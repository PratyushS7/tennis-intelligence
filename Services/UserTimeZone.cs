namespace TennisIntelligence.Services;

public sealed class UserTimeZone(TimeProvider timeProvider)
{
    public const string CookieName = "TennisTimeZone";

    public DateTime Today(HttpRequest request)
    {
        var utcNow = timeProvider.GetUtcNow();
        if (!request.Cookies.TryGetValue(CookieName, out var encodedTimeZoneId)
            || string.IsNullOrWhiteSpace(encodedTimeZoneId)
            || encodedTimeZoneId.Length > 100)
        {
            return utcNow.UtcDateTime.Date;
        }

        try
        {
            var timeZoneId = Uri.UnescapeDataString(encodedTimeZoneId);
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return TimeZoneInfo.ConvertTime(utcNow, timeZone).Date;
        }
        catch (TimeZoneNotFoundException)
        {
            return utcNow.UtcDateTime.Date;
        }
        catch (InvalidTimeZoneException)
        {
            return utcNow.UtcDateTime.Date;
        }
        catch (UriFormatException)
        {
            return utcNow.UtcDateTime.Date;
        }
    }
}
