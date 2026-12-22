using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TennisIntelligence.Data;
using TennisIntelligence.Models;

namespace TennisIntelligence.Services;

/// <summary>A suggested drill becomes a goal only when the player chooses it.</summary>
internal sealed record PracticeDrill(
    string Id, string Name, string Category, string Instructions, string Repeat, string Variation);

/// <summary>A player's check-in on the date it was played, not the date it was entered.</summary>
internal sealed record PracticeCheckIn(DateOnly Day, GoalCheckIn Entry);

/// <summary>A reminder can come from a different session than the latest check-in.</summary>
internal sealed record PracticeReminder(DateOnly Day, string Text);

/// <summary>One submission of a Quick log form, including the optional focus.</summary>
internal sealed record QuickLogRequest(Guid Id, Session Session, int? GoalId, string? Feeling, string? Note)
{
    public string? Note { get; } = string.IsNullOrWhiteSpace(Note) ? null : Note.Trim();

    /// <summary>A retry can cross midnight, so compare player input rather than server timestamps.</summary>
    internal bool Matches(Session saved)
    {
        var check = saved.GoalCheckIns.SingleOrDefault();
        var feeling = saved.SkippedGoalId.HasValue ? PracticeService.Skipped : check?.HowItFelt;
        return saved.EditRevision == 0 && saved.DurationMinutes == Session.DurationMinutes &&
            saved.SessionType == Session.SessionType && saved.SessionRating == Session.SessionRating &&
            saved.EnergyBefore == Session.EnergyBefore && saved.BreakdownAreas == Session.BreakdownAreas &&
            (saved.SkippedGoalId ?? check?.GoalId) == GoalId && feeling == Feeling && (check?.Note ?? saved.Notes) == Note;
    }
}

/// <summary>Only a new visit should trigger a post-session debrief.</summary>
internal enum QuickLogOutcome { Created, Replayed, Invalid, Conflict }

/// <summary>The save outcome and any message the player needs to act on.</summary>
internal sealed record QuickLogResult(QuickLogOutcome Outcome, string? Message = null);

/// <summary>Session progress and the next two drills for the player's local calendar week.</summary>
internal sealed record PracticeWeek(
    DateOnly Start, int? Target, int Sessions, int Minutes, int FocusSessions, string? NextDrill, string? FollowUp)
{
    internal bool TargetMet => Target is int target && Sessions >= target;
}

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
            "Rally crosscourt with a partner. Keep five of your forehands in play in a row, then start another round.",
            "Repeat the crosscourt rally. Count how many times you reach five forehands in a row.",
            "Start a point with a crosscourt rally. Keep the first five forehands in play before changing direction."),
        new("serve", "Second serve targets", GoalCategories.Technique,
            "Pick a wide target inside the service box. Hit five second serves from each side and count how many reach your target.",
            "Repeat the ten second serves with the same wide target. Count hits on each side separately.",
            "Alternate sides for ten second serves. Call your target before each toss and count how many you hit."),
        new("reset", "Reset between points", GoalCategories.Mental,
            "After each point, take one calm breath and choose a target for the next point. Try it for one game.",
            "Repeat the breath and target routine for one game. Notice when you remember it without a prompt.",
            "Play a tie-break. After each point, pause for one breath and name your next target.")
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

    /// <summary>Every visit counts toward the target. Only a check-in advances the current drill.</summary>
    internal static PracticeWeek PlanWeek(
        IEnumerable<Session> calendar, DateOnly today, int? target, DevelopmentGoal? focus)
    {
        var start = today.AddDays(-(int)today.DayOfWeek);
        var sessions = 0;
        var minutes = 0;
        var attempts = 0;
        foreach (var session in calendar)
        {
            var day = DateOnly.FromDateTime(session.Date);
            if (day < start || day > today) continue;

            sessions++;
            minutes += session.DurationMinutes;
            if (focus is not null && session.GoalCheckIns.Any(c => c.GoalId == focus.Id))
                attempts++;
        }

        var remaining = (target ?? 0) - sessions;
        return new PracticeWeek(start, target, sessions, minutes, attempts,
            focus is not null && remaining > 0 ? DrillFor(focus, attempts) : null,
            focus is not null && remaining > 1 ? DrillFor(focus, attempts + 1) : null);
    }

    /// <summary>Alternate repetition and variation without mistaking a same-named personal cue for a drill.</summary>
    private static string DrillFor(DevelopmentGoal focus, int attempts)
    {
        if (attempts == 0)
            return string.IsNullOrWhiteSpace(focus.Description)
                ? "Try this cue for one short part of your session. Note one thing to remember next time."
                : focus.Description;

        var drill = Drills.FirstOrDefault(d => d.Name == focus.Name && d.Instructions == focus.Description);
        return attempts % 2 == 1
            ? drill?.Repeat ?? "Repeat the same exercise with this cue. Note what felt different this time."
            : drill?.Variation ?? "Try this cue in a different part of your session. Note when it was easiest to use.";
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

    /// <summary>Saves one visit per form, even if the confirmation never reaches the player.</summary>
    internal async Task<QuickLogResult> LogAsync(
        QuickLogRequest request, DateTimeOffset now, string traceId, CancellationToken ct)
    {
        var (id, session, goalId, feeling, note) = request;
        if (id == Guid.Empty)
            return InvalidLog("Copy your note and reopen Quick log to start a new session.", traceId);
        if (session.SessionType is not null && !SessionVocabulary.SessionTypes.Contains(session.SessionType))
            return InvalidLog("Choose a session type from the list.", traceId);
        if (session.EnergyBefore is not (null or "Fresh" or "Normal" or "Tired"))
            return InvalidLog("Choose an energy level from the list.", traceId);
        if (feeling is not null && (goalId is null || (feeling != Skipped && !GoalFeelings.All.Contains(feeling))))
            return InvalidLog("Choose an active focus and a valid check-in.", traceId);
        if (goalId.HasValue && feeling is null)
            return InvalidLog("Choose how the focus felt, or select Didn't try it.", traceId);

        var receipt = await ReceiptAsync(id, ct);
        if (receipt is not null) return Replay(receipt, request, traceId);

        session.CreatedAt = now.UtcDateTime;
        session.SessionTypeSource = session.SessionType is null
            ? SessionValueSource.NotReported : SessionValueSource.UserReported;
        if (goalId.HasValue)
        {
            var goal = await ActiveGoals.SingleOrDefaultAsync(g => g.Id == goalId, ct);
            if (goal is null)
                return InvalidLog("That goal is no longer active. Choose another focus or log without one.", traceId);

            goal.LastFocusedAt = now;
            if (feeling == Skipped)
            {
                session.SkippedGoal = goal;
                session.Notes = note;
            }
            else
            {
                session.GoalCheckIns.Add(new GoalCheckIn { Goal = goal, HowItFelt = feeling!, Note = note });
                interaction.Record(PageNames.Home, InteractionActions.GoalCheckInLogged, now, "count:1");
            }
        }
        else
        {
            session.Notes = note;
        }

        db.QuickLogReceipts.Add(new QuickLogReceipt { Id = id, Session = session });
        interaction.Record(PageNames.Home, InteractionActions.SessionLogged, now, "quick-log");
        try
        {
            await db.SaveChangesAsync(ct);
            return new(QuickLogOutcome.Created);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_QuickLogReceipts" })
        {
            // A simultaneous submission won. Its transaction also owns the check-in and events.
            db.ChangeTracker.Clear();
            receipt = await ReceiptAsync(id, ct);
            if (receipt is null) throw;
            return Replay(receipt, request, traceId);
        }
    }

    /// <summary>Looks up the player's original visit even if its goal is no longer active.</summary>
    private Task<QuickLogReceipt?> ReceiptAsync(Guid id, CancellationToken ct) =>
        db.QuickLogReceipts.AsNoTracking().Include(r => r.Session!).ThenInclude(s => s.GoalCheckIns)
            .SingleOrDefaultAsync(r => r.Id == id, ct);

    /// <summary>Never acknowledge a changed draft as saved or overwrite a later correction.</summary>
    private QuickLogResult Replay(QuickLogReceipt receipt, QuickLogRequest request, string traceId)
    {
        if (receipt.Session is { } saved && request.Matches(saved))
        {
            logger.LogInformation("Confirmed a previous Quick log save. Trace {TraceId}.", traceId);
            return new(QuickLogOutcome.Replayed);
        }

        logger.LogWarning("Rejected a changed or removed Quick log retry. Trace {TraceId}.", traceId);
        return new(QuickLogOutcome.Conflict,
            "This form was already saved. No new changes were made. Copy your draft and check Journal.");
    }

    /// <summary>Validation failures leave the form available for correction.</summary>
    private QuickLogResult InvalidLog(string message, string traceId)
    {
        logger.LogWarning("Rejected Quick log: {Reason} Trace {TraceId}.", message, traceId);
        return new(QuickLogOutcome.Invalid, message);
    }

    /// <summary>Records the reason without logging personal notes.</summary>
    private ValidationResult Reject(string reason)
    {
        logger.LogWarning("Practice request rejected: {Reason}", reason);
        return new ValidationResult(reason);
    }
}
