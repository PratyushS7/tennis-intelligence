using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;

namespace TennisIntelligence.Services;

/// <summary>Builds phone-friendly activity context from imported daily step totals.</summary>
public sealed class ActivityGuidanceService
{
    private const int RecentWindowDays = 7;
    private const int BaselineWindowDays = 28;
    private const int MinimumRecentDays = 4;
    private const int MinimumBaselineDays = 14;
    private const double MeaningfulChange = 0.15;

    private readonly TennisDbContext _db;

    /// <summary>Creates the service over imported wearable data.</summary>
    public ActivityGuidanceService(TennisDbContext db)
    {
        _db = db;
    }

    /// <summary>Loads enough history to compare recent movement with the preceding baseline.</summary>
    public async Task<ActivityGuidance> GetAsync(CancellationToken cancellationToken)
    {
        var latestDate = await _db.ExternalDailySummaries
            .AsNoTracking()
            .Where(summary => summary.Steps > 0)
            .MaxAsync(summary => (DateOnly?)summary.SummaryDate, cancellationToken);

        if (latestDate is null)
        {
            return ActivityGuidance.Empty;
        }

        var firstDate = latestDate.Value.AddDays(-(RecentWindowDays + BaselineWindowDays));
        var rows = await _db.ExternalDailySummaries
            .AsNoTracking()
            .Where(summary =>
                summary.SummaryDate >= firstDate
                && summary.SummaryDate <= latestDate
                && summary.Steps > 0)
            .Select(summary => new DailyStepCount(
                summary.SummaryDate,
                summary.Steps!.Value))
            .ToListAsync(cancellationToken);

        return Build(rows);
    }

    /// <summary>Produces display text without treating steps as a medical recovery score.</summary>
    internal static ActivityGuidance Build(IEnumerable<DailyStepCount> rows)
    {
        var days = rows
            .Where(row => row.Steps > 0)
            .GroupBy(row => row.Date)
            .Select(group => new DailyStepCount(group.Key, group.Max(row => row.Steps)))
            .OrderBy(row => row.Date)
            .ToList();

        if (days.Count == 0)
        {
            return ActivityGuidance.Empty;
        }

        var latest = days[^1];
        var recentStart = latest.Date.AddDays(-RecentWindowDays);
        var baselineStart = recentStart.AddDays(-BaselineWindowDays);
        var recent = days
            .Where(day => day.Date >= recentStart && day.Date < latest.Date)
            .ToList();
        var baseline = days
            .Where(day => day.Date >= baselineStart && day.Date < recentStart)
            .ToList();

        var lines = new List<string>
        {
            $"Latest day, {latest.Date.ToString("MMM d", CultureInfo.InvariantCulture)}: " +
            $"{FormatSteps(latest.Steps)} steps."
        };

        if (recent.Count == 0)
        {
            lines.Add("Keep syncing to build a recent activity trend.");
            return new ActivityGuidance("Building your activity baseline", lines);
        }

        var recentAverage = AverageSteps(recent);
        lines.Add(
            $"Prior seven full days: {FormatSteps(recentAverage)} steps/day across " +
            $"{recent.Count} tracked {PluralizeDay(recent.Count)}.");

        if (recent.Count < MinimumRecentDays || baseline.Count < MinimumBaselineDays)
        {
            lines.Add("More complete days are needed before recent movement can be compared reliably.");
            return new ActivityGuidance("Building your activity baseline", lines);
        }

        var baselineAverage = AverageSteps(baseline);
        var change = (recentAverage - baselineAverage) / (double)baselineAverage;
        var percentage = (int)Math.Round(
            Math.Abs(change) * 100,
            MidpointRounding.AwayFromZero);

        if (percentage == 0)
        {
            lines.Add(
                $"That matches the earlier baseline of {FormatSteps(baselineAverage)}/day.");
        }
        else
        {
            var direction = change > 0 ? "above" : "below";
            lines.Add(
                $"That is {percentage}% {direction} the earlier baseline of " +
                $"{FormatSteps(baselineAverage)}/day.");
        }

        if (change >= MeaningfulChange)
        {
            lines.Add(
                "That extra movement adds leg load. Keep the next tennis session easy if your legs feel heavy.");
            return new ActivityGuidance("Activity is above your normal range", lines);
        }

        if (change <= -MeaningfulChange)
        {
            lines.Add(
                "Movement has dipped. An easy walk can rebuild consistency without turning recovery into hard work.");
            return new ActivityGuidance("Activity is below your normal range", lines);
        }

        lines.Add(
            "Movement is close to normal. Use energy and soreness, not steps alone, to choose the next session's intensity.");
        return new ActivityGuidance("Activity is near your normal range", lines);
    }

    private static long AverageSteps(IReadOnlyCollection<DailyStepCount> days) =>
        (long)Math.Round(days.Average(day => day.Steps), MidpointRounding.AwayFromZero);

    private static string FormatSteps(long steps) =>
        steps.ToString("N0", CultureInfo.InvariantCulture);

    private static string PluralizeDay(int count) => count == 1 ? "day" : "days";
}

/// <summary>One calendar day's usable step total.</summary>
internal sealed record DailyStepCount(DateOnly Date, long Steps);

/// <summary>Ready-to-display activity context for the connector.</summary>
public sealed record ActivityGuidance(string Headline, IReadOnlyList<string> Lines)
{
    public static ActivityGuidance Empty { get; } = new(string.Empty, []);

    public bool HasData => Lines.Count > 0;
}
