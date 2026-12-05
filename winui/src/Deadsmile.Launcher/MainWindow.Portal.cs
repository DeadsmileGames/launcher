using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Deadsmile.Core;
using Deadsmile.Launcher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Deadsmile.Launcher;

public sealed partial class MainWindow
{
    private bool booting = true;
    private ContentDialog? loginDialog;
    private ContentDialog? accountDialog;
    private ContentDialog? newsDialog;
    private bool newsDialogOpening;
    private readonly Stack<(string Page, Game? Game)> history = new();
    private JsonNode[] newsItems = [];
    private readonly HashSet<string> loadedNewsKeys = new(StringComparer.OrdinalIgnoreCase);
    private int newsOffset;
    private bool newsHasMore, newsLoading;
    private Action? arrangeNewswire;
    private void PageLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (page == "news") arrangeNewswire?.Invoke();
    }
    private readonly List<SearchEntry> searchResults = new();
    private MediaPlayer? bannerPlayer;
    private int pageRevision;
    private string[] quotes = ["One more try. This time, we've got this.", "It's dangerous to go alone. Take your library.",
        "The next checkpoint is just ahead.", "A new adventure is waiting for you.", "The library is in another castle.",
        "Continue? Of course!", "Press start for a good story.", "A small step, a great achievement.",
        "No shortcuts to the final level.", "You found a secret area: your games.", "Preparing the next mission.",
        "Save your energy for the boss.", "Loading another life.", "The journey begins at the home screen.",
        "The real loot is the games we discover."];
    private sealed class SearchEntry(string title, Game? game = null, string? setting = null)
    { public string Title { get; } = title; public Game? Game { get; } = game; public string? Setting { get; } = setting; public override string ToString() => Title; }
    private async Task StartBoot()
    {
        if (booting && BootRing.IsActive && BootRetry.Visibility == Visibility.Collapsed && Catalog.Length > 0) return;
        booting = true; BootPanel.Visibility = Visibility.Visible; Shell.Visibility = Visibility.Collapsed; LoginPanel.Visibility = Visibility.Collapsed;
        BootPanel.Opacity = 1; BootRing.IsActive = true; BootRing.Visibility = Visibility.Visible;
        BootErrorPhrase.Visibility = BootErrorCode.Visibility = BootRetry.Visibility = Visibility.Collapsed;
        SearchBox.Visibility = AccountButton.Visibility = Visibility.Collapsed;
        var watch = Stopwatch.StartNew(); var index = Random.Shared.Next(quotes.Length);
        BootQuote.Text = Locale.T(quotes[index]); var ticker = DispatcherQueue.CreateTimer(); ticker.Interval = TimeSpan.FromMilliseconds(750);
        ticker.Tick += (_, _) => { index = (index + 1) % quotes.Length; BootQuote.Text = Locale.T(quotes[index]); }; ticker.Start();
        try
        {
            try { User = await Api.Get("/auth/me"); }
            catch (LauncherException ex) when (ex.Status == 401) { User = null; Api.ClearSession(); }
            await Refresh(); await LoadNews();
            var remaining = TimeSpan.FromSeconds(3) - watch.Elapsed; if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
            ticker.Stop();
            if (MotionEnabled) { var animation = new FadeOutThemeAnimation(); Storyboard.SetTarget(animation, BootRing); var storyboard = new Storyboard(); storyboard.Children.Add(animation); storyboard.Begin(); await Task.Delay(180); }
            BootPanel.Visibility = Visibility.Collapsed; booting = false; await Enter(true);
            if (MotionEnabled) { var animation = new FadeInThemeAnimation(); Storyboard.SetTarget(animation, Shell); var storyboard = new Storyboard(); storyboard.Children.Add(animation); storyboard.Begin(); }
            if (pendingAuthCallback is { Length: > 0 } pendingCallback &&
                Uri.TryCreate(pendingCallback, UriKind.Absolute, out var pendingUri))
            {
                pendingAuthCallback = null;
                await CompleteBrowserSignIn(pendingUri);
            }
        }
        catch (Exception ex)
        {
            ticker.Stop(); BootRing.IsActive = false; BootRing.Visibility = Visibility.Collapsed;
            BootErrorPhrase.Text = Locale.T("The launcher hit a snag. Let's try again.");
            BootQuote.Text = Locale.T("Your next checkpoint can wait a moment.");
            BootErrorCode.Text = Locale.T("Error") + ": " + LauncherErrors.Number(ex);
            BootErrorPhrase.Visibility = BootErrorCode.Visibility = BootRetry.Visibility = Visibility.Visible;
            storage.Log("BOOT_" + LauncherErrors.Number(ex)); booting = false;
        }
    }
    private async void BootRetryClick(object sender, RoutedEventArgs e) => await StartBoot();
    private async void GuestSignInClick(object sender, RoutedEventArgs e) => await Guard(async () => { await OpenSignIn(); });
    private async void BrowserSignInClick(object sender, RoutedEventArgs e) => await Guard(StartBrowserSignIn);
    private async Task<bool> RequireAccount()
    {
        if (User is not null) return true;
        var width = Math.Max(200, Math.Min(440, Root.XamlRoot.Size.Width - 96));
        var content = new StackPanel { Spacing = 16, Width = width };
        var picture = new Image { Width = width, Height = width * 9 / 16, Stretch = Stretch.UniformToFill };
        try { var launcher = await Api.Get("/launcher"); SetImage(picture, launcher.At("screenshots").Items().FirstOrDefault().S("url")); }
        catch (Exception ex) { LauncherLog.Warning("UI", $"optional account artwork unavailable; exception={ex.GetType().Name}"); }
        content.Children.Add(new Border { CornerRadius = new CornerRadius(8), Child = picture });
        content.Children.Add(Text(Locale.T("Keep your library together, sync supported saves and achievements, and manage your games with a Deadsmile Games account.")));
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = UiTheme,
            DefaultButton = ContentDialogButton.Primary, Title = Locale.T("Your next adventure starts here"), Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(140, Root.XamlRoot.Size.Height - 200) }, PrimaryButtonText = Locale.T("Sign in"), CloseButtonText = Locale.T("Cancel") };
        accountDialog = dialog;
        ContentDialogResult choice;
        try { choice = await dialog.ShowAsync(); } finally { accountDialog = null; }
        return choice == ContentDialogResult.Primary && await OpenSignIn();
    }
    private async Task<bool> OpenSignIn()
    {
        if (User is not null) return true;
        if (loginDialog is not null) return false;
        LoginHeading.Text = Locale.T("Sign in");
        LoginDescription.Text = Locale.T("Sign in securely through the Deadsmile Games website. You will return here when authentication is complete.");
        LoginButton.Content = Locale.T("Continue in browser");
        LoginButton.IsEnabled = true;
        LoginError.IsOpen = false;
        LoginPanel.Content = null; LoginLayout.MinHeight = 0; LoginLayout.Padding = new Thickness(0);
        var scroll = new ScrollViewer { Content = LoginLayout, MaxHeight = Math.Max(240, Root.XamlRoot.Size.Height - 180), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        loginDialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = UiTheme, Content = scroll, CloseButtonText = Locale.T("Cancel") };
        try { await loginDialog.ShowAsync(); return User is not null; }
        finally
        {
            loginDialog = null; scroll.Content = null; LoginPanel.Content = LoginLayout;
            if (User is null) sessions.ClearPendingAuth();
        }
    }

    private Task StartBrowserSignIn()
    {
        if (User is not null || authenticating) return Task.CompletedTask;
        authenticating = true;
        LoginButton.IsEnabled = false;
        LoginError.IsOpen = false;
        try
        {
            var request = LauncherAuthFlow.Create();
            sessions.SavePendingAuth(request);
            var address = Urls.Website + "/login?client=launcher&state=" +
                Uri.EscapeDataString(request.State) + "&code_challenge=" + Uri.EscapeDataString(request.CodeChallenge);
            DesktopIntegration.Open(address);
            LauncherLog.Info("Auth", "external browser sign-in started; pkce=true");
        }
        catch (Exception ex)
        {
            sessions.ClearPendingAuth();
            LoginError.Message = Locale.Error(ex);
            LoginError.IsOpen = true;
            LauncherLog.Warning("Auth", $"external browser sign-in could not start; exception={ex.GetType().Name}");
        }
        finally
        {
            authenticating = false;
            LoginButton.IsEnabled = true;
        }
        return Task.CompletedTask;
    }

    private async Task CompleteBrowserSignIn(Uri callback)
    {
        if (authenticating) return;
        var pending = sessions.LoadPendingAuth();
        if (!LauncherAuthFlow.TryParseCallback(callback, out var code, out var state) ||
            !LauncherAuthFlow.MatchesState(pending, state))
        {
            LoginError.Message = Locale.T("This sign-in link is invalid or expired. Start sign-in again.");
            LoginError.IsOpen = true;
            if (loginDialog is null) Notify(LoginError.Message);
            LauncherLog.Warning("Auth", "launcher callback rejected; reason=invalid_state_or_uri");
            return;
        }

        authenticating = true;
        LoginButton.IsEnabled = false;
        LoginError.IsOpen = false;
        var exchangeStarted = false;
        try
        {
            exchangeStarted = true;
            var exchangedAccount = await Api.Post("/auth/launcher/exchange", new
            {
                code,
                state,
                codeVerifier = pending!.CodeVerifier
            });
            sessions.ClearPendingAuth();

            var user = await Api.Get("/auth/me");
            var exchangedId = exchangedAccount.S("id");
            var authenticatedId = user.S("id");
            if (exchangedId.Length == 0 || authenticatedId.Length == 0 ||
                !exchangedId.Equals(authenticatedId, StringComparison.OrdinalIgnoreCase))
            {
                Api.ClearSession();
                throw new LauncherException("INVALID_RESPONSE");
            }

            User = user;
            BootPanel.Visibility = Visibility.Collapsed;
            BootRing.IsActive = false;
            LoginPanel.Visibility = Visibility.Collapsed;
            loginDialog?.Hide();
            await Enter();
            await ConfirmBrowserSignIn(pending!.State);
            Notify(Locale.T("Signed in successfully."), InfoBarSeverity.Success);
            LauncherLog.Info("Auth", "external browser sign-in completed; account_verified=true");
        }
        catch (Exception ex)
        {
            if (exchangeStarted) sessions.ClearPendingAuth();
            LoginError.Message = Locale.Error(ex);
            LoginError.IsOpen = true;
            if (loginDialog is null) Notify(LoginError.Message);
            LauncherLog.Warning("Auth", $"external browser sign-in failed; exception={ex.GetType().Name}");
        }
        finally
        {
            authenticating = false;
            LoginButton.IsEnabled = true;
            UpdateBusy();
        }
    }
    private async Task ConfirmBrowserSignIn(string state)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await Api.Post("/auth/launcher/complete", new { state });
                LauncherLog.Info("Auth", "browser sign-in completion acknowledged by launcher");
                return;
            }
            catch (Exception ex)
            {
                LauncherLog.Warning("Auth", $"browser sign-in completion acknowledgement failed; attempt={attempt}; exception={ex.GetType().Name}");
                if (attempt < 3) await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt));
            }
        }
    }

    private void UpdateAccount()
    {
        var loggedIn = User is not null;
        Username.Text = loggedIn ? User.S("username") : Locale.T("Guest"); Avatar.DisplayName = loggedIn ? Username.Text : "";
        AccountActionLabel.Text = loggedIn ? Username.Text : Locale.T("Sign in");
        AutomationProperties.SetName(AccountButton, loggedIn ? Username.Text : Locale.T("Sign in"));
        SignInMenuItem.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        LogoutButton.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        SettingsMenuItem.Visibility = Visibility.Visible; MyAccountMenuItem.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        Avatar.ProfilePicture = null; if (loggedIn) _ = SetProfilePicture(Avatar, User.S("avatarUrl"));
    }
    internal static async Task SetProfilePicture(PersonPicture picture, string value)
    {
        try
        {
            if (Urls.Image(value) is { } image && Urls.Https(image) is { } uri) { picture.ProfilePicture = new BitmapImage(uri); return; }
            if (!Regex.IsMatch(value, @"^data:image/(png|jpeg|webp|gif);base64,[A-Za-z0-9+/]+={0,2}$", RegexOptions.IgnoreCase) || value.Length > 1000000) return;
            var bytes = Convert.FromBase64String(value[(value.IndexOf(',') + 1)..]);
            using var stream = new InMemoryRandomAccessStream(); using var writer = new DataWriter(stream.GetOutputStreamAt(0));
            writer.WriteBytes(bytes); await writer.StoreAsync(); stream.Seek(0);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            if (decoder.PixelWidth > 2048 || decoder.PixelHeight > 2048) return;
            stream.Seek(0); var bitmap = new BitmapImage(); await bitmap.SetSourceAsync(stream); picture.ProfilePicture = bitmap;
        }
        catch (Exception) { picture.ProfilePicture = null; }
    }
    private void RememberPage() { if (!booting) history.Push((page, selected)); if (history.Count > 50) { var keep = history.Take(50).Reverse().ToArray(); history.Clear(); foreach (var item in keep) history.Push(item); } }
    private void NavigateBack()
    {
        var previous = history.Count > 0 ? history.Pop() : ("explore", (Game?)null);
        page = previous.Item1; selected = previous.Item2; detailRevision++; ShowPage(); if (selected is not null) RenderDetail(selected);
    }
    private void CollapseClick(object sender, RoutedEventArgs e) { Shell.IsPaneOpen = !Shell.IsPaneOpen; CollapseLabel.Visibility = Shell.IsPaneOpen ? Visibility.Visible : Visibility.Collapsed; }
    private void SearchSuggestions(string query)
    {
        searchResults.Clear(); query = query.Trim();
        if (query.Length > 0)
        {
            foreach (var game in Catalog.Where(x => x.SearchText.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Take(8))
                searchResults.Add(new SearchEntry(game.Title, game));
            if (searchResults.Count == 0)
            {
                var settings = new[] { "App theme", "Animations", "Language", "Notifications", "Settings", "Profile", "Newswire", "Support" };
                var matches = settings.Where(key => key.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    Locale.T(key).Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
                foreach (var key in (matches.Length > 0 ? matches : settings))
                    searchResults.Add(new SearchEntry(Locale.T(key), setting: key));
            }
        }
        SearchBox.ItemsSource = searchResults.ToArray(); SearchBox.IsSuggestionListOpen = searchResults.Count > 0;
    }
    private async Task ChooseSearch(object? value)
    {
        if (value is not SearchEntry entry) return;
        SearchBox.IsSuggestionListOpen = false;
        if (entry.Game is { } game)
        {
            await Guard(() => LoadDetail(game));
            return;
        }
        if (entry.Setting == "Profile")
        {
            await OpenAccountPage();
            return;
        }
        RememberPage();
        selected = null;
        page = "settings";
        ShowPage();
        SettingsPanel.ChangeView(null, 0, null, true);
        FrameworkElement? target = entry.Setting switch
        {
            "App theme" => ThemeChoice,
            "Animations" => AnimationToggle,
            "Language" => SettingsLanguage,
            "Notifications" => NotificationsToggle,
            "Newswire" => NewswireToggle,
            "Support" => SupportSection,
            _ => SettingsBody
        };
        target?.StartBringIntoView();
    }
    private async Task LoadNews(bool renderNewsPage = true)
    {
        newsItems = [];
        newsOffset = 0;
        newsHasMore = true;
        newsLoading = false;
        loadedNewsKeys.Clear();
        HomeNewsRows.Children.Clear();
        await LoadMoreNews(renderNewsPage);
        HomeNews.Visibility = page == "explore" && Preferences.ShowNewswireOnHome && newsItems.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadMoreNews(bool renderNewsPage = true)
    {
        const int pageSize = 24;
        if (newsLoading || !newsHasMore || newsOffset > 10_000) return;
        newsLoading = true;
        try
        {
            var list = await Api.Get($"/newswire?limit={pageSize}&offset={newsOffset}");
            if (list is not JsonArray) throw new LauncherException("INVALID_RESPONSE");
            var batch = list.Items().Select(x => x.DeepClone()).ToArray();
            newsOffset += batch.Length;
            newsHasMore = batch.Length == pageSize && newsOffset <= 10_000;

            var additions = new List<JsonNode>();
            foreach (var item in batch)
            {
                var key = item.S("slug");
                if (!Regex.IsMatch(key, "^[a-z0-9-]{1,160}$") || !loadedNewsKeys.Add(key)) continue;
                additions.Add(item);
            }

            if (additions.Count > 0)
            {
                newsItems = newsItems.Concat(additions).ToArray();
                foreach (var item in additions) HomeNewsRows.Children.Add(NewsCard(item, 300));
                HomeNews.Visibility = page == "explore" && Preferences.ShowNewswireOnHome
                    ? Visibility.Visible : Visibility.Collapsed;
                if (page == "news" && renderNewsPage)
                {
                    var previousOffset = ContentPage.VerticalOffset;
                    await RenderContentPage();
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (page != "news") return;
                        ContentRows.UpdateLayout();
                        ContentPage.UpdateLayout();
                        ContentPage.ChangeView(null, Math.Min(previousOffset, ContentPage.ScrollableHeight), null, true);
                    });
                }
            }
            if (batch.Length == 0) newsHasMore = false;
        }
        finally { newsLoading = false; }
    }

    private async Task RefreshLiveContent()
    {
        var originalPage = page;
        var previouslyLoadedNews = newsItems.Length;
        var previousOffset = originalPage == "news" ? ContentPage.VerticalOffset : 0;

        await Refresh();
        await LoadNews(renderNewsPage: false);

        if (originalPage == "news" && page == "news")
        {
            while (newsItems.Length < previouslyLoadedNews && newsHasMore)
            {
                var previousCount = newsItems.Length;
                await LoadMoreNews(renderNewsPage: false);
                if (newsItems.Length == previousCount) break;
            }
        }

        if (page is "news" or "wishlist")
        {
            await RenderContentPage();
            if (page == "news")
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (page != "news") return;
                    ContentRows.UpdateLayout();
                    ContentPage.UpdateLayout();
                    ContentPage.ChangeView(null, Math.Min(previousOffset, ContentPage.ScrollableHeight), null, true);
                });
            }
        }
    }

    private async void HomeNewsScrollChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (page != "explore" || !newsHasMore || newsLoading || HomeNewsScroll.ScrollableWidth <= 0) return;
        if (HomeNewsScroll.ScrollableWidth - HomeNewsScroll.HorizontalOffset <= 360)
            await Guard(() => LoadMoreNews());
    }

    private async void ContentPageViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (page != "news" || !newsHasMore || newsLoading || ContentPage.ScrollableHeight <= 0) return;
        if (ContentPage.ScrollableHeight - ContentPage.VerticalOffset <= 320)
            await Guard(() => LoadMoreNews());
    }
    private Button NewsCard(JsonNode item, double cardWidth = 300)
    {
        cardWidth = Math.Clamp(cardWidth, 240, 420);
        var innerWidth = cardWidth - 24;
        var stack = new StackPanel { Spacing = 10, Width = innerWidth, MinWidth = 0 };
        var image = new Image
        {
            Width = innerWidth, Height = innerWidth * 9 / 16, Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        SetImage(image, Urls.Image(item.S("image", "coverImage", "cover_image")) ?? "");
        stack.Children.Add(new Border
        {
            Width = innerWidth, Height = innerWidth * 9 / 16, CornerRadius = new CornerRadius(8), Child = image
        });
        var title = Text(item.S("title"), 20, true);
        title.MaxLines = 2; title.TextTrimming = TextTrimming.CharacterEllipsis; stack.Children.Add(title);
        if (item.S("excerpt").Length > 0)
        {
            var excerpt = Text(item.S("excerpt"));
            excerpt.MaxLines = 2; excerpt.TextTrimming = TextTrimming.CharacterEllipsis; stack.Children.Add(excerpt);
        }
        var published = item.S("published_at", "publishedAt", "created_at", "createdAt", "date");
        if (published.Length > 0) stack.Children.Add(Text(FormatDate(published), 12));
        var button = new Button
        {
            Content = stack, Width = cardWidth, Height = 390, MinWidth = 0, MaxWidth = cardWidth,
            MinHeight = 390, MaxHeight = 390, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(12)
        };
        button.Click += async (_, _) => await Guard(() => ShowNews(item));
        return button;
    }
    private async Task ShowNews(JsonNode summary)
    {
        if (newsDialogOpening || newsDialog is not null)
        {
            LauncherLog.Info("UI", "duplicate news dialog request ignored");
            return;
        }
        newsDialogOpening = true;
        try
        {
        var slug = summary.S("slug"); if (!Regex.IsMatch(slug, "^[a-z0-9-]{1,160}$")) throw new LauncherException("INVALID_RESPONSE");
        var item = await Api.Get("/newswire/" + slug);
        var availableWidth = Root.XamlRoot?.Size.Width ?? Root.ActualWidth;
        var width = Math.Max(200, Math.Min(560, availableWidth - 128));
        var body = new StackPanel { Spacing = 10, Width = width, HorizontalAlignment = HorizontalAlignment.Center };
        body.Children.Add(Text(item.S("title"), 22, true));
        if (item.S("excerpt").Length > 0) body.Children.Add(Text(item.S("excerpt"), 16, true));
        var pictureWidth = Math.Min(width - 16, 440);
        var image = new Image { Width = pictureWidth, Height = pictureWidth * 9 / 16, Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center };
        SetImage(image, Urls.Image(item.S("image")) ?? ""); body.Children.Add(image);
        var text = Regex.Replace(item.S("body"), @"</(p|div|li|h[1-6])>|<br\s*/?>", "\n\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]+>", ""); body.Children.Add(Text(WebUtility.HtmlDecode(text)));
        if (item.S("game_slug").Length > 0 && Catalog.FirstOrDefault(x => x.Slug == item.S("game_slug")) is { } related)
        {
            body.Children.Add(Text(Locale.T("Related game"), 20, true));
            var game = new Button { Content = related.Title, HorizontalAlignment = HorizontalAlignment.Stretch };
            body.Children.Add(game);
            ContentDialog? current = null;
            game.Click += async (_, _) => { current?.Hide(); await Task.Delay(80); await Guard(() => LoadDetail(related)); };
            var viewer = NewsDialog(body, width); current = viewer; newsDialog = viewer;
            try { await viewer.ShowAsync(); } finally { newsDialog = null; } return;
        }
        newsDialog = NewsDialog(body, width); try { await newsDialog.ShowAsync(); } finally { newsDialog = null; }
    
        }
        finally
        {
            newsDialogOpening = false;
        }
    }

    private ContentDialog NewsDialog(StackPanel body, double width)
    {
        body.HorizontalAlignment = HorizontalAlignment.Center;
        var availableWidth = Root.XamlRoot?.Size.Width ?? Root.ActualWidth;
        var contentWidth = Math.Min(width + 16, Math.Max(200, availableWidth - 48));
        var availableHeight = Root.XamlRoot?.Size.Height ?? Root.ActualHeight;
        var article = new Border
        {
            Width = Math.Max(184, contentWidth - 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(0, 0, 8, 24),
            Child = body
        };
        var scroll = new ScrollViewer
        {
            Width = contentWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = article,
            Height = Math.Max(180, Math.Min(560, availableHeight - 144)),
            MaxHeight = Math.Max(180, Math.Min(600, availableHeight - 96)),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled
        };
        var host = new Grid { Width = contentWidth, MaxWidth = Math.Max(200, availableWidth - 48), HorizontalAlignment = HorizontalAlignment.Center };
        host.Children.Add(scroll);
        var viewer = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = UiTheme,
            Title = Locale.T("Newswire"),
            CloseButtonText = Locale.T("Close"),
            Content = host,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            MaxHeight = Math.Max(240, (Root.XamlRoot?.Size.Height ?? Root.ActualHeight) - 96)
        };
        viewer.Resources["ContentDialogMaxHeight"] = Math.Max(240, (Root.XamlRoot?.Size.Height ?? Root.ActualHeight) - 96);
        return viewer;
    }
    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        RememberPage(); selected = null; page = "settings"; ShowPage();
        SettingsPanel.ChangeView(null, 0, null, true);
        SettingsBody.StartBringIntoView();
    }
    private async Task OpenAccountPage()
    {
        if (!await RequireAccount()) return;
        RememberPage(); selected = null; page = "account"; profileLoaded = false; ShowPage();
        await LoadProfileSettings();
        AccountPanel.ChangeView(null, 0, null, true);
        ProfileSettingsSection.StartBringIntoView();
    }

    private async void AccountClick(object sender, RoutedEventArgs e) => await OpenAccountPage();
    private async Task RenderContentPage()
    {
        var revision = ++pageRevision; var current = page; arrangeNewswire = null; ContentRows.Children.Clear();
        if (current is "wishlist" or "account" && User is null)
        { ContentRows.Children.Add(Text(Locale.T("Sign in to manage your account."))); ContentRows.Children.Add(Action("Sign in", async () => { if (await RequireAccount()) await RenderContentPage(); }, true)); return; }
        if (current == "news")
        {
            var newsGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, ColumnSpacing = 16, RowSpacing = 18 };
            void ArrangeNews()
            {


                var viewport = PageLayout.ActualWidth;
                if (viewport <= 0) viewport = ContentPage.ActualWidth;
                var width = Math.Max(260, viewport - 48);


                var columns = Math.Clamp((int)((width + 16) / 300), 1, 4);
                var cellWidth = Math.Clamp((width - 16 * (columns - 1)) / columns, 240, 420);
                newsGrid.Width = width;
                if (newsGrid.ColumnDefinitions.Count != columns)
                {
                    newsGrid.ColumnDefinitions.Clear(); newsGrid.RowDefinitions.Clear();
                    for (var i = 0; i < columns; i++) newsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var rows = (newsItems.Length + columns - 1) / columns;
                    for (var i = 0; i < rows; i++) newsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    for (var i = 0; i < newsGrid.Children.Count; i++)
                    if (newsGrid.Children[i] is FrameworkElement child)
                    { Grid.SetColumn(child, i % columns); Grid.SetRow(child, i / columns); }
                }
                foreach (var child in newsGrid.Children)
                    if (child is Button button && button.Content is StackPanel stack)
                    {
                        button.Width = cellWidth; button.MaxWidth = cellWidth;
                        stack.Width = cellWidth - 24;
                        if (stack.Children.FirstOrDefault() is Border border && border.Child is Image image)
                        { image.Width = cellWidth - 24; image.Height = (cellWidth - 24) * 9 / 16; border.Width = image.Width; border.Height = image.Height; }
                    }
            }
            foreach (var item in newsItems) newsGrid.Children.Add(NewsCard(item, 300));
            ContentRows.Children.Add(newsGrid);
            arrangeNewswire = ArrangeNews;
            DispatcherQueue.TryEnqueue(ArrangeNews);
            return;
        }
        if (current == "support") { DesktopIntegration.Open(Urls.Website + "/support"); return; }
        ContentRows.Children.Add(new ProgressRing { IsActive = true });
        try
        {
            var data = await Api.Get(current == "wishlist" ? "/wishlist" : "/account");
            if (revision != pageRevision || page != current) return; ContentRows.Children.Clear();
            if (current == "account")
            {
                RememberPage(); selected = null; page = "settings"; profileLoaded = false; ShowPage();
                await LoadProfileSettings(); return;
            }
            if (current == "wishlist")
            {
                wishlistIds.Clear();
                foreach (var wishlistItem in data.Items())
                    if (Guid.TryParse(wishlistItem.S("id", "gameId"), out var parsed)) wishlistIds.Add(parsed.ToString());
                if (!data.Items().Any()) { ContentRows.Children.Add(Text(Locale.T("Your wishlist is empty."))); return; }
                foreach (var item in data.Items())
                {
                    var id = item.S("id", "gameId");
                    var game = Catalog.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                    var coverUrl = game is not null ? (game.Poster.Length > 0 ? game.Poster : game.Cover) : Urls.Image(item.S("cover_image", "coverImage"));
                    var card = new Grid { ColumnSpacing = 16 };
                    card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                    card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var cover = new Border
                    {
                        Width = 112, Height = 168, CornerRadius = new CornerRadius(8),
                        Background = CenteredArtwork(coverUrl ?? "")
                    };
                    if (game is not null) cover.ContextFlyout = BuildGameContextFlyout(game);
                    card.Children.Add(cover);
                    var details = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 };
                    var title = Text(item.S("title", "name", "gameTitle"), 20, true); title.MaxLines = 2; title.TextTrimming = TextTrimming.CharacterEllipsis; details.Children.Add(title);
                    var desc = item.S("short_description", "shortDescription");
                    if (desc.Length > 0) { var summary = Text(desc); summary.MaxLines = 3; summary.TextTrimming = TextTrimming.CharacterEllipsis; details.Children.Add(summary); }
                    if (game is not null) details.Children.Add(Action("View details", () => LoadDetail(game), true));
                    var remove = Action("Already in wishlist · Remove", async () =>
                    {
                        await Api.Delete("/wishlist/" + Urls.Id(id)); wishlistIds.Remove(id);
                        await RenderContentPage(); RefreshGameActions();
                    });
                    details.Children.Add(remove); Grid.SetColumn(details, 1); card.Children.Add(details);
                    ContentRows.Children.Add(new Border { Style = (Style)Application.Current.Resources["Panel"], Padding = new Thickness(16), Child = card });
                }
                return;
            }
            foreach (var item in data.Items())
            {
                var title = item.S("title"); var row = new StackPanel { Spacing = 8 }; row.Children.Add(Text(title, 20, true));
                var button = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                if (current == "wishlist")
                {
                    button.Click += async (_, _) => { if (Catalog.FirstOrDefault(x => x.Id == item.S("id")) is { } game) await Guard(() => LoadDetail(game)); };
                    var remove = Action("Remove from wishlist", async () => { await Api.Delete("/wishlist/" + Urls.Id(item.S("id"))); await RenderContentPage(); });
                    var line = new Grid { ColumnSpacing = 16 }; line.ColumnDefinitions.Add(new ColumnDefinition()); line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    line.Children.Add(button); Grid.SetColumn(remove, 1); line.Children.Add(remove);
                    ContentRows.Children.Add(new Border { Style = (Style)Application.Current.Resources["Panel"], Padding = new Thickness(16), Child = line }); continue;
                }
                else { var url = Urls.Https(item.S("video_url", "videoUrl")); button.Click += (_, _) => { if (url is not null) DesktopIntegration.Open(url.AbsoluteUri); }; }
                ContentRows.Children.Add(button);
            }
            if (ContentRows.Children.Count == 0) ContentRows.Children.Add(Text(Locale.T("Nothing here yet.")));
        }
        catch (Exception ex) { if (revision == pageRevision) { ContentRows.Children.Clear(); ContentRows.Children.Add(Text(Locale.Error(ex))); } }
    }
    private async Task ToggleWishlist(Game game)
    {
        if (!await RequireAccount()) return;
        var id = Urls.Id(game.Id);
        if (wishlistIds.Contains(id)) { Notify(Locale.T("Already in wishlist."), InfoBarSeverity.Informational); return; }
        await Api.Post("/wishlist", new { gameId = id });
        wishlistIds.Add(id); RefreshGameActions(); Notify(Locale.T("Added to wishlist."), InfoBarSeverity.Success);
    }
    private void UpdateHomeHeroControls()
    {
        HomeHeroPauseButton.Content = new SymbolIcon(homeHeroPaused ? Symbol.Play : Symbol.Pause);
        AutomationProperties.SetName(HomeHeroPauseButton, Locale.T(homeHeroPaused ? "Resume featured games" : "Pause featured games"));
        AutomationProperties.SetName(HomeHeroPreviousButton, Locale.T("Previous featured game"));
        AutomationProperties.SetName(HomeHeroNextButton, Locale.T("Next featured game"));
        ToolTipService.SetToolTip(HomeHeroPreviousButton, Locale.T("Previous featured game"));
        ToolTipService.SetToolTip(HomeHeroPauseButton, Locale.T(homeHeroPaused ? "Resume featured games" : "Pause featured games"));
        ToolTipService.SetToolTip(HomeHeroNextButton, Locale.T("Next featured game"));
    }
    private async void HomeHeroPreviousClick(object sender, RoutedEventArgs e) =>
        await AdvanceHomeHeroAsync(-1, manual: true);
    private async void HomeHeroNextClick(object sender, RoutedEventArgs e) =>
        await AdvanceHomeHeroAsync(1, manual: true);
    private void HomeHeroPauseClick(object sender, RoutedEventArgs e)
    {
        homeHeroPaused = !homeHeroPaused;
        if (homeHeroPaused) homeBannerPlayer?.Pause();
        else if (Preferences.VideoBackgrounds && MotionEnabled) homeBannerPlayer?.Play();
        UpdateHomeHeroControls();
    }
    private void HomeNewsOpenClick(object sender, RoutedEventArgs e)
    { RememberPage(); selected = null; page = "news"; ShowPage(); }
    private void HomeNewsDisableClick(object sender, RoutedEventArgs e)
    {
        RememberPage(); selected = null; page = "settings"; ShowPage();
        SettingsPanel.ChangeView(null, 0, null, true); NewswireToggle.StartBringIntoView();
        Notify(Locale.T("Turn off Show Newswire on Home in settings."), InfoBarSeverity.Informational);
    }
    private void StopHomeVideo()
    {
        homeMediaRevision++;
#if !UI_VALIDATION
        homeVideoGameId = null;
#endif
        homeBannerPlayer?.Dispose();
        homeBannerPlayer = null;
        FeaturedVideo.Visibility = Visibility.Collapsed;
    }
    private async Task ConfigureHomeVideo(Game game)
    {
#if UI_VALIDATION
        return;
#else
        if (!Preferences.VideoBackgrounds || !MotionEnabled || game.BackgroundVideo.Length == 0)
        { StopHomeVideo(); return; }
        if (homeVideoGameId == game.Id && homeBannerPlayer is not null) return;
        var revision = ++homeMediaRevision;
        homeVideoGameId = game.Id;
        homeBannerPlayer?.Dispose(); homeBannerPlayer = null;
        FeaturedVideo.Visibility = Visibility.Collapsed;
        try
        {
            var uri = Urls.Https(game.BackgroundVideo);
            if (uri is null)
            {
                LauncherLog.Warning("Media", "featured background video URL rejected");
                return;
            }
            MediaSource? source;
            if (uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                var adaptive = await AdaptiveMediaSource.CreateFromUriAsync(uri);
                if (revision != homeMediaRevision || adaptive.Status != AdaptiveMediaSourceCreationStatus.Success) return;
                adaptive.MediaSource.DesiredMinBitrate = 2_000_000;
                adaptive.MediaSource.InitialBitrate = 4_000_000;
                adaptive.MediaSource.DesiredMaxBitrate = 8_000_000;
                source = MediaSource.CreateFromAdaptiveMediaSource(adaptive.MediaSource);
            }
            else source = MediaSource.CreateFromUri(uri);
            if (revision != homeMediaRevision) { source.Dispose(); return; }
            var player = new MediaPlayer { Source = source, IsMuted = true, IsLoopingEnabled = true };
            homeBannerPlayer = player; FeaturedVideo.SetMediaPlayer(player);
            FeaturedVideo.Visibility = Visibility.Visible;
            FeaturedVideo.Width = HomeHeroSurface.ActualWidth;
            FeaturedVideo.Height = HomeHeroSurface.ActualHeight;
            player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            { if (revision == homeMediaRevision) FeaturedVideo.Visibility = Visibility.Collapsed; });
            player.Play();
        }
        catch (Exception ex)
        {
            LauncherLog.Warning("Media", $"featured background video unavailable; exception={ex.GetType().Name}");
            if (revision == homeMediaRevision) FeaturedVideo.Visibility = Visibility.Collapsed;
        }
#endif
    }
    private static LinearGradientBrush CreateHeroShade(Windows.UI.Color accent)
    {
        var shade = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        shade.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(232, accent.R, accent.G, accent.B), Offset = 0 });
        shade.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(220, 22, 22, 22), Offset = 0.48 });
        shade.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(45, 15, 15, 15), Offset = 1 });
        return shade;
    }

    private async void AddVideoBackground(Game game, Grid hero, Image fallback, Border accentOverlay)
    {
        bannerPlayer?.Dispose(); bannerPlayer = null;
        if (!Preferences.VideoBackgrounds || !MotionEnabled || game.BackgroundVideo.Length == 0) return;
        var revision = detailRevision;
        try
        {
            var uri = Urls.Https(game.BackgroundVideo) ?? throw new LauncherException("INVALID_RESPONSE");
            MediaSource? source;
            if (uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                var adaptive = await AdaptiveMediaSource.CreateFromUriAsync(uri);
                if (revision != detailRevision || adaptive.Status != AdaptiveMediaSourceCreationStatus.Success) return;
                adaptive.MediaSource.DesiredMinBitrate = 2_000_000;
                adaptive.MediaSource.InitialBitrate = 4_000_000;
                adaptive.MediaSource.DesiredMaxBitrate = 8_000_000;
                source = MediaSource.CreateFromAdaptiveMediaSource(adaptive.MediaSource);
            }
            else source = MediaSource.CreateFromUri(uri);
            if (revision != detailRevision) { source.Dispose(); return; }
            var player = new MediaPlayer { Source = source, IsMuted = true, IsLoopingEnabled = true }; bannerPlayer = player;
            var video = new MediaPlayerElement
            {
                Stretch = Stretch.Fill, AreTransportControlsEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 0, 12, 0)
            };
            video.SetMediaPlayer(player); hero.Children.Add(video);
            var contentStack = hero.Children.OfType<StackPanel>().FirstOrDefault(stack => stack.MaxWidth == 640);
            void LayoutVideo()
            {
                var available = Math.Max(0, hero.ActualWidth - 24);
                video.Width = Math.Min(available, hero.ActualWidth * 0.60);
                video.Height = hero.ActualHeight;
                video.MaxHeight = hero.ActualHeight;
                video.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, video.Width, video.Height) };
                if (contentStack is not null)
                    contentStack.Width = Math.Min(640, Math.Max(220, hero.ActualWidth - video.Width - 36));
            }
            hero.SizeChanged += (_, _) => LayoutVideo();
            LayoutVideo();
            player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() => { if (revision == detailRevision) video.Visibility = Visibility.Collapsed; });
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16) };
            var pause = new Button { Content = new SymbolIcon(Symbol.Pause) }; pause.Click += (_, _) => { if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) { player.Pause(); pause.Content = new SymbolIcon(Symbol.Play); } else { player.Play(); pause.Content = new SymbolIcon(Symbol.Pause); } };
            var mute = new Button { Content = new SymbolIcon(Symbol.Mute) }; mute.Click += (_, _) => { player.IsMuted = !player.IsMuted; mute.Content = new SymbolIcon(player.IsMuted ? Symbol.Mute : Symbol.Volume); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pause, Locale.T("Pause")); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mute, Locale.T("Sound"));
            controls.Children.Add(pause); controls.Children.Add(mute); hero.Children.Add(controls); player.Play();
        }
        catch (Exception ex) { LauncherLog.Warning("Media", $"game background video unavailable; game={game.Id}; exception={ex.GetType().Name}"); }
    }
}
