using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Deadsmile.Core;
using Deadsmile.Launcher.Services;
using Deadsmile.Launcher.Views;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace Deadsmile.Launcher;

public sealed partial class MainWindow : Window
{
    private sealed record LauncherNotification(string Title, string Message, string Kind, string? EntityId, string? Slug, DateTimeOffset CreatedAt);
    public Localization Locale { get; } = new();
    public ApiClient Api { get; }
    public GameService Games { get; }
    public Game[] Catalog { get; private set; } = [];
    public JsonNode? User { get; private set; }
    private readonly Storage storage;
    private readonly InstallationService installs;
    private readonly DownloadService downloads;
    private readonly LiveLibrary live;
    private readonly AchievementService achievements;
    private readonly DispatcherQueueTimer downloadTimer;
    private readonly DispatcherQueueTimer heroTimer;
    private readonly DispatcherQueueTimer appToastTimer;
    private DispatcherQueueTimer? releaseCountdownTimer;
    private TextBlock? releaseCountdownLabel;
    private Game? releaseCountdownGame;
    private Game? selected;
    private Game? featuredGame;
    private readonly Game?[] featuredGames = new Game?[3];
    private readonly HashSet<string> wishlistIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LauncherNotification> localNotifications = [];
    private int homeSlideIndex;
    private bool homeHeroPaused, homeHeroAnimating, notificationsUnread, profileLoaded, profileLoading, changingNavigation, browseMode, changingBrowseFilters;
    private bool launcherUpdateChecking;
    private string page = "explore";
    private string? loggedNavigationState;
    private bool ready, refreshing, refreshAgain, twoFactor, authenticating, changingLanguage, connecting, commandBusy, closeDialog, itchConfigured, itchConnected;
    private int downloadDirty = 1, detailRevision;
    private string? pendingLaunch;
    private Image? heroImage;
    private Windows.Media.Playback.MediaPlayer? homeBannerPlayer;
#if !UI_VALIDATION
    private string? homeVideoGameId;
#endif
    private int homeMediaRevision;
    private string[] heroImages = [];
    private int heroIndex;
    private bool heroPaused;
    private readonly SemaphoreSlim accountGate = new(1, 1);
    public MainWindow()
    {
        LauncherLog.Info("Lifecycle", "MainWindow construction started");
        InitializeComponent();
        storage = new Storage();
        LauncherLog.Info("Lifecycle", $"settings root ready; games_directory={storage.Games}");
        Preferences = storage.Read("winui-appearance.json", new UiPreferences());
        Locale.Language = storage.Read("winui-language.json", "pt-BR");
        if (Locale.Language is not ("pt-BR" or "en" or "es")) Locale.Language = "pt-BR";
        var sessions = new SessionStore(storage);
        #if UI_VALIDATION
        Api = new ApiClient(Locale, testHandler: new UiValidationHandler());
#else
        Api = new ApiClient(Locale, sessions.Load(), sessions.Save);
#endif
        installs = new InstallationService(storage);
        var saves = new CloudSaveService(Api, storage);
        achievements = new AchievementService(Api, storage);
        Games = new GameService(Api, installs, saves, achievements);
        downloads = new DownloadService(Api, installs, Games.Busy);
        Games.DownloadBusy = downloads.Busy;
        live = new LiveLibrary(Api);
        Api.Invalidated += () => { if (!booting && User is not null) UI(async () => { User = null; achievements.Stop(); await Enter(); }); };
        saves.Conflict += _ => UI(() => { Notify(Locale.Error("SAVE_CONFLICT")); return Task.CompletedTask; });
        Games.Failed += ex => UI(() => { Notify(Locale.Error(ex)); return Task.CompletedTask; });
        Games.Changed += () => UI(() => { UpdateBusy(); UpdateFeaturedAction(); RefreshGameActions(); return Task.CompletedTask; });
        achievements.Unlocked += (_, achievement) => UI(() => { ShowAchievement(achievement); return Task.CompletedTask; });
        downloads.Changed += () => Interlocked.Exchange(ref downloadDirty, 1);
        downloads.Installed += (install, game) => UI(async () =>
        {
            try { DesktopIntegration.Shortcut(install, game); } catch { Notify(Locale.Error("GAME_SHORTCUT_CREATE_FAILED")); }
            await Refresh(); RefreshGameActions();
        });
        live.Changed += () => UI(async () => { await Refresh(); await LoadNews(); });
        live.EventReceived += item => UI(() => { ContentNotification(item); return Task.CompletedTask; });
        downloadTimer = DispatcherQueue.CreateTimer(); downloadTimer.Interval = TimeSpan.FromMilliseconds(250);
        downloadTimer.Tick += (_, _) =>
        {
            if (Interlocked.Exchange(ref downloadDirty, 0) != 0 || downloads.Jobs.Any(x =>
                x.Status == "complete" && x.CompletedAt is { } completed && DateTimeOffset.UtcNow - completed < TimeSpan.FromSeconds(3)))
            { RenderDownloads(); UpdateBusy(); }
        };
        downloadTimer.Start();
        appToastTimer = DispatcherQueue.CreateTimer(); appToastTimer.Interval = TimeSpan.FromSeconds(5);
        appToastTimer.Tick += (_, _) => { appToastTimer.Stop(); AppToast.Visibility = Visibility.Collapsed; };
        heroTimer = DispatcherQueue.CreateTimer(); heroTimer.Interval = TimeSpan.FromSeconds(5);
        heroTimer.Tick += (_, _) =>
        {
            if (!Preferences.RotateBanners || !MotionEnabled || !AppWindow.IsVisible) return;
            if (selected is not null && !heroPaused && heroImages.Length > 1 && heroImage is not null)
            {
                heroIndex = (heroIndex + 1) % heroImages.Length; SetImage(heroImage, heroImages[heroIndex]);
                var animation = new FadeInThemeAnimation(); Storyboard.SetTarget(animation, heroImage);
                var storyboard = new Storyboard(); storyboard.Children.Add(animation); storyboard.Begin();
            }
            else if (selected is null && page == "explore" && !homeHeroPaused &&
                string.IsNullOrWhiteSpace(SearchBox.Text) && !(InstalledFilter.IsChecked ?? false) && Catalog.Length > 1)
                _ = AdvanceHomeHeroAsync();
        };
        heroTimer.Start();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Icon.ico"));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 960;
            presenter.PreferredMinimumHeight = 640;
        }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1271, 796));
        ExtendsContentIntoTitleBar = true; SetTitleBar(AppTitleBar);
        if (AppWindowTitleBar.IsCustomizationSupported())
        { AppWindow.TitleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(255, 32, 32, 32); AppWindow.TitleBar.ButtonForegroundColor = Colors.White; }
        AppWindow.Closing += (_, args) =>
        {
            if (Games.AnyBusy || downloads.AnyBusy || commandBusy)
            { args.Cancel = true; UI(ConfirmClose); }
        };
        Closed += (_, _) =>
        {
            LauncherLog.Info("Lifecycle", "main window closed; disposing launcher services");
            live.Dispose(); achievements.Stop(); downloads.Dispose(); notifications?.Dispose(); bannerPlayer?.Dispose(); homeBannerPlayer?.Dispose();
            downloadTimer.Stop(); heroTimer.Stop(); appToastTimer.Stop(); releaseCountdownTimer?.Stop(); systemUi.ColorValuesChanged -= SystemColorsChanged; Api.Dispose();
        };
        VersionLabel.Text = "Deadsmile Games Launcher " + BuildInfo.Version;
        Root.SizeChanged += (_, _) => AdjustLayout();
        GameGrid.SizeChanged += (_, _) => AdjustLayout();
        PageLayout.SizeChanged += PageLayoutSizeChanged;
        Shell.SelectedItem = ExploreItem;
        ready = true;
        ApplyAppearance();
        Root.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        systemUi.ColorValuesChanged += SystemColorsChanged;
        ApplyLanguage();
        Root.Loaded += async (_, _) => await Boot();
        try { DesktopIntegration.RegisterProtocol(); }
        catch (Exception) { storage.Log("PROTOCOL_REGISTRATION_UNAVAILABLE"); }
        InitializeDesktop();
    }
    private void UI(Func<Task> action) => DispatcherQueue.TryEnqueue(async () =>
    {
        try { await action(); }
        catch (Exception ex)
        {
            LauncherLog.Error("UI", "queued UI operation failed", ex);
            Notify(Locale.Error(ex)); storage.Log(ex is LauncherException le ? le.Code : "UI_OPERATION_FAILED");
        }
    });
    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            LauncherLog.Error("UI", "guarded UI operation failed", ex);
            Notify(Locale.Error(ex)); storage.Log(ex is LauncherException le ? le.Code : "UI_OPERATION_FAILED");
        }
    }
    private void Notify(string text, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        LauncherLog.Info("UI", $"InfoBar shown; severity={severity}");
        Notice.Title = "";
        Notice.ActionButton = null;
        Notice.Message = text; Notice.Severity = severity; Notice.IsOpen = true;
    }
    private void ShowInAppToast(string title, string message)
    {
        if (!AppWindow.IsVisible) return;
        AppToastTitle.Text = title; AppToastMessage.Text = message; AppToast.Visibility = Visibility.Visible;
        appToastTimer.Stop(); appToastTimer.Start();
    }
    private void DismissAppToastClick(object sender, RoutedEventArgs e)
    { appToastTimer.Stop(); AppToast.Visibility = Visibility.Collapsed; }
    private async Task Boot()
    {
        LauncherLog.Info("Startup", "launcher shell loaded; boot sequence started");
        try
        {
            await StartBoot();
#if !UI_VALIDATION
            _ = CheckLauncherUpdatesAsync();
#endif
        }
        catch (Exception ex) { LauncherLog.Error("Startup", "boot sequence failed", ex); throw; }
    }
    private void ShowLogin() => UI(async () => { await OpenSignIn(); });
    private async Task Enter(bool alreadyLoaded = false)
    {
        LauncherLog.Info("Auth", $"entering launcher shell; state={(User is null ? "guest" : "authenticated")}; already_loaded={alreadyLoaded}");
        LoginPanel.Visibility = Visibility.Collapsed; Shell.Visibility = Visibility.Visible;
        SearchBox.Visibility = Visibility.Visible; AccountButton.Visibility = Visibility.Visible;
        AppTitleBar.IsPaneToggleButtonVisible = false; AppTitleBar.IsBackButtonVisible = true;
        UpdateAccount(); PasswordBox.Password = ""; CodeBox.Text = ""; LoginError.IsOpen = false;
        if (!alreadyLoaded) await Refresh(); ShowPage(); loginDialog?.Hide();
#if !UI_VALIDATION
        live.Start(User is not null); if (User is not null) achievements.Start(User.S("id"));
#endif
        if (User is not null && pendingLaunch is { } id)
        { pendingLaunch = null; var game = Catalog.FirstOrDefault(x => x.Id == id); if (game is not null) await Guard(() => LaunchWithSequence(game)); }
    }
    private async void LoginClick(object sender, RoutedEventArgs e) => await SignIn();
    private async void LoginKeyDown(object sender, KeyRoutedEventArgs e)
    { if (e.Key == VirtualKey.Enter) { e.Handled = true; await SignIn(); } }
    private async Task SignIn()
    {
        if (authenticating) return;
        authenticating = true; LoginButton.IsEnabled = false; LoginError.IsOpen = false; LoginError.Severity = InfoBarSeverity.Error;
        try
        {
            var n = twoFactor ? await Api.Post("/auth/verify-2fa", new { token = CodeBox.Text.Trim() }) :
                await Api.Post("/auth/launcher-login", new { email = EmailBox.Text.Trim(), password = PasswordBox.Password });
            if (n.B("requiresTwoFactor"))
            {
                twoFactor = true; LoginHeading.Text = Locale.T("Verify sign in"); LoginBackButton.Visibility = Visibility.Visible; CredentialsPanel.Visibility = Visibility.Collapsed; CodeBox.Visibility = Visibility.Visible;
                CodeBox.Text = ""; CodeBox.Focus(FocusState.Programmatic); LoginButton.Content = Locale.T("Verify");
            }
            else { User = await Api.Get("/auth/me"); await Enter(); }
        }
        catch (Exception ex)
        {
            LoginError.Message = Locale.Error(ex); LoginError.IsOpen = true;
            ResendButton.Visibility = ex is LauncherException { Code: "EMAIL_NOT_VERIFIED" } ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { authenticating = false; LoginButton.IsEnabled = true; UpdateBusy(); }
    }
    private async void ResendClick(object sender, RoutedEventArgs e)
    {
        if (authenticating) return; authenticating = true;
        try { await Api.Post("/auth/resend-email", new { email = EmailBox.Text.Trim(), password = PasswordBox.Password });
            LoginError.Message = Locale.T("Verification email sent."); LoginError.Severity = InfoBarSeverity.Success; LoginError.IsOpen = true; }
        catch (Exception ex) { LoginError.Message = Locale.Error(ex); LoginError.IsOpen = true; }
        finally { authenticating = false; }
    }
    private void LoginBackClick(object sender, RoutedEventArgs e)
    {
        if (authenticating) return;
        twoFactor = false; LoginHeading.Text = Locale.T("Sign in"); CodeBox.Text = ""; CodeBox.Visibility = Visibility.Collapsed;
        CredentialsPanel.Visibility = Visibility.Visible; LoginBackButton.Visibility = Visibility.Collapsed;
        LoginButton.Content = Locale.T("Sign in"); LoginError.IsOpen = false;
    }
    private void RegisterClick(object sender, RoutedEventArgs e) => DesktopIntegration.Open(Urls.Website + "/register");
    private void ForgotClick(object sender, RoutedEventArgs e) => DesktopIntegration.Open(Urls.Website + "/forgot-password");
    private void WebsiteClick(object sender, RoutedEventArgs e) => DesktopIntegration.Open(Urls.Website);
    private async void LogoutClick(object sender, RoutedEventArgs e)
    {
        if (AllBusy) return;
        await accountGate.WaitAsync();
        try
        {
            if (AllBusy) return;
            await Api.Post("/auth/logout"); Api.ClearSession(); User = null; profileLoaded = false; privacyLoaded = false; wishlistIds.Clear();
            live.Stop(); achievements.Stop(); Catalog = []; GameGrid.ItemsSource = null; await Enter();
        }
        catch (Exception ex) { Notify(Locale.Error(ex)); }
        finally { accountGate.Release(); }
    }
    private async Task Refresh()
    {
        if (refreshing) { refreshAgain = true; return; }
        var user = User.S("id"); refreshing = true; BusyRing.IsActive = true; UpdateBusy();
        try
        {
            if (User is not null)
            {
                var connection = await Api.Get("/integrations/itch");
                itchConfigured = connection.B("configured"); itchConnected = connection.B("connected");
                ItchStatus.Text = Locale.T(itchConnected ? "Connected to itch.io" : "Connect itch.io to sync purchased games.");
                ItchButton.Tag = itchConnected; ItchButton.Content = Locale.T(itchConnected ? "Disconnect itch.io" : "Connect itch.io");
            }
            else { itchConfigured = itchConnected = false; ItchStatus.Text = Locale.T("Sign in to manage your account."); ItchButton.Content = Locale.T("Sign in"); }
            var catalog = await PublicCatalog.Load(Api, User is not null);
            if (User.S("id") != user) return;
            var legacyReady = User is not null && await DetectLegacyFreeInstallations(catalog);
            await installs.Refresh(catalog, id => Games.Busy(id) || downloads.Busy(id), legacyReady);
            Catalog = catalog; RenderCatalog();
            if (User is not null)
            {
                try
                {
                    var wishlist = await Api.Get("/wishlist");
                    wishlistIds.Clear();
                    foreach (var item in wishlist.Items())
                        if (Guid.TryParse(item.S("id", "gameId"), out var wishlistId)) wishlistIds.Add(wishlistId.ToString());
                }
                catch (Exception ex)
                {

                    storage.Log(ex is LauncherException le ? le.Code : "WISHLIST_REFRESH_UNAVAILABLE");
                }
            }
            RefreshGameActions();
        }
        finally { refreshing = false; BusyRing.IsActive = false; UpdateBusy();
            if (refreshAgain) { refreshAgain = false; UI(Refresh); } }
    }
    private async Task<bool> DetectLegacyFreeInstallations(IEnumerable<Game> catalog)
    {
        var canMigrateLegacyFolders = true;
        foreach (var game in catalog)
        {
            if (!game.IsReleased || !game.Data.S("accessType").Equals("free", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (string.IsNullOrWhiteSpace(game.Slug)) continue;
                var legacyFolder = Path.Combine(storage.Games, Urls.Slug(game.Slug));
                PathGuard.RequireInside(storage.Games, legacyFolder);
                if (!Directory.Exists(legacyFolder) || InstallationService.FindExe(legacyFolder) is null) continue;
                if (!game.InLibrary)
                {
                    try
                    {
                        await Api.Post("/library/" + Urls.Id(game.Id), new { });
                        if (game.Data is JsonObject data)
                        {
                            data["owned"] = true;
                            data["inLibrary"] = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        canMigrateLegacyFolders = false;
                        storage.Log(ex is LauncherException failure ? failure.Code : "EXTERNAL_FREE_GAME_CLAIM_FAILED");
                        continue;
                    }
                }
                DesktopNotice(Locale.T("Free game installation detected"), game.Title + " · " + Locale.T("Added to library."),
                    "game", game.Id, game.Slug);
            }
            catch (Exception ex)
            {
                storage.Log(ex is LauncherException failure ? failure.Code : "EXTERNAL_FREE_GAME_DETECTION_FAILED");
            }
        }
        return canMigrateLegacyFolders;
    }
    private async void RefreshClick(object sender, RoutedEventArgs e) => await Guard(Refresh);
    private void NavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!ready || changingNavigation) return;

        if (!args.IsSettingsSelected && args.SelectedItem is null && page == "account") return;
        RememberPage();
        page = args.IsSettingsSelected ? "settings" : (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "explore";
        selected = null; detailRevision++; ShowPage();
    }
    private void TitleBackRequested(TitleBar sender, object args)
    { NavigateBack(); }
    private void TitlePaneToggleRequested(TitleBar sender, object args) => Shell.IsPaneOpen = !Shell.IsPaneOpen;
    private void ShowPage()
    {

        if (page != "explore") browseMode = false;
        if (page == "account" && User is null)
        {
            page = "explore";
            selected = null;
        }
        var navigationState = selected is null ? page : page + "/detail";
        if (!string.Equals(loggedNavigationState, navigationState, StringComparison.Ordinal))
        {
            loggedNavigationState = navigationState;
            LauncherLog.Info("Navigation", $"page changed; destination={navigationState}");
        }
        if (selected is null) { heroImage = null; heroImages = []; bannerPlayer?.Dispose(); bannerPlayer = null; }
        if (selected is not null || page != "explore") StopHomeVideo();
        CatalogPanel.Visibility = selected is null && (page is "explore" or "library") ? Visibility.Visible : Visibility.Collapsed;
        DetailPanel.Visibility = selected is not null ? Visibility.Visible : Visibility.Collapsed;
        DownloadsPanel.Visibility = selected is null && page == "downloads" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = selected is null && page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        AccountPanel.Visibility = selected is null && page == "account" ? Visibility.Visible : Visibility.Collapsed;
        PageToolbar.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
        StoreSubnav.Visibility = page == "explore" && selected is null ? Visibility.Visible : Visibility.Collapsed;
        AppTitleBar.IsBackButtonVisible = true;
        AppTitleBar.IsBackButtonEnabled = selected is not null || page != "explore" || history.Count > 0;
        ContentPage.Visibility = selected is null && page is "wishlist" or "news" ? Visibility.Visible : Visibility.Collapsed;
        HomeNews.Visibility = page == "explore" && Preferences.ShowNewswireOnHome && newsItems.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selected is null) UpdateHomeHeroControls();
        CollapseLabel.Visibility = Shell.IsPaneOpen ? Visibility.Visible : Visibility.Collapsed;
        if (ContentPage.Visibility == Visibility.Visible) UI(RenderContentPage);
        PageHeading.Text = Locale.T(page switch { "explore" => "Store", "library" => "Library", "downloads" => "Downloads", "settings" => "Settings", "account" => "My account", "wishlist" => "Wishlist", "news" => "Newswire", _ => "Store" });
        changingNavigation = true;
        try { Shell.SelectedItem = page switch { "library" => LibraryItem, "downloads" => DownloadsItem, "wishlist" => WishlistItem, "news" => NewsItem, "account" => null, _ => ExploreItem }; }
        finally { changingNavigation = false; }
        RenderCatalog(); RenderDownloads(); AdjustLayout();
    }
    private void AdjustLayout()
    {
        if (LoginLayout is null || GameGrid is null) return;
        LoginLayout.MinHeight = 0;
        SearchBox.Width = Root.ActualWidth < 900 ? 180 : Math.Clamp(Root.ActualWidth * 0.4, 180, 600);
        AppTitleBar.Title = "Deadsmile Games Launcher";
        if (ContentPage.ActualWidth > 0) ContentRows.Width = Math.Max(0, ContentPage.ActualWidth - 16);
        if (DetailPanel.ActualWidth > 0) DetailContent.Width = Math.Max(0, DetailPanel.ActualWidth - 16);
        if (DownloadsPanel.ActualWidth > 0)
        {
            DownloadRows.Width = Math.Max(0, DownloadsPanel.ActualWidth - 16);
            foreach (var grid in DownloadRows.Children.OfType<GridView>()) grid.Width = Math.Max(252, DownloadRows.Width - 8);
        }
        if (SettingsPanel.ActualWidth > 0) SettingsBody.Width = Math.Max(0, SettingsPanel.ActualWidth - 16);
        if (AccountPanel.ActualWidth > 0) AccountBody.Width = Math.Max(0, AccountPanel.ActualWidth - 16);
        if (HomeHeroSurface.ActualWidth > 0 && FeaturedVideo.Visibility == Visibility.Visible)
        { FeaturedVideo.Width = HomeHeroSurface.ActualWidth; FeaturedVideo.Height = HomeHeroSurface.ActualHeight; }
        CatalogHeader.Width = Math.Max(0, GameGrid.ActualWidth - 16);
        var browsing = page == "explore" && browseMode && selected is null;
        BrowseFiltersColumn.Width = new GridLength(browsing ? 248 : 0);
        BrowseFilters.Visibility = browsing ? Visibility.Visible : Visibility.Collapsed;
        var showFeatureRail = page == "explore" && !browseMode && Root.ActualWidth >= 1160 &&
            featuredGames.Any(game => game is not null);
        FeaturedSide.Visibility = showFeatureRail ? Visibility.Visible : Visibility.Collapsed;
        FeaturedSideColumn.Width = new GridLength(showFeatureRail ? 1 : 0, GridUnitType.Star);
        FeaturedPanel.ColumnDefinitions[0].Width = new GridLength(showFeatureRail ? 1.65 : 1, GridUnitType.Star);
        FeaturedPanel.Visibility = featuredGame is not null && !browseMode && Root.ActualHeight >= 600 ? Visibility.Visible : Visibility.Collapsed;
        FeaturedPanel.Height = Root.ActualWidth >= 1160 ? 360 : 280;
        StoreDiscoverButton.Style = (Style)Application.Current.Resources[browseMode ? "SubtleButtonStyle" : "AccentButtonStyle"];
        StoreBrowseButton.Style = (Style)Application.Current.Resources[browseMode ? "AccentButtonStyle" : "SubtleButtonStyle"];
    }
    private void RenderCatalog()
    {
        RefreshGenreFilter();
        var query = page is "explore" or "library" ? SearchBox.Text?.Trim() ?? "" : "";
        var items = Catalog.Where(x => (page != "library" || x.InLibrary) &&
            (!(InstalledFilter.IsChecked ?? false) || installs.Installed.ContainsKey(x.Id)) &&
            x.SearchText.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        if (page == "explore" && browseMode)
        {
            var price = (PriceFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";
            var genre = GenreFilter.SelectedItem as string;
            items = items.Where(game =>
                (price == "all" || (price == "free" && game.IsFree) || (price == "paid" && !game.IsFree)) &&
                (string.IsNullOrEmpty(genre) || genre == Locale.T("All genres") ||
                    game.Data.At("genres").Items().Any(item => item.S().Equals(genre, StringComparison.CurrentCultureIgnoreCase))))
                .ToArray();
        }
        featuredGame = page == "explore" && !browseMode && selected is null && query.Length == 0 &&
            !(InstalledFilter.IsChecked ?? false) && items.Length > 0
            ? items[homeSlideIndex % items.Length] : null;
        var catalogItems = featuredGame is null ? items :
            items.Where(x => !x.Id.Equals(featuredGame.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
        GameGrid.ItemsSource = catalogItems;
        if (featuredGame is null) StopHomeVideo();
        if (featuredGame is not null)
        {
            FeaturedImage.Source = null;
            SetImage(FeaturedImage, featuredGame.HeroImages.FirstOrDefault() ?? featuredGame.Cover);
            FeaturedTitle.Text = featuredGame.Title; FeaturedGenres.Text = featuredGame.Genres;
            UpdateFeaturedAction();
            if (selected is null && page == "explore") _ = ConfigureHomeVideo(featuredGame);
        }
        Array.Fill(featuredGames, null);
        var sideGames = page == "explore" && !browseMode ? catalogItems.Take(3).ToArray() : [];
        for (var index = 0; index < featuredGames.Length; index++)
        {
            featuredGames[index] = index < sideGames.Length ? sideGames[index] : null;
        }
        SetImage(SecondaryFeaturedImage, sideGames.ElementAtOrDefault(0)?.Poster ?? "");
        SetImage(ThirdFeaturedImage, sideGames.ElementAtOrDefault(1)?.Poster ?? "");
        SetImage(FourthFeaturedImage, sideGames.ElementAtOrDefault(2)?.Poster ?? "");
        SecondaryFeaturedTitle.Text = sideGames.ElementAtOrDefault(0)?.Title ?? "";
        ThirdFeaturedTitle.Text = sideGames.ElementAtOrDefault(1)?.Title ?? "";
        FourthFeaturedTitle.Text = sideGames.ElementAtOrDefault(2)?.Title ?? "";
        SecondaryFeature.Visibility = sideGames.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ThirdFeature.Visibility = sideGames.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        FourthFeature.Visibility = sideGames.Length > 2 ? Visibility.Visible : Visibility.Collapsed;
        AdjustLayout();
        EmptyCatalog.Text = Locale.T(page == "library" ? "Your library is empty." : "No games found.");
        EmptyCatalog.Visibility = catalogItems.Length == 0 && featuredGame is null ? Visibility.Visible : Visibility.Collapsed;
    }
    private void NavigationInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (!ready) return;
        if (args.InvokedItemContainer is NavigationViewItem item && item.Tag?.ToString() == page)
        {
            selected = null;
            detailRevision++;
            ShowPage();
            if (page is "news" or "wishlist") UI(RenderContentPage);
        }
    }
    private void NavigationCompactClick(object sender, RoutedEventArgs e) => NavigationChoice.SelectedIndex = 0;
    private void NavigationExpandedClick(object sender, RoutedEventArgs e) => NavigationChoice.SelectedIndex = 1;
    private void SearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!ready || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        SearchSuggestions(sender.Text); RenderCatalog();
    }
    private async void SearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    { await ChooseSearch(args.ChosenSuggestion ?? searchResults.FirstOrDefault()); }
    private void SearchChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    { if (args.SelectedItem is SearchEntry entry) sender.Text = entry.Title; }
    private void UpdateFeaturedAction()
    {
        if (featuredGame is not { } game)
        {
            FeaturedButton.Content = Locale.T("View details");
            FeaturedButton.IsEnabled = true;
            return;
        }
        var canLaunch = installs.Installed.ContainsKey(game.Id) && game.CanLaunch;
        var running = Games.Running.Any(entry => entry.Game.Id == game.Id && !entry.Process.HasExited);
        var label = canLaunch ? running ? "Stop" : "Play" : "View details";
        FeaturedButton.Content = Locale.T(label);
        AutomationProperties.SetName(FeaturedButton, Locale.T(label));
        FeaturedButton.IsEnabled = running || (!Games.Busy(game.Id) && !downloads.Busy(game.Id) && !commandBusy);
    }
    private async Task AdvanceHomeHeroAsync(int direction = 1, bool manual = false)
    {
        if (homeHeroAnimating || (homeHeroPaused && !manual) || selected is not null || page != "explore" || Catalog.Length < 2) return;
        homeHeroAnimating = true;
        try
        {
            var outgoing = new TranslateTransform();
            HomeHeroSurface.RenderTransform = outgoing;
            HomeHeroSurface.Opacity = 1;
            var leave = new Storyboard();
            var leaveX = new DoubleAnimation
            {
                To = direction >= 0 ? -72 : 72, Duration = TimeSpan.FromMilliseconds(230),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(leaveX, outgoing);
            Storyboard.SetTargetProperty(leaveX, "X");
            var leaveFade = new DoubleAnimation { To = 0.82, Duration = TimeSpan.FromMilliseconds(230) };
            Storyboard.SetTarget(leaveFade, HomeHeroSurface);
            Storyboard.SetTargetProperty(leaveFade, "Opacity");
            leave.Children.Add(leaveX); leave.Children.Add(leaveFade); leave.Begin();
            await Task.Delay(250);
            if ((homeHeroPaused && !manual) || page != "explore" || selected is not null) return;
            homeSlideIndex = (homeSlideIndex + direction + Catalog.Length) % Catalog.Length;
            RenderCatalog();
            var incoming = new TranslateTransform { X = direction >= 0 ? 72 : -72 };
            HomeHeroSurface.RenderTransform = incoming;
            HomeHeroSurface.Opacity = 0.82;
            var enter = new Storyboard();
            var enterX = new DoubleAnimation
            {
                To = 0, Duration = TimeSpan.FromMilliseconds(280),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(enterX, incoming);
            Storyboard.SetTargetProperty(enterX, "X");
            var enterFade = new DoubleAnimation { To = 1, Duration = TimeSpan.FromMilliseconds(280) };
            Storyboard.SetTarget(enterFade, HomeHeroSurface);
            Storyboard.SetTargetProperty(enterFade, "Opacity");
            enter.Children.Add(enterX); enter.Children.Add(enterFade); enter.Begin();
            await Task.Delay(300);
        }
        finally
        {
            HomeHeroSurface.RenderTransform = new TranslateTransform();
            HomeHeroSurface.Opacity = 1;
            homeHeroAnimating = false;
        }
    }
    internal static bool IsHeroInteractiveSource(DependencyObject? source, DependencyObject surface)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, surface))
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return true;
            current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private async void HomeHeroSurfaceTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (IsHeroInteractiveSource(e.OriginalSource as DependencyObject, HomeHeroSurface)) return;
        if (featuredGame is not { } game) return;
        e.Handled = true;
        await Guard(() => LoadDetail(game));
    }

    private async void FeaturedClick(object sender, RoutedEventArgs e)
    {
        if (featuredGame is not { } game) return;
        if (installs.Installed.ContainsKey(game.Id) && game.CanLaunch)
        {
            if (Games.Running.Any(entry => entry.Game.Id == game.Id && !entry.Process.HasExited))
                Games.Stop(game.Id);
            else
                await LaunchWithSequence(game);
            UpdateFeaturedAction();
            return;
        }
        await LoadDetail(game);
    }
    private async void SecondaryFeaturedClick(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(((Button)sender).Tag?.ToString(), out var index) && index >= 0 && index < featuredGames.Length && featuredGames[index] is { } game)
            await LoadDetail(game);
    }
    private void FilterChanged(object sender, RoutedEventArgs e) { if (ready) RenderCatalog(); }
    private async void GameClick(object sender, ItemClickEventArgs e)
    { if (e.ClickedItem is Game game) await LoadDetail(game); }
    private async Task LoadDetail(Game game)
    {
        RememberPage(); selected = game; ShowPage(); var revision = ++detailRevision;
        heroImage = null; heroImages = [];
        DetailContent.Children.Clear(); DetailContent.Children.Add(new ProgressRing { IsActive = true });
        try
        {
            var detail = await Api.Get("/games/" + Urls.Slug(game.Slug));
            if (revision != detailRevision) return;
            if (detail is null) throw new LauncherException("INVALID_RESPONSE");
            selected = game.Merge(new Game(detail)); RenderDetail(selected);
        }
        catch (Exception ex)
        {
            if (revision != detailRevision) return;
            DetailContent.Children.Clear(); DetailContent.Children.Add(Text(Locale.Error(ex)));
            DetailContent.Children.Add(Action("Try again", () => LoadDetail(game)));
        }
    }
    private void RefreshGameActions() { if (selected is not null) RenderDetail(selected); }
    private Button Action(string key, Func<Task> callback, bool primary = false)
    {
        var b = new Button { Content = Locale.T(key) };
        if (primary) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click += async (_, _) => await Guard(callback); return b;
    }
    private TextBlock Text(string text, double size = 14, bool heading = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources[heading ? (size >= 36 ? "TitleLargeTextBlockStyle" : size >= 26 ? "TitleTextBlockStyle" : "SubtitleTextBlockStyle") : "BodyTextBlockStyle"]
    };
    private Border Section(string title, UIElement content)
    {
        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(new TextBlock { Text = Locale.T(title), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        panel.Children.Add(content);
        return new Border { Style = (Style)Application.Current.Resources["Panel"], Child = panel };
    }
    private MenuFlyout BuildGameContextFlyout(Game game)
    {
        var flyout = new MenuFlyout();
        var busy = Games.Busy(game.Id) || downloads.Busy(game.Id) || commandBusy;
        void Add(string key, Func<Task> callback, bool enabled = true, Symbol symbol = Symbol.Accept)
        {
            var item = new MenuFlyoutItem { Text = Locale.T(key), Icon = new SymbolIcon(symbol), IsEnabled = enabled && !busy };
            item.Click += async (_, _) => await Guard(callback);
            flyout.Items.Add(item);
        }
        if (installs.Installed.ContainsKey(game.Id))
        {
            var running = Games.Running.Any(entry => entry.Game.Id == game.Id && !entry.Process.HasExited);
            if (game.CanLaunch)
                Add(running ? "Stop" : "Play", () =>
                {
                    if (running) { Games.Stop(game.Id); return Task.CompletedTask; }
                    return LaunchWithSequence(game);
                }, true, running ? Symbol.Stop : Symbol.Play);
            Add("Update game", async () =>
            {
                var remote = await Api.Metadata(game.Id);
                if (Versions.Compare(remote.Version, installs.Installed[game.Id].Version) > 0) await Download(game);
                else Notify(Locale.T("No update available."), InfoBarSeverity.Informational);
            }, true, Symbol.Refresh);
            Add("Uninstall", () => Uninstall(game), true, Symbol.Delete);
        }
        else if (game.DownloadAvailable && (game.CanLaunch || game.Data.S("accessType") == "free" || User is null))
            Add("Install", () => Download(game), true, Symbol.Download);
        if (flyout.Items.Count > 0) flyout.Items.Add(new MenuFlyoutSeparator());
        var inWishlist = wishlistIds.Contains(Urls.Id(game.Id));
        Add(inWishlist ? "Remove from wishlist" : "Add to wishlist",
            () => ToggleWishlist(game), true, Symbol.Favorite);
        return flyout;
    }
    private void GameCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Border card && card.DataContext is Game game)
        {
            card.Background = CenteredArtwork(game.Poster);
            card.RenderTransform = new ScaleTransform();
            card.ContextFlyout = BuildGameContextFlyout(game);
            var upcoming = !game.IsReleased && game.Data.S("status") is "announced" or "in_development";
            var parent = VisualTreeHelper.GetParent(card) as StackPanel;
            if (parent is not null)
            {
                var oldDate = parent.Children.OfType<TextBlock>().FirstOrDefault(child => Equals(child.Tag, "ReleaseDateLabel"));
                if (oldDate is not null) parent.Children.Remove(oldDate);
            }
            if (upcoming)
            {
                var badge = new Border
                {
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(232, 32, 32, 32)),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 6, 10, 6),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(10),
                    Child = Text(Locale.T("Coming soon"), 12, true)
                };
                AutomationProperties.SetName(badge, Locale.T("Coming soon"));
                card.Child = new Grid { Children = { badge } };
                AutomationProperties.SetName(card, game.Title + " · " + Locale.T("Coming soon"));
                var release = FormatDate(game.Data.S("releaseDate"));
                if (release.Length > 0 && parent is not null)
                {
                    var dateLabel = new TextBlock
                    {
                        Text = Locale.T("Release date") + ": " + release,
                        Tag = "ReleaseDateLabel",
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        TextWrapping = TextWrapping.Wrap
                    };
                    AutomationProperties.SetName(dateLabel, Locale.T("Release date") + ": " + release);
                    parent.Children.Add(dateLabel);
                }
            }
        }
    }
    private void GameCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border card) return;
        if (card.Tag is not Brush) card.Tag = card.BorderBrush;
        card.BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        card.BorderThickness = new Thickness(2);
        AnimateGameCard(card, 1.025);
    }

    private void GameCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border card) return;
        if (card.Tag is Brush previous) card.BorderBrush = previous;
        card.BorderThickness = new Thickness(1);
        AnimateGameCard(card, 1);
    }

    private void AnimateGameCard(Border card, double scaleValue)
    {
        if (card.RenderTransform is not ScaleTransform scale) return;
        if (!MotionEnabled)
        {
            scale.ScaleX = scaleValue;
            scale.ScaleY = scaleValue;
            return;
        }
        var storyboard = new Storyboard();
        foreach (var property in new[] { "ScaleX", "ScaleY" })
        {
            var animation = new DoubleAnimation
            {
                To = scaleValue,
                Duration = TimeSpan.FromMilliseconds(150),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, scale);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
        storyboard.Begin();
    }

    private static ImageBrush CenteredArtwork(string value)
    {
        ImageSource source;
        #if UI_VALIDATION
        if (value.Contains("fixture.invalid", StringComparison.Ordinal))
            source = new BitmapImage(new Uri("ms-appx:///Assets/StoreLogo.png"));
        else
        #endif
        {
            var safe = Urls.Image(value);
            source = string.IsNullOrWhiteSpace(safe)
                ? new BitmapImage(new Uri("ms-appx:///Assets/StoreLogo.png"))
                : safe.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                    ? new SvgImageSource(new Uri(safe)) : new BitmapImage(new Uri(safe));
        }
        return new ImageBrush
        {
            ImageSource = source, Stretch = Stretch.UniformToFill,
            AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center
        };
    }
    private static void SetImage(Image image, string value)
    {
        #if UI_VALIDATION
        if (value.Contains("fixture.invalid", StringComparison.Ordinal))
        { image.Source = new BitmapImage(new Uri("ms-appx:///Assets/StoreLogo.png")); return; }
#endif
        if (Urls.Https(value) is { } uri) image.Source = uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? new SvgImageSource(uri) : new BitmapImage(uri);
    }
    private async Task Download(Game game)
    {
        if (!game.IsReleased)
        {
            Notify(Locale.Error(new LauncherException("GAME_NOT_RELEASED", 409)));
            return;
        }
        if (!game.DownloadAvailable)
        {
            Notify(Locale.Error(new LauncherException("GAME_RELEASE_NOT_CONFIGURED", 409)));
            return;
        }
        if (!await RequireAccount()) return;
        await accountGate.WaitAsync();
        try
        {
            if (User is null) return;
            if (Games.Busy(game.Id)) throw new LauncherException("GAME_RUNNING");
            if (game.Data.S("accessType") == "free" && !game.InLibrary) { await Api.Post("/library/" + game.Id); await Refresh(); }
            downloads.Enqueue(game); page = "downloads"; selected = null; detailRevision++; ShowPage();
        }
        finally { accountGate.Release(); }
    }
    private Grid WrapActions(IEnumerable<Button> buttons)
    {
        var grid = new Grid { RowSpacing = 12, ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var b in buttons) { b.HorizontalAlignment = HorizontalAlignment.Stretch; grid.Children.Add(b); }
        var last = 0;
        void Arrange()
        {
            var count = Math.Max(1, (int)(grid.ActualWidth / 190)); if (count == last) return; last = count;
            grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
            for (var i = 0; i < count; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < (grid.Children.Count + count - 1) / count; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < grid.Children.Count; i++) { Grid.SetColumn((FrameworkElement)grid.Children[i], i % count); Grid.SetRow((FrameworkElement)grid.Children[i], i / count); }
        }
        grid.SizeChanged += (_, _) => Arrange(); Arrange(); return grid;
    }
    private static Windows.UI.Color HeroAccent(Game game) =>
        Windows.UI.Color.FromArgb(255, 74, 49, 40);

    private async Task StartPreRegistration(Game game)
    {
        if (!await RequireAccount() || User is null) return;
        if (!game.PreorderWindowOpen)
        {
            Notify(Locale.T("The pre-registration window is closed."), InfoBarSeverity.Informational);
            return;
        }

        var names = User.S("fullName").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var firstName = new TextBox { Header = Locale.T("First name"), MaxLength = 100, Text = names.FirstOrDefault() ?? "" };
        var lastName = new TextBox { Header = Locale.T("Last name"), MaxLength = 100, Text = names.Length > 1 ? names[1] : "" };
        var age = new TextBox { Header = Locale.T("Age"), MaxLength = 3, PlaceholderText = "18" };
        var note = new TextBlock
        {
            Text = Locale.T("Your account email will receive a confirmation message.") + " " + User.S("email"),
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"]
        };
        var content = new StackPanel { Spacing = 12, MinWidth = 320 };
        content.Children.Add(firstName);
        content.Children.Add(lastName);
        content.Children.Add(age);
        content.Children.Add(note);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            Title = Locale.T("Pre-register") + " · " + game.Title,
            Content = content,
            PrimaryButtonText = Locale.T("Pre-register"),
            CloseButtonText = Locale.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        if (string.IsNullOrWhiteSpace(firstName.Text) || string.IsNullOrWhiteSpace(lastName.Text) ||
            !int.TryParse(age.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var ageValue) ||
            ageValue is < 1 or > 120)
        {
            Notify(Locale.T("Enter your first name, last name and age."));
            return;
        }

        try
        {
            await Api.Post("/preorders/" + Urls.Slug(game.Slug), new
            {
                firstName = firstName.Text.Trim(),
                lastName = lastName.Text.Trim(),
                age = ageValue,
                email = User.S("email").Trim(),
                locale = Locale.Language
            });
            if (game.Data is JsonObject data)
            {
                data["preorderRegistered"] = true;
                data["preorderStatus"] = "pending";
            }
            selected = game;
            RenderDetail(game);
            Notify(Locale.T("A confirmation email has been sent. Open your inbox to finish pre-registration."), InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            Notify(Locale.Error(ex));
        }
    }

    private void AddReleaseCountdown(Game game, StackPanel contents)
    {
        if (game.IsReleased || string.IsNullOrWhiteSpace(game.Data.S("releaseDate"))) return;
        releaseCountdownGame = game;
        releaseCountdownLabel = Text("", 18, true);
        AutomationProperties.SetName(releaseCountdownLabel, Locale.T("Release countdown"));
        var group = new StackPanel { Spacing = 7 };
        group.Children.Add(Text(Locale.T("Release countdown"), 12, true));
        group.Children.Add(releaseCountdownLabel);
        var panel = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(218, 32, 32, 32)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = group
        };
        AutomationProperties.SetName(panel, Locale.T("Release countdown"));
        contents.Children.Add(panel);
        UpdateReleaseCountdown();
        if (releaseCountdownTimer is null)
        {
            releaseCountdownTimer = DispatcherQueue.CreateTimer();
            releaseCountdownTimer.Interval = TimeSpan.FromMinutes(1);
            releaseCountdownTimer.Tick += (_, _) => UpdateReleaseCountdown();
        }
        releaseCountdownTimer.Start();
    }

    private void UpdateReleaseCountdown()
    {
        if (releaseCountdownGame is not { } game || releaseCountdownLabel is null) return;
        var release = ReleaseSchedule.GetReleaseInstant(game.Data.S("releaseDate", "release_date"));
        if (release is null)
        {
            releaseCountdownLabel.Text = Locale.T("To be announced");
            return;
        }

        var remaining = release.Value - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            releaseCountdownLabel.Text = Locale.T("Release date needs an update");
            return;
        }
        if (remaining.TotalDays >= 1)
        {
            var days = (int)Math.Ceiling(remaining.TotalDays);
            releaseCountdownLabel.Text = Locale.T("Releases in") + " " + days + " " +
                Locale.T(days == 1 ? "day" : "days");
        }
        else if (remaining.TotalHours >= 1)
        {
            var hours = (int)Math.Ceiling(remaining.TotalHours);
            releaseCountdownLabel.Text = Locale.T("Releases in") + " " + hours + " " + Locale.T("hours");
        }
        else
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
            releaseCountdownLabel.Text = Locale.T("Releases in") + " " + minutes + " " + Locale.T("minutes");
        }
    }

    private void RenderDetail(Game game)
    {
        releaseCountdownTimer?.Stop();
        releaseCountdownLabel = null;
        releaseCountdownGame = null;
        DetailContent.Children.Clear(); heroImages = game.HeroImages; heroIndex = 0;
        var hero = new Grid { Height = 360, MaxHeight = 360, CornerRadius = new CornerRadius(8) };
        var hasStoreScreenshots = game.Store.At("screenshots").Items().Any();
        var hasBackgroundVideo = game.BackgroundVideo.Length > 0;
        var backdropUrl = hasBackgroundVideo
            ? game.Cover.Length > 0 ? game.Cover : game.Poster
            : hasStoreScreenshots ? game.HeroImages.FirstOrDefault() ?? game.Cover
            : game.Poster.Length > 0 ? game.Poster : game.Cover;
        hero.Background = Root.Background;
        hero.Children.Add(new Border
        {
            Background = CenteredArtwork(backdropUrl),
            CornerRadius = new CornerRadius(8)
        });
        heroImage = new Image
        {
            Height = 360, MaxHeight = 360, Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = hasStoreScreenshots && !hasBackgroundVideo ? Visibility.Visible : Visibility.Collapsed
        };
        var banner = heroImage;
        if (hasStoreScreenshots && !hasBackgroundVideo) SetImage(heroImage, backdropUrl);
        hero.Children.Add(heroImage);
        var accentOverlay = new Border
        {
            Background = CreateHeroShade(HeroAccent(game)),
            CornerRadius = new CornerRadius(8)
        };
        hero.Children.Add(accentOverlay);
        hero.ContextFlyout = BuildGameContextFlyout(game);
        var contents = new StackPanel { Spacing = 16, Padding = new Thickness(24), MaxWidth = 640, RequestedTheme = ElementTheme.Dark,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var hasProductIcon = !string.IsNullOrWhiteSpace(game.ProductIcon);
        var identity = new Grid { ColumnSpacing = hasProductIcon ? 24 : 0 };
        if (hasProductIcon)
        {
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = new Image { Width = 96, Height = 96, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };
            SetImage(icon, game.ProductIcon);
            identity.Children.Add(new Border { Width = 96, Height = 96, CornerRadius = new CornerRadius(16), Child = icon });
        }
        else identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var heading = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(Text(game.Title, 28, true));
        var publisher = game.Data.S("publisher"); if (publisher.Length == 0) publisher = game.Store.S("publisher");
        if (publisher.Length > 0) heading.Children.Add(Text(publisher));
        if (game.Genres.Length > 0) heading.Children.Add(Text(game.Genres));
        Grid.SetColumn(heading, hasProductIcon ? 1 : 0); identity.Children.Add(heading); contents.Children.Add(identity);
        if (game.Description.Length > 0)
        { var summary = Text(game.Description); summary.MaxLines = 2; summary.TextTrimming = TextTrimming.CharacterEllipsis; contents.Children.Add(summary); }
        AddReleaseCountdown(game, contents);
        var buttons = new List<Button>(); var options = new MenuFlyout();
        var busy = Games.Busy(game.Id) || downloads.Busy(game.Id) || commandBusy;
        if (installs.Installed.ContainsKey(game.Id) && game.CanLaunch)
        {
            var runningNow = Games.Running.Any(x => x.Game.Id == game.Id && !x.Process.HasExited);
            var play = runningNow
                ? Action("Stop", () => { Games.Stop(game.Id); return Task.CompletedTask; }, true)
                : Action("Play", async () => { if (await RequireAccount()) await LaunchWithSequence(game); }, true);
            play.IsEnabled = runningNow || !busy; buttons.Add(play);
            var update = new MenuFlyoutItem { Text = Locale.T("Update game"), Icon = new SymbolIcon(Symbol.Refresh), IsEnabled = !busy };
            update.Click += async (_, _) => await Guard(async () =>
            {
                var remote = await Api.Metadata(game.Id);
                if (Versions.Compare(remote.Version, installs.Installed[game.Id].Version) > 0) await Download(game);
                else Notify(Locale.T("No update available."), InfoBarSeverity.Informational);
            }); options.Items.Add(update);
            var remove = new MenuFlyoutItem { Text = Locale.T("Uninstall"), Icon = new SymbolIcon(Symbol.Delete), IsEnabled = !busy };
            remove.Click += async (_, _) => await Guard(() => Uninstall(game)); options.Items.Add(remove);
        }
        else if (game.DownloadAvailable && (game.CanLaunch || game.Data.S("accessType") == "free" || User is null))
        { var install = Action("Install", () => Download(game), true); install.IsEnabled = !busy; buttons.Add(install); }
        if (!game.IsReleased && game.PreorderEnabled && game.IsFree)
        {
            if (game.PreorderRegistered)
            {
                var pendingConfirmation = game.PreorderStatus == "pending";
                var registered = Action(
                    pendingConfirmation ? "Awaiting email confirmation" : "Already registered",
                    () => Task.CompletedTask);
                registered.IsEnabled = false;
                AutomationProperties.SetHelpText(registered, Locale.T(
                    pendingConfirmation
                        ? "Open your account inbox and confirm the pre-registration email."
                        : "This account is already registered for this game."));
                buttons.Add(registered);
            }
            else if (game.PreorderWindowOpen)
            {
                var preRegister = Action("Pre-register", () => StartPreRegistration(game), true);
                AutomationProperties.SetName(preRegister, Locale.T("Pre-register"));
                AutomationProperties.SetHelpText(preRegister, Locale.T("Your account email will receive a confirmation message."));
                buttons.Add(preRegister);
            }
        }
        foreach (var offer in game.Data.At("offers").Items())
        {
            if (game.CanLaunch) break;
            var url = Urls.Https(offer.S("href")); var provider = offer.S("provider");
            if (url is null || provider is not ("itch" or "microsoft")) continue;
            if (provider == "itch" && url.Host != "itch.io" && !url.Host.EndsWith(".itch.io")) continue;
            buttons.Add(Action(provider == "itch" ? (game.Data.B("isFree") ? "Get on itch.io" : "Buy on itch.io") : (game.Data.B("isFree") ? "Get on Microsoft Store" : "Buy on Microsoft Store"),
                () => { DesktopIntegration.Open(url.AbsoluteUri); return Task.CompletedTask; }, true));
        }
        if (!game.CanLaunch && game.DownloadAvailable && game.Data.S("accessType") == "paid")
        { var verify = Action("Verify purchase", () => VerifyPurchase(game)); verify.IsEnabled = !busy; buttons.Add(verify); }
        if (options.Items.Count > 0)
        {
            var more = new Button { Content = new SymbolIcon(Symbol.More), Flyout = options };
            AutomationProperties.SetName(more, Locale.T("More options")); buttons.Add(more);
        }
        if (buttons.Count == 0) { var unavailable = Action("Unavailable", () => Task.CompletedTask); unavailable.IsEnabled = false; buttons.Add(unavailable); }
        var inWishlist = wishlistIds.Contains(Urls.Id(game.Id));
        var wishlistButton = Action(inWishlist ? "Already in wishlist" : "Add to wishlist", () => ToggleWishlist(game));
        wishlistButton.IsEnabled = !inWishlist;
        buttons.Add(wishlistButton);
        contents.Children.Add(WrapActions(buttons)); hero.Children.Add(contents);
        hero.SizeChanged += (_, _) =>
        {
            banner.Width = Math.Max(0, hero.ActualWidth);
            banner.MaxWidth = banner.Width;
            banner.Clip = new RectangleGeometry { Rect = new Rect(0, 0, hero.ActualWidth, 360) };
            if (hero.Children.FirstOrDefault() is Border backdrop)
                backdrop.Clip = new RectangleGeometry { Rect = new Rect(0, 0, hero.ActualWidth, 360) };
            var video = hero.Children.OfType<MediaPlayerElement>().FirstOrDefault(element => element.Visibility == Visibility.Visible);
            contents.Width = Math.Min(640, Math.Max(240, hero.ActualWidth - (video is null ? 0 : video.Width + 36)));
            hero.Clip = new RectangleGeometry { Rect = new Rect(0, 0, hero.ActualWidth, 360) };
        };
        AddVideoBackground(game, hero, banner, accentOverlay);
        if (heroImages.Length > 1 && game.BackgroundVideo.Length == 0)
        {
            var pause = new Button { Content = new SymbolIcon(heroPaused ? Symbol.Play : Symbol.Pause), Margin = new Thickness(16),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            AutomationProperties.SetName(pause, Locale.T(heroPaused ? "Resume" : "Pause"));
            pause.Click += (_, _) => { heroPaused = !heroPaused; pause.Content = new SymbolIcon(heroPaused ? Symbol.Play : Symbol.Pause);
                AutomationProperties.SetName(pause, Locale.T(heroPaused ? "Resume" : "Pause")); };
            hero.Children.Add(pause);
        }
        DetailContent.Children.Add(hero);
        var body = new Grid { ColumnSpacing = 24, RowSpacing = 24 };
        var main = new StackPanel { Spacing = 16 }; var information = new StackPanel { Spacing = 16 };
        body.Children.Add(main); body.Children.Add(information);
        body.SizeChanged += (_, _) => ArrangeDetailColumns(body, main, information);
        var pictures = game.Screenshots.Length > 0 ? game.Screenshots : game.Store.At("screenshots").Items()
            .Select(x => Urls.Image(x is JsonObject ? x.S("url") : x.S())).Where(x => x is not null).Select(x => x!).ToArray();
        if (pictures.Length > 0 || game.Trailer.Length > 0)
        {
            var media = new StackPanel { Spacing = 16 };
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            for (var i = 0; i < pictures.Length; i++)
            {
                var index = i; var image = new Image { Width = 320, Height = 180, Stretch = Stretch.UniformToFill };
                SetImage(image, pictures[i]); var button = new Button { Content = image, Padding = new Thickness(0) };
                AutomationProperties.SetName(button, Locale.T("Screenshots") + " " + (i + 1));
                button.Click += async (_, _) => await Guard(() => Gallery(pictures, index)); strip.Children.Add(button);
            }
            media.Children.Add(new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled });
            if (game.Trailer.Length > 0) media.Children.Add(Action("Watch trailer", () => { DesktopIntegration.Open(game.Trailer); return Task.CompletedTask; }));
            main.Children.Add(Section("Screenshots", media));
        }
        if (game.Description.Length > 0) main.Children.Add(Section("About this game", Text(game.Description)));
        var meta = new StackPanel { Spacing = 12 };
        foreach (var (key, field) in new[] { ("Genres", "genres"), ("Developer", "developer"), ("Publisher", "publisher"),
            ("Release date", "releaseDate"), ("Version", "version"), ("Age rating", "ageRating") })
        {
            var value = game.Data.At(field);
            var text = value is JsonArray array ? string.Join(", ", array.Items().Select(x => x.S())) : value.S();
            if (field == "releaseDate") text = FormatDate(text);
            if (text.Length == 0) continue;
            var row = new StackPanel { Spacing = 4 };
            row.Children.Add(new TextBlock { Text = Locale.T(key), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
            row.Children.Add(Text(text)); meta.Children.Add(row);
        }
        var times = storage.Read("playtime.json", new Dictionary<string, double>());
        if (times.GetValueOrDefault(game.Id) > 0) meta.Children.Add(Text(Locale.T("Playtime") + ": " + TimeSpan.FromSeconds(times[game.Id]).ToString(@"hh\:mm")));
        if (meta.Children.Count > 0) information.Children.Add(Section("Additional information", meta));
        AddStoreInformation(game, information);
        var achievementsPanel = new StackPanel { Spacing = 12 }; if (User is not null) main.Children.Add(Section("Achievements", achievementsPanel));
        DetailContent.Children.Add(body);
        ArrangeDetailColumns(body, main, information);
        if (User is not null) _ = FillAchievements(game.Id, achievementsPanel, detailRevision);
    }
    internal static void ArrangeDetailColumns(Grid body, StackPanel main, StackPanel information)
    {
        var hasMainContent = main.Children.Count > 0;
        var hasInformationContent = information.Children.Count > 0;
        body.ColumnDefinitions.Clear(); body.RowDefinitions.Clear();
        main.Visibility = hasMainContent ? Visibility.Visible : Visibility.Collapsed;
        information.Visibility = hasInformationContent ? Visibility.Visible : Visibility.Collapsed;
        if (!hasMainContent && !hasInformationContent) return;
        if (!hasMainContent || !hasInformationContent)
        {
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var onlyContent = hasMainContent ? main : information;
            Grid.SetColumn(onlyContent, 0); Grid.SetRow(onlyContent, 0);
            return;
        }
        var wide = body.ActualWidth >= 1056;
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wide ? 2 : 1, GridUnitType.Star) });
        if (wide) body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        else
        {
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        Grid.SetColumn(main, 0); Grid.SetRow(main, 0);
        Grid.SetColumn(information, wide ? 1 : 0); Grid.SetRow(information, wide ? 0 : 1);
    }

    private async Task VerifyPurchase(Game game)
    {
        if (AllBusy || !await RequireAccount()) return;
        await accountGate.WaitAsync(); commandBusy = true; UpdateBusy();
        try
        {
            await Api.Post("/library/" + Urls.Id(game.Id)); await Refresh();
            if (Catalog.FirstOrDefault(x => x.Id == game.Id) is { } current) await LoadDetail(current);
        }
        finally { commandBusy = false; UpdateBusy(); RefreshGameActions(); accountGate.Release(); }
    }
    private async Task FillAchievements(string id, StackPanel panel, int revision)
    {
        try
        {
            var data = await Api.Get("/platform/achievements/" + Urls.Id(id));
            if (revision != detailRevision) return;
            foreach (var a in data.Items())
            {
                var unlocked = a.At("unlocked_at", "unlockedAt") is not null;
                var rawTitle = a.S("title");
                var rawDescription = a.S("description");
                var title = a.B("hidden") && !unlocked ? Locale.T("Hidden achievement") :
                    Locale.HasKey(rawTitle) ? Locale.T(rawTitle) : rawTitle;
                var description = Locale.HasKey(rawDescription) ? Locale.T(rawDescription) : rawDescription;
                panel.Children.Add(new Border { Style = (Style)Application.Current.Resources["Panel"],
                    Child = Text(title + "\n" + (a.B("hidden") && !unlocked ? "" : description) +
                    "\n" + Locale.T(unlocked ? "Unlocked" : "Locked") + " · " + a.L("points")) });
            }
            if (panel.Children.Count == 0) panel.Children.Add(Text(Locale.T("No achievements yet.")));
        }
        catch (Exception ex) { if (revision == detailRevision) panel.Children.Add(Text(Locale.Error(ex))); }
    }
    private async Task Gallery(string[] images, int index)
    {
        var viewer = CreateGallery(images, index);
        await viewer.ShowAsync();
    }
    private async Task Uninstall(Game game)
    {
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = Locale.T("Uninstall") + " " + game.Title, Content = Locale.T("Uninstall this game?"),
            PrimaryButtonText = Locale.T("Uninstall"), CloseButtonText = Locale.T("Cancel") };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await accountGate.WaitAsync();
        try
        {
            commandBusy = true; UpdateBusy();
            await Api.TrustedGame(game.Id, game.Slug);
            await installs.Uninstall(game.Id, id => Games.Busy(id) || downloads.Busy(id));
            DesktopIntegration.RemoveShortcuts(game.Id); await Refresh(); RenderDetail(game);
        }
        finally { commandBusy = false; UpdateBusy(); RefreshGameActions(); accountGate.Release(); }
    }
    internal static Game[] OrderInstalledGames(IEnumerable<Game> catalog, IEnumerable<string> installedIds)
    {
        var ids = new HashSet<string>(installedIds, StringComparer.OrdinalIgnoreCase);
        return catalog.Where(game => ids.Contains(game.Id)).OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void RenderDownloads()
    {
        DownloadRows.Children.Clear();
        var jobs = downloads.Jobs.Where(job => job.Status != "complete")
            .OrderBy(job => job.Status is "queued" or "downloading" or "extracting" or "committing" ? 0 : 1)
            .ThenBy(job => job.Game.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var installedGames = OrderInstalledGames(Catalog, installs.Installed.Keys);
        var activeCount = downloads.Jobs.Count(job => downloads.Busy(job.Id));
        DownloadsItem.InfoBadge = activeCount > 0 ? new InfoBadge { Value = activeCount } : null;
        if (jobs.Length == 0 && installedGames.Length == 0)
        {
            DownloadRows.Children.Add(Text(Locale.T("No downloads yet.")));
            return;
        }
        if (jobs.Length > 0)
        {
            DownloadRows.Children.Add(Text(Locale.T("Downloads"), 24, true));
            foreach (var job in jobs)
            {
                var card = new Grid { ColumnSpacing = 16 };
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var cover = new Grid { Width = 112, Height = 158, Background = CenteredArtwork(job.Game.Poster.Length > 0 ? job.Game.Poster : job.Game.Cover) };
                cover.Clip = new RectangleGeometry { Rect = new Rect(0, 0, 112, 158) };
                if (job.Status is not ("cancelled" or "failed"))
                {
                    cover.Children.Add(new Border { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(190, 0, 0, 0)) });
                    var percent = job.Status is "extracting" or "committing" ? 96 : (int)Math.Clamp(job.Percent, 0, 95);
                    cover.Children.Add(CircularProgress(percent));
                }
                var artwork = new StackPanel { Width = 112, Spacing = 6 };
                artwork.Children.Add(cover); card.Children.Add(artwork);
                var content = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 };
                content.Children.Add(Text(job.Game.Title, 22, true));
                var status = Locale.T(job.Status switch
                {
                    "queued" => "Queued", "paused" => "Paused", "extracting" => "Extracting…",
                    "committing" => "Installing…", "cancelled" => "Cancelled", "failed" => "Failed", _ => "Downloading…"
                });
                content.Children.Add(Text(status + " · " + Bytes(job.Received) + " / " + Bytes(job.Total)));
                content.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = job.Status is "extracting" or "committing" ? 96 : job.Percent });
                if (job.Game.Genres.Length > 0) content.Children.Add(Text(job.Game.Genres, 13));
                if (job.Error is not null && job.Status == "failed") content.Children.Add(Text(Locale.Error(job.Error)));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                if (job.Status is "queued" or "downloading") actions.Children.Add(Action("Pause", () => { downloads.Pause(job.Id); return Task.CompletedTask; }));
                if (job.Status is "paused" or "failed") actions.Children.Add(Action(job.Status == "paused" ? "Resume" : "Retry", () => { downloads.Resume(job.Id); return Task.CompletedTask; }));
                if (job.Status is "queued" or "downloading" or "paused") actions.Children.Add(Action("Cancel", () => { downloads.Cancel(job.Id); return Task.CompletedTask; }));
                content.Children.Add(actions); Grid.SetColumn(content, 1); card.Children.Add(content);
                DownloadRows.Children.Add(new Border { Style = (Style)Application.Current.Resources["Panel"], Padding = new Thickness(16), Child = card });
            }
        }
        if (installedGames.Length > 0)
        {
            DownloadRows.Children.Add(Text(Locale.T("Installed games"), 24, true));
            var pageWidth = DownloadsPanel.ActualWidth > 0 ? DownloadsPanel.ActualWidth : PageLayout.ActualWidth;
            var installedGrid = new GridView
            {
                Width = Math.Max(252, pageWidth - 40),
                SelectionMode = ListViewSelectionMode.None,
                IsItemClickEnabled = false,
                IsTabStop = false,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            foreach (var game in installedGames)
            {
                if (!installs.Installed.TryGetValue(game.Id, out var installed) &&
                    !installs.Installed.TryGetValue(Urls.Id(game.Id), out installed)) continue;
                var cover = new Grid
                {
                    Width = 220, Height = 118,
                    Background = CenteredArtwork(game.Poster.Length > 0 ? game.Poster : game.Cover),
                    Clip = new RectangleGeometry { Rect = new Rect(0, 0, 220, 118) }
                };
                cover.Children.Add(new Border { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(90, 0, 0, 0)) });
                cover.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8),
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 132, 216, 0)), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 4, 8, 4),
                    Child = new TextBlock { Text = Locale.T("Installed"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) }
                });
                var content = new StackPanel { Width = 220, Spacing = 7 };
                content.Children.Add(cover);
                var title = Text(game.Title, 17, true); title.MaxLines = 2; title.TextTrimming = TextTrimming.CharacterEllipsis;
                content.Children.Add(title);
                var version = string.IsNullOrWhiteSpace(installed.Version) ? game.Version : installed.Version!;
                content.Children.Add(Text(Locale.T("Installed") + (version.Length > 0 ? " · " + version : "")));
                if (game.Genres.Length > 0)
                {
                    var genres = Text(game.Genres, 12); genres.MaxLines = 1; genres.TextTrimming = TextTrimming.CharacterEllipsis;
                    content.Children.Add(genres);
                }
                if (game.Description.Length > 0)
                {
                    var description = Text(game.Description, 12); description.MaxLines = 2; description.TextTrimming = TextTrimming.CharacterEllipsis;
                    content.Children.Add(description);
                }
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var details = Action("View details", () => LoadDetail(game)); details.MinWidth = 0; details.Width = 112; actions.Children.Add(details);
                if (game.CanLaunch)
                {
                    var running = Games.Running.Any(entry => entry.Game.Id == game.Id && !entry.Process.HasExited);
                    var play = Action(running ? "Stop" : "Play", async () => { if (running) Games.Stop(game.Id); else await LaunchWithSequence(game); }, primary: true);
                    play.MinWidth = 0; play.Width = 88;
                    play.IsEnabled = running || (!AllBusy && !downloads.Busy(game.Id) && !Games.Busy(game.Id));
                    actions.Children.Add(play);
                }
                content.Children.Add(actions);
                installedGrid.Items.Add(new Border { Width = 240, Height = 338, Margin = new Thickness(0, 0, 12, 12), Style = (Style)Application.Current.Resources["Panel"], Padding = new Thickness(10), Child = content });
            }
            DownloadRows.Children.Add(installedGrid);
        }
    }
    private Grid CircularProgress(int value)
    {
        value = Math.Clamp(value, 0, 99);
        const double size = 76, center = 38, radius = 33;
        var canvas = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = size, Height = size, StrokeThickness = 4,
            Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(110, 255, 255, 255)),
            Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0))
        });
        if (value > 0)
        {
            var angle = value / 100d * 2 * Math.PI;
            var end = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
            var figure = new Microsoft.UI.Xaml.Media.PathFigure { StartPoint = new Point(center, center - radius), IsClosed = false };
            figure.Segments.Add(new Microsoft.UI.Xaml.Media.ArcSegment
            {
                Point = end, Size = new Size(radius, radius), IsLargeArc = value > 50,
                SweepDirection = Microsoft.UI.Xaml.Media.SweepDirection.Clockwise
            });
            var geometry = new Microsoft.UI.Xaml.Media.PathGeometry(); geometry.Figures.Add(figure);
            canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry, StrokeThickness = 5,
                StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
                StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
                Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 132, 216, 0))
            });
        }
        canvas.Children.Add(new TextBlock { Text = value + "%", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return canvas;
    }
    internal string FormatDate(string value, bool includeTime = false)
    {
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) return value;
        var culture = CultureInfo.GetCultureInfo(Locale.Language == "en" ? "en-US" : Locale.Language == "es" ? "es-ES" : "pt-BR");
        return date.ToLocalTime().ToString(includeTime ? "g" : "d", culture);
    }
    private async Task LaunchWithSequence(Game game)
    {
        if (Games.Busy(game.Id) || !await RequireAccount()) return;
        if (!AppWindow.IsVisible || NativeWindow.Minimized(WinRT.Interop.WindowNative.GetWindowHandle(this)))
            RestoreFromNotification();
        await Guard(() => Games.Launch(game));
    }
    private static string Bytes(long value) => value >= 1073741824 ? (value / 1073741824.0).ToString("0.0") + " GB" :
        value >= 1048576 ? (value / 1048576.0).ToString("0.0") + " MB" : value >= 1024 ? (value / 1024.0).ToString("0") + " KB" : value + " B";
    private bool AllBusy => Games.AnyBusy || downloads.AnyBusy || commandBusy || connecting || authenticating || refreshing;
    private void UpdateBusy()
    {
        if (!ready) return;
        LogoutButton.IsEnabled = !AllBusy; ItchButton.IsEnabled = !AllBusy && (User is null || itchConfigured || itchConnected); UpdateButton.IsEnabled = !AllBusy;
    }
    private async void ItchClick(object sender, RoutedEventArgs e)
    {
        if (AllBusy || !await RequireAccount()) return; await accountGate.WaitAsync(); connecting = true; UpdateBusy();
        try
        {
            var connection = await Api.Get("/integrations/itch");
            if (connection.B("connected"))
            { await Api.Delete("/integrations/itch"); await Refresh(); return; }
            DesktopIntegration.Open(Urls.Website + "/account#games");
            Notify(Locale.T("Complete the itch.io connection in your browser using this same Deadsmile account."));
            ItchButton.Content = Locale.T("Connecting…");
            var until = DateTimeOffset.UtcNow.AddMinutes(5);
            while (DateTimeOffset.UtcNow < until)
            {
                await Task.Delay(8000); var state = await Api.Get("/integrations/itch");
                if (!state.B("connected")) continue;
                await Api.Post("/library/sync"); await Refresh(); return;
            }
            throw new LauncherException("ITCH_LINK_EXPIRED");
        }
        catch (Exception ex) { Notify(Locale.Error(ex)); }
        finally { connecting = false; UpdateBusy(); accountGate.Release(); }
    }
    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || changingLanguage || ((ComboBox)sender).SelectedItem is not ComboBoxItem item) return;
        Locale.Language = (string)item.Tag; storage.Write("winui-language.json", Locale.Language);
        ApplyLanguage(); if (selected is not null) RenderDetail(selected); else ShowPage();
        UI(Refresh);
    }
    private void ApplyLanguage()
    {
        changingLanguage = true;
        try
        {
            foreach (var combo in new[] { LoginLanguage, SettingsLanguage })
                combo.SelectedIndex = Locale.Language == "pt-BR" ? 0 : Locale.Language == "en" ? 1 : 2;
            Translate(Root);
            ExploreItem.Content = Locale.T("Store"); LibraryItem.Content = Locale.T("Library"); DownloadsItem.Content = Locale.T("Downloads");
            WishlistItem.Content = Locale.T("Wishlist"); NewsItem.Content = Locale.T("Newswire");
            SignInMenuItem.Text = Locale.T("Sign in"); SettingsMenuItem.Text = Locale.T("Settings"); MyAccountMenuItem.Text = Locale.T("My account"); UpdateAccount();
            LogoutButton.Text = Locale.T("Sign out"); WebsiteMenuItem.Text = Locale.T("Website");
            FeaturedButton.Content = Locale.T("View details");
            AppearanceLabels();
            UpdateHomeHeroControls(); RefreshTwoFactorLabels();
            AutomationProperties.SetName(AccountButton, Locale.T(User is null ? "Sign in" : "Settings"));
            UpdateNotificationsIcon(Preferences.Notifications);
            AutomationProperties.SetName(SearchBox, Locale.T("Search games"));
            AutomationProperties.SetName(CollapseButton, Locale.T("Collapse navigation"));
            AutomationProperties.SetName(NavigationCompactCard, Locale.T("Compact navigation layout"));
            AutomationProperties.SetName(NavigationExpandedCard, Locale.T("Expanded navigation layout"));
            EmailBox.Header = Locale.T("Email or username"); PasswordBox.Header = Locale.T("Password");
            CodeBox.Header = Locale.T("Authentication code"); SearchBox.PlaceholderText = Locale.T("Search games");
            InstalledFilter.Content = Locale.T("Installed only"); LoginLanguage.Header = Locale.T("Language");
            foreach (var item in ThemeChoice.Items.OfType<ComboBoxItem>())
                item.Content = Locale.T(item.Tag?.ToString() switch { "dark" => "Dark", "light" => "Light", _ => "Use system setting" });
            foreach (var item in NavigationChoice.Items.OfType<ComboBoxItem>())
                item.Content = Locale.T(item.Tag?.ToString() switch { "compact" => "Compact", _ => "Expanded" });
        }
        finally { changingLanguage = false; }
    }
    private void Translate(DependencyObject node)
    {
        if (node is FrameworkElement element && element.Tag is string key && Locale.HasKey(key))
        {
            var translated = Locale.T(key);
            if (node is TextBlock textBlock) textBlock.Text = translated;
            else if (node is ButtonBase button && button.Content is string) button.Content = translated;
            else if (node is TextBox textBox && textBox.Header is string) textBox.Header = translated;
            else if (node is PasswordBox passwordBox && passwordBox.Header is string) passwordBox.Header = translated;
            else if (node is ComboBox comboBox && comboBox.Header is string) comboBox.Header = translated;
            else if (node is ToggleSwitch toggleSwitch && toggleSwitch.Header is string) toggleSwitch.Header = translated;
            if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(element)))
                AutomationProperties.SetName(element, translated);
        }
        if (node is ToggleSwitch toggle)
        {
            toggle.OnContent = Locale.T("On");
            toggle.OffContent = Locale.T("Off");
        }
        if (node is Panel panel) { foreach (var child in panel.Children) Translate(child); return; }
        if (node is Border border && border.Child is { } childBorder) { Translate(childBorder); return; }
        if (node is NavigationView navigation && navigation.Content is DependencyObject navContent) { Translate(navContent); return; }
        if (node is ContentControl control && control.Content is DependencyObject content) { Translate(content); return; }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Translate(VisualTreeHelper.GetChild(node, i));
    }
    private void ShowAchievement(JsonNode achievement)
    {
        var rawTitle = achievement.S("title");
        var title = Locale.HasKey(rawTitle) ? Locale.T(rawTitle) : rawTitle;
        Notify(Locale.T("Achievement unlocked") + ": " + title, InfoBarSeverity.Success);
        if (!Preferences.AchievementToasts) return;
        var toast = new AchievementWindow(this, Locale.T("Achievement unlocked"), title);
        toast.ShowOn(Games.Running.FirstOrDefault()?.Process.MainWindowHandle ?? IntPtr.Zero);
    }
    private void OpenGamesClick(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + storage.Games + "\"") { UseShellExecute = true });
    private async void UpdateClick(object sender, RoutedEventArgs e)
    {
        if (AllBusy) return;
        await CheckLauncherUpdatesAsync(manual: true);
    }

    private async Task CheckLauncherUpdatesAsync(bool manual = false)
    {
        if (launcherUpdateChecking) return;
        launcherUpdateChecking = true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            using var service = new LauncherReleaseService(http);
            var update = await service.GetUpdateAsync(BuildInfo.Version);
            if (update is null)
            {
                if (manual) Notify(Locale.T("No launcher update is available."), InfoBarSeverity.Informational);
                return;
            }

            var releaseButton = new Button { Content = Locale.T("View release notes") };
            AutomationProperties.SetName(releaseButton, Locale.T("View release notes"));
            AutomationProperties.SetHelpText(releaseButton, Locale.T("Open the official GitHub release notes."));
            releaseButton.Click += async (_, _) => await Guard(() =>
            {
                DesktopIntegration.Open(update.Url);
                return Task.CompletedTask;
            });
            Notice.Title = Locale.T("Launcher update available");
            Notice.Message = string.Format(CultureInfo.CurrentCulture,
                Locale.T("Version {0} is available in a new release. Update using the same source you used to install the launcher."),
                update.Version);
            Notice.Severity = InfoBarSeverity.Informational;
            Notice.ActionButton = releaseButton;
            Notice.IsOpen = true;
            LauncherLog.Info("Updates", $"stable GitHub release {update.Version} is newer than installed version {BuildInfo.Version}");
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Updates", "GitHub Releases check failed", ex);
            if (manual) Notify(Locale.T("Update check unavailable."));
        }
        finally
        {
            launcherUpdateChecking = false;
        }
    }
    private async Task ConfirmClose()
    {
        if (closeDialog) return; closeDialog = true;
        try
        {
        if (Games.AnyBusy || commandBusy)
        { Notify(Locale.T("Close running games before exiting the launcher.")); return; }
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = Locale.T("Downloads in progress"), Content = Locale.T("Cancel downloads and exit?"),
            PrimaryButtonText = Locale.T("Exit"), CloseButtonText = Locale.T("Cancel") };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        foreach (var j in downloads.Jobs) downloads.Cancel(j.Id);
        while (downloads.Jobs.Any(x => downloads.Busy(x.Id))) await Task.Delay(100);
        Close();
        } finally { closeDialog = false; }
    }
    private void ShowForActivation()
    {
        AppWindow.Show();
        Activate();
    }
#if UI_VALIDATION
    internal void ValidationShowForActivation() => ShowForActivation();
#endif
    public void HandleActivation(AppActivationArguments args)
    {
        LauncherLog.Info("Activation", $"handling activation; kind={args.Kind}");
        ShowForActivation();
        var value = args.Data is ProtocolActivatedEventArgs protocol ? protocol.Uri.AbsoluteUri :
            args.Data is Windows.ApplicationModel.Activation.LaunchActivatedEventArgs launch ? launch.Arguments :
            string.Join(" ", Environment.GetCommandLineArgs().Skip(1));
        var uri = Regex.Match(value, @"deadsmile://launch/[0-9a-fA-F-]{36}").Value;
        var id = Urls.LaunchId(uri);
        if (id is null)
        {
            var argument = Regex.Match(value, @"--launch-game\s+([0-9a-fA-F-]{36})").Groups[1].Value;
            if (Guid.TryParse(argument, out var parsed)) id = parsed.ToString();
        }
        if (id is null) return;
        var game = Catalog.FirstOrDefault(x => x.Id == id);
        if (User is null || game is null) { pendingLaunch = id; return; }
        UI(() => LaunchWithSequence(game));
    }
}

