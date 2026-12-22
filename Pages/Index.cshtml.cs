using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>Shows the next focus and collects a short post-session check-in.</summary>
public sealed class IndexModel : PageModel
{
    private readonly TennisDbContext _db;
    private readonly PracticeService _practice;
    private readonly PlayerAccountService _accounts;
    private readonly TimeProvider _clock;

    /// <summary>Uses the same goals, sessions and clock as the rest of the website.</summary>
    public IndexModel(
        TennisDbContext db,
        PracticeService practice,
        PlayerAccountService accounts,
        TimeProvider clock)
    {
        _db = db;
        _practice = practice;
        _accounts = accounts;
        _clock = clock;
    }

    public bool IsQuickLog { get; private set; }
    public List<DevelopmentGoal> ActiveGoals { get; private set; } = [];
    public DevelopmentGoal? Focus => ActiveGoals.FirstOrDefault();
    internal PracticeReminder? Reminder { get; private set; }
    internal IReadOnlyList<PracticeCheckIn> RecentAttempts { get; private set; } = [];
    internal PracticeWeek Week { get; private set; } = null!;
    internal PracticeDrills Drills { get; private set; } = null!;
    public List<PracticeDay> LastSevenDays { get; private set; } = [];

    public Session? RecentSession { get; set; }
    public int TotalSessions { get; set; }
    public int CurrentStreak { get; set; }
    public PlayerPreferences Preferences { get; private set; } = new();
    public double? AvgEnergy { get; set; }
    public double AvgElbowPain { get; set; }
    public double AvgShoulderTightness { get; set; }
    public int FocusAchievedCount { get; set; }
    public int FocusTotalCount { get; set; }
    public string TopBreakdownArea { get; set; } = "";
    public List<Session> RecentSessions { get; set; } = [];
    public string MotivationalMessage { get; set; } = "";
    public string? MilestoneMessage { get; set; }
    public int DaysSinceLastSession { get; set; }
    public string EnergyTrend { get; set; } = "";

    // Goal journey data for home page
    public List<GoalJourney> ActiveGoalJourneys { get; set; } = [];
    public string? PreSessionTip { get; set; }

    // Chart data (last 10 sessions)
    public string ChartLabels { get; set; } = "[]";
    public string ChartEnergy { get; set; } = "[]";
    public string ChartElbow { get; set; } = "[]";
    public string ChartShoulder { get; set; } = "[]";

    [BindProperty, StringLength(100, ErrorMessage = "Keep your focus to 100 characters or fewer.")]
    public string? Cue { get; set; }

    [BindProperty]
    public Guid QuickLogId { get; set; }
    [BindProperty]
    public DateOnly QuickLogDay { get; set; }
    [BindProperty]
    public int? QuickGoalId { get; set; }
    [BindProperty]
    public string? QuickFeeling { get; set; }
    [BindProperty, StringLength(200, ErrorMessage = "Keep your note to 200 characters or fewer.")]
    public string? QuickNote { get; set; }
    [BindProperty]
    public string? QuickSessionType { get; set; }
    [BindProperty, Range(1, 600, ErrorMessage = "Enter a duration from 1 to 600 minutes.")]
    public int QuickDuration { get; set; } = 60;
    [BindProperty, Range(1, 5, ErrorMessage = "Choose a session rating from 1 to 5.")]
    public int? QuickRating { get; set; }
    [BindProperty]
    public string? QuickEnergyBefore { get; set; }
    [BindProperty]
    public List<string> QuickBreakdowns { get; set; } = [];

    public List<string> BreakdownAreaOptions =>
        ["Forehand", "Backhand", "Serve", "Footwork", "Fitness"];

    /// <summary>Loads today's focus even if the player has not logged a session yet.</summary>
    public async Task OnGetAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var zone = UserTimeZone.Resolve(Request);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        Preferences = await _accounts.PreferencesAsync(ct);
        ActiveGoals = await _practice.ActiveGoals.AsNoTracking().ToListAsync(ct);
        var history = _db.Sessions.Include(s => s.GoalCheckIns.Where(c => c.Goal.Status == GoalStatuses.Active));
        var sessions = await PracticeService.CalendarAsync(history, zone, ct);
        var played = sessions.Where(s => s.Date.Date <= today);
        var byGoal = played.SelectMany(s => s.GoalCheckIns,
                (s, checkIn) => new PracticeCheckIn(DateOnly.FromDateTime(s.Date), checkIn))
            .ToLookup(c => c.Entry.GoalId);
        if (Focus is { } focus)
        {
            Reminder = PracticeService.LastReminder(played, focus.Id);
            RecentAttempts = byGoal[focus.Id].Take(2).Reverse().ToList();
        }

        TotalSessions = sessions.Count;
        Drills = Preferences.Drills;
        Week = PracticeService.PlanWeek(sessions, DateOnly.FromDateTime(today), Preferences.SessionsPerWeek, Focus, Drills);
        var rollingStart = today.AddDays(-6);
        var days = played.Where(s => s.Date.Date >= rollingStart).ToLookup(s => s.Date.Date);
        LastSevenDays = Enumerable.Range(-6, 7).Select(offset => today.AddDays(offset))
            .Select(day => new PracticeDay(DateOnly.FromDateTime(day), days[day].Count(), days[day].Sum(s => s.DurationMinutes)))
            .ToList();
        if (sessions.Count == 0) return;

        RecentSession = sessions[0];
        RecentSessions = sessions.Take(5).ToList();

        // Days since last session
        DaysSinceLastSession = Math.Max(0, (today - RecentSession.Date.Date).Days);

        // Current streak
        CurrentStreak = CalculateStreak(sessions, today);

        // Averages
        AvgEnergy = sessions.Average(s => s.ReportedEnergyLevel);
        AvgElbowPain = sessions.Where(s => s.ElbowPain.HasValue).Select(s => (double)s.ElbowPain!.Value).DefaultIfEmpty(0).Average();
        AvgShoulderTightness = sessions.Where(s => s.ShoulderTightness.HasValue).Select(s => (double)s.ShoulderTightness!.Value).DefaultIfEmpty(0).Average();

        // Focus stats
        var focused = sessions.Where(s => s.FocusAchieved.HasValue).ToList();
        FocusTotalCount = focused.Count;
        FocusAchievedCount = focused.Count(s => s.FocusAchieved == true);

        // Top breakdown area
        TopBreakdownArea = sessions
            .SelectMany(s => s.BreakdownAreaList)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .GroupBy(a => a.Trim())
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault() ?? "None yet";

        // Energy trend (last 3 sessions)
        EnergyTrend = GetEnergyTrend(sessions);

        // Motivational message
        MotivationalMessage = GetMotivationalMessage();

        // Milestone check
        MilestoneMessage = GetMilestone(TotalSessions);

        // Chart data (last 10 sessions, oldest first for chart)
        var chartSessions = sessions.Take(10).Reverse().ToList();
        ChartLabels = "[" + string.Join(",", chartSessions.Select(s => $"\"{s.Date:MMM dd}\"")) + "]";
        ChartEnergy = "[" + string.Join(",", chartSessions.Select(s => s.ReportedEnergyLevel?.ToString() ?? "null")) + "]";
        ChartElbow = "[" + string.Join(",", chartSessions.Select(s => s.ElbowPain?.ToString() ?? "null")) + "]";
        ChartShoulder = "[" + string.Join(",", chartSessions.Select(s => s.ShoulderTightness?.ToString() ?? "null")) + "]";

        ActiveGoalJourneys = ActiveGoals.Select(g =>
        {
            var checkIns = byGoal[g.Id].Select(c => c.Entry).ToList();
            var last5 = checkIns.Take(5).Reverse().ToList();
            var trend = GetGoalTrend(last5);
            return new GoalJourney
            {
                Id = g.Id,
                Name = g.Name,
                Category = g.Category,
                TotalCheckIns = checkIns.Count,
                Last5Emojis = last5.Select(c => GoalFeelings.ToEmoji(c.HowItFelt)).ToList(),
                Trend = trend,
                DaysActive = (int)(now.UtcDateTime - g.CreatedAt).TotalDays,
                ClickedRate = checkIns.Count > 0
                    ? (int)(100.0 * checkIns.Count(c => c.HowItFelt == GoalFeelings.Clicked) / checkIns.Count)
                    : 0
            };
        }).ToList();

        // Generate pre-session tip based on goals and recent patterns
        PreSessionTip = GeneratePreSessionTip(sessions, ActiveGoalJourneys);
    }

    private string GetMotivationalMessage()
    {
        if (CurrentStreak >= 5)
            return $"🔥 {CurrentStreak}-session streak! You're on fire!";
        if (CurrentStreak >= 3)
            return $"💪 {CurrentStreak} sessions in a row — keep the momentum!";
        if (Week.TargetMet)
            return "🎉 Weekly goal crushed! You're putting in the work!";
        if (DaysSinceLastSession == 0)
            return "🎾 Great session today! How are you feeling?";
        if (DaysSinceLastSession == 1)
            return "👋 Played yesterday — rest day or ready to go again?";
        if (DaysSinceLastSession <= 3)
            return $"🎾 {DaysSinceLastSession} days since your last hit — get back out there!";
        if (DaysSinceLastSession <= 7)
            return $"⏰ It's been {DaysSinceLastSession} days — your racket misses you!";
        return $"👀 {DaysSinceLastSession} days off — time to shake off the rust!";
    }

    private static string? GetMilestone(int total)
    {
        return total switch
        {
            5 => "🏅 5 sessions logged! You're building a habit!",
            10 => "🎉 Double digits! 10 sessions tracked!",
            25 => "🏆 25 sessions! You're getting serious!",
            50 => "🌟 50 sessions! Half-century milestone!",
            100 => "💯 100 sessions! Legendary commitment!",
            _ => null
        };
    }

    private static string GetEnergyTrend(List<Session> sessions)
    {
        if (sessions.Count < 3) return "";
        var recent3 = sessions.Take(3).ToList();
        var avgRecent = recent3.Average(s => s.ReportedEnergyLevel);
        var older = sessions.Skip(3).Take(5).ToList();
        if (recent3.Any(s => !s.ReportedEnergyLevel.HasValue) || older.Count == 0
            || older.Any(s => !s.ReportedEnergyLevel.HasValue)) return "";
        var avgOlder = older.Average(s => s.ReportedEnergyLevel);

        if (avgRecent - avgOlder > 1) return "⬆️ Energy trending up!";
        if (avgOlder - avgRecent > 1) return "⬇️ Energy dipping — rest up!";
        return "➡️ Energy holding steady";
    }

    private static int CalculateStreak(List<Session> sessions, DateTime today)
    {
        if (sessions.Count == 0) return 0;

        var dates = sessions.Select(s => s.Date.Date).Distinct().OrderByDescending(d => d).ToList();

        if (dates[0] != today && dates[0] != today.AddDays(-1))
            return 0;

        int streak = 1;
        for (int i = 1; i < dates.Count; i++)
        {
            var gap = (dates[i - 1] - dates[i]).Days;
            if (gap <= 2)
                streak++;
            else
                break;
        }
        return streak;
    }

    /// <summary>Sets a focus before play without creating a session.</summary>
    public async Task<IActionResult> OnPostFocusAsync(int? goalId, string? drillId, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            var error = await _practice.ChooseAsync(goalId, drillId, Cue, _clock.GetUtcNow(), ct);
            if (error is null) return RedirectToPage();
            ModelState.AddModelError(string.Empty, error.ErrorMessage!);
        }

        await OnGetAsync(ct);
        return Page();
    }

    /// <summary>Opens the short form with the current focus selected.</summary>
    public async Task OnGetQuickLogAsync(CancellationToken ct)
    {
        IsQuickLog = true;
        QuickLogId = Guid.NewGuid();
        QuickLogDay = DateOnly.FromDateTime(UserTimeZone.LocalDate(Request, _clock.GetUtcNow()));
        ActiveGoals = await _practice.ActiveGoals.AsNoTracking().ToListAsync(ct);
        QuickGoalId = Focus?.Id;
    }

    /// <summary>Keep older open forms readable without attempting an untracked save.</summary>
    public Task<IActionResult> OnPostQuickLogAsync(CancellationToken ct)
    {
        Response.StatusCode = StatusCodes.Status409Conflict;
        ModelState.AddModelError(string.Empty, "This form is out of date. Copy your draft and check Journal before reopening Quick log.");
        return QuickLogErrorAsync(ct);
    }

    /// <summary>A distinct action keeps older deployments from accepting a retry as a new visit.</summary>
    public async Task<IActionResult> OnPostSaveQuickLogAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var today = DateOnly.FromDateTime(UserTimeZone.LocalDate(Request, now));
        var session = new Session
        {
            Date = QuickLogDay.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            DurationMinutes = QuickDuration,
            SessionType = QuickSessionType,
            EnergyBefore = QuickEnergyBefore,
            SessionRating = QuickRating,
            BreakdownAreas = string.Join(
                ",",
                QuickBreakdowns
                    .Where(SessionVocabulary.IsKnownBreakdownArea)
                    .Distinct(StringComparer.OrdinalIgnoreCase))
        };

        if (ModelState.IsValid)
        {
            var entry = new QuickLogRequest(QuickLogId, session, QuickGoalId, QuickFeeling, QuickNote);
            var result = await _practice.LogAsync(entry, now, today, HttpContext.TraceIdentifier, ct);
            switch (result.Outcome)
            {
                case QuickLogOutcome.Created:
                    TempData["Success"] = "Session saved in your journal.";
                    TempData["ShowDebrief"] = true;
                    break;
                case QuickLogOutcome.Replayed:
                    TempData["Success"] = "Already saved in your journal. No second session was added.";
                    break;
                case QuickLogOutcome.Conflict:
                    Response.StatusCode = StatusCodes.Status409Conflict;
                    ModelState.AddModelError(string.Empty, result.Message!);
                    break;
                case QuickLogOutcome.Invalid:
                    ModelState.AddModelError(string.Empty, result.Message!);
                    break;
            }
        }
        if (!ModelState.IsValid) return await QuickLogErrorAsync(ct);
        return Request.Headers.Accept == "application/json" ? new JsonResult(new { saved = QuickLogId }) : RedirectToPage();
    }

    /// <summary>Keep the draft in the current tab or re-render it for a native form submission.</summary>
    private async Task<IActionResult> QuickLogErrorAsync(CancellationToken ct)
    {
        if (Request.Headers.Accept == "application/json")
        {
            if (Response.StatusCode != StatusCodes.Status409Conflict)
                Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage);
            return new JsonResult(new { errors });
        }
        IsQuickLog = true;
        ActiveGoals = await _practice.ActiveGoals.AsNoTracking().ToListAsync(ct);
        return Page();
    }

    private static string GetGoalTrend(List<GoalCheckIn> last5)
    {
        if (last5.Count < 2) return "🆕";
        var recent = last5.TakeLast(2).ToList();
        var feelings = new Dictionary<string, int>
        {
            [GoalFeelings.Struggled] = 0,
            [GoalFeelings.Okay] = 1,
            [GoalFeelings.Clicked] = 2
        };
        if (!feelings.TryGetValue(recent[1].HowItFelt, out var latest) ||
            !feelings.TryGetValue(recent[0].HowItFelt, out var previous))
            return "➡️";

        if (latest > previous) return "📈";
        if (latest < previous) return "📉";
        return "➡️";
    }

    private static string? GeneratePreSessionTip(List<Session> sessions, List<GoalJourney> goals)
    {
        if (goals.Count == 0 && sessions.Count == 0) return null;

        // Find a goal that's been struggling recently
        var strugglingGoal = goals.FirstOrDefault(g =>
            g.Last5Emojis.Count > 0 && g.Last5Emojis.Last() == GoalFeelings.ToEmoji(GoalFeelings.Struggled));
        if (strugglingGoal != null)
            return $"💡 Your {strugglingGoal.Name} felt tough last time. Try focusing on just that one thing today — keep it simple.";

        // Find goal with most momentum (clicking)
        var clickingGoal = goals.FirstOrDefault(g =>
            g.Last5Emojis.Count >= 2 && g.Last5Emojis.TakeLast(2).All(e => e == GoalFeelings.ToEmoji(GoalFeelings.Clicked)));
        if (clickingGoal != null)
            return $"🔥 {clickingGoal.Name} has been clicking! Keep the momentum — maybe push it in a match situation today.";

        // Suggest focus on newest goal with no check-ins
        var newGoal = goals.FirstOrDefault(g => g.TotalCheckIns == 0);
        if (newGoal != null)
            return $"🎯 You added {newGoal.Name} but haven't checked in yet. Make it your focus today!";

        // Default: pick the top breakdown area
        if (sessions.Count > 0)
        {
            var topBreakdown = sessions.Take(5)
                .SelectMany(s => s.BreakdownAreaList)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .GroupBy(a => a.Trim())
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .FirstOrDefault();
            if (topBreakdown != null)
                return $"💡 {topBreakdown} has been breaking down recently. Spend 10 minutes warming it up before you play.";
        }

        return goals.Count > 0
            ? $"🎾 You have {goals.Count} active goal(s). Pick one to focus on today!"
            : null;
    }
}

/// <summary>One local calendar day in the rolling week.</summary>
public sealed record PracticeDay(DateOnly Date, int Sessions, int Minutes);

public sealed class GoalJourney
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int TotalCheckIns { get; set; }
    public List<string> Last5Emojis { get; set; } = [];
    public string Trend { get; set; } = "";
    public int DaysActive { get; set; }
    public int ClickedRate { get; set; }
}
