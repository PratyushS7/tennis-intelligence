using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using static TennisIntelligence.Tests.ConnectorTestHost;

namespace TennisIntelligence.Tests;

/// <summary>Exercises interrupted saves through the signed-in Quick log form.</summary>
public sealed class QuickLogTests
{
    private const string Route = "/?handler=QuickLog";

    /// <summary>Verifies a lost confirmation can be retried without counting the practice twice.</summary>
    [Fact]
    public async Task LostConfirmation_RetryCountsOnceButNewVisitStillCounts()
    {
        var clock = new TestClock();
        await using var host = await StartWebAsync(timeProvider: clock);
        using var focus = await SubmitAsync(host.Client, "/", "/?handler=Focus", new() { ["drillId"] = "serve" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = await db.DevelopmentGoals.AsNoTracking().SingleAsync();
        var fields = new Dictionary<string, string>
        {
            ["QuickDuration"] = "45",
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickFeeling"] = "Okay",
            ["QuickNote"] = "  Aim deep  "
        };

        using var first = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        clock.UtcNow = clock.UtcNow.AddMinutes(5);
        using var retry = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Contains("Already saved", await retry.Content.ReadAsStringAsync());
        var journal = await host.Client.GetStringAsync("/History");
        Assert.Contains("1 session recorded", journal);
        Assert.Contains("45 min", journal);
        Assert.Contains("Aim deep", journal);
        Assert.Single(await db.GoalCheckIns.ToListAsync());
        Assert.Equal(Now, (await db.DevelopmentGoals.AsNoTracking().SingleAsync()).LastFocusedAt);
        Assert.Single(await db.InteractionLogs.Where(l => l.Action == InteractionActions.SessionLogged).ToListAsync());
        Assert.Single(await db.InteractionLogs.Where(l => l.Action == InteractionActions.GoalCheckInLogged).ToListAsync());

        fields.Remove("QuickLogId");
        fields.Remove("QuickLogDay");
        using var later = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        Assert.Contains("2 sessions &middot; 90 min on court", await later.Content.ReadAsStringAsync());
        Assert.Equal(2, await db.GoalCheckIns.CountAsync());
    }

    /// <summary>Verifies an interrupted Saturday practice stays out of Sunday's new week.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_AcrossLocalSundayKeepsTheFirstSubmissionDay(bool firstReachedServer)
    {
        var clock = new TestClock { UtcNow = new DateTimeOffset(2026, 9, 13, 6, 55, 0, TimeSpan.Zero) };
        await using var host = await StartWebAsync(timeProvider: clock);
        host.Client.DefaultRequestHeaders.Add("Cookie", "TennisTimeZone=America%2FLos_Angeles");
        using var profile = await SubmitAsync(host.Client, "/Profile", "/Profile", new()
        {
            ["Preferences.Level"] = "Beginner",
            ["Preferences.SessionsPerWeek"] = "2",
            ["Preferences.PracticeStyle"] = "Solo drills"
        });
        using var focus = await SubmitAsync(host.Client, "/", "/?handler=Focus", new() { ["drillId"] = "serve" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var fields = new Dictionary<string, string>
        {
            ["QuickDuration"] = "45",
            ["QuickGoalId"] = (await db.DevelopmentGoals.SingleAsync()).Id.ToString(),
            ["QuickFeeling"] = "Okay",
            ["QuickNote"] = "Saturday cue"
        };
        AddQuickLogFields(await host.Client.GetStringAsync(Route), fields);
        Assert.Equal("2026-09-12", fields["QuickLogDay"]);
        if (firstReachedServer)
        {
            using var first = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
            Assert.Contains("Session saved", await first.Content.ReadAsStringAsync());
        }

        clock.UtcNow = clock.UtcNow.AddMinutes(10);
        using var retry = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        var today = await retry.Content.ReadAsStringAsync();
        Assert.Contains("0 of 2 sessions", today);
        Assert.Contains("Saturday cue", today);
        Assert.Contains("Aim for the middle of the service box", today);
        var session = await db.Sessions.AsNoTracking().SingleAsync();
        Assert.Equal(new DateOnly(2026, 9, 12), DateOnly.FromDateTime(session.Date));
        Assert.Single(await db.GoalCheckIns.ToListAsync());
    }

    /// <summary>Verifies an open form from before receipts cannot accidentally insert a second visit.</summary>
    [Fact]
    public async Task QuickLog_OldPostActionOnlyRecoversTheDraft()
    {
        await using var host = await StartWebAsync();
        using var response = await SubmitAsync(host.Client, Route, Route,
            new() { ["QuickDuration"] = "45", ["QuickNote"] = "Copy this first" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var draft = await response.Content.ReadAsStringAsync();
        Assert.Contains("Copy this first", draft);
        Assert.Contains("Check Journal", draft);
        Assert.Contains("Your first hit goes here", await host.Client.GetStringAsync("/History"));
    }

    /// <summary>Verifies a corrected draft gets a receipt only after it passes validation and antiforgery.</summary>
    [Fact]
    public async Task QuickLog_InvalidSubmissionCanBeCorrectedAndRetried()
    {
        await using var host = await StartWebAsync();
        host.Client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        var fields = new Dictionary<string, string> { ["QuickDuration"] = "601", ["QuickNote"] = "Still here" };
        using var invalid = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Contains("1 to 600 minutes", await invalid.Content.ReadAsStringAsync());
        fields["QuickDuration"] = "30";
        var missing = new Dictionary<string, string>(fields);
        missing.Remove("QuickLogId");
        using var noId = await host.Client.PostAsync(QuickLogPost, new FormUrlEncodedContent(missing));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noId.StatusCode);
        foreach (var day in new[] { "2026-09-09", "2026-09-12" })
        {
            var wrongDay = new Dictionary<string, string>(fields) { ["QuickLogDay"] = day };
            using var rejected = await SubmitAsync(host.Client, Route, QuickLogPost, wrongDay);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            Assert.Contains("Detailed log", await rejected.Content.ReadAsStringAsync());
        }
        fields.Remove("__RequestVerificationToken");
        using var noToken = await host.Client.PostAsync(QuickLogPost, new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        Assert.Empty(await db.Sessions.ToListAsync());

        using var saved = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        using var retry = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        foreach (var response in new[] { saved, retry })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var receipt = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(fields["QuickLogId"], receipt.GetProperty("saved").GetString());
        }
        Assert.Equal("Still here", (await db.Sessions.SingleAsync()).Notes);
    }

    /// <summary>Verifies an old form cannot replace a correction or restore a deleted visit.</summary>
    [Fact]
    public async Task Retry_ChangedOrDeletedVisitKeepsTheDraftWithoutSaving()
    {
        await using var host = await StartWebAsync();
        var fields = new Dictionary<string, string> { ["QuickDuration"] = "45", ["QuickNote"] = "First" };
        using var saved = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        fields["QuickNote"] = "A different draft";
        using var mismatch = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Contains("A different draft", await mismatch.Content.ReadAsStringAsync());
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var visit = await db.Sessions.AsNoTracking().SingleAsync();
        Assert.Equal("First", visit.Notes);
        var url = $"/EditSession/{visit.Id}";
        using var corrected = await SubmitAsync(host.Client, url, url, EditFields(await host.Client.GetStringAsync(url), "60"));
        fields["QuickNote"] = "First";
        using var old = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        Assert.Equal(HttpStatusCode.Conflict, old.StatusCode);
        Assert.Equal(60, (await db.Sessions.AsNoTracking().SingleAsync()).DurationMinutes);
        var latest = EditFields(await host.Client.GetStringAsync(url), "60");
        using var deleted = await SubmitAsync(host.Client, "/History", $"/History?handler=Delete&id={visit.Id}",
            new() { ["revision"] = latest["Edit.Revision"] });
        using var replay = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Empty(await db.Sessions.AsNoTracking().ToListAsync());
    }

    /// <summary>Verifies concurrent double taps save one skipped drill and return the same confirmation.</summary>
    [PostgresFact]
    public async Task ConcurrentQuickLogs_CommitOnceAndConfirmBoth()
    {
        await using var host = await StartAsync(interceptor: new ConcurrentSessionSaves());
        await SignInOwnerAsync(host.Client);
        using var focus = await SubmitAsync(host.Client, "/", "/?handler=Focus", new() { ["drillId"] = "rally" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = await db.DevelopmentGoals.SingleAsync();
        host.Client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        var fields = new Dictionary<string, string>
        {
            ["QuickDuration"] = "40",
            ["QuickFeeling"] = "Skipped",
            ["QuickGoalId"] = goal.Id.ToString(),
            ["QuickNote"] = "Try it tomorrow"
        };
        AddQuickLogFields(await host.Client.GetStringAsync(Route), fields);
        var first = SubmitAsync(host.Client, Route, QuickLogPost, new(fields));
        var second = SubmitAsync(host.Client, Route, QuickLogPost, new(fields));
        using var a = await first;
        using var b = await second;
        foreach (var response in new[] { a, b })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var receipt = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(fields["QuickLogId"], receipt.GetProperty("saved").GetString());
        }
        var visit = await db.Sessions.AsNoTracking().SingleAsync();
        Assert.Equal(goal.Id, visit.SkippedGoalId);
        Assert.Equal("Try it tomorrow", visit.Notes);
        Assert.Empty(await db.GoalCheckIns.ToListAsync());
        Assert.Single(await db.InteractionLogs.Where(l => l.Action == InteractionActions.SessionLogged).ToListAsync());
    }

    /// <summary>Verifies a downgrade cannot remove the receipt for a deleted visit.</summary>
    [PostgresFact]
    public async Task Migration_ProtectsQuickLogReceipts()
    {
        const string previous = "20261222104905_SessionEditRevision";
        await using var host = await StartWebAsync();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();
        var fields = new Dictionary<string, string> { ["QuickDuration"] = "30" };
        using var saved = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        var id = (await db.Sessions.SingleAsync()).Id;
        using var deleted = await SubmitAsync(host.Client, "/History", $"/History?handler=Delete&id={id}",
            new() { ["revision"] = "0" });
        Assert.Contains("Session deleted.", await deleted.Content.ReadAsStringAsync());
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Contains("Quick log receipts", error.MessageText);
        await migrator.MigrateAsync();
        using var retry = await SubmitAsync(host.Client, Route, QuickLogPost, fields);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Empty(await db.Sessions.AsNoTracking().ToListAsync());
    }
}
