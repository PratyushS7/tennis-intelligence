namespace TennisIntelligence.Services;

public sealed class UserTimeZone(TimeProvider timeProvider)
{
    public const string CookieName = "TennisTimeZone";

    public DateTime Today(HttpRequest request) => LocalDate(request, timeProvider.GetUtcNow());

    /// <summary>Resolves the player's calendar date at the time a session was saved.</summary>
    internal static DateTime LocalDate(HttpRequest request, DateTimeOffset utcNow) =>
        TimeZoneInfo.ConvertTime(utcNow, Resolve(request)).Date;

    /// <summary>Uses the browser's time zone for both today and recorded workout timestamps.</summary>
    internal static TimeZoneInfo Resolve(HttpRequest request)
    {
        if (!request.Cookies.TryGetValue(CookieName, out var encodedTimeZoneId)
            || string.IsNullOrWhiteSpace(encodedTimeZoneId)
            || encodedTimeZoneId.Length > 100)
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            var timeZoneId = Uri.UnescapeDataString(encodedTimeZoneId);
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (UriFormatException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}
