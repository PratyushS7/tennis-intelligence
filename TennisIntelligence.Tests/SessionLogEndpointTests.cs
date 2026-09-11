using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TennisIntelligence.Connectors;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Tests;

/// <summary>Verifies manual feedback through the real HTTP routes, authorization, and database writes.</summary>
public sealed class SessionLogEndpointTests
{
    private const string OptionsRoute = "/api/connectors/session-log-options";
    private const string SaveRoute = "/api/connectors/session-log";
    private const string PendingRoute = "/api/connectors/pending-log";

    /// <summary>Verifies that an expired reminder remains manually selectable and saves the supplied feedback.</summary>
    [Fact]
    public async Task PastSession_SelectAndSave_PersistsFeedbackAndRemovesOption()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var workout = ConnectorTestHost.Workout(1, 30);
        await host.SeedAsync(workout);

        var pending = await host.Client.GetFromJsonAsync<ConnectorPendingLogResponse>(PendingRoute);
        Assert.NotNull(pending);
        Assert.False(pending.HasPending);
        Assert.Null(pending.Pending);

        var page = await host.Client.GetFromJsonAsync<SessionLogPage>(OptionsRoute);
        Assert.NotNull(page);
        var option = Assert.Single(page.Sessions);
        Assert.Equal(workout.Id, option.WorkoutId);
        Assert.Equal(workout.StartedAt, option.StartedAt);
        Assert.Contains("Serve", option.BreakdownAreaOptions);
        Assert.Equal(5, option.RatingEmojis.Count);
        Assert.Null(page.NextOffset);

        using var response = await host.Client.PostAsJsonAsync(SaveRoute,
            new SessionLogRequest(option.WorkoutId, 4, ["Serve", "Serve", "Unknown"], "Footwork"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var sessionId = body.GetProperty("sessionId").GetInt32();

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var saved = await db.Sessions.SingleAsync();
        Assert.Equal(sessionId, saved.Id);
        Assert.Equal(workout.Id, saved.ExternalWorkoutId);
        Assert.Equal(4, saved.SessionRating);
        Assert.Equal("Serve", saved.BreakdownAreas);
        Assert.Equal("Footwork", saved.FocusArea);
        Assert.Equal(workout.StartedAt.UtcDateTime.Date, saved.Date);
        Assert.Equal(ConnectorTestHost.Now.UtcDateTime, saved.CreatedAt);
        Assert.Equal(60, saved.DurationMinutes);
        Assert.Null(saved.EnergyLevel);
        Assert.Null(saved.SessionType);
        Assert.Equal(SessionValueSource.NotReported, saved.EnergyLevelSource);
        Assert.Equal(SessionValueSource.NotReported, saved.SessionTypeSource);

        page = await host.Client.GetFromJsonAsync<SessionLogPage>(OptionsRoute);
        Assert.NotNull(page);
        Assert.Empty(page.Sessions);
    }

    /// <summary>Verifies bounded, stable pages exclude runs and workouts that have not finished.</summary>
    [Fact]
    public async Task Options_MultiplePages_ReturnEveryEligibleWorkoutOnce()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var workouts = Enumerable.Range(1, 43)
            .Select(id => ConnectorTestHost.Workout(id, 10)).ToArray();
        var unfinished = ConnectorTestHost.Workout(102, 0);
        unfinished.EndedAt = ConnectorTestHost.Now.AddHours(1);
        await host.SeedAsync([.. workouts, ConnectorTestHost.Workout(100, 1, "Running"),
            ConnectorTestHost.Workout(101, -1), unfinished]);

        var collected = new List<int>();
        int? offset = 0;
        do
        {
            var page = await host.Client.GetFromJsonAsync<SessionLogPage>($"{OptionsRoute}?offset={offset}");
            Assert.NotNull(page);
            Assert.InRange(page.Sessions.Count, 1, 20);
            Assert.Equal(page.Sessions.Select(s => s.WorkoutId).OrderDescending(),
                page.Sessions.Select(s => s.WorkoutId));
            collected.AddRange(page.Sessions.Select(s => s.WorkoutId));
            Assert.Equal(collected.Count < 43 ? collected.Count : (int?)null, page.NextOffset);
            offset = page.NextOffset;
        } while (offset is not null);

        Assert.Equal(Enumerable.Range(1, 43).Reverse(), collected);
        Assert.Equal(43, collected.Distinct().Count());
    }

    /// <summary>Verifies an automatic reminder uses the clock and excludes finished-but-expired and ongoing workouts.</summary>
    [Fact]
    public async Task Pending_UsesReminderWindowAndFinishedWorkouts()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var ongoing = ConnectorTestHost.Workout(3, 0);
        ongoing.EndedAt = ConnectorTestHost.Now.AddHours(1);
        await host.SeedAsync(ConnectorTestHost.Workout(1, 30), ConnectorTestHost.Workout(2), ongoing);

        var pending = await host.Client.GetFromJsonAsync<ConnectorPendingLogResponse>(PendingRoute);
        Assert.NotNull(pending);
        Assert.True(pending.HasPending);
        Assert.Equal(2, pending.Pending?.WorkoutId);
    }

    /// <summary>Verifies a retry reports the original saved identity without overwriting feedback.</summary>
    [Fact]
    public async Task Save_AlreadyLogged_ReturnsConflictWithExistingId()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        await host.SeedAsync(ConnectorTestHost.Workout(1));
        using var first = await host.Client.PostAsJsonAsync(SaveRoute,
            new SessionLogRequest(1, 4, ["Serve"], "Footwork"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var created = await first.Content.ReadFromJsonAsync<JsonElement>();

        using var repeated = await host.Client.PostAsJsonAsync(SaveRoute,
            new SessionLogRequest(1, 1, ["Backhand"], "Serve"));
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        var conflict = await repeated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(created.GetProperty("sessionId").GetInt32(), conflict.GetProperty("sessionId").GetInt32());
        Assert.Contains("already", conflict.GetProperty("error").GetString());
        using var scope = host.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.SingleAsync();
        Assert.Equal(4, saved.SessionRating);
        Assert.Equal("Serve", saved.BreakdownAreas);
        Assert.Null(saved.EnergyLevel);
        Assert.Null(saved.SessionType);
    }

    /// <summary>Verifies that an absent or incorrect connector key cannot read or write feedback.</summary>
    [Theory]
    [InlineData("GET", OptionsRoute, null)]
    [InlineData("GET", OptionsRoute, "wrong-key")]
    [InlineData("GET", PendingRoute, null)]
    [InlineData("POST", SaveRoute, null)]
    [InlineData("POST", SaveRoute, "wrong-key")]
    public async Task Feedback_Unauthorized_Returns401(string method, string route, string? suppliedKey)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        await host.SeedAsync(ConnectorTestHost.Workout(1));
        host.Client.DefaultRequestHeaders.Remove(ConnectorOptions.ApiKeyHeader);
        if (suppliedKey is not null)
            host.Client.DefaultRequestHeaders.Add(ConnectorOptions.ApiKeyHeader, suppliedKey);
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        if (method == "POST") request.Content = JsonContent.Create(new SessionLogRequest(1, 3, [], null));
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var scope = host.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.ToListAsync());
    }

    /// <summary>Verifies missing production key configuration fails closed.</summary>
    [Theory]
    [InlineData("GET", OptionsRoute)]
    [InlineData("POST", SaveRoute)]
    public async Task Feedback_Disabled_Returns503(string method, string route)
    {
        await using var host = await ConnectorTestHost.StartAsync(configuredKey: null);
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        if (method == "POST") request.Content = JsonContent.Create(new SessionLogRequest(1, 3, [], null));
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    /// <summary>Verifies malformed pagination is a rejected request rather than an empty successful page.</summary>
    [Theory]
    [InlineData("-1")]
    [InlineData("not-a-number")]
    public async Task Options_InvalidOffset_Returns400(string offset)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var response = await host.Client.GetAsync($"{OptionsRoute}?offset={offset}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Verifies invalid payloads are rejected before authorization or a write.</summary>
    [Theory]
    [InlineData(0, 3)]
    [InlineData(-1, 3)]
    [InlineData(1, 0)]
    [InlineData(1, 6)]
    public async Task Save_InvalidPayload_Returns400(int workoutId, int rating)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        host.Client.DefaultRequestHeaders.Remove(ConnectorOptions.ApiKeyHeader);
        using var response = await host.Client.PostAsJsonAsync(SaveRoute,
            new SessionLogRequest(workoutId, rating, [], null));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Verifies missing, non-tennis, and unfinished workouts cannot receive feedback.</summary>
    [Theory]
    [InlineData(99)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Save_IneligibleWorkout_Returns404(int workoutId)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        await host.SeedAsync(ConnectorTestHost.Workout(1, 1, "Running"), ConnectorTestHost.Workout(2, -1));
        using var response = await host.Client.PostAsJsonAsync(SaveRoute,
            new SessionLogRequest(workoutId, 3, [], null));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Verifies database cancellation is propagated rather than returned as an empty page.</summary>
    [Fact]
    public async Task Options_Canceled_Throws()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var scope = host.Services.CreateScope();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var service = scope.ServiceProvider.GetRequiredService<SessionLogService>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetOptionsAsync(0, ConnectorTestHost.Now, cancellation.Token));
    }

    /// <summary>Verifies unrelated database failures are not presented as a saved or duplicate session.</summary>
    [Fact]
    public async Task Save_DatabaseFailure_Returns500WithoutSaving()
    {
        await using var host = await ConnectorTestHost.StartAsync(interceptor: new FailingSave());
        await host.SeedAsync(ConnectorTestHost.Workout(1));
        using var response = await host.Client.PostAsJsonAsync(SaveRoute, new SessionLogRequest(1, 3, [], null));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var scope = host.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.ToListAsync());
    }

    /// <summary>Verifies concurrent submissions reach the database constraint and persist only one session.</summary>
    [PostgresFact]
    public async Task Save_ConcurrentRequests_ReturnOneSuccessAndOneConflict()
    {
        await using var host = await ConnectorTestHost.StartAsync(interceptor: new ConcurrentSaves());
        await host.SeedAsync(ConnectorTestHost.Workout(1));
        var responses = await Task.WhenAll(
            host.Client.PostAsJsonAsync(SaveRoute, new SessionLogRequest(1, 3, [], null)),
            host.Client.PostAsJsonAsync(SaveRoute, new SessionLogRequest(1, 3, [], null)));
        try
        {
            Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            var ids = new List<int>();
            foreach (var response in responses)
            {
                var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                ids.Add(body.GetProperty("sessionId").GetInt32());
            }
            Assert.Single(ids.Distinct());
            using var scope = host.Services.CreateScope();
            Assert.Single(await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Sessions.ToListAsync());
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    /// <summary>Verifies the import-to-picker-to-save workflow without inserting fixtures directly into storage.</summary>
    [PostgresFact]
    public async Task Import_SelectPastSession_Save_PersistsThroughProductionRoutes()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var imported = await host.Client.PostAsJsonAsync("/api/connectors/workouts", new
        {
            schemaVersion = 2,
            source = "Test",
            exportedAt = ConnectorTestHost.Now,
            workouts = new[]
            {
                new
                {
                    sourceRecordId = "synthetic-past-tennis",
                    activityType = "Tennis",
                    startedAt = ConnectorTestHost.Now.AddDays(-30).AddHours(-2),
                    endedAt = ConnectorTestHost.Now.AddDays(-30).AddHours(-1),
                    heartRateSamples = Array.Empty<object>()
                }
            },
            dailySummaries = Array.Empty<object>(),
            bodyMeasurements = Array.Empty<object>()
        });
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        var importResult = await imported.Content.ReadFromJsonAsync<ConnectorSyncResponse>();
        Assert.NotNull(importResult);
        Assert.Equal(1, importResult.Inserted);
        Assert.Equal(0, importResult.Rejected);

        var page = await host.Client.GetFromJsonAsync<SessionLogPage>(OptionsRoute);
        Assert.NotNull(page);
        var option = Assert.Single(page.Sessions);
        using var saved = await host.Client.PostAsJsonAsync(SaveRoute,
            new SessionLogRequest(option.WorkoutId, 4, ["Serve"], "Footwork"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        Assert.Contains(await db.Sessions.ToListAsync(),
            session => session.ExternalWorkoutId == option.WorkoutId && session.SessionRating == 4);
    }

    /// <summary>Injects a database boundary failure only when feedback is being persisted.</summary>
    private sealed class FailingSave : SaveChangesInterceptor
    {
        /// <summary>Lets fixture creation succeed while failing the production feedback write.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Session>().Any(e => e.State == EntityState.Added))
                throw new DbUpdateException("Synthetic storage failure.");
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Holds both writes until their duplicate prechecks have completed.</summary>
    private sealed class ConcurrentSaves : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _bothSaving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        /// <summary>Exercises the real unique constraint rather than serializing the requests in the test.</summary>
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Session>().Any(e => e.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref _count) == 2) _bothSaving.TrySetResult();
                await _bothSaving.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return result;
        }
    }
}
