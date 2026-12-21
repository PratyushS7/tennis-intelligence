using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

namespace TennisIntelligence.Tests;

/// <summary>Verifies step guidance through the production service entry point.</summary>
public sealed class ActivityGuidanceServiceTests
{
    private static readonly DateOnly LatestDate = new(2026, 8, 27);
    private static readonly DateTimeOffset ExportedAt =
        new(2026, 8, 27, 7, 30, 0, TimeSpan.Zero);

    /// <summary>Verifies that absent positive step totals produce no card.</summary>
    [Fact]
    public async Task GetAsync_NoPositiveSteps_ReturnsEmpty()
    {
        await using var db = CreateDb();
        await AddDaysAsync(db, [(LatestDate, 0)]);

        var guidance = await new ActivityGuidanceService(db)
            .GetAsync(CancellationToken.None);

        Assert.False(guidance.HasData);
        Assert.Empty(guidance.Lines);
    }

    /// <summary>Verifies that sparse history asks for more data instead of guessing.</summary>
    [Fact]
    public async Task GetAsync_SparseHistory_BuildsBaseline()
    {
        await using var db = CreateDb();
        await AddDaysAsync(db, [(LatestDate, 9_500)]);

        var guidance = await new ActivityGuidanceService(db)
            .GetAsync(CancellationToken.None);

        Assert.True(guidance.HasData);
        Assert.Equal("Building your activity baseline", guidance.Headline);
        Assert.Contains(guidance.Lines, line => line.Contains("Keep syncing"));
    }

    /// <summary>Verifies that recent movement is classified against the earlier baseline.</summary>
    [Theory]
    [InlineData(8_000, "Activity is above your normal range")]
    [InlineData(5_000, "Activity is near your normal range")]
    [InlineData(3_000, "Activity is below your normal range")]
    public async Task GetAsync_CompleteHistory_ClassifiesRecentActivity(
        long recentSteps,
        string expectedHeadline)
    {
        await using var db = CreateDb();
        await AddHistoryAsync(
            db,
            baselineSteps: 5_000,
            recentSteps,
            latestSteps: 3_000);

        var guidance = await new ActivityGuidanceService(db)
            .GetAsync(CancellationToken.None);

        Assert.Equal(expectedHeadline, guidance.Headline);
        Assert.Contains(
            guidance.Lines,
            line => line.Contains($"{recentSteps:N0} steps/day"));
        Assert.Contains(
            guidance.Lines,
            line => line.Contains("baseline of 5,000/day"));
    }

    /// <summary>Verifies that the latest partial day is excluded from the recent average.</summary>
    [Fact]
    public async Task GetAsync_LatestPartialDay_DoesNotLowerRecentAverage()
    {
        await using var db = CreateDb();
        await AddHistoryAsync(
            db,
            baselineSteps: 5_000,
            recentSteps: 8_000,
            latestSteps: 250);

        var guidance = await new ActivityGuidanceService(db)
            .GetAsync(CancellationToken.None);

        Assert.Contains(
            guidance.Lines,
            line => line.Contains("Prior seven full days: 8,000 steps/day"));
    }

    /// <summary>Verifies that database cancellation reaches the caller.</summary>
    [Fact]
    public async Task GetAsync_Canceled_Throws()
    {
        await using var db = CreateDb();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new ActivityGuidanceService(db).GetAsync(cancellation.Token));
    }

    private static TennisDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<TennisDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TennisDbContext(options, PlayerScope.ForOwner());
    }

    private static async Task AddHistoryAsync(
        TennisDbContext db,
        long baselineSteps,
        long recentSteps,
        long latestSteps)
    {
        var days = Enumerable.Range(0, 36)
            .Select(index =>
            {
                var date = LatestDate.AddDays(index - 35);
                var steps = index switch
                {
                    35 => latestSteps,
                    >= 28 => recentSteps,
                    _ => baselineSteps
                };
                return (date, steps);
            })
            .ToList();

        await AddDaysAsync(db, days);
    }

    private static async Task AddDaysAsync(
        TennisDbContext db,
        IReadOnlyCollection<(DateOnly Date, long Steps)> days)
    {
        var batch = new ImportBatch
        {
            Source = "Test",
            FileName = "activity-guidance-test.json",
            SchemaVersion = 2,
            ExportedAt = ExportedAt,
            ImportedAt = ExportedAt,
            TotalRecords = days.Count,
            InsertedRecords = days.Count
        };
        db.ImportBatches.Add(batch);

        foreach (var (date, steps) in days)
        {
            db.ExternalDailySummaries.Add(new ExternalDailySummary
            {
                Source = "Test",
                SummaryDate = date,
                SourceExportedAt = ExportedAt,
                Steps = steps,
                LastImportBatch = batch,
                RawPayload = "{}"
            });
        }

        await db.SaveChangesAsync();
    }
}
