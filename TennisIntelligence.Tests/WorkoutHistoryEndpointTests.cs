using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TennisIntelligence.Connectors;
using TennisIntelligence.Data;
using TennisIntelligence.Services;

namespace TennisIntelligence.Tests;

/// <summary>Verifies video-link choices through the production workout history route.</summary>
public sealed class WorkoutHistoryEndpointTests
{
    private const string Route = "/api/connectors/workouts";

    /// <summary>Verifies saved feedback never removes a workout from video-link choices.</summary>
    [Fact]
    public async Task History_IncludesLoggedAndUnloggedFinishedTennis()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        await host.SeedAsync(ConnectorTestHost.Workout(1, 30), ConnectorTestHost.Workout(2),
            ConnectorTestHost.Workout(3, 1, "Running"), ConnectorTestHost.Workout(4, -1));
        using var saved = await host.Client.PostAsJsonAsync("/api/connectors/session-log",
            new SessionLogRequest(1, 4, ["Serve"], null));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using var response = await host.Client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var page = await response.Content.ReadFromJsonAsync<WorkoutHistoryPage>();
        Assert.NotNull(page);
        Assert.Equal(2, page.Workouts.Count);
        Assert.Contains(page.Workouts, w => w.WorkoutId == 1 && w.SessionId > 0 && w.DurationMinutes == 60);
        Assert.Contains(page.Workouts, w => w.WorkoutId == 2 && w.SessionId is null);
        Assert.Null(page.NextOffset);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        Assert.Equal(4, await db.ExternalWorkouts.CountAsync());
        Assert.Equal(1, await db.Sessions.CountAsync());
    }

    /// <summary>Verifies bounded pages sort by time before using the id tie-breaker.</summary>
    [Fact]
    public async Task History_PaginatesInStableChronologicalOrder()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var older = Enumerable.Range(100, 23).Select(id => ConnectorTestHost.Workout(id, 30));
        await host.SeedAsync([ConnectorTestHost.Workout(1), .. older]);

        var first = await host.Client.GetFromJsonAsync<WorkoutHistoryPage>(Route);
        Assert.NotNull(first);
        Assert.Equal(20, first.Workouts.Count);
        Assert.Equal(20, first.NextOffset);

        var second = await host.Client.GetFromJsonAsync<WorkoutHistoryPage>($"{Route}?offset={first.NextOffset}");
        Assert.NotNull(second);
        Assert.Equal(4, second.Workouts.Count);
        Assert.Null(second.NextOffset);
        Assert.Equal(new[] { 1 }.Concat(Enumerable.Range(100, 23).Reverse()),
            first.Workouts.Concat(second.Workouts).Select(w => w.WorkoutId));
    }

    /// <summary>Verifies successful emptiness is explicit for an empty history or exhausted page.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task History_NoMatchingPage_ReturnsEmpty(int offset)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var page = await host.Client.GetFromJsonAsync<WorkoutHistoryPage>($"{Route}?offset={offset}");
        Assert.NotNull(page);
        Assert.Empty(page.Workouts);
        Assert.Null(page.NextOffset);
    }

    /// <summary>Verifies a missing or invalid key cannot disclose workout metadata.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("incorrect")]
    public async Task History_Unauthorized_Returns401(string? key)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        host.Client.DefaultRequestHeaders.Remove(ConnectorOptions.ApiKeyHeader);
        if (key is not null) host.Client.DefaultRequestHeaders.Add(ConnectorOptions.ApiKeyHeader, key);
        using var response = await host.Client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    /// <summary>Verifies an absent server key fails closed rather than exposing history.</summary>
    [Fact]
    public async Task History_Disabled_Returns503()
    {
        await using var host = await ConnectorTestHost.StartAsync(configuredKey: null);
        using var response = await host.Client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    /// <summary>Verifies invalid offsets do not produce successful empty history.</summary>
    [Theory]
    [InlineData("-1")]
    [InlineData("invalid")]
    public async Task History_InvalidOffset_Returns400(string offset)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var response = await host.Client.GetAsync($"{Route}?offset={offset}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Verifies cancellation reaches the history query instead of becoming an empty page.</summary>
    [Fact]
    public async Task History_Canceled_Throws()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var scope = host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkoutHistoryService>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetAsync(0, ConnectorTestHost.Now, cancellation.Token));
    }
}
