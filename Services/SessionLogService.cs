using Microsoft.EntityFrameworkCore;
using Npgsql;
using TennisIntelligence.Data;
using TennisIntelligence.Models;

namespace TennisIntelligence.Services;

/// <summary>A finished tennis session the watch recorded but nothing has been said about yet.</summary>
public sealed record PendingSessionLog(
    int WorkoutId,
    DateTimeOffset StartedAt,
    int DurationMinutes,
    int? AverageHeartRateBpm,
    int? MaxHeartRateBpm,
    string? Character,
    IReadOnlyList<string> BreakdownAreaOptions,
    IReadOnlyList<string> RatingEmojis);

/// <summary>What the phone collected in three taps.</summary>
public sealed record SessionLogRequest(
    int WorkoutId,
    int? Rating,
    IReadOnlyList<string>? BreakdownAreas,
    string? FocusArea);

public enum SessionLogOutcome
{
    Created,
    WorkoutNotFound,
    AlreadyLogged,
    InvalidRating,
    InvalidWorkoutId
}

public sealed record SessionLogResult(SessionLogOutcome Outcome, int? SessionId = null);

/// <summary>A page of finished tennis workouts still available for feedback.</summary>
public sealed record SessionLogPage(IReadOnlyList<PendingSessionLog> Sessions, int? NextOffset);

/// <summary>
/// Turns a wearable workout into a logged session. The watch already knows when it happened and
/// how long it lasted, so only what it cannot measure is asked for.
/// </summary>
public sealed class SessionLogService
{
    /// <summary>Older sessions are not worth prompting about; the detail has gone by then.</summary>
    private static readonly TimeSpan PromptWindow = TimeSpan.FromDays(7);
    private const int PageSize = 20;

    private readonly TennisDbContext _db;
    private readonly TrainingLoadService _trainingLoad;
    private readonly ILogger<SessionLogService> _logger;

    /// <summary>Uses stored workouts and the shared training analysis to collect feedback.</summary>
    public SessionLogService(
        TennisDbContext db,
        TrainingLoadService trainingLoad,
        ILogger<SessionLogService> logger)
    {
        _db = db;
        _trainingLoad = trainingLoad;
        _logger = logger;
    }

    /// <summary>Offers the newest eligible workout within the automatic reminder window.</summary>
    public async Task<PendingSessionLog?> GetPendingAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var cutoff = now - PromptWindow;

        var candidate = await UnloggedWorkouts(now)
            .Where(w => w.StartedAt >= cutoff)
            .OrderByDescending(w => w.StartedAt)
            .ThenByDescending(w => w.Id)
            .Select(w => new SessionLogWorkout(
                w.Id, w.StartedAt, w.EndedAt, w.AverageHeartRateBpm, w.MaxHeartRateBpm))
            .FirstOrDefaultAsync(ct);

        if (candidate is null) return null;

        return (await DescribeAsync([candidate], ct))[0];
    }

    /// <summary>Manual selection has no reminder cutoff; only one bounded page is loaded.</summary>
    public async Task<SessionLogPage> GetOptionsAsync(int offset, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        var candidates = await UnloggedWorkouts(now)
            .OrderByDescending(w => w.StartedAt)
            .ThenByDescending(w => w.Id)
            .Skip(offset)
            .Take(PageSize + 1)
            .Select(w => new SessionLogWorkout(
                w.Id, w.StartedAt, w.EndedAt, w.AverageHeartRateBpm, w.MaxHeartRateBpm))
            .ToListAsync(ct);

        int? nextOffset = candidates.Count > PageSize ? offset + PageSize : null;
        if (nextOffset is not null) candidates.RemoveAt(PageSize);

        return new SessionLogPage(await DescribeAsync(candidates, ct), nextOffset);
    }

    /// <summary>Saves feedback once for a finished tennis workout, regardless of reminder age.</summary>
    public async Task<SessionLogResult> LogAsync(SessionLogRequest request, DateTimeOffset now, CancellationToken ct = default)
    {
        if (Validate(request) is { } invalid) return Reject(request.WorkoutId, invalid);

        var workout = await _db.ExternalWorkouts
            .AsNoTracking()
            .Where(w => w.Id == request.WorkoutId
                        && w.ActivityType.ToLower().Contains("tennis")
                        && w.EndedAt <= now)
            .Select(w => new { w.Id, w.StartedAt, w.EndedAt })
            .FirstOrDefaultAsync(ct);

        if (workout is null) return Reject(request.WorkoutId, SessionLogOutcome.WorkoutNotFound);

        var existingId = await GetSessionIdAsync(workout.Id, ct);
        if (existingId is not null)
            return Reject(workout.Id, SessionLogOutcome.AlreadyLogged, existingId);

        // Only areas the rest of the app understands are stored, so unknown chips from an older
        // build cannot pollute the breakdown counts the coach reads.
        var areas = (request.BreakdownAreas ?? [])
            .Where(SessionVocabulary.IsKnownBreakdownArea)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var focus = SessionVocabulary.IsKnownBreakdownArea(request.FocusArea ?? string.Empty)
            ? request.FocusArea
            : null;

        var session = new Session
        {
            Date = workout.StartedAt.UtcDateTime.Date,
            DurationMinutes = Math.Clamp((int)Math.Round((workout.EndedAt - workout.StartedAt).TotalMinutes), 1, 600),
            EnergyLevel = 5,
            SessionType = "Practice",
            SessionRating = request.Rating,
            BreakdownAreas = string.Join(",", areas),
            BreakdownReasons = string.Empty,
            FocusArea = focus,
            Notes = string.Empty,
            ExternalWorkoutId = workout.Id,
            CreatedAt = now.UtcDateTime
        };

        _db.Sessions.Add(session);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: "IX_Sessions_ExternalWorkoutId"
               })
        {
            _db.Entry(session).State = EntityState.Detached;
            existingId = await GetSessionIdAsync(workout.Id, ct);
            if (existingId is null) throw;
            return Reject(workout.Id, SessionLogOutcome.AlreadyLogged, existingId);
        }

        _logger.LogInformation("Saved session {SessionId} for workout {WorkoutId}.", session.Id, workout.Id);
        return new SessionLogResult(SessionLogOutcome.Created, session.Id);
    }

    /// <summary>Validates the feedback payload before looking up a workout or authorizing it.</summary>
    public static SessionLogOutcome? Validate(SessionLogRequest request) =>
        request.WorkoutId <= 0 ? SessionLogOutcome.InvalidWorkoutId :
        request.Rating is not null and (< 1 or > 5) ? SessionLogOutcome.InvalidRating : null;

    /// <summary>Uses the same eligibility rules for reminders and manual selection.</summary>
    private IQueryable<ExternalWorkout> UnloggedWorkouts(DateTimeOffset now) =>
        _db.ExternalWorkouts.AsNoTracking()
            .Where(w => w.ActivityType.ToLower().Contains("tennis")
                        && w.EndedAt <= now
                        && !_db.Sessions.Any(s => s.ExternalWorkoutId == w.Id));

    /// <summary>Shares the training card's character and vocabulary with both feedback entry points.</summary>
    private async Task<IReadOnlyList<PendingSessionLog>> DescribeAsync(
        IReadOnlyList<SessionLogWorkout> workouts, CancellationToken ct)
    {
        if (workouts.Count == 0) return [];

        var report = await _trainingLoad.GetReportAsync(ct);
        var sessions = new List<PendingSessionLog>(workouts.Count);
        foreach (var workout in workouts)
        {
            var character = report.Workouts.FirstOrDefault(w => w.Id == workout.Id)?.Analysis.Character;
            sessions.Add(new PendingSessionLog(
                workout.Id,
                workout.StartedAt,
                (int)Math.Round((workout.EndedAt - workout.StartedAt).TotalMinutes),
                workout.AverageHeartRateBpm,
                workout.MaxHeartRateBpm,
                character is null or SessionCharacter.Unknown ? null : character.ToString(),
                SessionVocabulary.BreakdownAreas,
                SessionVocabulary.RatingEmojis));
        }
        return sessions;
    }

    /// <summary>Returns the saved identity so a repeated submission can be explained accurately.</summary>
    private Task<int?> GetSessionIdAsync(int workoutId, CancellationToken ct) =>
        _db.Sessions.AsNoTracking()
            .Where(s => s.ExternalWorkoutId == workoutId)
            .Select(s => (int?)s.Id)
            .SingleOrDefaultAsync(ct);

    /// <summary>Records a rejection without including the user's feedback.</summary>
    private SessionLogResult Reject(int workoutId, SessionLogOutcome outcome, int? sessionId = null)
    {
        _logger.LogWarning("Rejected session log for workout {WorkoutId}: {Outcome}.", workoutId, outcome);
        return new SessionLogResult(outcome, sessionId);
    }

    /// <summary>Loads feedback metadata without fetching the workout's raw sensor payload.</summary>
    private sealed record SessionLogWorkout(
        int Id, DateTimeOffset StartedAt, DateTimeOffset EndedAt,
        int? AverageHeartRateBpm, int? MaxHeartRateBpm);
}
