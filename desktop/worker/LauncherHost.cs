using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Deadsmile.Core;

namespace Deadsmile.Worker;

internal sealed class LauncherHost : IDisposable
{
    private readonly Storage storage = new();
    private readonly Localization locale = new();
    private readonly SessionStore sessions;
    private readonly ApiClient api;
    private readonly InstallationService installs;
    private readonly CloudSaveService saves;
    private readonly AchievementService achievements;
    private readonly GameService games;
    private readonly DownloadService downloads;
    private readonly LiveLibrary live;
    private readonly LauncherReleaseService releases = new();
    private readonly ConcurrentQueue<object> achievementToasts = new();
    private readonly ConcurrentQueue<JsonNode> liveNotifications = new();
    private readonly ConcurrentQueue<string> runtimeAlerts = new();
    private readonly HashSet<string> legacyFreeInstallsDetected = new(StringComparer.OrdinalIgnoreCase);
    private Game[] catalog = [];
    private JsonNode? user;
    private string? pendingState;
    private string? pendingVerifier;
    private Dictionary<string, object?> preferences;

    public LauncherHost()
    {
        locale.Language = storage.Read("winui-language.json", "pt-BR");
        if (locale.Language is not ("pt-BR" or "en" or "es")) locale.Language = "pt-BR";
        sessions = new SessionStore(storage);
        api = new ApiClient(locale, sessions.Load(), sessions.Save);
        installs = new InstallationService(storage);
        saves = new CloudSaveService(api, storage);
        achievements = new AchievementService(api, storage);
        games = new GameService(api, installs, saves, achievements);
        downloads = new DownloadService(api, installs, games.Busy);
        games.DownloadBusy = downloads.Busy;
        live = new LiveLibrary(api);
        preferences = ReadPreferences();

        achievements.Unlocked += (gameId, item) =>
            achievementToasts.Enqueue(new { gameId, achievement = item.DeepClone() });
        live.EventReceived += item => liveNotifications.Enqueue(item.DeepClone());
        downloads.Installed += (install, game) =>
        {
            try { DesktopIntegration.Shortcut(install, game); }
            catch { storage.Log("GAME_SHORTCUT_CREATE_FAILED"); }
        };
        api.Invalidated += () =>
        {
            user = null;
            achievements.Stop();
            live.Stop();
        };
        games.Failed += ex => storage.Log(ex is LauncherException le ? le.Code : "GAME_OPERATION_FAILED");
        saves.Conflict += _ =>
        {
            storage.Log("SAVE_CONFLICT");
            runtimeAlerts.Enqueue(locale.Error("SAVE_CONFLICT"));
        };
        LauncherLog.Info("Worker", "Tauri bridge worker initialized");
    }

    public async Task<object?> Execute(string command, JsonObject payload)
    {
        if (payload["language"]?.GetValue<string>() is { } language &&
            language is "pt-BR" or "en" or "es")
            locale.Language = language;

        return command switch
        {
            "get_public_state" => await PublicState(),
            "get_runtime_state" => RuntimeState(drainEvents: true),
            "get_game_details" => await GameDetails(payload),
            "get_news_item" => await NewsItem(payload),
            "get_achievements" => await GetAchievements(payload),
            "check_game_update" => await CheckGameUpdate(payload),
            "verify_purchase" => await VerifyPurchase(payload),
            "get_library" => await Library(),
            "get_wishlist" => await Wishlist(),
            "toggle_wishlist" => await ToggleWishlist(payload),
            "start_sign_in" => StartSignIn(),
            "complete_browser_sign_in" => await CompleteSignIn(payload),
            "logout" => await Logout(),
            "get_account" => await api.Get("/account"),
            "update_account" => await api.Patch("/account", payload),
            "get_privacy" => await api.Get("/account/privacy"),
            "update_privacy" => await api.Put("/account/privacy", payload),
            "get_account_sessions" => await api.Get("/account/sessions"),
            "revoke_session" => await RevokeSession(payload),
            "get_totp_status" => await api.Get("/account/totp/status"),
            "check_update" => await releases.GetUpdateAsync("1.0.5"),
            "sync_library" => await SyncLibrary(),
            "get_preorder_status" => await PreorderStatus(payload),
            "setup_totp" => await api.Post("/account/totp/setup", new { }),
            "enable_totp" => await api.Post("/account/totp/enable", new { token = Text(payload, "token") }),
            "disable_totp" => await api.Request(HttpMethod.Delete, "/account/totp/disable", new { token = Text(payload, "token") }, CancellationToken.None),
            "request_email_change" => await api.Post("/account/email/change",
                new { email = Text(payload, "email"), password = Text(payload, "password") }),
            "get_itch" => await api.Get("/integrations/itch"),
            "disconnect_itch" => await api.Delete("/integrations/itch"),
            "register_preorder" => await RegisterPreorder(payload),
            "cancel_preorder" => await CancelPreorder(payload),
            "enqueue_download" => EnqueueDownload(payload),
            "pause_download" => PauseDownload(payload),
            "resume_download" => ResumeDownload(payload),
            "cancel_download" => CancelDownload(payload),
            "launch_game" => await LaunchGame(payload),
            "stop_game" => StopGame(payload),
            "uninstall_game" => await UninstallGame(payload),
            "get_settings" => preferences,
            "save_settings" => SaveSettings(payload),
            "refresh" => await PublicState(),
            _ => throw new LauncherException("BLOCKED_REQUEST")
        };
    }

    private async Task<object> PublicState()
    {
        try { user = await api.Get("/auth/me"); }
        catch (LauncherException ex) when (ex.Status == 401)
        {
            user = null;
            api.ClearSession();
        }

        catalog = await PublicCatalog.Load(api, user is not null);
        await installs.Refresh(catalog, games.Busy);
        if (user is not null) await DetectLegacyFreeInstallations();
        var news = await api.Get("/newswire?limit=24&offset=0");
        live.Start(user is not null);
        if (user is not null) achievements.Start(user.S("id"));
        else achievements.Stop();

        return new
        {
            games = catalog.Select(EnrichGame).ToArray(),
            news = news?.DeepClone(),
            user = user?.DeepClone(),
            installed = installs.Installed.Values.ToArray(),
            downloads = DownloadSnapshots(),
            playtime = storage.Read("playtime.json", new Dictionary<string, double>()),
            preferences
        };
    }

    private async Task DetectLegacyFreeInstallations()
    {
        foreach (var game in catalog)
        {
            if (!game.IsReleased ||
                !game.Data.S("accessType").Equals("free", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(game.Slug) ||
                !Guid.TryParse(game.Id, out _))
                continue;

            var id = Urls.Id(game.Id);
            if (legacyFreeInstallsDetected.Contains(id) || game.InLibrary)
                continue;

            try
            {
                var legacyFolder = Path.Combine(installs.Storage.Games, Urls.Slug(game.Slug));
                PathGuard.RequireInside(installs.Storage.Games, legacyFolder);
                if (!Directory.Exists(legacyFolder) || InstallationService.FindExe(legacyFolder) is null)
                    continue;

                await api.Post("/library/" + id, new { });
                if (game.Data is JsonObject data)
                {
                    data["owned"] = true;
                    data["inLibrary"] = true;
                }
                legacyFreeInstallsDetected.Add(id);
                runtimeAlerts.Enqueue(
                    locale.T("Free game installation detected") + " · " +
                    game.Title + " · " + locale.T("Added to library."));
            }
            catch (Exception ex)
            {
                storage.Log(ex is LauncherException failure
                    ? failure.Code
                    : "EXTERNAL_FREE_GAME_DETECTION_FAILED");
            }
        }
    }

    private static JsonNode EnrichGame(Game game)
    {
        var data = (JsonObject)game.Data.DeepClone();
        data["posterImage"] = game.Poster;
        data["productIcon"] = game.ProductIcon;
        data["backgroundVideo"] = game.BackgroundVideo;
        data["releaseAt"] = ReleaseSchedule.GetReleaseInstant(game.Data.S("releaseDate", "release_date"))?.ToString("O");
        data["preorderWindowOpen"] = game.PreorderWindowOpen;
        data["resolvedScreenshots"] = new JsonArray(
            game.Screenshots.Concat(game.HeroImages)
                .Where(image => !string.IsNullOrWhiteSpace(image))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(image => (JsonNode?)JsonValue.Create(image)).ToArray());
        return data;
    }

    private object RuntimeState(bool drainEvents = false)
    {
        var toasts = new List<object>();
        var notifications = new List<JsonNode>();
        var alerts = new List<string>();
        if (drainEvents)
        {
            while (achievementToasts.TryDequeue(out var item)) toasts.Add(item);
            while (liveNotifications.TryDequeue(out var notification)) notifications.Add(notification.DeepClone());
            while (runtimeAlerts.TryDequeue(out var message)) alerts.Add(message);
        }
        return new
        {
            user = user?.DeepClone(),
            installed = installs.Installed.Values.ToArray(),
            downloads = DownloadSnapshots(),
            running = games.Running.Select(item => new
            {
                gameId = item.Game.Id,
                title = item.Game.Title,
                startedAt = item.Started,
                processId = item.Process.Id
            }).ToArray(),
            achievementToasts = toasts,
            notifications,
            alerts
        };
    }

    private object[] DownloadSnapshots() => downloads.Jobs.Select(job => (object)new
    {
        gameId = job.Id,
        title = job.Game.Title,
        status = job.Status,
        received = job.Received,
        total = job.Total,
        percent = job.Percent,
        error = job.Error,
        completedAt = job.CompletedAt,
        busy = downloads.Busy(job.Id)
    }).ToArray();

    private async Task<JsonNode?> GameDetails(JsonObject payload)
    {
        var slug = SafeSlug(Text(payload, "slug"), 120);
        var game = await api.Get("/games/" + slug);
        if (game is null) throw new LauncherException("GAME_METADATA_UNAVAILABLE");
        if (user is not null)
        {
            var library = await api.Get("/library/catalog");
            var owned = library.At("items").Items().FirstOrDefault(item => item.S("id") == game.S("id"));
            if (game is JsonObject target && owned is not null)
            {
                foreach (var key in new[] { "owned", "inLibrary", "accessType", "version", "preorderRegistered", "preorderLocked" })
                    if (owned.At(key) is { } value) target[key] = value.DeepClone();
            }
        }
        return EnrichGame(new Game(game));
    }

    private async Task<JsonNode?> NewsItem(JsonObject payload)
    {
        var slug = SafeSlug(Text(payload, "slug"), 160);
        return await api.Get("/newswire/" + slug);
    }

    private async Task<JsonNode?> Library()
    {
        RequireAccount();
        return (await api.Get("/library/catalog"))?.DeepClone();
    }

    private async Task<JsonNode?> Wishlist()
    {
        RequireAccount();
        return (await api.Get("/wishlist"))?.DeepClone();
    }

    private async Task<object?> ToggleWishlist(JsonObject payload)
    {
        RequireAccount();
        var id = GameId(payload);
        var list = await api.Get("/wishlist");
        var exists = list.Items().Any(item =>
            item.S("gameId", "game_id", "id").Equals(id, StringComparison.OrdinalIgnoreCase));
        if (exists) await api.Delete("/wishlist/" + id);
        else await api.Post("/wishlist", new { gameId = id });
        return await api.Get("/wishlist");
    }

    private object StartSignIn()
    {
        if (user is not null) return new { authenticated = true };
        pendingState = Base64Url(RandomNumberGenerator.GetBytes(32));
        pendingVerifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(pendingVerifier)));
        var url = Urls.Website.TrimEnd('/') + "/login?client=launcher&state=" +
            Uri.EscapeDataString(pendingState) + "&code_challenge=" + Uri.EscapeDataString(challenge);
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            pendingState = null;
            pendingVerifier = null;
            LauncherLog.Error("Auth", "browser sign-in could not be opened", ex);
            throw new LauncherException("AUTH_BROWSER_FAILED");
        }
        return new { authenticated = false, opened = true };
    }

    private async Task<object> CompleteSignIn(JsonObject payload)
    {
        var code = Text(payload, "code");
        var state = Text(payload, "state");
        var valid = System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Za-z0-9_-]{43}$") &&
            System.Text.RegularExpressions.Regex.IsMatch(state, "^[A-Za-z0-9_-]{43}$") &&
            pendingState is not null && pendingVerifier is not null &&
            CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(pendingState), Encoding.UTF8.GetBytes(state));
        var verifier = pendingVerifier;
        pendingState = null;
        pendingVerifier = null;
        if (!valid || verifier is null) throw new LauncherException("AUTH_CALLBACK_INVALID");
        await api.Post("/auth/launcher/exchange", new { code, state, codeVerifier = verifier });
        user = await api.Get("/auth/me");
        if (user is null) throw new LauncherException("UNAUTHENTICATED", 401);
        return await PublicState();
    }

    private async Task<object> Logout()
    {
        try { await api.Post("/auth/logout", new { }); }
        finally
        {
            api.ClearSession();
            user = null;
            live.Stop();
            achievements.Stop();
        }
        return new { authenticated = false };
    }

    private async Task<JsonNode?> RevokeSession(JsonObject payload)
    {
        RequireAccount();
        var id = Text(payload, "sessionId");
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_.%\\-]{1,384}$"))
            throw new LauncherException("INVALID_RESPONSE");
        return await api.Delete("/account/sessions/" + Uri.EscapeDataString(id));
    }

    private async Task<JsonNode?> GetAchievements(JsonObject payload)
    {
        RequireAccount();
        var id = GameId(payload);
        return await api.Get("/platform/achievements/" + id);
    }

    private async Task<object> CheckGameUpdate(JsonObject payload)
    {
        RequireAccount();
        var id = GameId(payload);
        if (!installs.Installed.TryGetValue(id, out var installed))
            throw new LauncherException("GAME_NOT_INSTALLED");
        if (games.Busy(id) || downloads.Busy(id))
            throw new LauncherException("GAME_BUSY");
        var metadata = await api.Metadata(id);
        if (Versions.Compare(metadata.Version, installed.Version) <= 0)
            return new { available = false, state = RuntimeState() };
        var game = FindGame(payload);
        downloads.Enqueue(game);
        return new { available = true, state = RuntimeState() };
    }

    private async Task<object> VerifyPurchase(JsonObject payload)
    {
        RequireAccount();
        var id = GameId(payload);
        await api.Post("/library/" + id, null);
        return await PublicState();
    }

    private async Task<object?> SyncLibrary()
    {
        RequireAccount();
        await api.Post("/library/sync", new { });
        return await PublicState();
    }

    private async Task<JsonNode?> PreorderStatus(JsonObject payload)
    {
        RequireAccount();
        var slug = SafeSlug(Text(payload, "slug"), 120);
        return await api.Get("/preorders/" + slug + "/status");
    }

    private async Task<object?> RegisterPreorder(JsonObject payload)
    {
        RequireAccount();
        var slug = SafeSlug(Text(payload, "slug"), 120);
        var firstName = Text(payload, "firstName").Trim();
        var lastName = Text(payload, "lastName").Trim();
        var age = payload["age"]?.GetValue<int>() ?? 0;
        if (firstName.Length is < 1 or > 100 || lastName.Length is < 1 or > 100 || age is < 1 or > 120)
            throw new LauncherException("INVALID_RESPONSE");
        return await api.Post("/preorders/" + slug, new
        {
            firstName, lastName, age,
            email = user?.S("email").Trim() ?? "",
            locale = locale.Language
        });
    }

    private async Task<object?> CancelPreorder(JsonObject payload)
    {
        RequireAccount();
        var slug = SafeSlug(Text(payload, "slug"), 120);
        return await api.Delete("/preorders/" + slug);
    }

    private async Task<object> EnqueueDownload(JsonObject payload)
    {
        RequireAccount();
        var game = FindGame(payload);
        if (!game.IsReleased) throw new LauncherException("GAME_NOT_RELEASED");
        if (!game.DownloadAvailable) throw new LauncherException("GAME_RELEASE_NOT_CONFIGURED");

        if (game.Data.S("accessType").Equals("free", StringComparison.OrdinalIgnoreCase) && !game.InLibrary)
        {
            await api.Post("/library/" + Urls.Id(game.Id), new { });
            if (game.Data is JsonObject data)
            {
                data["owned"] = true;
                data["inLibrary"] = true;
            }
        }
        else if (game.Data.S("accessType").Equals("paid", StringComparison.OrdinalIgnoreCase) &&
                 !game.Data.B("owned"))
        {
            throw new LauncherException("GAME_ACCESS_UNAVAILABLE");
        }

        downloads.Enqueue(game);
        return RuntimeState();
    }

    private object PauseDownload(JsonObject payload)
    {
        downloads.Pause(GameId(payload));
        return RuntimeState();
    }

    private object ResumeDownload(JsonObject payload)
    {
        downloads.Resume(GameId(payload));
        return RuntimeState();
    }

    private object CancelDownload(JsonObject payload)
    {
        downloads.Cancel(GameId(payload));
        return RuntimeState();
    }

    private async Task<object> LaunchGame(JsonObject payload)
    {
        RequireAccount();
        await games.Launch(FindGame(payload));
        return RuntimeState();
    }

    private object StopGame(JsonObject payload)
    {
        var id = GameId(payload);
        return new { stopped = games.Stop(id), state = RuntimeState() };
    }

    private async Task<object> UninstallGame(JsonObject payload)
    {
        var id = GameId(payload);
        await installs.Uninstall(id, games.Busy);
        DesktopIntegration.RemoveShortcuts(id);
        return RuntimeState();
    }

    private object SaveSettings(JsonObject payload)
    {
        if (payload["language"]?.GetValue<string>() is { } language &&
            language is "pt-BR" or "en" or "es")
        {
            locale.Language = language;
            storage.Write("winui-language.json", language);
        }
        var theme = Text(payload, "theme", "dark");
        if (theme is not ("dark" or "light" or "system")) theme = "dark";
        var navigation = Text(payload, "navigation", "expanded");
        if (navigation is not ("compact" or "expanded")) navigation = "expanded";
        preferences = new Dictionary<string, object?>
        {
            ["theme"] = theme,
            ["navigation"] = navigation,
            ["animations"] = Bool(payload, "animations", true),
            ["rotateBanners"] = Bool(payload, "rotateBanners", true),
            ["achievementToasts"] = Bool(payload, "achievementToasts", true),
            ["windowsMaterials"] = Bool(payload, "windowsMaterials", true),
            ["notifications"] = Bool(payload, "notifications", true),
            ["videoBackgrounds"] = Bool(payload, "videoBackgrounds", true),
            ["showNewswireOnHome"] = Bool(payload, "showNewswireOnHome", true),
            ["language"] = locale.Language
        };
        storage.Write("tauri-preferences.json", preferences);
        return preferences;
    }

    private Dictionary<string, object?> ReadPreferences()
    {
        var current = storage.Read("tauri-preferences.json", new Dictionary<string, object?>());
        if (current.Count > 0) return current;
        var old = storage.Read("winui-appearance.json", new UiPreferenceFallback());
        return new Dictionary<string, object?>
        {
            ["theme"] = old.Theme,
            ["navigation"] = old.Navigation,
            ["animations"] = old.Animations,
            ["rotateBanners"] = old.RotateBanners,
            ["achievementToasts"] = old.AchievementToasts,
            ["windowsMaterials"] = old.WindowsMaterials,
            ["notifications"] = old.Notifications,
            ["videoBackgrounds"] = old.VideoBackgrounds,
            ["showNewswireOnHome"] = old.ShowNewswireOnHome,
            ["language"] = locale.Language
        };
    }

    private Game FindGame(JsonObject payload)
    {
        var id = GameId(payload);
        return catalog.FirstOrDefault(item => Urls.Id(item.Id) == id)
            ?? throw new LauncherException("GAME_METADATA_UNAVAILABLE");
    }

    private void RequireAccount()
    {
        if (user is null) throw new LauncherException("UNAUTHENTICATED", 401);
    }

    private static string GameId(JsonObject payload)
    {
        var id = Text(payload, "gameId");
        if (!Guid.TryParse(id, out _)) throw new LauncherException("INVALID_RESPONSE");
        return Urls.Id(id);
    }

    private static string Text(JsonObject payload, string key, string fallback = "") =>
        payload[key]?.GetValue<string>() ?? fallback;

    private static bool Bool(JsonObject payload, string key, bool fallback) =>
        payload[key]?.GetValue<bool>() ?? fallback;

    private static string SafeSlug(string value, int max)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, "^[a-z0-9-]{1," + max + "}$"))
            throw new LauncherException("INVALID_RESPONSE");
        return value;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose()
    {
        live.Dispose();
        downloads.Dispose();
        api.Dispose();
        releases.Dispose();
    }

    private sealed record UiPreferenceFallback
    {
        public string Theme { get; init; } = "dark";
        public string Navigation { get; init; } = "expanded";
        public bool Animations { get; init; } = true;
        public bool RotateBanners { get; init; } = true;
        public bool AchievementToasts { get; init; } = true;
        public bool WindowsMaterials { get; init; } = true;
        public bool Notifications { get; init; } = true;
        public bool VideoBackgrounds { get; init; } = true;
        public bool ShowNewswireOnHome { get; init; } = true;
    }
}