using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;
using static TennisIntelligence.Tests.ConnectorTestHost;

namespace TennisIntelligence.Tests;

/// <summary>Exercises session corrections through the signed-in journal and its real forms.</summary>
public sealed class EditSessionTests
{
    /// <summary>Verifies a stale or invalid form cannot overwrite the saved visit.</summary>
    [Fact]
    public async Task InvalidAndStaleEdits_KeepTheDraftAndOriginalVisit()
    {
        await using var host = await StartWebAsync();
        using var logged = await SubmitAsync(host.Client, "/?handler=QuickLog", "/?handler=QuickLog",
            new() { ["QuickDuration"] = "30", ["QuickNote"] = "Before" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var hit = await db.Sessions.AsNoTracking().SingleAsync();
        var url = $"/EditSession/{hit.Id}";
        var original = await host.Client.GetStringAsync(url);
        var fields = EditFields(original, "601");
        fields["Edit.SessionNote"] = "Keep this draft";
        using var invalid = await SubmitAsync(host.Client, url, url, fields);
        var html = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("1 to 600 minutes", html);
        Assert.Contains("Keep this draft", html);
        Assert.Equal("Before", (await db.Sessions.AsNoTracking().SingleAsync()).Notes);

        var valid = EditFields(original, "45");
        valid["Edit.SessionNote"] = "Saved in the other tab";
        using var missingToken = await host.Client.PostAsync(url, new FormUrlEncodedContent(valid));
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        using var saved = await SubmitAsync(host.Client, url, url, valid);
        Assert.Contains("Session updated.", await saved.Content.ReadAsStringAsync());
        fields["Edit.DurationMinutes"] = "55";
        using var stale = await SubmitAsync(host.Client, url, url, fields);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var conflict = await stale.Content.ReadAsStringAsync();
        Assert.Contains("Reload session", conflict);
        Assert.Contains("Keep this draft", conflict);
        using var staleDelete = await SubmitAsync(host.Client, "/History", $"/History?handler=Delete&id={hit.Id}",
            new() { ["revision"] = fields["Edit.Revision"] });
        Assert.Contains("not deleted", await staleDelete.Content.ReadAsStringAsync());
        var current = await db.Sessions.AsNoTracking().SingleAsync();
        Assert.Equal(hit.Id, current.Id);
        Assert.Equal(45, current.DurationMinutes);
        Assert.Equal("Saved in the other tab", current.Notes);
        Assert.Single(await db.InteractionLogs.Where(l => l.Action == InteractionActions.SessionEdited).ToListAsync());
    }

    /// <summary>Verifies a draft stays visible if another tab clears the separate session note.</summary>
    [Fact]
    public async Task StaleSessionNote_RemainsAvailableToCopy()
    {
        await using var host = await StartWebAsync();
        using var focus = await SubmitAsync(host.Client, "/", "/?handler=Focus", new() { ["drillId"] = "serve" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = (await db.DevelopmentGoals.SingleAsync()).Id.ToString();
        using var logged = await SubmitAsync(host.Client, "/LogSession", "/LogSession", new()
        {
            ["Session.Date"] = "2026-09-10",
            ["Session.DurationMinutes"] = "45",
            ["Session.Notes"] = "Separate note",
            ["GoalCheckIns[0].GoalId"] = goal,
            ["GoalCheckIns[0].WorkedOnIt"] = "true",
            ["GoalCheckIns[0].HowItFelt"] = "Okay"
        });
        var url = $"/EditSession/{(await db.Sessions.SingleAsync()).Id}";
        var fields = EditFields(await host.Client.GetStringAsync(url), "45");
        fields["Edit.CheckIns[0].GoalId"] = goal;
        fields["Edit.CheckIns[0].Feeling"] = "Okay";
        fields["Edit.CheckIns[0].Note"] = "";
        using var cleared = await SubmitAsync(host.Client, url, url, fields);
        Assert.Contains("Session updated.", await cleared.Content.ReadAsStringAsync());
        fields["Edit.SessionNote"] = "Keep my draft";
        using var conflict = await SubmitAsync(host.Client, url, url, fields);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Matches("<textarea[^>]*name=\"Edit.SessionNote\"[^>]*>\\s*Keep my draft</textarea>",
            await conflict.Content.ReadAsStringAsync());
    }

    /// <summary>Verifies multiple goals, a separate note and unverified historical values survive a correction.</summary>
    [Fact]
    public async Task DetailedEntry_PreservesOtherCheckInsAndProvenance()
    {
        await using var host = await StartWebAsync();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var first = new DevelopmentGoal { Name = "Targets", CreatedAt = Now.AddDays(-2).UtcDateTime, Status = GoalStatuses.Completed };
        var second = new DevelopmentGoal { Name = "Recovery", CreatedAt = Now.UtcDateTime };
        var hit = new Session
        {
            Date = Now.AddDays(-1).UtcDateTime,
            CreatedAt = Now.UtcDateTime,
            DurationMinutes = 60,
            Notes = "Session context",
            MatchResult = "Won",
            SessionRating = 4,
            SessionType = "Practice",
            EnergyLevel = 5,
            SessionTypeSource = SessionValueSource.Unverified,
            EnergyLevelSource = SessionValueSource.Unverified,
            GoalCheckIns = [
                new() { Goal = first, Note = "Before", HowItFelt = "Okay" },
                new() { Goal = second, Note = "Leave alone", HowItFelt = "Struggled" }
            ]
        };
        db.Sessions.Add(hit);
        await db.SaveChangesAsync();
        var url = $"/EditSession/{hit.Id}";
        var form = await host.Client.GetStringAsync(url);
        Assert.Contains("Session context", form);
        Assert.DoesNotContain("value=\"Skipped\"", form);
        var fields = EditFields(form, "70");
        fields["Edit.SessionNote"] = "Updated context";
        fields["Edit.EnergyLevel"] = "10";
        fields["Edit.SessionType"] = "Match";
        fields["Edit.Date"] = "2026-09-01";
        var index = 0;
        foreach (var check in hit.GoalCheckIns.OrderBy(c => c.GoalId))
        {
            var prefix = $"Edit.CheckIns[{index++}]";
            fields[$"{prefix}.GoalId"] = check.GoalId.ToString();
            fields[$"{prefix}.Feeling"] = check.GoalId == first.Id ? "Clicked" : check.HowItFelt;
            fields[$"{prefix}.Note"] = check.GoalId == first.Id ? "Corrected" : check.Note!;
        }
        var skip = new Dictionary<string, string>(fields) { ["Edit.CheckIns[0].Feeling"] = "Skipped" };
        using var rejected = await SubmitAsync(host.Client, url, url, skip);
        Assert.Contains("valid feeling", await rejected.Content.ReadAsStringAsync());
        Assert.Equal(60, (await db.Sessions.AsNoTracking().SingleAsync()).DurationMinutes);
        using var saved = await SubmitAsync(host.Client, url, url, fields);
        Assert.Contains("Session updated.", await saved.Content.ReadAsStringAsync());
        var current = await db.Sessions.AsNoTracking().Include(s => s.GoalCheckIns).SingleAsync();
        Assert.Equal(hit.Id, current.Id);
        Assert.Equal(hit.Date, current.Date);
        Assert.Equal(hit.CreatedAt, current.CreatedAt);
        Assert.Equal("Updated context", current.Notes);
        Assert.Equal("Won", current.MatchResult);
        Assert.Equal(4, current.SessionRating);
        Assert.True(current.HasUnverifiedEnergy && current.HasUnverifiedSessionType);
        Assert.Equal(5, current.EnergyLevel);
        Assert.Equal("Practice", current.SessionType);
        Assert.Contains(current.GoalCheckIns, c => c.GoalId == first.Id && c.Note == "Corrected" && c.HowItFelt == "Clicked");
        Assert.Contains(current.GoalCheckIns, c => c.GoalId == second.Id && c.Note == "Leave alone" && c.HowItFelt == "Struggled");
        Assert.Contains("id=\"focusName\">Recovery", await host.Client.GetStringAsync("/"));
    }

    /// <summary>Verifies corrected journal minutes leave the linked workout and its local date intact.</summary>
    [Fact]
    public async Task PhoneSession_ChangesOnlyTheJournal()
    {
        await using var host = await StartWebAsync();
        host.Client.DefaultRequestHeaders.Add("Cookie", "TennisTimeZone=Asia%2FKolkata");
        await host.SeedAsync(Workout(1));
        using var recorded = await host.Client.PostAsJsonAsync("/api/connectors/session-log",
            new SessionLogRequest(1, 4, ["Serve"], "Footwork"));
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var hit = await db.Sessions.AsNoTracking().SingleAsync();
        var url = $"/EditSession/{hit.Id}";
        var form = await host.Client.GetStringAsync(url);
        Assert.Contains("10 Sep 2026", form);
        var fields = EditFields(form, "45");
        fields["Edit.ExternalWorkoutId"] = "2";
        fields["Edit.SessionNote"] = "Shorter court time";
        using var saved = await SubmitAsync(host.Client, url, url, fields);
        Assert.Contains("Session updated.", await saved.Content.ReadAsStringAsync());
        var journal = await db.Sessions.AsNoTracking().SingleAsync();
        Assert.Equal(45, journal.DurationMinutes);
        Assert.Equal(hit.Date, journal.Date);
        Assert.Equal(1, journal.ExternalWorkoutId);
        Assert.Null(journal.EnergyLevel);
        Assert.Null(journal.SessionType);
        var workouts = await host.Client.GetFromJsonAsync<WorkoutHistoryPage>("/api/connectors/workouts");
        Assert.Contains(workouts!.Workouts, w => w.WorkoutId == 1 && w.DurationMinutes == 60 && w.SessionId == hit.Id);
    }

    /// <summary>Verifies deletion in another tab leaves only the submitted draft and never restores the session.</summary>
    [Fact]
    public async Task DeletedSession_OffersOnlyTheUnsavedDraft()
    {
        await using var host = await StartWebAsync();
        using var logged = await SubmitAsync(host.Client, "/?handler=QuickLog", "/?handler=QuickLog",
            new() { ["QuickDuration"] = "30", ["QuickNote"] = "Saved text" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var id = (await db.Sessions.SingleAsync()).Id;
        var url = $"/EditSession/{id}";
        var fields = EditFields(await host.Client.GetStringAsync(url), "55");
        fields["Edit.SessionNote"] = "Unsaved <draft>";
        using var deleted = await SubmitAsync(host.Client, "/History", $"/History?handler=Delete&id={id}",
            new() { ["revision"] = fields["Edit.Revision"] });
        Assert.Contains("Session deleted.", await deleted.Content.ReadAsStringAsync());
        using var submitted = await SubmitAsync(host.Client, "/History", url, fields);
        Assert.Equal(HttpStatusCode.NotFound, submitted.StatusCode);
        var page = await submitted.Content.ReadAsStringAsync();
        Assert.Contains("Unsaved &lt;draft&gt;", page);
        Assert.Contains("Back to Journal", page);
        Assert.DoesNotContain("Saved text", page);
        Assert.DoesNotContain("Save changes", page);

        using var reopened = await host.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, reopened.StatusCode);
        var missing = await reopened.Content.ReadAsStringAsync();
        Assert.Contains("Back to Journal", missing);
        Assert.DoesNotContain("draft", missing);
        Assert.DoesNotContain("Saved text", missing);
        Assert.Empty(await db.Sessions.AsNoTracking().ToListAsync());
    }

    /// <summary>Verifies recovery cannot reset a corrected session to the revision held by an old form.</summary>
    [PostgresFact]
    public async Task Migration_ProtectsEditRevisionsOnRollback()
    {
        const string previous = "20261221065034_PlayerAccounts";
        await using var host = await StartWebAsync();
        using var logged = await SubmitAsync(host.Client, "/LogSession", "/LogSession",
            new() { ["Session.Date"] = "2026-09-10", ["Session.DurationMinutes"] = "30" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();
        var id = (await db.Sessions.SingleAsync()).Id;
        var url = $"/EditSession/{id}";
        var fields = EditFields(await host.Client.GetStringAsync(url), "45");
        using var corrected = await SubmitAsync(host.Client, url, url, fields);
        Assert.Contains("Session updated.", await corrected.Content.ReadAsStringAsync());
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Contains("session edit revisions", error.MessageText);
        await migrator.MigrateAsync();
        fields["Edit.DurationMinutes"] = "60";
        using var stale = await SubmitAsync(host.Client, url, url, fields);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var deleted = await SubmitAsync(host.Client, "/History", $"/History?handler=Delete&id={id}",
            new() { ["revision"] = fields["Edit.Revision"] });
        Assert.Contains("not deleted", await deleted.Content.ReadAsStringAsync());
        Assert.Equal(45, (await db.Sessions.AsNoTracking().SingleAsync()).DurationMinutes);
    }

    /// <summary>Verifies two simultaneous corrections to the same skipped drill commit exactly once.</summary>
    [PostgresFact]
    public async Task ConcurrentEdits_KeepOneCompleteCorrection()
    {
        var gate = new ConcurrentEdits();
        await using var host = await StartAsync(interceptor: gate);
        await SignInOwnerAsync(host.Client);
        using var focus = await SubmitAsync(host.Client, "/", "/?handler=Focus", new() { ["drillId"] = "serve" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = (await db.DevelopmentGoals.SingleAsync()).Id.ToString();
        using var logged = await SubmitAsync(host.Client, "/?handler=QuickLog", "/?handler=QuickLog",
            new() { ["QuickGoalId"] = goal, ["QuickFeeling"] = "Skipped", ["QuickDuration"] = "30" });
        var url = $"/EditSession/{(await db.Sessions.AsNoTracking().SingleAsync()).Id}";
        var form = await host.Client.GetStringAsync(url);
        var first = EditFields(form, "40");
        first["Edit.CheckIns[0].GoalId"] = goal;
        first["Edit.CheckIns[0].Feeling"] = "Okay";
        first["Edit.CheckIns[0].Note"] = "Forty";
        var second = new Dictionary<string, string>(first)
        {
            ["Edit.DurationMinutes"] = "50",
            ["Edit.CheckIns[0].Note"] = "Fifty"
        };
        gate.Enabled = true;
        var responses = await Task.WhenAll(SubmitAsync(host.Client, url, url, first), SubmitAsync(host.Client, url, url, second));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            var current = await db.Sessions.AsNoTracking().Include(s => s.GoalCheckIns).SingleAsync();
            var check = Assert.Single(current.GoalCheckIns);
            Assert.Null(current.SkippedGoalId);
            Assert.True((current.DurationMinutes, check.Note) is (40, "Forty") or (50, "Fifty"));
            Assert.Single(await db.InteractionLogs.Where(l => l.Action == InteractionActions.SessionEdited).ToListAsync());
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    /// <summary>Verifies an edit and a cascading delete cannot both win or leave a partial check-in.</summary>
    [PostgresFact]
    public async Task ConcurrentEditAndDelete_PreserveOneCompleteOutcome()
    {
        var gate = new ConcurrentEdits();
        await using var host = await StartAsync(interceptor: gate);
        await SignInOwnerAsync(host.Client);
        using var other = new HttpClient { BaseAddress = host.Client.BaseAddress };
        await SignInOwnerAsync(other);
        using var focus = await SubmitAsync(host.Client, "/", "/?handler=Focus", new() { ["drillId"] = "rally" });
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var goal = (await db.DevelopmentGoals.SingleAsync()).Id.ToString();
        using var logged = await SubmitAsync(host.Client, "/?handler=QuickLog", "/?handler=QuickLog",
            new() { ["QuickGoalId"] = goal, ["QuickFeeling"] = "Okay", ["QuickDuration"] = "30" });
        var id = (await db.Sessions.SingleAsync()).Id;
        var url = $"/EditSession/{id}";
        var fields = EditFields(await host.Client.GetStringAsync(url), "30");
        fields["Edit.CheckIns[0].GoalId"] = goal;
        fields["Edit.CheckIns[0].Feeling"] = "Clicked";
        fields["Edit.CheckIns[0].Note"] = "Correction";
        gate.Enabled = true;
        var edit = SubmitAsync(host.Client, url, url, fields);
        var delete = SubmitAsync(other, url, $"/History?handler=Delete&id={id}", new() { ["revision"] = fields["Edit.Revision"] });
        using var saved = await edit;
        using var removed = await delete;
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        if (saved.StatusCode == HttpStatusCode.OK)
        {
            Assert.Contains("not deleted", await removed.Content.ReadAsStringAsync());
            Assert.Equal("Correction", (await db.GoalCheckIns.AsNoTracking().SingleAsync()).Note);
        }
        else
        {
            Assert.Equal(HttpStatusCode.NotFound, saved.StatusCode);
            Assert.Contains("Correction", await saved.Content.ReadAsStringAsync());
            Assert.Contains("Session deleted.", await removed.Content.ReadAsStringAsync());
            Assert.Empty(await db.Sessions.AsNoTracking().ToListAsync());
            Assert.Empty(await db.GoalCheckIns.AsNoTracking().ToListAsync());
        }
        Assert.Single(await db.InteractionLogs.Where(l =>
            l.Action == InteractionActions.SessionEdited || l.Action == InteractionActions.SessionDeleted).ToListAsync());
    }

    /// <summary>Starts both real transactions before either can lock the session.</summary>
    private sealed class ConcurrentEdits : DbTransactionInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;
        internal bool Enabled { get; set; }

        /// <summary>Leaves database setup and fixture creation unblocked.</summary>
        public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection,
            TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            if (Enabled)
            {
                if (Interlocked.Increment(ref _count) == 2) _ready.TrySetResult();
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }
}
