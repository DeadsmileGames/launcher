using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Deadsmile.Core;

public sealed record LauncherAuthRequest(
    string State,
    string CodeVerifier,
    string CodeChallenge,
    DateTimeOffset CreatedAt);

public static class LauncherAuthFlow
{
    private static readonly Regex StatePattern = new("^[A-Za-z0-9_-]{43}$", RegexOptions.Compiled);
    private static readonly Regex VerifierPattern = new("^[A-Za-z0-9._~-]{43,128}$", RegexOptions.Compiled);
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(10);

    public static LauncherAuthRequest Create(DateTimeOffset? now = null)
    {
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return new LauncherAuthRequest(state, verifier, challenge, now ?? DateTimeOffset.UtcNow);
    }

    public static bool IsValidPending(LauncherAuthRequest? request, DateTimeOffset? now = null)
    {
        if (request is null || !StatePattern.IsMatch(request.State) ||
            !VerifierPattern.IsMatch(request.CodeVerifier) || !StatePattern.IsMatch(request.CodeChallenge))
            return false;

        var current = now ?? DateTimeOffset.UtcNow;
        var age = current - request.CreatedAt;
        if (age < TimeSpan.FromMinutes(-1) || age > RequestLifetime) return false;

        var expected = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(request.CodeVerifier)));
        return FixedEquals(expected, request.CodeChallenge);
    }

    public static bool TryParseCallback(Uri? uri, out string code, out string state)
    {
        code = "";
        state = "";
        if (uri is null || !uri.IsAbsoluteUri ||
            !uri.Scheme.Equals("deadsmile", StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("auth", StringComparison.OrdinalIgnoreCase) ||
            !uri.Authority.Equals("auth", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath != "/callback" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            return false;

        var values = uri.Query.TrimStart('?').Split('&', StringSplitOptions.None);
        if (values.Length != 2) return false;

        string? parsedCode = null;
        string? parsedState = null;
        foreach (var pair in values)
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0 || separator == pair.Length - 1) return false;
            var key = pair[..separator];
            var value = pair[(separator + 1)..];
            if (key == "code" && parsedCode is null && StatePattern.IsMatch(value))
                parsedCode = value;
            else if (key == "state" && parsedState is null && StatePattern.IsMatch(value))
                parsedState = value;
            else
                return false;
        }

        if (parsedCode is null || parsedState is null) return false;
        code = parsedCode;
        state = parsedState;
        return true;
    }

    public static bool MatchesState(LauncherAuthRequest? request, string state, DateTimeOffset? now = null) =>
        IsValidPending(request, now) && StatePattern.IsMatch(state) && FixedEquals(request!.State, state);

    private static bool FixedEquals(string left, string right)
    {
        var a = Encoding.ASCII.GetBytes(left);
        var b = Encoding.ASCII.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
