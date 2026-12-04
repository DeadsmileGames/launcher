using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Deadsmile.Core;

public sealed record LauncherRelease(string Version, string Name, string Url, string Notes);

public sealed class LauncherReleaseService : IDisposable
{
    private static readonly Uri LatestReleaseUri = new("https://api.github.com/repos/DeadsmileGames/launcher/releases/latest");
    private readonly HttpClient http;
    private readonly bool ownsHttp;

    public LauncherReleaseService(HttpClient? client = null)
    {
        ownsHttp = client is null;
        http = client ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (!http.DefaultRequestHeaders.UserAgent.Any())
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Deadsmile-Games-Launcher/" + BuildInfo.Version);
        if (!http.DefaultRequestHeaders.Accept.Any())
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<LauncherRelease?> GetUpdateAsync(string installedVersion, CancellationToken ct = default)
    {
        var latest = await GetLatestAsync(ct);
        return latest is not null && Versions.Compare(latest.Version, installedVersion) > 0 ? latest : null;
    }

    public async Task<LauncherRelease?> GetLatestAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUri);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw new LauncherException("RELEASE_CHECK_FAILED", (int)response.StatusCode);
        if (response.Content.Headers.ContentLength is > 1_000_000) throw new LauncherException("INVALID_RESPONSE");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (memory.Length + read > 1_000_000) throw new LauncherException("INVALID_RESPONSE");
            memory.Write(buffer, 0, read);
        }
        try { return ParseLatest(memory.ToArray()); }
        catch (JsonException) { throw new LauncherException("INVALID_RESPONSE"); }
    }

    public static LauncherRelease ParseLatest(ReadOnlySpan<byte> json)
    {
        using var document = JsonDocument.Parse(json.ToArray());
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) ||
            (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True))
            throw new LauncherException("INVALID_RESPONSE");
        var tag = root.TryGetProperty("tag_name", out var tagValue) ? tagValue.GetString() ?? "" : "";
        var match = Regex.Match(tag, @"(?<!\d)(\d+\.\d+(?:\.\d+){0,2})(?!\d)");
        var url = root.TryGetProperty("html_url", out var urlValue) ? urlValue.GetString() ?? "" : "";
        if (!match.Success || !Uri.TryCreate(url, UriKind.Absolute, out var releaseUri) ||
            releaseUri.Scheme != Uri.UriSchemeHttps ||
            releaseUri.Host != "github.com" ||
            !releaseUri.AbsolutePath.StartsWith("/DeadsmileGames/launcher/releases/tag/", StringComparison.OrdinalIgnoreCase))
            throw new LauncherException("INVALID_RESPONSE");
        var name = root.TryGetProperty("name", out var nameValue) ? nameValue.GetString() ?? tag : tag;
        var notes = root.TryGetProperty("body", out var bodyValue) ? bodyValue.GetString() ?? "" : "";
        if (notes.Length > 8_000) notes = notes[..8_000];
        return new LauncherRelease(match.Groups[1].Value, name, releaseUri.AbsoluteUri, notes);
    }

    public void Dispose()
    {
        if (ownsHttp) http.Dispose();
    }
}
