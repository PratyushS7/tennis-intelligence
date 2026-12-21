using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;

namespace TennisIntelligence.Services;

/// <summary>A suggested drill becomes a goal only when the player chooses it.</summary>
internal sealed record PracticeDrill(string Id, string Name, string Category, string Instructions);

/// <summary>A player's check-in on the date it was played, not the date it was entered.</summary>
internal sealed record PracticeCheckIn(DateOnly Day, GoalCheckIn Entry);

/// <summary>A reminder can come from a different session than the latest check-in.</summary>
internal sealed record PracticeReminder(DateOnly Day, string Text);

/// <summary>Connects the next practice focus, session check-in and journal reminder.</summary>
public sealed class PracticeService(
    TennisDbContext db,
    InteractionService interaction,
    ILogger<PracticeService> logger)
{
    internal const string Skipped = "Skipped";

    internal static readonly IReadOnlyList<PracticeDrill> Drills =
    [
        new("rally", "Five in a row", GoalCategories.Fundamentals,
            "Rally crosscourt with a partner. Keep five of your forehands in play in a row, then start another round."),
        new("serve", "Second serve targets", GoalCategories.Technique,
            "Pick a wide target inside the service box. Hit five second serves from each side and count how many reach your target."),
        new("reset", "Reset between points", GoalCategories.Mental,
            "After each point, take one calm breath and choose a target for the next point. Try it for one game.")
    ];

    /// <summary>Only active goals can be selected or checked in.</summary>
    internal IQueryable<DevelopmentGoal> ActiveGoals => db.DevelopmentGoals
        .Where(g => g.Status == GoalStatuses.Active)
        .OrderByDescending(g => g.LastFocusedAt.HasValue)
        .ThenByDescending(g => g.LastFocusedAt)
        .ThenByDescending(g => g.CreatedAt)
        .ThenByDescending(g => g.Id);

    /// <summary>Shows linked workouts on the player's day without rewriting an explicitly different journal date.</summary>
    internal static async Task<List<Session>> CalendarAsync(
        IQueryable<Session> source, TimeZoneInfo zone, CancellationToken ct)
    {
        var entries = await source.AsNoTracking()
            .Select(s => new { Hit = s, Start = s.ExternalWorkout == null ? (DateTimeOffset?)null : s.ExternalWorkout.StartedAt })
            .ToListAsync(ct);
        foreach (var entry in entries)
        {
            if (entry.Start is { } start && entry.Hit.Date.Date == start.UtcDateTime.Date)
                entry.Hit.Date = TimeZoneInfo.ConvertTime(start, zone).Date;
        }

        return entries.Select(e => e.Hit).OrderByDescending(s => s.Date).ThenByDescending(s => s.Id).ToList();
    }

    /// <summary>Finds the latest non-empty note for this focus, including notes from skipped sessions.</summary>
    internal static PracticeReminder? LastReminder(IEnumerable<Session> calendar, int goalId)
    {
        foreach (var session in calendar)
        {
            var note = session.SkippedGoalId == goalId
                ? session.Notes
                : session.GoalCheckIns.FirstOrDefault(c => c.GoalId == goalId)?.Note;
            if (!string.IsNullOrWhiteSpace(note))
                return new PracticeReminder(DateOnly.FromDateTime(session.Date), note);
        }

        return null;
    }

    /// <summary>Chooses an existing goal or adds a drill or personal cue to the same goal list.</summary>
    internal async Task<ValidationResult?> ChooseAsync(
        int? goalId, string? drillId, string? cue, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = goalId.HasValue ? null : await db.BeginGoalCreationAsync(ct);
        var active = await ActiveGoals.ToListAsync(ct);
        DevelopmentGoal goal;
        if (goalId.HasValue && drillId is null && cue is null)
        {
            if (active.Find(g => g.Id == goalId) is not { } selected)
                return Reject("That goal is no longer active. Choose another focus.");
            goal = selected;
        }
        else
        {
            var drill = Drills.SingleOrDefault(d => d.Id == drillId);
            var name = (goalId, drillId, cue) switch
            {
                (null, not null, null) => drill?.Name,
                (null, null, string text) => text.Trim(),
                _ => null
            };
            if (string.IsNullOrEmpty(name))
                return Reject("Choose one goal or drill, or enter your own focus.");

            if (active.Find(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                goal = existing;
            }
            else
            {
                if (active.Count >= DevelopmentGoal.MaxActive)
                    return Reject("Complete or archive an active goal before adding another focus.");

                goal = new DevelopmentGoal
                {
                    Name = name,
                    Category = drill?.Category ?? GoalCategories.Technique,
                    Description = drill?.Instructions,
                    CreatedAt = now.UtcDateTime
                };
                db.DevelopmentGoals.Add(goal);
                interaction.Record(PageNames.Home, InteractionActions.GoalCreated, now);
            }
        }

        goal.LastFocusedAt = now;
        interaction.Record(PageNames.Home, InteractionActions.PracticeFocusSelected, now);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return ValidationResult.Success;
    }

    /// <summary>Saves the session and only the check-in the player actually supplied.</summary>
    internal async Task<ValidationResult?> LogAsync(
        Session session, int? goalId, string? feeling, string? note, DateTimeOffset now, CancellationToken ct)
    {
        if (session.SessionType is not null && !SessionVocabulary.SessionTypes.Contains(session.SessionType))
            return Reject("Choose a session type from the list.");
        if (session.EnergyBefore is not (null or "Fresh" or "Normal" or "Tired"))
            return Reject("Choose an energy level from the list.");
        if (feeling is not null && (goalId is null || (feeling != Skipped && !GoalFeelings.All.Contains(feeling))))
            return Reject("Choose an active focus and a valid check-in.");

        session.CreatedAt = now.UtcDateTime;
        session.SessionTypeSource = session.SessionType is null
            ? SessionValueSource.NotReported : SessionValueSource.UserReported;
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (goalId.HasValue)
        {
            if (feeling is null)
                return Reject("Choose how the focus felt, or select Didn't try it.");

            var goal = await ActiveGoals.SingleOrDefaultAsync(g => g.Id == goalId, ct);
            if (goal is null)
                return Reject("That goal is no longer active. Choose another focus or log without one.");

            goal.LastFocusedAt = now;
            if (feeling == Skipped)
            {
                session.SkippedGoal = goal;
                session.Notes = note;
            }
            else
            {
                session.GoalCheckIns.Add(new GoalCheckIn { Goal = goal, HowItFelt = feeling, Note = note });
                interaction.Record(PageNames.Home, InteractionActions.GoalCheckInLogged, now, "count:1");
            }
        }
        else
        {
            session.Notes = note;
        }

        db.Sessions.Add(session);
        interaction.Record(PageNames.Home, InteractionActions.SessionLogged, now, "quick-log");
        await db.SaveChangesAsync(ct);
        return ValidationResult.Success;
    }

    /// <summary>Records the reason without logging personal notes.</summary>
    private ValidationResult Reject(string reason)
    {
        logger.LogWarning("Practice request rejected: {Reason}", reason);
        return new ValidationResult(reason);
    }
}
