using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace TennisIntelligence.Models;

/// <summary>Distinguishes supplied feedback from missing or ambiguous stored values.</summary>
public enum SessionValueSource
{
    NotReported = 0,
    UserReported = 1,
    Unverified = 2
}

public sealed class Session
{
    [BindNever]
    public int Id { get; set; }

    internal int EditRevision { get; set; }
    internal Guid? QuickLogId { get; set; }

    [Required]
    public DateTime Date { get; set; } = DateTime.Today;

    [Range(1, 600)]
    public int DurationMinutes { get; set; }

    [Range(0, 10)]
    public int? EnergyLevel { get; set; }

    public SessionValueSource EnergyLevelSource { get; set; }

    // Before/After energy: Fresh, Normal, Tired / Still had gas, Just right, Completely gassed
    public string? EnergyBefore { get; set; }
    public string? EnergyAfter { get; set; }

    // Match format: Singles, Doubles
    public string? MatchFormat { get; set; }

    // Body feel (v2 simplified body check)
    public string? BodyFeel { get; set; }  // Good, Okay, Sore

    // Legacy pain tracking (nullable — v2 deprioritizes these)
    [Range(1, 10)]
    public int? ElbowPain { get; set; }

    [Range(1, 10)]
    public int? ShoulderTightness { get; set; }

    // Comma-separated: Forehand, Backhand, Footwork, Serve, Fitness
    public string BreakdownAreas { get; set; } = string.Empty;

    // Comma-separated: Late to ball, Poor timing, Bad decision, Low energy
    public string BreakdownReasons { get; set; } = string.Empty;

    // Focus tracking
    public string? FocusArea { get; set; }
    public bool? FocusAchieved { get; set; }

    public string? Notes { get; set; }

    // Session rating (1-5 emoji scale: 😫😕😐🙂🔥)
    [Range(1, 5)]
    public int? SessionRating { get; set; }

    // Session type: Practice, Match, Drill, Hitting
    public string? SessionType { get; set; }
    public SessionValueSource SessionTypeSource { get; set; }

    // Match context (optional, for richer AI coaching)
    public string? OpponentLevel { get; set; }   // Below me, Similar, Above me
    public string? PlayStyle { get; set; }        // Aggressive, Defensive, All-Court, Counter-Puncher
    public string? MentalState { get; set; }      // Confident, Neutral, Frustrated, Choked
    public string? MatchResult { get; set; }      // Won, Lost, N/A

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The wearable workout this session describes, when it was logged from the phone.</summary>
    public int? ExternalWorkoutId { get; set; }
    [BindNever]
    public ExternalWorkout? ExternalWorkout { get; set; }

    [BindNever]
    public List<GoalCheckIn> GoalCheckIns { get; set; } = [];

    // Skipping a planned goal is not a check-in or a negative rating.
    [BindNever]
    public int? SkippedGoalId { get; internal set; }
    [BindNever]
    public DevelopmentGoal? SkippedGoal { get; internal set; }

    // Helper properties (not mapped)
    public int? ReportedEnergyLevel => EnergyLevelSource == SessionValueSource.UserReported ? EnergyLevel : null;
    public string? ReportedSessionType => SessionTypeSource == SessionValueSource.UserReported ? SessionType : null;
    public bool HasUnverifiedEnergy => EnergyLevel.HasValue && !ReportedEnergyLevel.HasValue;
    public bool HasUnverifiedSessionType => !string.IsNullOrEmpty(SessionType) && ReportedSessionType is null;
    public string EnergyLabel => EnergyLevel is null ? "Not reported"
        : HasUnverifiedEnergy ? $"Unverified ({EnergyLevel}/10)" : $"{EnergyLevel}/10";
    public string SessionTypeLabel => string.IsNullOrEmpty(SessionType) ? "Not reported"
        : HasUnverifiedSessionType ? $"{SessionType} (unverified)" : SessionType;

    public List<string> BreakdownAreaList =>
        string.IsNullOrEmpty(BreakdownAreas) ? [] : BreakdownAreas.Split(',').ToList();

    public List<string> BreakdownReasonList =>
        string.IsNullOrEmpty(BreakdownReasons) ? [] : BreakdownReasons.Split(',').ToList();
}

/// <summary>Retains just the form identity after deletion so a late retry cannot recreate a visit.</summary>
internal sealed class QuickLogReceipt
{
    public required Guid Id { get; init; }
    public Session? Session { get; init; }
}
