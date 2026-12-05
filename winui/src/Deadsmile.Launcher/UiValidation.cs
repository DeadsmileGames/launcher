#if UI_VALIDATION

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Deadsmile.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Deadsmile.Launcher.Views;

namespace Deadsmile.Launcher;

internal sealed class UiValidationHandler : HttpMessageHandler
{
    private bool authenticated;
    internal static bool FailCatalog;
    internal const string GameId = "c24ddf96-8bea-46f5-9707-d6997d996c2b";
    internal static JsonObject GameData() => J.Obj(
        ("id", GameId), ("slug", "abbys-restless-heart"), ("title", "Abby's Restless Heart"),
        ("description", "A labyrinth of deadly traps and ancient ruins. Wall-jump, dodge fireballs and collect magic bubbles."),
        ("coverImage", "https://fixture.invalid/cover.png"), ("screenshots", new[] { "https://fixture.invalid/screen-1.png", "https://fixture.invalid/screen-2.png" }),
        ("genres", new[] { "Ação e aventura", "Plataforma" }), ("publisher", "Deadsmile Games"), ("developer", "Deadsmile Games"),
        ("version", "1.0.0"), ("status", "in_development"), ("releaseDate", "2099-12-18"),
        ("preorderEnabled", true), ("preorderStartsAt", "2026-12-01T00:00:00Z"),
        ("preorderEndsAt", "2099-12-18T23:59:59Z"), ("accessType", "free"), ("isFree", true),
        ("inLibrary", true), ("owned", true), ("downloadAvailable", true),
        ("microsoftStore", J.Obj(("publisher", "Deadsmile Games"), ("ratings", new[] {
            J.Obj(("system", "DJCTQ"), ("label", "Livre"), ("description", "Livre para todas as idades")) }))));
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        JsonNode? data = null; var status = 200;
        if (FailCatalog && path.EndsWith("/games")) status = 503;
        else if (path.EndsWith("/csrf")) data = J.Obj(("token", "ci-layout-token"));
        else if (path.EndsWith("/auth/launcher/exchange")) { authenticated = true; data = J.Obj(("id", "ci-layout")); }
        else if (path.EndsWith("/auth/me"))
        { if (authenticated) data = J.Obj(("id", "ci-layout"), ("username", "Conta de teste")); else status = 401; }
        else if (path.EndsWith("/integrations/itch")) data = J.Obj(("configured", true), ("connected", false));
        else if (path.Contains("/preorders/") && path.EndsWith("/status"))
            data = J.Obj(("preorderStatus", null), ("hasPreorderRecord", false));
        else if (path.EndsWith("/library/catalog") || path.EndsWith("/games"))
        {
            var items = new JsonArray();
            for (var i = 0; i < 6; i++)
            {
                var game = GameData();
                if (i > 0)
                {
                    game["id"] = new Guid(i, 0, 0, new byte[8]).ToString();
                    game["slug"] = "jogo-de-teste-" + (i + 1);
                    game["title"] = "Jogo de teste " + (i + 1);
                }
                if (i == 2)
                {
                    game["accessType"] = "paid";
                    game["isFree"] = false;
                }
                if (i == 3) game["genres"] = new JsonArray { JsonValue.Create("RPG") };
                items.Add(game);
            }
            data = new JsonObject { ["items"] = items, ["pagination"] = J.Obj(("totalPages", 1)) };
        }
        else if (path.EndsWith("/launcher")) data = J.Obj(("screenshots", new[] { J.Obj(("url", "https://fixture.invalid/launcher.png")) }));
        else if (path.EndsWith("/newswire")) data = new JsonArray(Enumerable.Range(1, 8).Select(index => (JsonNode?)J.Obj(
            ("id", "news-ci-" + index), ("slug", "a-new-adventure-" + index),
            ("title", "Uma nova aventura " + index), ("excerpt", "Notícias da biblioteca " + index),
            ("image", "https://fixture.invalid/news.png"))).ToArray());
        else if (path.Contains("/newswire/")) data = J.Obj(("slug", "a-new-adventure"), ("title", "Uma nova aventura"), ("excerpt", "Notícias da biblioteca"), ("body", "<p>Conteúdo seguro de teste.</p>"), ("image", "https://fixture.invalid/news.png"));
        else if (path.EndsWith("/wishlist")) data = new JsonArray { GameData() };
        else if (path.EndsWith("/videos")) data = new JsonArray { J.Obj(("title", "Trailer"), ("video_url", "https://fixture.invalid/video.mp4")) };
        else if (path.EndsWith("/account")) data = J.Obj(("username", "Conta de teste"), ("email", "layout@example.invalid"));
        else if (path.Contains("/games/")) data = GameData();
        else if (path.Contains("/platform/achievements/")) data = new JsonArray
        {
            J.Obj(("title", "First steps"), ("description", "Complete the first level."), ("points", 10), ("unlockedAt", "2026-10-12T00:00:00Z")),
            J.Obj(("title", "Explorer"), ("description", "Discover every room."), ("points", 20))
        };
        else { status = 404; }
        var payload = status == 200 ? new JsonObject { ["data"] = data } :
            new JsonObject { ["error"] = J.Obj(("code", status == 401 ? "UNAUTHENTICATED" : status == 503 ? "INTERNAL_ERROR" : "NOT_FOUND")) };
        return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        { Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json") });
    }
}

public sealed partial class MainWindow
{
    private static double RelativeLuminance(Windows.UI.Color color)
    {
        static double Linear(byte value)
        {
            var channel = value / 255d;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }
    private static double ContrastRatio(Windows.UI.Color foreground, Windows.UI.Color background)
    {
        var a = RelativeLuminance(foreground);
        var b = RelativeLuminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    internal async Task ValidateNativeUi()
    {
        var output = Environment.GetEnvironmentVariable("DEADSMILE_UI_ARTIFACTS") ?? Path.Combine(AppContext.BaseDirectory, "ui-screenshots");
        var checks = new List<string>();
        Directory.CreateDirectory(output);
        void Check(bool value, string name)
        { if (!value) throw new InvalidOperationException(name); checks.Add(name); }
        void Fits(FrameworkElement control, string name)
        {
            var rect = control.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, control.ActualWidth, control.ActualHeight));
            Check(control.ActualWidth > 0 && rect.Left >= -1 && rect.Right <= Root.ActualWidth + 1 && rect.Top >= -1 && rect.Bottom <= Root.ActualHeight + 1, name);
        }
        async Task Resize(int width, int height)
        { AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height)); await Task.Delay(700); Root.UpdateLayout(); }
        async Task Capture(string name, FrameworkElement? surface = null)
        {
            surface ??= Root;
            void UseLocalArtwork(DependencyObject node)
            {
                if (node is Image { Source: BitmapImage { UriSource: { Host: "fixture.invalid" } } } image)
                    image.Source = new BitmapImage(new Uri("ms-appx:///Assets/StoreLogo.png"));
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) UseLocalArtwork(VisualTreeHelper.GetChild(node, i));
            }
            UseLocalArtwork(surface);
            await Task.Delay(500); surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap(); await bitmap.RenderAsync(surface);
            var buffer = await bitmap.GetPixelsAsync(); var bytes = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
            var nonZeroBytes = bytes.Count(x => x != 0);
            var rendered = bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0 && nonZeroBytes > 0;
            Check(rendered, $"Rendered {name} (pixels {bitmap.PixelWidth}x{bitmap.PixelHeight}; surface {surface.ActualWidth:0.##}x{surface.ActualHeight:0.##}; root {Root.ActualWidth:0.##}x{Root.ActualHeight:0.##}; nonzero bytes {nonZeroBytes}/{bytes.Length})");
            if (surface == Root && Root.RequestedTheme == ElementTheme.Dark && Shell.Visibility == Visibility.Visible)
            {
                var scale = bitmap.PixelWidth / Root.ActualWidth;
                void Pixel(int x, int y, Windows.UI.Color expected, string label)
                {
                    var offset = (y * bitmap.PixelWidth + x) * 4;
                    Check(bytes[offset] == expected.B && bytes[offset + 1] == expected.G &&
                        bytes[offset + 2] == expected.R && bytes[offset + 3] == expected.A,
                        label + " in " + name);
                }
                var sidebarColor = ((SolidColorBrush)Shell.Background).Color;
                var bodyColor = ((SolidColorBrush)Root.Background).Color;
                Pixel((int)(4 * scale), (int)((AppTitleBar.ActualHeight + 200) * scale), sidebarColor,
                    "Rendered sidebar matches the active EDS sidebar surface");
                Pixel(bitmap.PixelWidth - 4, bitmap.PixelHeight - 4, bodyColor,
                    "Rendered body matches the active EDS base surface");
            }
            var file = await (await StorageFolder.GetFolderFromPathAsync(output)).CreateFileAsync(name + ".png", CreationCollisionOption.ReplaceExisting);
            using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
            await encoder.FlushAsync();
        }
        ContentDialog? FindDialog(DependencyObject node)
        {
            if (node is ContentDialog dialog) return dialog;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) if (FindDialog(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
            return null;
        }
        try
        {
            await Task.Delay(1000);
            AppWindow.Hide();
            ValidationShowForActivation();
            await Task.Delay(150);
            Check(AppWindow.IsVisible, "A second activation restores a previously hidden launcher window");
            await Resize(1280, 800); await Capture("00-boot"); await Task.Delay(3000);
            Check(User is null && Shell.Visibility == Visibility.Visible, "Guests enter directly after a successful public API boot");
            Check(BootPanel.Visibility == Visibility.Collapsed && AppTitleBar.IsBackButtonVisible, "Boot completes and back button remains visible");
            Check(AccountActionLabel.Text == Locale.T("Sign in"), "Guest account button offers sign-in");
            Check(HomeNewsRows.Children.Count == 2, "Newswire home section shows two compact posts");
            await Capture("01-guest-explore");
            var gate = RequireAccount(); await Task.Delay(500); Check(User is null, "Download account gate does not silently sign in");
            Check(accountDialog is not null, "Account benefits use a native ContentDialog");
            await Capture("02-account-benefits", accountDialog!); accountDialog!.Hide();
            Check(!await gate, "Cancel preserves visitor mode");
            var pageBeforeProfileAttempt = page;
            page = "account"; selected = null; ShowPage();
            Check(page == "explore" && AccountPanel.Visibility == Visibility.Collapsed,
                "A stale private-profile route is discarded after sign-out");
            page = pageBeforeProfileAttempt; ShowPage();
            var profileSearchGate = ChooseSearch(new SearchEntry(Locale.T("Profile"), setting: "Profile"));
            await Task.Delay(500);
            Check(accountDialog is not null && page != "account",
                "Guest profile search is stopped at the account sign-in gate");
            accountDialog?.Hide();
            await profileSearchGate;
            Check(page == pageBeforeProfileAttempt, "Canceling profile sign-in preserves the current page");
            var profileMenuGate = OpenAccountPage();
            await Task.Delay(500);
            Check(accountDialog is not null && page != "account",
                "My account cannot open private profile content while signed out");
            accountDialog?.Hide();
            await profileMenuGate;
            Check(page == pageBeforeProfileAttempt, "Canceling the account-menu gate preserves the current page");
            var handoffState = new string('S', 43);
            var handoffCode = new string('C', 43);
            var callback = "deadsmile://auth/callback?code=" + handoffCode + "&state=" + handoffState;
            Check(TryReadLauncherAuthCallback(callback, out var parsedCode, out var parsedState) &&
                parsedCode == handoffCode && parsedState == handoffState,
                "The launcher accepts only the registered callback scheme with its code and state");
            Check(!TryReadLauncherAuthCallback(callback.Replace("deadsmile://auth/", "deadsmile://untrusted/"), out _, out _) &&
                !TryReadLauncherAuthCallback(callback + "&state=" + handoffState, out _, out _),
                "The launcher rejects untrusted callback hosts and duplicate parameters");
            pendingLauncherAuthState = handoffState;
            pendingLauncherAuthVerifier = new string('V', 43);
            await CompleteBrowserSignIn(handoffCode, handoffState);
            await Task.Delay(300);
            Check(pendingLauncherAuthState is null && pendingLauncherAuthVerifier is null &&
                User is not null && Shell.Visibility == Visibility.Visible,
                "A one-time browser authorization code establishes the launcher's own session");
            Check(AccountActionLabel.Text == Username.Text && AccountActionLabel.Text != Locale.T("Settings"), "Signed-in account control shows the username, not Settings");
            Check(ItchButton.IsEnabled && LogoutButton.IsEnabled, "Account controls re-enable after sign-in");
            Check(Shell is NavigationView && AppTitleBar is TitleBar, "Shell uses native NavigationView and TitleBar");
            Check(FeaturedSide.Visibility == Visibility.Visible && SecondaryFeature.Visibility == Visibility.Visible &&
                ThirdFeature.Visibility == Visibility.Visible && FourthFeature.Visibility == Visibility.Visible &&
                FeaturedSideColumn.Width.Value > 0 && FeaturedPanel.Visibility == Visibility.Visible,
                $"Store hero presents one editorial feature with three contextual side picks (root={Root.ActualWidth:0}x{Root.ActualHeight:0}; hero={FeaturedPanel.ActualWidth:0}x{FeaturedPanel.ActualHeight:0}; rail={FeaturedSide.Visibility}; entries={string.Join(",", featuredGames.Select(game => game?.Title ?? "empty"))})");
            var firstHero = featuredGame?.Id;
            homeHeroPaused = true;
            homeSlideIndex = 1;
            ShowPage();
            Check(featuredGame is not null && featuredGame.Id != firstHero &&
                !GameGrid.Items.Cast<Game>().Any(game => game.Id.Equals(featuredGame.Id, StringComparison.OrdinalIgnoreCase)),
                "Home slider advances to the next featured game without duplicating it");
            homeHeroPaused = false;
            homeSlideIndex = 0;
            ShowPage();
            Check(HomeHeroPauseButton.Content is SymbolIcon pauseIcon && pauseIcon.Symbol == Symbol.Pause, "Home hero pause uses an icon");
            Check(HomeHeroSurface.IsTapEnabled && !IsHeroInteractiveSource(FeaturedTitle, HomeHeroSurface) && IsHeroInteractiveSource(FeaturedButton, HomeHeroSurface), "Home hero artwork opens details without hijacking child controls");
            Check(OrderInstalledGames(Catalog, new[] { Catalog[0].Id }).Length == 1, "Downloads derive a persistent installed-games list from the catalog and install index");
            var configuredNotificationState = Preferences.Notifications;
            UpdateNotificationsIcon(true);
            var enabledNotificationsGlyph = NotificationIcon.Glyph == "\uEA8F";
            UpdateNotificationsIcon(false);
            var disabledNotificationsGlyph = NotificationIcon.Glyph == "\uE7ED";
            UpdateNotificationsIcon(configuredNotificationState);
            Check(enabledNotificationsGlyph && disabledNotificationsGlyph &&
                NotificationIcon.Glyph == (configuredNotificationState ? "\uEA8F" : "\uE7ED"),
                "Notifications use the active bell when enabled and the silent glyph only when disabled");
            var originalLanguage = Locale.Language;
            Locale.Language = "pt-BR"; ApplyLanguage();
            Check(ProfileUsername.Header?.ToString() == "Nome de usuário", "Profile field headers translate to Portuguese");
            Check(HomeNewsOpenButton.Content?.ToString() == "Abrir Newswire", "Home Newswire action translates to Portuguese");
            Check(SearchBox.PlaceholderText == "Buscar jogos", "Global search placeholder translates to Brazilian Portuguese");
            Check(ShareGameActivityToggle.Header?.ToString() == "Compartilhar atividade de jogos", "Privacy settings translate to Portuguese");
            Check((PriceFilter.Items[1] as ComboBoxItem)?.Content?.ToString() == "Gratuito" &&
                GenreFilter.Items[0]?.ToString() == "Todos os gêneros",
                "Browse price and genre filters update to Brazilian Portuguese");
            Locale.Language = "es"; ApplyLanguage();
            Check(ProfileUsername.Header?.ToString() == "Nombre de usuario", "Profile field headers translate to Spanish");
            Check(HomeNewsOpenButton.Content?.ToString() == "Abrir Newswire", "Home Newswire action translates to Spanish");
            Check(SearchBox.PlaceholderText == "Buscar juegos", "Global search placeholder translates to Spanish");
            Check(ShareGameActivityToggle.Header?.ToString() == "Compartir actividad de juegos", "Privacy settings translate to Spanish");
            Check((PriceFilter.Items[1] as ComboBoxItem)?.Content?.ToString() == "Gratis" &&
                GenreFilter.Items[0]?.ToString() == "Todos los géneros",
                "Browse price and genre filters update to Spanish");
            Locale.Language = originalLanguage; ApplyLanguage(); ShowPage();
            Check(ReferenceEquals(SearchBox.Style, Application.Current.Resources["LauncherSearchBoxStyle"]) &&
                ReferenceEquals(NotificationsButton.Style, Application.Current.Resources["LauncherIconButtonStyle"]) &&
                ReferenceEquals(FeaturedButton.Style, Application.Current.Resources["LauncherPrimaryButtonStyle"]),
                "SearchInput, ActionIconButton and CTA use the EDS high-density component variants");
            Check(ReferenceEquals(PriceFilter.Style, Application.Current.Resources["LauncherComboBoxStyle"]) &&
                ReferenceEquals(ProfileUsername.Style, Application.Current.Resources["LauncherTextBoxStyle"]) &&
                ReferenceEquals(AccountEmailPassword.Style, Application.Current.Resources["LauncherPasswordBoxStyle"]) &&
                ReferenceEquals(InstalledFilter.Style, Application.Current.Resources["LauncherCheckBoxStyle"]) &&
                ReferenceEquals(ShareGameActivityToggle.Style, Application.Current.Resources["LauncherToggleSwitchStyle"]),
                "EDS TextField, ComboBox, Checkbox and Switch variants are mapped to native WinUI controls");
            Check(SearchBox.Height == 36 && NotificationsButton.Width == 36 &&
                FeaturedButton.Height == 28 && HomeHeroPauseButton.Width == 28 &&
                SearchBox.QueryIcon is PathIcon,
                "EDS high-density dimensions, magnifier and semantic token dictionary are active");
            Check(Shell.PaneDisplayMode == NavigationViewPaneDisplayMode.Left && Shell.IsPaneOpen, "Store opens with the expanded native navigation pane");
            Check(((SolidColorBrush)Root.Background).Color == Windows.UI.Color.FromArgb(255, 32, 32, 36), "Body uses the EDS neutral.200 token #202024");
            Check(((SolidColorBrush)Shell.Background).Color == Windows.UI.Color.FromArgb(255, 16, 16, 20), "Sidebar uses the EDS neutral.100 token #101014");
            if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
                Check(AppWindow.TitleBar.ButtonBackgroundColor == ((SolidColorBrush)AppTitleBar.Background).Color,
                    "Native caption buttons follow the active EDS dark sidebar surface");
            Check(GameGrid.Items.Count == 5 && featuredGame is not null &&
                !GameGrid.Items.Cast<Game>().Any(game => game.Id.Equals(featuredGame.Id, StringComparison.OrdinalIgnoreCase)),
                "Home hero shows its featured game once and keeps remaining catalog items");
            Check(QuickLaunchSection.Visibility == Visibility.Collapsed && QuickLaunchRows.Children.Count == 0,
                "Quick launch stays out of the pane when the guest has no authenticated install list");
            StoreBrowseClick(this, new RoutedEventArgs());
            Check(BrowseFilters.Visibility == Visibility.Visible && FeaturedPanel.Visibility == Visibility.Collapsed &&
                HomeNews.Visibility == Visibility.Collapsed, "Browse switches to a focused catalog with a filter rail");
            PriceFilter.SelectedIndex = 1;
            Check(GameGrid.Items.Count == 5 && GameGrid.Items.Cast<Game>().All(game => game.IsFree),
                "Free price filter excludes paid titles from Browse");
            PriceFilter.SelectedIndex = 2;
            Check(GameGrid.Items.Count == 1 && GameGrid.Items.Cast<Game>().All(game => !game.IsFree),
                "Paid price filter returns only paid titles");
            PriceFilter.SelectedIndex = 0;
            GenreFilter.SelectedItem = "RPG";
            Check(GameGrid.Items.Count == 1 && GameGrid.Items.Cast<Game>().All(game => game.Data.At("genres").Items().Any(genre => genre.S() == "RPG")),
                "Genre filter uses the selected game metadata");
            ResetBrowseFiltersClick(this, new RoutedEventArgs());
            Check(GameGrid.Items.Count == 6 && (PriceFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "all",
                "Reset restores the complete Store catalog");
            StoreDiscoverClick(this, new RoutedEventArgs());
            await Capture("03-explore-1280");
            Shell.IsPaneOpen = true; await Capture("04-navigation-expanded"); Shell.IsPaneOpen = false;
            Shell.SelectedItem = LibraryItem; await Task.Delay(200);
            Check(page == "library" && CatalogPanel.Visibility == Visibility.Visible, "Native library selection navigates");
            await Capture("05-library-1280");
            var catalogCountBeforeSuggestions = GameGrid.Items.Count;
            SearchSuggestions("Abby");
            Check(searchResults.Count == 1, "Search suggestions match the one game containing Abby");
            Check(GameGrid.Items.Count == catalogCountBeforeSuggestions, "Opening suggestions does not replace the catalog");
            SearchSuggestions("no-match-ci"); Check(searchResults.Count > 0 && searchResults.All(x => x.Setting is not null), "Search falls back to settings suggestions");
            SearchBox.Text = ""; SearchBox.IsSuggestionListOpen = false;
            await LoadDetail(Catalog[0]); await Task.Delay(300);
            Check(DetailPanel.Visibility == Visibility.Visible && AppTitleBar.IsBackButtonEnabled, "Game details enable native back navigation");
            bool FindPreRegister(DependencyObject node)
            {
                if (node is Button button && button.Content is string content &&
                    content == Locale.T("Pre-register") && button.IsTabStop &&
                    AutomationProperties.GetName(button) == Locale.T("Pre-register")) return true;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    if (FindPreRegister(VisualTreeHelper.GetChild(node, i))) return true;
                return false;
            }
            bool FindCountdown(DependencyObject node)
            {
                if (node is TextBlock block && block.Text.Contains(Locale.T("days"), StringComparison.OrdinalIgnoreCase)) return true;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    if (FindCountdown(VisualTreeHelper.GetChild(node, i))) return true;
                return false;
            }
            Check(FindPreRegister(DetailContent), "Pre-registration action is keyboard accessible and has a descriptive automation name");
            Check(FindCountdown(DetailContent), "Upcoming game details render a localized release countdown");
            var emptyMainColumn = new StackPanel();
            var populatedInformationColumn = new StackPanel();
            populatedInformationColumn.Children.Add(new TextBlock { Text = "Light fixture metadata" });
            var oneSidedDetails = new Grid();
            oneSidedDetails.Children.Add(emptyMainColumn); oneSidedDetails.Children.Add(populatedInformationColumn);
            ArrangeDetailColumns(oneSidedDetails, emptyMainColumn, populatedInformationColumn);
            Check(emptyMainColumn.Visibility == Visibility.Collapsed && Grid.GetColumn(populatedInformationColumn) == 0 && oneSidedDetails.ColumnDefinitions.Count == 1, "Game details collapse an empty column instead of leaving metadata aligned to the right");
            await Capture("06-game-details-1280");
            var productBanner = (Grid)DetailContent.Children[0];
            Check(Math.Abs(productBanner.ActualHeight - 360) < 1 && heroImage?.MaxHeight == 360 && heroImage.Clip is RectangleGeometry,
                $"Product banner is limited to 360 DIPs (container: {productBanner.ActualHeight}; image: {heroImage?.ActualHeight})");
            Check(((Grid)DetailContent.Children[0]).Clip is RectangleGeometry, "Product image is clipped to its banner container");
            async Task GalleryCheck(string name, bool portrait, bool square = false)
            {
                var dialog = CreateGallery(["https://fixture.invalid/screen-1.png", "https://fixture.invalid/screen-2.png"], 0);
                Check(dialog.Content is Grid hostCheck && hostCheck.HorizontalAlignment == HorizontalAlignment.Center && dialog.HorizontalContentAlignment == HorizontalAlignment.Center && dialog.MinWidth == 0 && double.IsPositiveInfinity(dialog.MaxWidth) && hostCheck.Width <= (double)Application.Current.Resources["ContentDialogMaxWidth"], "Screenshot dialog uses a centered host without forced dialog width");
                var galleryHost = (Grid)dialog.Content;
                var content = (StackPanel)galleryHost.Children[0];
                var imageScroll = (ScrollViewer)content.Children[0];
                var imageCanvas = (Grid)imageScroll.Content;
                var full = (Image)imageCanvas.Children[0];
                var navigation = (Grid)content.Children[1];
                var zoomControls = (StackPanel)content.Children[2];
                Check(navigation.Children.OfType<Button>().Count() == 3 &&
                    zoomControls.Children.OfType<Button>().Count() == 2 &&
                    zoomControls.Children.OfType<Slider>().Any(slider =>
                        AutomationProperties.GetName(slider) == Locale.T("Zoom")),
                    "Screenshot viewer keeps previous/next/reset buttons and zoom controls");

                var w = square ? 720 : portrait ? 180 : 1200; var h = square ? 720 : portrait ? 1200 : 180;
                var pixels = new byte[w * h * 4];
                for (var y = 0; y < h; y++) for (var x = 0; x < w; x++)
                {
                    var offset = (y * w + x) * 4;
                    pixels[offset] = (byte)(x < w / 2 ? 180 : 70);
                    pixels[offset + 1] = (byte)(y < h / 2 ? 120 : 210);
                    pixels[offset + 2] = (byte)(x < w / 2 ? 80 : 160); pixels[offset + 3] = 255;
                }
                using var pattern = new InMemoryRandomAccessStream();
                var png = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, pattern);
                png.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)w, (uint)h, 96, 96, pixels);
                await png.FlushAsync(); pattern.Seek(0);
                var source = new BitmapImage(); await source.SetSourceAsync(pattern); full.Source = source;
                var showing = dialog.ShowAsync(); await Task.Delay(600); content.UpdateLayout();
                var bounds = full.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, full.ActualWidth, full.ActualHeight));
                var hostBounds = galleryHost.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, galleryHost.ActualWidth, galleryHost.ActualHeight));
                var popupCenter = (hostBounds.Left + hostBounds.Right) / 2;
                var windowCenter = Root.ActualWidth / 2;
                var centerOffset = Math.Abs(popupCenter - windowCenter);
                Check(centerOffset <= 32, $"Screenshot popup is centered in the launcher window (offset {centerOffset:N1} DIPs; popup center {popupCenter:N1}; window center {windowCenter:N1})");
                var imageBounds = full.TransformToVisual(imageCanvas).TransformBounds(new Windows.Foundation.Rect(0, 0, full.ActualWidth, full.ActualHeight));
                Check(Math.Abs((imageBounds.Left + imageBounds.Right) / 2 - imageCanvas.ActualWidth / 2) <= 1 &&
                    Math.Abs((imageBounds.Top + imageBounds.Bottom) / 2 - imageCanvas.ActualHeight / 2) <= 1,
                    "Actual image centers inside the viewport for " + name);
                Check(full.Stretch == Stretch.Uniform && full.HorizontalAlignment == HorizontalAlignment.Center && full.VerticalAlignment == VerticalAlignment.Center && bounds.Left >= 0 && bounds.Right <= Root.ActualWidth && bounds.Top >= 0 && bounds.Bottom <= Root.ActualHeight,
                    "Entire " + (square ? "square" : portrait ? "portrait" : "panoramic") + " screenshot fits and centers in the native dialog in " + name);
                await Capture(name, dialog); dialog.Hide(); await showing;
            }
            await GalleryCheck("12-gallery-wide-1280", false);
            await GalleryCheck("14-gallery-square-1280", false, true);
            await Resize(960, 640); await Capture("07-game-details-960");
            await GalleryCheck("13-gallery-portrait-960", true);
            TitleBackRequested(AppTitleBar, new object());
            Check(DetailPanel.Visibility == Visibility.Collapsed && AppTitleBar.IsBackButtonVisible, "Native back restores the library");
            await Resize(1280, 800); Shell.SelectedItem = DownloadsItem; await Task.Delay(200);
            Check(page == "downloads" && DownloadsPanel.Visibility == Visibility.Visible && DownloadRows.ActualWidth >= DownloadsPanel.ActualWidth - 24,
                $"Native downloads use full viewport width (body={DownloadRows.ActualWidth:0}; viewport={DownloadsPanel.ActualWidth:0})");
            await Capture("08-downloads-1280");
            Shell.SelectedItem = ExploreItem; await Task.Delay(100); page = "settings"; selected = null; ShowPage(); await Task.Delay(200);
            Check(page == "settings" && SettingsPanel.Visibility == Visibility.Visible, "Native settings selection navigates");
            await Capture("09-settings-1280");
            Check(ThemeChoice.Items.Count == 3 && ThemeDarkCard.Visibility == Visibility.Visible && ThemeLightCard.Visibility == Visibility.Visible && ThemeSystemCard.Visibility == Visibility.Visible && AnimationToggle.IsOn && MaterialsToggle.IsOn, "Appearance preferences include three visible visual theme cards");
            await Resize(960, 640); ThemeDarkCard.StartBringIntoView(); await Task.Delay(300); Fits(ThemeDarkCard, "Visual theme cards fit at the 960x640 minimum"); await Capture("10-settings-960");
            SettingsLanguage.StartBringIntoView(); await Task.Delay(300); Fits(SettingsLanguage, "Language setting fits at 800x600");
            await Resize(640, 480); SettingsLanguage.StartBringIntoView(); await Task.Delay(300); Fits(SettingsLanguage, "Language setting fits at minimum width"); await Capture("11-settings-640");
            await Resize(1280, 800); ThemeChoice.SelectedIndex = 1; SettingsPanel.ChangeView(null, 0, null, true); await Task.Delay(300);
            Check(Root.RequestedTheme == ElementTheme.Light && ((SolidColorBrush)Root.Background).Color.R > 240, "Light theme applies immediately with native resources");
            if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
                Check(AppWindow.TitleBar.ButtonBackgroundColor == ((SolidColorBrush)AppTitleBar.Background).Color,
                    "Native caption buttons follow the active EDS light sidebar surface");
            var lightPalette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries["Light"];
            var mutedLightText = (SolidColorBrush)lightPalette["LauncherMutedTextBrush"];
            var lightPageBackground = (SolidColorBrush)lightPalette["BaseBrush"];
            Check(ContrastRatio(mutedLightText.Color, lightPageBackground.Color) >= 4.5, "Light theme secondary text meets WCAG AA contrast against the page background");
            Check(ThemeLightCardBorder.BorderThickness.Left == 2 && ThemeDarkCardBorder.BorderThickness.Left == 1, "Light theme preview visibly marks the selected card");
            await Capture("14-settings-light");
            AnimationToggle.IsOn = false;
            Check(!MotionEnabled && DetailContent.ChildrenTransitions is null, "Reduced motion removes native application transitions");
            AnimationToggle.IsOn = true; ThemeChoice.SelectedIndex = 2;
            Check(ThemeSystemCardBorder.BorderThickness.Left == 2 && ThemeLightCardBorder.BorderThickness.Left == 1, "System theme preview visibly marks the selected card");
            ThemeChoice.SelectedIndex = 0;
            Check(ThemeDarkCardBorder.BorderThickness.Left == 2 && ThemeSystemCardBorder.BorderThickness.Left == 1, "Dark theme preview visibly marks the selected card");
            NavigationChoice.SelectedIndex = 1;
            Check(Shell.PaneDisplayMode == NavigationViewPaneDisplayMode.Left, "Expanded navigation preference applies");
            NavigationChoice.SelectedIndex = 0;
            Check(storage.Read("winui-appearance.json", new Services.UiPreferences()).Theme == "dark", "Appearance preferences persist");
            foreach (var (item, expected) in new[] { (WishlistItem, "wishlist"), (NewsItem, "news") })
            {
                Shell.SelectedItem = item; await Task.Delay(500);
                Check(page == expected && ContentPage.Visibility == Visibility.Visible && ContentRows.Children.Count > 0, "Connected native page: " + expected);
                if (expected == "news" && ContentRows.Children.OfType<Grid>().FirstOrDefault() is { } newsGrid)
                {
                    var wideColumns = newsGrid.ColumnDefinitions.Count;
                    var wideViewport = PageLayout.ActualWidth;
                    Check(wideColumns >= 3, $"Newswire uses three columns at the wide viewport ({wideViewport:0} DIPs, {wideColumns} columns)");
                    await Resize(960, 640);
                    var narrowColumns = newsGrid.ColumnDefinitions.Count;
                    var narrowViewport = PageLayout.ActualWidth;
                    Check(narrowViewport < wideViewport,
                        $"Native page viewport shrinks on resize ({wideViewport:0} -> {narrowViewport:0} DIPs)");
                    Check(narrowColumns < wideColumns,
                        $"Newswire adapts columns to a narrower window ({wideColumns} -> {narrowColumns}; viewport {wideViewport:0} -> {narrowViewport:0}; scroll viewport {ContentPage.ActualWidth:0})");
                    await Resize(1280, 800);
                    Check(PageLayout.ActualWidth > narrowViewport, "Native page viewport expands when the window is restored");
                    Check(newsGrid.ColumnDefinitions.Count == wideColumns,
                        $"Newswire restores columns after resizing ({narrowColumns} -> {newsGrid.ColumnDefinitions.Count})");
                }
                await Capture("page-" + expected);
            }
            page = "settings"; selected = null; profileLoaded = false; ShowPage(); await Task.Delay(200);
            Check(SettingsPanel.Visibility == Visibility.Visible && AccountPanel.Visibility == Visibility.Collapsed && SettingsBody.ActualWidth >= SettingsPanel.ActualWidth - 24,
                $"Launcher preferences fill the available viewport width (body={SettingsBody.ActualWidth:0}; viewport={SettingsPanel.ActualWidth:0})");
            page = "account"; selected = null; profileLoaded = false; ShowPage(); await LoadProfileSettings(); await Task.Delay(300);
            var accountPageIsSeparate = AccountPanel.Visibility == Visibility.Visible && SettingsPanel.Visibility == Visibility.Collapsed && ProfileSettingsAvatar is not null;
            Check(accountPageIsSeparate && AccountBody.ActualWidth >= AccountPanel.ActualWidth - 24,
                $"Profile, email, security and privacy live on a full-width account page (page={page}; account={AccountPanel.Visibility}; settings={SettingsPanel.Visibility}; body={AccountBody.ActualWidth:0}; viewport={AccountPanel.ActualWidth:0})");
            if (twoFactorStatusAvailable)
            {
                var previousEnabled = twoFactorEnabled;
                var previousDisabling = twoFactorDisabling;
                var previousStatus = twoFactorStatusKey;
                twoFactorEnabled = true; twoFactorDisabling = false;
                TwoFactorActionClick(TwoFactorActionButton, new RoutedEventArgs());
                Check(twoFactorDisabling && TwoFactorTokenBox.Visibility == Visibility.Visible && TwoFactorConfirmButton.Visibility == Visibility.Visible, "Disabling two-step verification requires the current authentication code");
                TwoFactorActionClick(TwoFactorActionButton, new RoutedEventArgs());
                twoFactorEnabled = previousEnabled; twoFactorDisabling = previousDisabling;
                SetTwoFactorStatus(previousStatus); RefreshTwoFactorLabels();
            }
            await Capture("page-account");
            var reading = ShowNews(newsItems[0]); await Task.Delay(400);
            var newsHostBounds = newsDialog?.Content is Grid centerHost ? centerHost.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, centerHost.ActualWidth, centerHost.ActualHeight)) : new Windows.Foundation.Rect();
            var newsCenterOffset = Math.Abs((newsHostBounds.Left + newsHostBounds.Right) / 2 - Root.ActualWidth / 2);
            Check(newsDialog is not null && newsDialog.Content is Grid newsHost && newsHost.HorizontalAlignment == HorizontalAlignment.Center && newsHost.Children.OfType<ScrollViewer>().Any() && newsDialog.HorizontalContentAlignment == HorizontalAlignment.Center && newsDialog.MinWidth == 0 && double.IsPositiveInfinity(newsDialog.MaxWidth) && newsCenterOffset <= 32,
                $"Newswire dialog is centered without forced sizing (offset={newsCenterOffset:0.0} DIPs)");
            await Capture("news-dialog", newsDialog!); newsDialog!.Hide(); await reading;
            var galleryValidation = CreateGallery(["https://fixture.invalid/screen-1.png", "https://fixture.invalid/screen-2.png"], 0);
            Check(galleryValidation.Content is Grid galleryHost && galleryHost.HorizontalAlignment == HorizontalAlignment.Center &&
                galleryHost.Children.OfType<StackPanel>().Any(galleryBody =>
                    galleryBody.Children.OfType<ScrollViewer>().Any() &&
                    galleryBody.Children.OfType<StackPanel>().Any(row => row.Children.OfType<Slider>().Any(slider =>
                        AutomationProperties.GetName(slider) == Locale.T("Zoom"))) &&
                    galleryBody.Children.OfType<Grid>().Any(row => row.Children.OfType<Button>().Count() >= 3)),
                "Screenshot viewer has centered, unclipped navigation controls and a zoom slider");
            SearchSuggestions("Abby"); SearchBox.IsSuggestionListOpen = true; await Task.Delay(300);
            Check(SearchBox.ItemsSource is SearchEntry[] results && results.Length == 1, "Native search popup presents game suggestions"); SearchBox.IsSuggestionListOpen = false;
            var toast = new AchievementWindow(this, Locale.T("Achievement unlocked"), "Uma conquista com um título longo, para conferir a leitura do aviso");
            toast.ShowOn(IntPtr.Zero); await Task.Delay(300);
            Check(toast.ValidationSolid, "Windows 10 achievement fallback always has an opaque background");
            await Capture("16-achievement-solid", toast.ValidationRoot); toast.Close();
            UiValidationHandler.FailCatalog = true; await StartBoot();
            Check(Shell.Visibility == Visibility.Collapsed && BootErrorCode.Text.Contains("6799") && BootRetry.Visibility == Visibility.Visible,
                "API failure prevents entry and displays a local error code with retry"); await Capture("boot-error");
            UiValidationHandler.FailCatalog = false;
            await File.WriteAllTextAsync(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new { passed = true, checks, screenshots = Directory.GetFiles(output, "*.png").Length }, new JsonSerializerOptions { WriteIndented = true }));
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new { passed = false, checks, error = ex.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            Environment.Exit(1);
        }
    }
}
#endif
