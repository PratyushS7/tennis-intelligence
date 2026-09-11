using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

#pragma warning disable CS8618 // initialized in constructor
public sealed class LogSessionModel : PageModel
{
    private readonly TennisDbContext _db;
    private readonly CoachService _coach;
    private readonly InteractionService _interaction;
    private readonly UserTimeZone _userTimeZone;

    public LogSessionModel(
        TennisDbContext db,
        CoachService coach,
        InteractionService interaction,
        UserTimeZone userTimeZone)
    {
        _db = db;
        _coach = coach;
        _interaction = interaction;
        _userTimeZone = userTimeZone;
    }

    [BindProperty]
    public Session Session { get; set; } = new()
    {
        DurationMinutes = 60
    };

    [BindProperty]
    public List<string> SelectedBreakdownAreas { get; set; } = [];

    [BindProperty]
    public List<string> SelectedBreakdownReasons { get; set; } = [];

    // Goal check-in input models
    [BindProperty]
    public List<GoalCheckInInput> GoalCheckIns { get; set; } = [];

    // Active goals to display in the form
    public List<DevelopmentGoal> ActiveGoals { get; set; } = [];

    public List<string> BreakdownAreaOptions => [.. SessionVocabulary.BreakdownAreas];

    public List<string> BreakdownReasonOptions => [.. SessionVocabulary.BreakdownReasons];

    public List<string> SessionTypeOptions => [.. SessionVocabulary.SessionTypes];

    public List<string> OpponentLevelOptions => ["Below me", "Similar", "Above me"];
    public List<string> PlayStyleOptions => ["Aggressive", "Defensive", "All-Court", "Counter-Puncher"];
    public List<string> MentalStateOptions => ["Confident", "Neutral", "Frustrated", "Choked"];
    public List<string> MatchResultOptions => ["Won", "Lost", "N/A"];

    public async Task OnGetAsync()
    {
        Session.Date = _userTimeZone.Today(Request);

        ActiveGoals = await _db.DevelopmentGoals
            .Where(g => g.Status == GoalStatuses.Active)
            .OrderBy(g => g.CreatedAt)
            .ToListAsync();

        // Pre-populate GoalCheckIns input list
        GoalCheckIns = ActiveGoals.Select(g => new GoalCheckInInput
        {
            GoalId = g.Id,
            GoalName = g.Name,
            WorkedOnIt = false
        }).ToList();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        // Reload active goals for display if validation fails
        ActiveGoals = await _db.DevelopmentGoals
            .Where(g => g.Status == GoalStatuses.Active)
            .OrderBy(g => g.CreatedAt)
            .ToListAsync(ct);

        if (!ModelState.IsValid)
            return Page();

        Session.BreakdownAreas = string.Join(
            ",",
            SelectedBreakdownAreas
                .Where(SessionVocabulary.IsKnownBreakdownArea)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        Session.BreakdownReasons = string.Join(
            ",",
            SelectedBreakdownReasons
                .Where(SessionVocabulary.IsKnownBreakdownReason)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        Session.FocusArea ??= string.Empty;
        Session.Notes ??= string.Empty;
        Session.Date = DateTime.SpecifyKind(Session.Date, DateTimeKind.Utc);
        Session.CreatedAt = DateTime.UtcNow;
        Session.EnergyLevelSource = Session.EnergyLevel.HasValue
            ? SessionValueSource.UserReported : SessionValueSource.NotReported;
        Session.SessionTypeSource = !string.IsNullOrEmpty(Session.SessionType)
            ? SessionValueSource.UserReported : SessionValueSource.NotReported;

        var activeGoalIds = await _db.DevelopmentGoals
            .Where(g => g.Status == GoalStatuses.Active)
            .Select(g => g.Id)
            .ToHashSetAsync(ct);

        var checkInCount = 0;
        foreach (var input in GoalCheckIns
            .Where(input => input.WorkedOnIt && activeGoalIds.Contains(input.GoalId))
            .DistinctBy(input => input.GoalId))
        {
            var feeling = input.HowItFelt != null && GoalFeelings.All.Contains(input.HowItFelt) ? input.HowItFelt : GoalFeelings.Okay;

            Session.GoalCheckIns.Add(new GoalCheckIn
            {
                GoalId = input.GoalId,
                HowItFelt = feeling,
                Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim()
            });
            checkInCount++;
        }

        _db.Sessions.Add(Session);
        await _db.SaveChangesAsync(ct);

        await _interaction.LogAsync(PageNames.LogSession, InteractionActions.SessionLogged,
            checkInCount > 0 ? $"goals:{checkInCount}" : null);

        if (checkInCount > 0)
        {
            await _interaction.LogAsync(PageNames.LogSession, InteractionActions.GoalCheckInLogged,
                $"count:{checkInCount}");
        }

        TempData["Success"] = checkInCount > 0
            ? $"Session logged with {checkInCount} goal check-in(s)! 🎾🎯"
            : "Session logged successfully! 🎾";
        TempData["ShowInsight"] = true;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnGetInsightAsync()
    {
        try
        {
            await _interaction.LogAsync(PageNames.LogSession, InteractionActions.InsightRequested);
            var tip = await _coach.AskCoachAsync(
                "Give me ONE brief, actionable tip (2-3 sentences max) based on my most recent session and active goals. Be specific and encouraging.",
                HttpContext.RequestAborted);
            return new JsonResult(new { tip });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new JsonResult(new { tip = "Great job logging your session! Keep tracking to unlock personalized insights. 🎾" });
        }
    }
}

public sealed class GoalCheckInInput
{
    public int GoalId { get; set; }
    public string? GoalName { get; set; }
    public bool WorkedOnIt { get; set; }
    public string? HowItFelt { get; set; }

    [StringLength(200)]
    public string? Note { get; set; }
}
