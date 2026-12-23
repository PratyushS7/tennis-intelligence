using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

public sealed class GoalsModel : PageModel
{
    private readonly TennisDbContext _db;
    private readonly InteractionService _interaction;
    private readonly CoachService _coach;
    private readonly PlayerAccountService _accounts;

    /// <summary>Uses the same practice preferences as Today.</summary>
    public GoalsModel(TennisDbContext db, InteractionService interaction, CoachService coach, PlayerAccountService accounts)
    {
        _db = db;
        _interaction = interaction;
        _coach = coach;
        _accounts = accounts;
    }

    public List<GoalViewModel> ActiveGoals { get; set; } = [];
    public List<GoalViewModel> CompletedGoals { get; set; } = [];

    [BindProperty]
    public string NewGoalName { get; set; } = string.Empty;

    [BindProperty]
    public string NewGoalCategory { get; set; } = GoalCategories.Technique;

    [BindProperty]
    public string? NewGoalDescription { get; set; }

    /// <summary>Loads the signed-in player's goals and check-ins.</summary>
    public async Task OnGetAsync(CancellationToken ct)
    {
        await LoadGoalsAsync(ct);
    }

    /// <summary>Adds a personal goal without replacing a suggested drill.</summary>
    public async Task<IActionResult> OnPostCreateAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(NewGoalName))
        {
            TempData["Error"] = "Goal name is required.";
            await LoadGoalsAsync(ct);
            return Page();
        }

        await using var transaction = await _db.BeginGoalCreationAsync(ct);
        var activeNames = await _db.DevelopmentGoals.Where(g => g.Status == GoalStatuses.Active)
            .Select(g => g.Name).ToListAsync(ct);
        if (activeNames.Contains(NewGoalName.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            TempData["Error"] = "You already have an active goal with that name.";
            await LoadGoalsAsync(ct);
            return Page();
        }
        if (activeNames.Count >= DevelopmentGoal.MaxActive)
        {
            TempData["Error"] = $"You can have at most {DevelopmentGoal.MaxActive} active goals. Complete or archive one first.";
            await LoadGoalsAsync(ct);
            return Page();
        }

        var goal = new DevelopmentGoal
        {
            Name = NewGoalName.Trim(),
            Category = GoalCategories.All.Contains(NewGoalCategory) ? NewGoalCategory : GoalCategories.Technique,
            Description = string.IsNullOrWhiteSpace(NewGoalDescription) ? null : NewGoalDescription.Trim(),
            Status = GoalStatuses.Active,
            CreatedAt = DateTime.UtcNow
        };

        _db.DevelopmentGoals.Add(goal);
        await _db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        await _interaction.LogAsync(PageNames.Goals, InteractionActions.GoalCreated, goal.Name);

        TempData["Success"] = $"Goal \"{goal.Name}\" created! 🎯";
        return RedirectToPage();
    }

    /// <summary>Freeze the exercise shown in Journal before closing the goal.</summary>
    private async Task<DevelopmentGoal?> GoalToCloseAsync(int id, CancellationToken ct)
    {
        if (id <= 0) return null;
        var goal = await _db.DevelopmentGoals.SingleOrDefaultAsync(g => g.Id == id, ct);
        if (goal is { Status: GoalStatuses.Active })
            goal.Description = (await _accounts.PreferencesAsync(ct)).Drills.InstructionsFor(goal);
        return goal;
    }

    /// <summary>Completes a goal only in the signed-in player's list.</summary>
    public async Task<IActionResult> OnPostCompleteAsync(int id, CancellationToken ct)
    {
        var goal = await GoalToCloseAsync(id, ct);
        if (goal is null) return NotFound();
        if (goal.Status == GoalStatuses.Active)
        {
            goal.Status = GoalStatuses.Completed;
            goal.CompletedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            await _interaction.LogAsync(PageNames.Goals, InteractionActions.GoalCompleted, goal.Name);
            TempData["Success"] = $"🎉 \"{goal.Name}\" marked as completed! Great progress!";
        }
        return RedirectToPage();
    }

    /// <summary>Archives a goal only in the signed-in player's list.</summary>
    public async Task<IActionResult> OnPostArchiveAsync(int id, CancellationToken ct)
    {
        var goal = await GoalToCloseAsync(id, ct);
        if (goal is null) return NotFound();
        goal.Status = GoalStatuses.Archived;
        goal.CompletedAt ??= DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _interaction.LogAsync(PageNames.Goals, InteractionActions.GoalArchived, goal.Name);
        TempData["Success"] = $"\"{goal.Name}\" archived.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnGetSuggestAsync(CancellationToken ct)
    {
        var sessionCount = await _db.Sessions.CountAsync(ct);
        var activeGoals = await _db.DevelopmentGoals
            .Where(g => g.Status == GoalStatuses.Active)
            .Select(g => g.Name)
            .ToListAsync(ct);

        if (sessionCount == 0)
        {
            var candidates = new[]
            {
                ("Build a reliable second serve", "Fundamentals", "Reduce double faults by using the same relaxed toss and swing every time."),
                ("Recover after every shot", "Fundamentals", "Return to a balanced ready position so the next ball does not rush you."),
                ("Use a between-point reset", "Mental", "Build one breath-and-cue routine that keeps mistakes from carrying into the next point.")
            };
            var suggestions = candidates
                .Where(candidate => !activeGoals.Contains(candidate.Item1, StringComparer.OrdinalIgnoreCase))
                .Take(3)
                .Select(candidate => $"- {candidate.Item1} — {candidate.Item2} — {candidate.Item3}")
                .ToList();

            return new JsonResult(new
            {
                suggestions = suggestions.Count > 0
                    ? string.Join(Environment.NewLine, suggestions)
                    : "Your current goals already cover the strongest starting points. Log a few sessions and come back for personalized suggestions."
            });
        }

        var prompt = "Based on my session history, suggest 2-3 new development goals I should work on. " +
            "For each suggestion, give: the goal name, the category (Technique/Tactical/Mental/Fitness/Fundamentals), " +
            "and a one-sentence reason why this would help me improve. " +
            "Format each as a bullet point.";

        if (activeGoals.Count > 0)
            prompt += $" My current active goals are: {string.Join(", ", activeGoals)}. Don't suggest duplicates.";

        try
        {
            var response = await _coach.AskCoachAsync(prompt, ct);
            return new JsonResult(new { suggestions = response });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new JsonResult(new { suggestions = "Couldn't generate suggestions right now. Try again later or check if Ollama is running." });
        }
    }

    /// <summary>Adapts only active built-in drills to the current profile.</summary>
    private async Task LoadGoalsAsync(CancellationToken ct)
    {
        var goals = await _db.DevelopmentGoals
            .Include(g => g.CheckIns)
            .OrderBy(g => g.Status == GoalStatuses.Active ? 0 : 1)
            .ThenByDescending(g => g.CreatedAt)
            .ToListAsync(ct);

        var drills = (await _accounts.PreferencesAsync(ct)).Drills;
        ActiveGoals = goals
            .Where(g => g.Status == GoalStatuses.Active)
            .Select(g => ToViewModel(g, drills))
            .ToList();

        CompletedGoals = goals
            .Where(g => g.Status is GoalStatuses.Completed or GoalStatuses.Archived)
            .Select(g => ToViewModel(g, drills))
            .ToList();
    }

    /// <summary>Combines the current exercise with the original check-in history.</summary>
    private static GoalViewModel ToViewModel(DevelopmentGoal g, PracticeDrills drills)
    {
        var checkIns = g.CheckIns.OrderByDescending(c => c.Id).ToList();
        var last5 = checkIns.Take(5).Select(c => c.HowItFelt).Reverse().ToList();

        return new GoalViewModel
        {
            Id = g.Id,
            Name = g.Name,
            Category = g.Category,
            Description = drills.InstructionsFor(g),
            Status = g.Status,
            CreatedAt = g.CreatedAt,
            CompletedAt = g.CompletedAt,
            TotalCheckIns = checkIns.Count,
            StruggledCount = checkIns.Count(c => c.HowItFelt == GoalFeelings.Struggled),
            OkayCount = checkIns.Count(c => c.HowItFelt == GoalFeelings.Okay),
            ClickedCount = checkIns.Count(c => c.HowItFelt == GoalFeelings.Clicked),
            Last5Feelings = last5,
            DaysActive = (int)((g.CompletedAt ?? DateTime.UtcNow) - g.CreatedAt).TotalDays
        };
    }
}

public sealed class GoalViewModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int TotalCheckIns { get; set; }
    public int StruggledCount { get; set; }
    public int OkayCount { get; set; }
    public int ClickedCount { get; set; }
    public List<string> Last5Feelings { get; set; } = [];
    public int DaysActive { get; set; }
}
