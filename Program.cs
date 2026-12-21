using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TennisIntelligence.Connectors;
using TennisIntelligence.Data;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPlayerAccounts(builder.Configuration, builder.Environment);

builder.Services.AddDbContext<TennisDbContext>(options =>
{
    var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL");
    if (!string.IsNullOrEmpty(databaseUrl))
    {
        options.UseNpgsql(BuildPostgresConnectionString(databaseUrl));
    }
    else
    {
        options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"));
    }
});

builder.Services.AddHttpClient<OllamaCoachProvider>();
builder.Services.AddScoped<RuleBasedCoachProvider>();
builder.Services.AddScoped<CoachService>();
builder.Services.AddScoped<WearableImportService>();
builder.Services.AddMemoryCache(options => options.SizeLimit = 64);
builder.Services.AddScoped<TrainingLoadService>();
builder.Services.AddScoped<ActivityGuidanceService>();
builder.Services.AddScoped<SessionLogService>();
builder.Services.AddScoped<PracticeService>();
builder.Services.AddScoped<WorkoutHistoryService>();
builder.Services.AddConnectorDiagnostics();
builder.Services.Configure<ConnectorOptions>(
    builder.Configuration.GetSection(ConnectorOptions.SectionName));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedHost |
        ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

builder.Services.AddScoped<InteractionService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<UserTimeZone>();
builder.Services.AddHostedService<KeepAliveService>();

var app = builder.Build();

if (string.IsNullOrWhiteSpace(app.Configuration[$"{AppAuthOptions.SectionName}:Password"]))
{
    throw new InvalidOperationException("Set AppAuth:Password for the original owner before starting the site.");
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
    db.Database.Migrate();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseForwardedHeaders();
app.UseRouting();
app.UsePlayerAccounts();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

// Render injects RENDER_GIT_COMMIT, so the running build is identifiable without a dashboard login.
var startedAt = DateTimeOffset.UtcNow;
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    commit = Environment.GetEnvironmentVariable("RENDER_GIT_COMMIT") ?? "local",
    startedAt
}));
app.MapConnectorEndpoints();

app.Run();

static string BuildPostgresConnectionString(string databaseUrl)
{
    if (!Uri.TryCreate(databaseUrl, UriKind.Absolute, out var uri)
        || (uri.Scheme != "postgres" && uri.Scheme != "postgresql"))
    {
        throw new InvalidOperationException("DATABASE_URL must be a valid PostgreSQL URL.");
    }

    var separator = uri.UserInfo.IndexOf(':');
    if (separator <= 0 || separator == uri.UserInfo.Length - 1)
    {
        throw new InvalidOperationException("DATABASE_URL must include a username and password.");
    }

    var database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
    if (string.IsNullOrWhiteSpace(database))
    {
        throw new InvalidOperationException("DATABASE_URL must include a database name.");
    }

    return new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.IsDefaultPort ? 5432 : uri.Port,
        Database = database,
        Username = Uri.UnescapeDataString(uri.UserInfo[..separator]),
        Password = Uri.UnescapeDataString(uri.UserInfo[(separator + 1)..]),
        SslMode = SslMode.Require,
        Timeout = 15,
        CommandTimeout = 30
    }.ConnectionString;
}
