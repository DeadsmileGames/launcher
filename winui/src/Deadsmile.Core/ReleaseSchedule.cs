using System.Globalization;

namespace Deadsmile.Core;

public static class ReleaseSchedule
{
    public static DateTimeOffset? GetReleaseInstant(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var input = value.Trim();
        if (input.Length >= 10 && DateOnly.TryParseExact(input[..10], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            var localMidnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time"); }
            catch (TimeZoneNotFoundException)
            {
                try { zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"); }
                catch (TimeZoneNotFoundException) { zone = TimeZoneInfo.CreateCustomTimeZone("SaoPaulo", TimeSpan.FromHours(-3), "Sao Paulo", "Sao Paulo"); }
            }
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localMidnight, zone), TimeSpan.Zero);
        }
        return DateTimeOffset.TryParse(input, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
            ? instant : null;
    }
}
