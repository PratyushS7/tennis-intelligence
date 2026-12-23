using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TennisIntelligence.Data;
using TennisIntelligence.Models;

namespace TennisIntelligence.Services;

/// <summary>The journal fields a player can correct without replacing the original visit.</summary>
public sealed class SessionEdit
{
    [Required]
    public int? Revision { get; set; }

    [Range(1, 600, ErrorMessage = "Enter a duration from 1 to 600 minutes.")]
    public int DurationMinutes { get; set; }

    [BindRequired, StringLength(2000, ErrorMessage = "Keep the session note to 2,000 characters or fewer.")]
    public string? SessionNote { get; set; }

    public List<CheckInEdit> CheckIns { get; set; } = [];

    internal DateOnly Day { get; init; }
    internal bool LinkedWorkout { get; init; }
    internal bool CanSkip { get; init; }
}

/// <summary>One existing goal link, including a drill the player skipped.</summary>
public sealed class CheckInEdit
{
    [Range(1, int.MaxValue)]
    public int GoalId { get; set; }

    [Required(ErrorMessage = "Choose how the focus felt.")]
    public string Feeling { get; set; } = string.Empty;

    [BindRequired, StringLength(200, ErrorMessage = "Keep each reminder to 200 characters or fewer.")]
    public string? Note { get; set; }

    internal string? GoalName { get; init; }
}

/// <summary>Outcomes of correcting a personal journal entry.</summary>
internal enum SessionEditOutcome { Saved, NotFound, Invalid, Conflict }

/// <summary>Corrects a visit in place without changing its date, focus selection or device data.</summary>
public sealed class SessionEditService(
    TennisDbContext db,
    InteractionService interaction,
    TimeProvider clock,
    ILogger<SessionEditService> logger)
{
    /// <summary>Uses the same local workout day and player scope as Journal.</summary>
    internal async Task<SessionEdit?> LoadAsync(int id, TimeZoneInfo zone, CancellationToken ct)
    {
        var query = db.Sessions.Where(s => s.Id == id)
            .Include(s => s.SkippedGoal)
            .Include(s => s.GoalCheckIns).ThenInclude(c => c.Goal);
        var session = (await PracticeService.CalendarAsync(query, zone, ct)).SingleOrDefault();
        if (session is null) return null;

        var edit = new SessionEdit
        {
            Revision = session.EditRevision,
            Day = DateOnly.FromDateTime(session.Date),
            LinkedWorkout = session.ExternalWorkoutId.HasValue,
            DurationMinutes = session.DurationMinutes,
            CanSkip = CanSkip(session),
            SessionNote = session.SkippedGoalId is null ? session.Notes : null
        };
        if (session.SkippedGoal is { } skipped)
        {
            edit.CheckIns.Add(new CheckInEdit
            {
                GoalId = skipped.Id,
                GoalName = skipped.Name,
                Feeling = PracticeService.Skipped,
                Note = session.Notes
            });
        }
        foreach (var check in session.GoalCheckIns.OrderBy(c => c.GoalId))
        {
            edit.CheckIns.Add(new CheckInEdit
            {
                GoalId = check.GoalId,
                GoalName = check.Goal.Name,
                Feeling = check.HowItFelt,
                Note = check.Note
            });
        }
        return edit;
    }

    /// <summary>Checks every link before saving the visit, its check-ins and the edit event together.</summary>
    internal async Task<SessionEditOutcome> SaveAsync(int id, SessionEdit edit, string traceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginSessionChangeAsync(id, ct);
        var session = await db.Sessions.Include(s => s.GoalCheckIns).SingleOrDefaultAsync(s => s.Id == id, ct);
        if (session is null) return Reject(SessionEditOutcome.NotFound, traceId);
        if (session.EditRevision != edit.Revision) return Reject(SessionEditOutcome.Conflict, traceId);

        var existing = session.GoalCheckIns.OrderBy(c => c.GoalId).ToList();
        var sameGoals = session.SkippedGoalId is int skipped
            ? existing.Count == 0 && edit.CheckIns.Count == 1 && edit.CheckIns[0].GoalId == skipped
            : existing.Select(c => c.GoalId).SequenceEqual(edit.CheckIns.Select(c => c.GoalId));
        if (!sameGoals) return Reject(SessionEditOutcome.NotFound, traceId);

        var canSkip = CanSkip(session);
        if ((canSkip && !string.IsNullOrEmpty(edit.SessionNote)) ||
            edit.CheckIns.Any(c => !GoalFeelings.All.Contains(c.Feeling) && !(canSkip && c.Feeling == PracticeService.Skipped)))
            return Reject(SessionEditOutcome.Invalid, traceId);

        session.DurationMinutes = edit.DurationMinutes;
        session.Notes = edit.SessionNote;
        session.SkippedGoalId = null;
        for (var i = 0; i < edit.CheckIns.Count; i++)
        {
            var change = edit.CheckIns[i];
            var note = string.IsNullOrWhiteSpace(change.Note) ? null : change.Note.Trim();
            var check = existing.ElementAtOrDefault(i);
            if (change.Feeling == PracticeService.Skipped)
            {
                if (check is not null) db.GoalCheckIns.Remove(check);
                session.SkippedGoalId = change.GoalId;
                session.Notes = note;
            }
            else
            {
                if (check is null)
                {
                    check = new GoalCheckIn { GoalId = change.GoalId };
                    session.GoalCheckIns.Add(check);
                }
                check.HowItFelt = change.Feeling;
                check.Note = note;
            }
        }

        // Check-in-only changes must also invalidate older copies of the form.
        if (!db.ChangeTracker.HasChanges()) return SessionEditOutcome.Saved;
        session.EditRevision++;
        interaction.Record(PageNames.History, InteractionActions.SessionEdited, now);
        return await CommitAsync(transaction, traceId, ct);
    }

    /// <summary>Prevents an older Journal tab from deleting a more recent correction.</summary>
    internal async Task<SessionEditOutcome> DeleteAsync(int id, int revision, string traceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginSessionChangeAsync(id, ct);
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (session is null) return Reject(SessionEditOutcome.NotFound, traceId);
        if (session.EditRevision != revision) return Reject(SessionEditOutcome.Conflict, traceId);

        db.Sessions.Remove(session);
        interaction.Record(PageNames.History, InteractionActions.SessionDeleted, now);
        return await CommitAsync(transaction, traceId, ct);
    }

    /// <summary>Reports a concurrent change instead of replaying a stale correction.</summary>
    private async Task<SessionEditOutcome> CommitAsync(IDbContextTransaction? transaction, string traceId, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Reject(SessionEditOutcome.Conflict, traceId);
        }
        return SessionEditOutcome.Saved;
    }

    /// <summary>A skipped reminder occupies the session note and can refer to only one goal.</summary>
    private static bool CanSkip(Session session) =>
        session.SkippedGoalId.HasValue || (session.GoalCheckIns.Count == 1 && string.IsNullOrEmpty(session.Notes));

    /// <summary>Records the outcome without logging any journal text.</summary>
    private SessionEditOutcome Reject(SessionEditOutcome outcome, string traceId)
    {
        logger.LogWarning("Rejected journal edit: {Outcome}. Trace {TraceId}.", outcome, traceId);
        return outcome;
    }
}
