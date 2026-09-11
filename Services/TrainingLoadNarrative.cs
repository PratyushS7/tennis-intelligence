namespace TennisIntelligence.Services;

/// <summary>
/// Turns a <see cref="TrainingLoadReport"/> into plain sentences. Kept in one place so the coach
/// and the phone say the same thing, and so the wording can change without shipping a new APK.
/// </summary>
public static class TrainingLoadNarrative
{
    /// <summary>Lower bound for describing estimated high-zone exposure.</summary>
    private const double EasyThresholdPct = 15;

    /// <summary>Upper bound for describing estimated high-zone exposure.</summary>
    private const double HardThresholdPct = 50;

    /// <summary>Display threshold for a change in the recorded recovery value.</summary>
    private const int MeaningfulBpmChange = 3;

    /// <summary>The load picture as display lines, most important first.</summary>
    public static List<string> Describe(TrainingLoadReport report)
    {
        var lines = new List<string>();
        if (!report.HasData) return lines;

        var tennis = report.TennisWorkouts;
        if (tennis.Count > 0)
        {
            lines.Add($"{tennis.Count} analysed tennis session(s), zones anchored to your observed max of {report.ObservedMaxHeartRate} bpm.");
            lines.Add($"Intensity mix: {report.TennisHardSessions} hard, {report.TennisModerateSessions} moderate, {report.TennisLightSessions} light.");
            lines.Add($"Time in estimated high heart-rate zones: {report.TennisZones.HardPct:F0}% of recorded tennis time.");

            if (report.TennisZones.HardPct < EasyThresholdPct)
                lines.Add("Most recorded tennis time was below these zones. Heart rate alone does not establish the type of play or its training benefit.");
            else if (report.TennisZones.HardPct > HardThresholdPct)
                lines.Add("More than half of recorded tennis time was in these zones. Check how you feel before choosing the next session's intensity; this is not a recovery assessment.");
        }

        AppendRecovery(lines, report);
        AppendDrift(lines, report);
        AppendRhythm(lines, report);
        return lines;
    }

    /// <summary>
    /// Describes how continuously a session was played. Heart rate lags effort by several seconds
    /// and smooths short bursts together, so this is the rhythm of passages of play, never a count
    /// of points, and the wording must not imply otherwise.
    /// </summary>
    private static void AppendRhythm(List<string> lines, TrainingLoadReport report)
    {
        var rhythms = report.TennisWorkouts
            .Select(w => w.Analysis.Rhythm)
            .Where(r => r is not null && r.WorkToRestRatio.HasValue)
            .Select(r => r!)
            .ToList();

        if (rhythms.Count < 3) return;

        var ratios = rhythms.Select(r => r.WorkToRestRatio!.Value).OrderBy(v => v).ToList();
        var median = ratios[ratios.Count / 2];

        lines.Add($"Session rhythm: about {rhythms.Average(r => r.BoutsPerHour):F0} pushes an hour, " +
                  $"typically {median:F1}s of climbing heart rate per second of recovery.");

        if (median >= 1.4)
            lines.Add("The heart-rate trace has relatively more rising than recovering time; it cannot show actual rally duration or conditioning.");
        else if (median <= 0.8)
            lines.Add("The heart-rate trace has relatively more recovering than rising time; it cannot distinguish drills from match play.");

        if (ratios[^1] - ratios[0] >= 0.8)
            lines.Add($"Your sessions vary a lot in how continuous they are, from {ratios[0]:F1} to {ratios[^1]:F1}. Two sessions of equal intensity can still be very different workouts.");
    }

    private static void AppendRecovery(List<string> lines, TrainingLoadReport report)
    {
        var trend = report.RecoveryTrend;
        if (trend.Count < 2) return;

        var first = trend[0].Analysis.HeartRateRecovery60;
        var latest = trend[^1].Analysis.HeartRateRecovery60;
        if (first is not int firstValue || latest is not int latestValue) return;

        var delta = latestValue - firstValue;
        var direction = delta >= MeaningfulBpmChange ? "higher"
            : delta <= -MeaningfulBpmChange ? "lower"
            : "similar";

        lines.Add($"One-minute heart-rate recovery: {latestValue} bpm latest vs {firstValue} bpm earliest — {direction} across {trend.Count} recorded sessions.");
        lines.Add("Recovery readings depend on effort, breaks and recording conditions; they do not establish a fitness change or the cause of fatigue.");
    }

    private static void AppendDrift(List<string> lines, TrainingLoadReport report)
    {
        var drift = MedianDrift(report);
        if (drift is not int value) return;

        lines.Add($"Late-session drift: {value:+#;-#;0} bpm, median change from the middle to final third. Pace and conditions may differ; this does not identify an endurance or technique limitation.");
    }

    /// <summary>Typical bpm rise from the middle to the final third of a tennis session.</summary>
    public static int? MedianDrift(TrainingLoadReport report)
    {
        var drifts = report.TennisWorkouts
            .Where(w => w.Analysis.DriftBpm.HasValue)
            .Select(w => w.Analysis.DriftBpm!.Value)
            .OrderBy(d => d)
            .ToList();

        return drifts.Count > 0 ? drifts[drifts.Count / 2] : null;
    }
}
