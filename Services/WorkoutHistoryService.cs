using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;

namespace TennisIntelligence.Services;

/// <summary>A finished tennis workout that can be linked to a local video.</summary>
public sealed record WorkoutHistoryItem(
    int WorkoutId, DateTimeOffset StartedAt, int DurationMinutes, int? SessionId);

/// <summary>A bounded page of workouts, including those with saved feedback.</summary>
public sealed record WorkoutHistoryPage(IReadOnlyList<WorkoutHistoryItem> Workouts, int? NextOffset);

/// <summary>Provides workout identity without loading sensor data or receiving video files.</summary>
public sealed class WorkoutHistoryService
{
    private const int PageSize = 20;
    private readonly TennisDbContext _db;

    /// <summary>Reads the existing workout and feedback records.</summary>
    public WorkoutHistoryService(TennisDbContext db) => _db = db;

    /// <summary>Lists finished tennis workouts regardless of feedback or reminder age.</summary>
    public async Task<WorkoutHistoryPage> GetAsync(int offset, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        var rows = await _db.ExternalWorkouts.AsNoTracking()
            .Where(w => w.ActivityType.ToLower().Contains("tennis") && w.EndedAt <= now)
            .OrderByDescending(w => w.StartedAt)
            .ThenByDescending(w => w.Id)
            .Skip(offset)
            .Take(PageSize + 1)
            .Select(w => new
            {
                w.Id,
                w.StartedAt,
                w.EndedAt,
                SessionId = _db.Sessions.Where(s => s.ExternalWorkoutId == w.Id)
                    .Select(s => (int?)s.Id).FirstOrDefault()
            })
            .ToListAsync(ct);

        int? nextOffset = rows.Count > PageSize ? offset + PageSize : null;
        if (nextOffset is not null) rows.RemoveAt(PageSize);

        var workouts = new List<WorkoutHistoryItem>(rows.Count);
        foreach (var row in rows)
        {
            workouts.Add(new WorkoutHistoryItem(
                row.Id, row.StartedAt,
                (int)Math.Round((row.EndedAt - row.StartedAt).TotalMinutes), row.SessionId));
        }

        return new WorkoutHistoryPage(workouts, nextOffset);
    }
}
