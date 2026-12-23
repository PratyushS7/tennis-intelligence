using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using TennisIntelligence.Connectors;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

namespace TennisIntelligence.Tests;

/// <summary>Runs the production connector routes against an isolated database and loopback HTTP.</summary>
internal sealed class ConnectorTestHost : IAsyncDisposable
{
    internal const string ApiKey = "connector-functional-test-key";
    private const string OwnerPassword = "synthetic-owner-for-loopback-only";
    internal static readonly DateTimeOffset Now = new(2026, 9, 11, 0, 0, 0, TimeSpan.Zero);
    internal const string PostgresEnvironmentVariable = "TENNIS_TEST_POSTGRES";
    internal const string QuickLogPost = "/practice/SaveQuickLog";
    private readonly WebApplication _app;

    /// <summary>Owns the test host and its HTTP client.</summary>
    private ConnectorTestHost(WebApplication app, HttpClient client)
    {
        _app = app;
        Client = client;
    }

    internal HttpClient Client { get; }
    internal IServiceProvider Services => _app.Services;

    /// <summary>Uses the real login form for tests of the original owner's journal.</summary>
    internal static async Task<ConnectorTestHost> StartWebAsync(
        HttpMessageHandler? ollamaHandler = null, TimeProvider? timeProvider = null)
    {
        var host = await StartAsync(ollamaHandler: ollamaHandler, timeProvider: timeProvider);
        try
        {
            await SignInOwnerAsync(host.Client);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Signs in a browser without manufacturing a cookie or a principal.</summary>
    internal static async Task SignInOwnerAsync(HttpClient client)
    {
        using var response = await SubmitAsync(client, "/Login", "/Login", new()
        {
            ["Username"] = "owner",
            ["Password"] = OwnerPassword,
            ["ReturnUrl"] = "/Profile"
        });
        var destination = response.Headers.Location?.OriginalString ?? response.RequestMessage?.RequestUri?.AbsolutePath;
        Assert.Equal("/Profile", destination);
    }

    /// <summary>Uses each browser's own antiforgery cookie and form token.</summary>
    internal static async Task<HttpResponseMessage> SubmitAsync(
        HttpClient client, string get, string post, Dictionary<string, string> fields)
    {
        var form = await client.GetStringAsync(get);
        var token = Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success, "The Razor form must issue an antiforgery token.");
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value);
        if (post == QuickLogPost) AddQuickLogFields(form, fields);
        return await client.PostAsync(post, new FormUrlEncodedContent(fields));
    }

    /// <summary>Keep the original form identity and playing day when retrying.</summary>
    internal static void AddQuickLogFields(string form, Dictionary<string, string> fields)
    {
        Assert.Contains($"action=\"{QuickLogPost}\"", form);
        var id = Regex.Match(form, "name=\"QuickLogId\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var day = Regex.Match(form, "name=\"QuickLogDay\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.True(Guid.TryParse(id, out var value) && value != Guid.Empty);
        Assert.True(DateOnly.TryParseExact(day, "yyyy-MM-dd", out _));
        fields.TryAdd("QuickLogId", id);
        fields.TryAdd("QuickLogDay", day);
    }

    /// <summary>Uses the revision from the rendered form, even when another browser has since saved.</summary>
    internal static Dictionary<string, string> EditFields(string form, string minutes)
    {
        var revision = Regex.Match(form, "name=\"Edit\\.Revision\"[^>]*value=\"(\\d+)\"").Groups[1].Value;
        Assert.NotEmpty(revision);
        return new() { ["Edit.Revision"] = revision, ["Edit.DurationMinutes"] = minutes, ["Edit.SessionNote"] = "" };
    }

    /// <summary>Registers real services and prevents optional PostgreSQL tests from using a remote database.</summary>
    internal static async Task<ConnectorTestHost> StartAsync(
        string? configuredKey = ApiKey, IInterceptor? interceptor = null,
        HttpMessageHandler? ollamaHandler = null, ILoggerProvider? loggerProvider = null,
        TimeProvider? timeProvider = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development",
            ApplicationName = typeof(TennisDbContext).Assembly.GetName().Name
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AppAuth:Password"] = OwnerPassword,
            ["Coach:Ollama:BaseUrl"] = "http://127.0.0.1:1",
            ["Coach:Ollama:Model"] = "synthetic-test-model"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        if (loggerProvider is not null) builder.Logging.AddProvider(loggerProvider);
        builder.Services.AddPlayerAccounts(builder.Configuration, builder.Environment);
        // The real HTTP cookie jar checks expiry against the machine clock, not the journal's fixture date.
        builder.Services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme,
            options => options.TimeProvider = TimeProvider.System);
        builder.Services.AddHttpContextAccessor();
        // Only out-of-request fixture setup and assertions have an explicit owner.
        builder.Services.AddScoped(sp => sp.GetRequiredService<IHttpContextAccessor>().HttpContext is null
            ? PlayerScope.ForOwner() : new PlayerScope());
        var name = $"feedback_test_{Guid.NewGuid():N}";
        var postgres = Environment.GetEnvironmentVariable(PostgresEnvironmentVariable);
        string? connection = null;
        if (!string.IsNullOrWhiteSpace(postgres))
        {
            var options = new NpgsqlConnectionStringBuilder(postgres);
            if (options.Host is not ("127.0.0.1" or "localhost"))
                throw new ArgumentException("Connector tests require a loopback PostgreSQL host.");
            options.Database = name;
            connection = options.ConnectionString;
        }

        builder.Services.AddDbContext<TennisDbContext>(options =>
        {
            if (connection is null) options.UseInMemoryDatabase(name);
            else options.UseNpgsql(connection);
            if (interceptor is not null) options.AddInterceptors(interceptor);
        });
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton(timeProvider ?? new TestClock());
        builder.Services.AddScoped<TrainingLoadService>();
        builder.Services.AddScoped<ActivityGuidanceService>();
        builder.Services.AddScoped<SessionLogService>();
        builder.Services.AddScoped<SessionEditService>();
        builder.Services.AddScoped<PracticeService>();
        builder.Services.AddScoped<WorkoutHistoryService>();
        builder.Services.AddConnectorDiagnostics();
        builder.Services.AddScoped<WearableImportService>();
        builder.Services.AddSingleton<UserTimeZone>();
        builder.Services.AddScoped<InteractionService>();
        builder.Services.AddScoped<RuleBasedCoachProvider>();
        builder.Services.AddScoped<CoachService>();
        builder.Services.AddHttpClient<OllamaCoachProvider>()
            .ConfigurePrimaryHttpMessageHandler(() => ollamaHandler ?? new NoOllamaRequests());
        builder.Services.Configure<ConnectorOptions>(options => options.ApiKey = configuredKey);

        var app = builder.Build();
        app.UseRouting();
        app.UsePlayerAccounts();
        app.MapConnectorEndpoints();
        app.MapRazorPages();
        app.Services.GetRequiredService<IMemoryCache>().Set("ollama:availability", ollamaHandler is not null);
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
            if (connection is null) await db.Database.EnsureCreatedAsync();
            else await db.Database.MigrateAsync();
            await app.StartAsync();
            var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.Add(ConnectorOptions.ApiKeyHeader, ApiKey);
            return new ConnectorTestHost(app, client);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    /// <summary>Fails the test if an unconfigured coach tries to send any HTTP request.</summary>
    private sealed class NoOllamaRequests : HttpMessageHandler
    {
        /// <summary>Never contacts an actual model or remote service.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No Ollama request is expected in this test.");
    }

    /// <summary>Seeds only synthetic imported-workout records at the database boundary.</summary>
    internal async Task SeedAsync(params ExternalWorkout[] workouts)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var batch = new ImportBatch
        {
            Source = "Test",
            FileName = "feedback-fixture.json",
            SchemaVersion = 2,
            ExportedAt = Now,
            ImportedAt = Now,
            TotalRecords = workouts.Length
        };
        foreach (var workout in workouts) workout.LastImportBatch = batch;
        db.ExternalWorkouts.AddRange(workouts);
        await db.SaveChangesAsync();
    }

    /// <summary>Creates a deterministic workout with no personal or sensor data.</summary>
    internal static ExternalWorkout Workout(int id, int daysAgo = 1, string activity = "Tennis") => new()
    {
        Id = id,
        Source = "Test",
        SourceRecordId = $"fixture-{id}",
        ActivityType = activity,
        StartedAt = Now.AddDays(-daysAgo).AddHours(-2),
        EndedAt = Now.AddDays(-daysAgo).AddHours(-1),
        AverageHeartRateBpm = 130,
        MaxHeartRateBpm = 160
    };

    /// <summary>Deletes only this host's randomly named test database and closes its listener.</summary>
    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        try
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<TennisDbContext>().Database.EnsureDeletedAsync();
        }
        finally
        {
            await _app.DisposeAsync();
        }
    }

    /// <summary>Holds both session inserts until their duplicate checks have completed.</summary>
    internal sealed class ConcurrentSessionSaves : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _bothSaving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        /// <summary>Exercises the real unique constraint rather than serializing requests in the test.</summary>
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

    /// <summary>Starts at the fixture time and can advance between visits.</summary>
    internal sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset UtcNow { get; set; } = Now;

        /// <summary>Returns the current fixture time.</summary>
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}

/// <summary>Marks cases that need PostgreSQL transactions or unique constraints.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    /// <summary>Reports an explicit skip when the optional local database fixture is unavailable.</summary>
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectorTestHost.PostgresEnvironmentVariable)))
            Skip = "Set TENNIS_TEST_POSTGRES to an isolated loopback PostgreSQL instance.";
    }
}
