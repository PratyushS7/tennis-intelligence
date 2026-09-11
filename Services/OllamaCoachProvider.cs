using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using TennisIntelligence.Models;

namespace TennisIntelligence.Services;

public sealed class OllamaCoachProvider : ICoachProvider
{
    private static readonly TimeSpan AvailabilityTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private const string AvailabilityCacheKey = "ollama:availability";

    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly string _model;
    private readonly string _baseUrl;

    public string ProviderName => $"Ollama ({_model})";

    public bool IsAvailable
    {
        get
        {
            // Cache availability for 60 seconds
            if (_cache.TryGetValue(AvailabilityCacheKey, out bool available))
                return available;

            if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out var uri))
            {
                MarkUnavailable();
                return false;
            }

            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                using var timeout = new CancellationTokenSource(AvailabilityTimeout);
                tcp.ConnectAsync(uri.Host, uri.Port, timeout.Token)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                SetAvailability(tcp.Connected);
            }
            catch (System.Net.Sockets.SocketException)
            {
                MarkUnavailable();
            }
            catch (OperationCanceledException)
            {
                MarkUnavailable();
            }

            return _cache.TryGetValue(AvailabilityCacheKey, out available) && available;
        }
    }

    public OllamaCoachProvider(
        HttpClient http,
        IConfiguration config,
        IMemoryCache cache)
    {
        _http = http;
        _cache = cache;
        _baseUrl = config["Coach:Ollama:BaseUrl"] ?? "http://localhost:11434";
        _model = config["Coach:Ollama:Model"] ?? "llama3.2";
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public async Task<string> GetCoachingAsync(string userMessage, SessionContext context, CancellationToken ct = default)
        => await GetCoachingAsync(userMessage, context, [], ct);

    public async Task<string> GetCoachingAsync(string userMessage, SessionContext context, List<ChatMessage> conversationHistory, CancellationToken ct = default)
    {
        var systemPrompt = BuildSystemPrompt(context);

        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt }
        };

        // Add conversation history for multi-turn context
        foreach (var msg in conversationHistory)
            messages.Add(new { role = msg.Role, content = msg.Content });

        // Add the current user message
        messages.Add(new { role = "user", content = userMessage });

        var request = new
        {
            model = _model,
            messages,
            stream = false,
            options = new { temperature = 0.7, num_predict = 512 }
        };

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);

            var json = JsonSerializer.Serialize(request);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(
                $"{_baseUrl}/api/chat",
                content,
                timeout.Token);
            response.EnsureSuccessStatusCode();

            var responseBody = await response.Content.ReadAsStringAsync(timeout.Token);
            using var doc = JsonDocument.Parse(responseBody);
            return doc.RootElement
                .GetProperty("message")
                .GetProperty("content")
                .GetString()
                ?? "No response from AI.";
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            MarkUnavailable();
            throw new CoachProviderException("Ollama did not respond within 30 seconds.", ex);
        }
        catch (HttpRequestException ex)
        {
            MarkUnavailable();
            throw new CoachProviderException("Ollama could not complete the request.", ex);
        }
        catch (JsonException ex)
        {
            MarkUnavailable();
            throw new CoachProviderException("Ollama returned an invalid response.", ex);
        }
        catch (KeyNotFoundException ex)
        {
            MarkUnavailable();
            throw new CoachProviderException("Ollama returned an incomplete response.", ex);
        }
        catch (InvalidOperationException ex)
        {
            MarkUnavailable();
            throw new CoachProviderException("Ollama returned an unexpected response shape.", ex);
        }
    }

    private void MarkUnavailable()
    {
        SetAvailability(false);
    }

    private void SetAvailability(bool available)
    {
        _cache.Set(
            AvailabilityCacheKey,
            available,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1),
                Size = 1
            });
    }

    private static readonly string[] RatingEmojis = ["", "😫", "😕", "😐", "🙂", "🔥"];

    private static string BuildSystemPrompt(SessionContext ctx)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are an experienced tennis coach analyzing a casual player's training data.");
        sb.AppendLine("You are building a long-term understanding of this player's game style, tactical tendencies, and mental patterns.");
        sb.AppendLine("Use their match context data to provide increasingly personalized advice.");
        sb.AppendLine("Your job is to provide personalized, actionable advice based on their session history.");
        sb.AppendLine("Be encouraging but honest. Keep responses concise and practical.");
        sb.AppendLine("Use bullet points and structure your advice clearly.");
        sb.AppendLine("If suggesting drills, explain them briefly so a casual player can follow along.");
        sb.AppendLine("Unreported fields are unknown, not zero or normal. Never infer energy or session type from a workout.");
        sb.AppendLine("Earlier assistant replies are not evidence. Use only the current reported context for energy and session type.");
        sb.AppendLine("Heart-rate zones, drift and recovery are descriptive estimates, not proof of fitness, technique, pain causes or readiness.");
        sb.AppendLine("Heart-rate drift does not establish unchanged play or an endurance limitation. Do not prescribe harder or longer work from heart rate alone.");
        sb.AppendLine("State what is known and what is missing. Offer optional practical checks, not diagnoses; never advise pushing through pain or fatigue.");
        sb.AppendLine();
        sb.AppendLine("## Player Data Summary");
        sb.AppendLine($"- Total sessions logged: {ctx.TotalSessions}");
        sb.AppendLine(ctx.AvgEnergy is double energy
            ? $"- Average reported energy level: {energy:F1}/10 across {ctx.EnergySampleCount} reported session(s)"
            : ctx.UnverifiedEnergyCount > 0 ? "- Energy level: no verified reports" : "- Energy level: not reported");
        if (ctx.UnverifiedEnergyCount > 0)
            sb.AppendLine($"- {ctx.UnverifiedEnergyCount} unverified historical energy value(s) excluded; do not infer energy from them.");
        if (ctx.UnverifiedSessionTypeCount > 0)
            sb.AppendLine($"- {ctx.UnverifiedSessionTypeCount} unverified historical session type(s) excluded; do not infer practice or match play from them.");
        if (ctx.ElbowPainSampleCount > 0)
            sb.AppendLine($"- Average elbow pain: {ctx.AvgElbowPain:F1}/10 across {ctx.ElbowPainSampleCount} session(s)");
        if (ctx.ShoulderTightnessSampleCount > 0)
            sb.AppendLine($"- Average shoulder tightness: {ctx.AvgShoulderTightness:F1}/10 across {ctx.ShoulderTightnessSampleCount} session(s)");

        if (ctx.FocusTotalCount > 0)
        {
            var pct = (int)(100.0 * ctx.FocusAchievedCount / ctx.FocusTotalCount);
            sb.AppendLine($"- Focus achievement rate: {pct}% ({ctx.FocusAchievedCount}/{ctx.FocusTotalCount})");
        }

        // Game profile section
        if (ctx.PlayStyleCounts.Count > 0 || ctx.MatchesWon + ctx.MatchesLost > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Player Game Profile");

            if (ctx.PlayStyleCounts.Count > 0)
            {
                var topStyle = ctx.PlayStyleCounts.OrderByDescending(x => x.Value).First();
                sb.AppendLine($"- Preferred play style: {topStyle.Key} ({topStyle.Value} sessions)");
                sb.Append("- Play style distribution: ");
                sb.AppendLine(string.Join(", ", ctx.PlayStyleCounts.OrderByDescending(x => x.Value)
                    .Select(x => $"{x.Key}: {x.Value}")));
            }

            if (ctx.MentalStateCounts.Count > 0)
            {
                sb.Append("- Mental state distribution: ");
                sb.AppendLine(string.Join(", ", ctx.MentalStateCounts.OrderByDescending(x => x.Value)
                    .Select(x => $"{x.Key}: {x.Value}")));
            }

            if (ctx.MatchesWon + ctx.MatchesLost > 0)
                sb.AppendLine($"- Match record: {ctx.MatchesWon} wins, {ctx.MatchesLost} losses");

            if (ctx.WinRateByOpponentLevel.Count > 0)
            {
                sb.AppendLine("- Win rate by opponent level:");
                foreach (var level in new[] { "Below me", "Similar", "Above me" })
                {
                    if (ctx.WinRateByOpponentLevel.TryGetValue(level, out var record))
                    {
                        var total = record.Wins + record.Losses;
                        var pct = total > 0 ? (int)(100.0 * record.Wins / total) : 0;
                        sb.AppendLine($"  - {level}: {record.Wins}/{total} ({pct}%)");
                    }
                }
            }
        }

        if (ctx.BreakdownAreaCounts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Most Common Breakdown Areas");
            foreach (var (area, count) in ctx.BreakdownAreaCounts.OrderByDescending(x => x.Value).Take(5))
                sb.AppendLine($"- {area}: {count} time(s)");
        }

        if (ctx.BreakdownReasonCounts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Most Common Breakdown Reasons");
            foreach (var (reason, count) in ctx.BreakdownReasonCounts.OrderByDescending(x => x.Value).Take(5))
                sb.AppendLine($"- {reason}: {count} time(s)");
        }

        if (ctx.RecentSessions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Recent Sessions");
            foreach (var s in ctx.RecentSessions.Take(10))
            {
                var parts = new List<string>
                {
                    $"{s.DurationMinutes}min",
                    s.EnergyLevelSource == SessionValueSource.Unverified ? "Energy unverified (excluded)"
                        : s.EnergyLevel is int reportedEnergy ? $"Energy {reportedEnergy}/10" : "Energy not reported"
                };

                if (s.SessionRating is >= 1 and <= 5)
                    parts.Add($"Rating {RatingEmojis[s.SessionRating.Value]}");
                parts.Add(s.SessionTypeSource == SessionValueSource.Unverified ? "Session type unverified (excluded)"
                    : !string.IsNullOrEmpty(s.SessionType) ? s.SessionType : "Session type not reported");
                if (!string.IsNullOrEmpty(s.OpponentLevel))
                    parts.Add($"vs {s.OpponentLevel} opponent");
                if (!string.IsNullOrEmpty(s.PlayStyle))
                    parts.Add(s.PlayStyle);
                if (!string.IsNullOrEmpty(s.MentalState))
                    parts.Add(s.MentalState);
                if (!string.IsNullOrEmpty(s.MatchResult) && s.MatchResult != "N/A")
                    parts.Add(s.MatchResult);

                sb.AppendLine($"- {s.Date:MMM dd}: {string.Join(", ", parts)}");

                if (!string.IsNullOrEmpty(s.BreakdownAreas))
                    sb.AppendLine($"  Breakdowns: {s.BreakdownAreas}");
                if (!string.IsNullOrEmpty(s.BreakdownReasons))
                    sb.AppendLine($"  Reasons: {s.BreakdownReasons}");
                if (!string.IsNullOrEmpty(s.FocusArea))
                    sb.AppendLine($"  Focus: {s.FocusArea} → {(s.FocusAchieved == true ? "Achieved ✅" : s.FocusAchieved == false ? "Not achieved ❌" : "N/A")}");
                if (!string.IsNullOrEmpty(s.Notes))
                    sb.AppendLine($"  Notes: {s.Notes}");
            }
        }

        // Development goals context (v2)
        if (ctx.ActiveGoals.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Active Development Goals");
            sb.AppendLine("These are the player's current focus areas. Prioritize advice that relates to these goals.");
            foreach (var g in ctx.ActiveGoals)
            {
                sb.Append($"- **{g.Name}** ({g.Category})");
                if (g.TotalCheckIns > 0)
                {
                    sb.Append($" — {g.TotalCheckIns} check-ins (😤{g.StruggledCount} 😐{g.OkayCount} ✅{g.ClickedCount})");
                    if (g.Last5Feelings.Count > 0)
                        sb.Append($" Recent: {string.Join(" ", g.Last5Feelings.Select(GoalFeelings.ToEmoji))}");
                }
                else
                {
                    sb.Append(" — new goal, no check-ins yet");
                }
                sb.AppendLine();
            }
        }

        if (ctx.RecentlyCompleted.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Recently Completed Goals (last 30 days)");
            foreach (var g in ctx.RecentlyCompleted)
                sb.AppendLine($"- **{g.Name}** ({g.Category}) — completed after {g.DaysActive} days, {g.TotalCheckIns} check-ins");
        }

        if (ctx.RecentWearableDays.Count > 0 || ctx.RecentWearableWorkouts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Wearable Recovery and Training Load");
            sb.AppendLine("Use these signals as context, not as medical diagnosis. Look for trends across multiple days.");

            foreach (var day in ctx.RecentWearableDays.Take(7))
            {
                var values = new List<string>();
                if (day.SleepDurationMinutes.HasValue)
                    values.Add($"sleep {day.SleepDurationMinutes.Value / 60}h {day.SleepDurationMinutes.Value % 60}m");
                if (day.DeepSleepMinutes.HasValue)
                    values.Add($"deep {day.DeepSleepMinutes}m");
                if (day.RemSleepMinutes.HasValue)
                    values.Add($"REM {day.RemSleepMinutes}m");
                if (day.RestingHeartRateBpm.HasValue)
                    values.Add($"RHR {day.RestingHeartRateBpm} bpm");
                if (day.HeartRateVariabilityRmssdMs.HasValue)
                    values.Add($"HRV {day.HeartRateVariabilityRmssdMs:F1} ms");
                if (day.OxygenSaturationPercent.HasValue)
                    values.Add($"SpO₂ {day.OxygenSaturationPercent:F1}%");
                if (day.Vo2MaxMlPerKgPerMin.HasValue)
                    values.Add($"VO₂ max {day.Vo2MaxMlPerKgPerMin:F1} ml/kg/min");
                if (day.Steps.HasValue)
                    values.Add($"{day.Steps:N0} steps");

                if (values.Count > 0)
                    sb.AppendLine($"- {day.Date:MMM dd}: {string.Join(", ", values)}");
            }

            foreach (var workout in ctx.RecentWearableWorkouts.Take(5))
            {
                var parts = new List<string>
                {
                    $"{workout.DurationMinutes} min",
                    $"avg HR {workout.AverageHeartRateBpm?.ToString() ?? "n/a"}",
                    $"max HR {workout.MaxHeartRateBpm?.ToString() ?? "n/a"}",
                    $"{workout.CaloriesKcal?.ToString("0") ?? "n/a"} kcal"
                };

                if (workout.Character is string character)
                    parts.Add($"{character.ToLowerInvariant()} session");
                if (workout.HardZonePct is double hardPct)
                    parts.Add($"{hardPct:F0}% at threshold+");
                if (workout.HeartRateRecovery60 is int recovery)
                    parts.Add($"{recovery} bpm 1-min recovery");
                if (workout.DriftBpm is int drift)
                    parts.Add($"{drift:+#;-#;0} bpm late drift");

                var sport = string.IsNullOrWhiteSpace(workout.ActivityType) ? "Session" : workout.ActivityType;
                sb.AppendLine($"- {sport} {workout.StartedAt:MMM dd}: {string.Join(", ", parts)}");
            }

            if (ctx.TrainingLoadLines.Count > 0)
            {
                foreach (var line in ctx.TrainingLoadLines)
                    sb.AppendLine($"- {line}");
            }

            if (ctx.LatestWeightKg.HasValue)
                sb.AppendLine($"- Latest weight: {ctx.LatestWeightKg:F1} kg");
            if (ctx.LatestBodyFatPercent.HasValue)
                sb.AppendLine($"- Latest body fat: {ctx.LatestBodyFatPercent:F1}%");
        }

        // App usage context for feedback loop
        if (ctx.Usage != null)
        {
            sb.AppendLine();
            sb.AppendLine("## App Usage Patterns");
            sb.AppendLine("Use this to give the player contextual nudges about their tracking habits.");

            if (ctx.Usage.DaysSinceLastSessionLog >= 0)
                sb.AppendLine($"- Days since last session logged: {ctx.Usage.DaysSinceLastSessionLog}");
            if (ctx.Usage.SessionLoggingFrequencyDays > 0)
                sb.AppendLine($"- Average days between sessions: {ctx.Usage.SessionLoggingFrequencyDays:F1}");
            if (ctx.Usage.CoachQuestionsAsked > 0)
                sb.AppendLine($"- Coach questions asked (last 30 days): {ctx.Usage.CoachQuestionsAsked}");
            sb.AppendLine($"- Insights page views (last 30 days): {ctx.Usage.InsightsPageViewCount}");
            sb.AppendLine($"- App visits this week: {ctx.Usage.CurrentWeekVisitCount}");

            if (ctx.Usage.FieldCompletionRates.Count > 0)
            {
                sb.AppendLine("- Field completion rates:");
                foreach (var (field, rate) in ctx.Usage.FieldCompletionRates)
                    sb.AppendLine($"  - {field}: {rate}%");
            }
        }

        return sb.ToString();
    }
}
