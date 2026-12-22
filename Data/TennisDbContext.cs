using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TennisIntelligence.Models;
using TennisIntelligence.Security;

namespace TennisIntelligence.Data;

/// <summary>Scopes the journal to a signed-in player and the legacy device data to its owner.</summary>
public sealed class TennisDbContext : DbContext
{
    private const string PlayerKey = "PlayerId";
    private readonly PlayerScope _player;
    internal Guid PlayerId => _player.Id;
    internal bool IsOwner => _player.IsOwner;

    /// <summary>The connector binds its scope after checking the device key, not when DI creates the context.</summary>
    public TennisDbContext(DbContextOptions<TennisDbContext> options, PlayerScope player) : base(options)
    {
        _player = player;
        SavingChanges += (_, _) => ApplyOwnership();
    }

    internal DbSet<PlayerAccount> Players => Set<PlayerAccount>();
    internal DbSet<PlayerInvitation> Invitations => Set<PlayerInvitation>();
    internal DbSet<QuickLogReceipt> QuickLogReceipts => Set<QuickLogReceipt>();

    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<InteractionLog> InteractionLogs => Set<InteractionLog>();
    public DbSet<DevelopmentGoal> DevelopmentGoals => Set<DevelopmentGoal>();
    public DbSet<GoalCheckIn> GoalCheckIns => Set<GoalCheckIn>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ExternalWorkout> ExternalWorkouts => Set<ExternalWorkout>();
    public DbSet<ExternalDailySummary> ExternalDailySummaries => Set<ExternalDailySummary>();
    public DbSet<ExternalBodyMeasurement> ExternalBodyMeasurements => Set<ExternalBodyMeasurement>();
    public DbSet<CoachChatEntry> CoachChatEntries => Set<CoachChatEntry>();
    public DbSet<DiagnosticBatch> DiagnosticBatches => Set<DiagnosticBatch>();

    /// <summary>Serializes both goal forms for one player without locking other journals.</summary>
    internal Task<IDbContextTransaction?> BeginGoalCreationAsync(CancellationToken ct) =>
        BeginLockedAsync($"""SELECT 1 FROM "Players" WHERE "Id" = {PlayerId} FOR UPDATE""", ct);

    /// <summary>Edits and cascading deletes lock the same player's visit before touching its check-ins.</summary>
    internal Task<IDbContextTransaction?> BeginSessionChangeAsync(int id, CancellationToken ct) =>
        BeginLockedAsync($"""SELECT 1 FROM "Sessions" WHERE "PlayerId" = {PlayerId} AND "Id" = {id} FOR UPDATE""", ct);

    /// <summary>Transfers the transaction to the caller only after acquiring the row lock.</summary>
    private async Task<IDbContextTransaction?> BeginLockedAsync(FormattableString query, CancellationToken ct)
    {
        if (!Database.IsRelational()) return null;

        var transaction = await Database.BeginTransactionAsync(ct);
        try
        {
            await Database.ExecuteSqlInterpolatedAsync(query, ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>Assigns new rows to the current player and rejects changes to existing ownership.</summary>
    private void ApplyOwnership()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            if (entry.Metadata.FindProperty(PlayerKey) is not null)
            {
                var key = entry.Property(PlayerKey);
                if (PlayerId == Guid.Empty)
                    throw new UnauthorizedAccessException("A player is required to save a journal entry.");
                if (entry.State == EntityState.Added)
                    key.CurrentValue = PlayerId;
                else if (key.IsModified || !Equals(key.CurrentValue, PlayerId) || !Equals(key.OriginalValue, PlayerId))
                    throw new UnauthorizedAccessException("A journal entry cannot change owners.");
            }
            if (!IsOwner && entry.Entity is ImportBatch or ExternalWorkout or ExternalDailySummary
                or ExternalBodyMeasurement or DiagnosticBatch or Session { ExternalWorkoutId: not null })
                throw new UnauthorizedAccessException("Only the paired owner can write device data.");
        }
    }

    /// <summary>PlayerId is never accepted from a form or returned as part of the domain model.</summary>
    private void ScopeToPlayer<TEntity>(ModelBuilder modelBuilder) where TEntity : class
    {
        var entity = modelBuilder.Entity<TEntity>();
        entity.Property<Guid>(PlayerKey).ValueGeneratedNever().IsConcurrencyToken();
        entity.HasOne<PlayerAccount>().WithMany().HasForeignKey(PlayerKey).OnDelete(DeleteBehavior.Restrict);
        entity.HasQueryFilter(e => PlayerId != Guid.Empty && EF.Property<Guid>(e, PlayerKey) == PlayerId);
    }

    /// <summary>Enforces same-player links even when a check-in references an existing goal by ID.</summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PlayerAccount>(entity =>
        {
            entity.HasIndex(p => p.Username).IsUnique();
            entity.HasData(new PlayerAccount { Id = PlayerAccount.OwnerId, Username = PlayerAccount.OwnerName });
            entity.HasQueryFilter(p => p.Id == PlayerId);
        });
        modelBuilder.Entity<PlayerInvitation>();
        ScopeToPlayer<Session>(modelBuilder);
        ScopeToPlayer<QuickLogReceipt>(modelBuilder);
        ScopeToPlayer<DevelopmentGoal>(modelBuilder);
        ScopeToPlayer<GoalCheckIn>(modelBuilder);
        ScopeToPlayer<CoachChatEntry>(modelBuilder);
        ScopeToPlayer<InteractionLog>(modelBuilder);
        modelBuilder.Entity<ImportBatch>().HasQueryFilter(_ => IsOwner);
        modelBuilder.Entity<ExternalWorkout>().HasQueryFilter(_ => IsOwner);
        modelBuilder.Entity<ExternalDailySummary>().HasQueryFilter(_ => IsOwner);
        modelBuilder.Entity<ExternalBodyMeasurement>().HasQueryFilter(_ => IsOwner);
        modelBuilder.Entity<DiagnosticBatch>().HasQueryFilter(_ => IsOwner);

        modelBuilder.Entity<QuickLogReceipt>(entity =>
        {
            entity.HasKey(PlayerKey, nameof(QuickLogReceipt.Id));
            entity.HasOne(r => r.Session).WithOne()
                .HasForeignKey<Session>(PlayerKey, nameof(Session.QuickLogId))
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Session>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EditRevision).IsConcurrencyToken();
            entity.Property(e => e.QuickLogId);
            entity.Property(e => e.Date).IsRequired();
            entity.Property(e => e.BreakdownAreas).HasMaxLength(500);
            entity.Property(e => e.BreakdownReasons).HasMaxLength(500);
            entity.Property(e => e.FocusArea).HasMaxLength(200);
            entity.Property(e => e.Notes).HasMaxLength(2000);
            entity.Property(e => e.BodyFeel).HasMaxLength(20);

            entity.Ignore(e => e.BreakdownAreaList);
            entity.Ignore(e => e.BreakdownReasonList);
            entity.Ignore(e => e.ReportedEnergyLevel);
            entity.Ignore(e => e.ReportedSessionType);
            entity.Ignore(e => e.HasUnverifiedEnergy);
            entity.Ignore(e => e.HasUnverifiedSessionType);
            entity.Ignore(e => e.EnergyLabel);
            entity.Ignore(e => e.SessionTypeLabel);

            // Unique over non-null values only, so a workout cannot be logged twice by any path
            // while hand-written sessions stay unlinked.
            entity.HasIndex(e => e.ExternalWorkoutId)
                  .IsUnique()
                  .HasFilter("\"ExternalWorkoutId\" IS NOT NULL");
            entity.HasOne(e => e.ExternalWorkout)
                  .WithMany()
                  .HasForeignKey(e => e.ExternalWorkoutId)
                  .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.SkippedGoal)
                  .WithMany()
                  .HasForeignKey(PlayerKey, nameof(Session.SkippedGoalId))
                  .HasPrincipalKey(PlayerKey, nameof(DevelopmentGoal.Id))
                  .OnDelete(DeleteBehavior.Restrict);
            entity.ToTable("Sessions", table => table.HasCheckConstraint("CK_Sessions_OwnerWorkout",
                $"\"ExternalWorkoutId\" IS NULL OR \"PlayerId\" = '{PlayerAccount.OwnerId}'"));
        });

        modelBuilder.Entity<InteractionLog>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Timestamp);
            entity.HasIndex(e => new { e.Action, e.Timestamp });
        });

        modelBuilder.Entity<DevelopmentGoal>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Status);
            entity.HasMany(e => e.CheckIns)
                  .WithOne(c => c.Goal)
                  .HasForeignKey(PlayerKey, nameof(GoalCheckIn.GoalId))
                  .HasPrincipalKey(PlayerKey, nameof(DevelopmentGoal.Id))
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GoalCheckIn>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.GoalId, e.SessionId }).IsUnique();
            entity.HasOne(e => e.Session)
                  .WithMany(s => s.GoalCheckIns)
                  .HasForeignKey(PlayerKey, nameof(GoalCheckIn.SessionId))
                  .HasPrincipalKey(PlayerKey, nameof(Session.Id))
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ImportBatch>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ImportedAt);
        });

        modelBuilder.Entity<ExternalWorkout>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.Source, e.SourceRecordId }).IsUnique();
            entity.HasIndex(e => e.StartedAt);
            entity.Property(e => e.DistanceMeters).HasPrecision(12, 2);
            entity.Property(e => e.CaloriesKcal).HasPrecision(10, 2);
            entity.Property(e => e.HeartRateSamples).HasColumnType("jsonb");
            entity.Property(e => e.RawPayload).HasColumnType("jsonb");
            entity.HasOne(e => e.LastImportBatch)
                  .WithMany()
                  .HasForeignKey(e => e.LastImportBatchId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExternalDailySummary>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.Source, e.SummaryDate }).IsUnique();
            entity.Property(e => e.ActiveCaloriesKcal).HasPrecision(10, 2);
            entity.Property(e => e.TotalCaloriesKcal).HasPrecision(10, 2);
            entity.Property(e => e.DistanceMeters).HasPrecision(12, 2);
            entity.Property(e => e.HeartRateVariabilityRmssdMs).HasPrecision(8, 2);
            entity.Property(e => e.OxygenSaturationPercent).HasPrecision(5, 2);
            entity.Property(e => e.Vo2MaxMlPerKgPerMin).HasPrecision(5, 2);
            entity.Property(e => e.RawPayload).HasColumnType("jsonb");
            entity.HasOne(e => e.LastImportBatch)
                  .WithMany()
                  .HasForeignKey(e => e.LastImportBatchId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExternalBodyMeasurement>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.Source, e.SourceRecordId }).IsUnique();
            entity.HasIndex(e => e.MeasuredAt);
            entity.Property(e => e.WeightKg).HasPrecision(8, 3);
            entity.Property(e => e.BodyFatPercent).HasPrecision(5, 2);
            entity.Property(e => e.RawPayload).HasColumnType("jsonb");
            entity.HasOne(e => e.LastImportBatch)
                  .WithMany()
                  .HasForeignKey(e => e.LastImportBatchId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CoachChatEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Timestamp);
        });

        modelBuilder.Entity<DiagnosticBatch>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.BatchId).IsUnique();
            entity.HasIndex(e => new { e.ReceivedAt, e.Id });
            entity.Property(e => e.Payload).IsRequired();
            entity.ToTable("DiagnosticBatches", table =>
            {
                table.HasCheckConstraint("CK_DiagnosticBatches_PayloadSize",
                    "octet_length(\"Payload\") <= 65536");
                table.HasCheckConstraint("CK_DiagnosticBatches_EventCount",
                    "\"EventCount\" BETWEEN 1 AND 100");
            });
        });
    }
}
