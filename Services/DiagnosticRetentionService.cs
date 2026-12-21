using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TennisIntelligence.Models;
using TennisIntelligence.Security;

namespace TennisIntelligence.Services;

/// <summary>Physically removes expired diagnostics while the server is running.</summary>
internal sealed class DiagnosticRetentionService(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<DiagnosticRetentionService> logger) : BackgroundService
{
    internal static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(15);

    /// <summary>Retries known storage failures on the next tick without concealing them.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CleanupInterval, clock);
        do
        {
            using var activity = new Activity("DiagnosticRetention").Start();
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<PlayerScope>().TryBind(PlayerAccount.OwnerId);
                await scope.ServiceProvider.GetRequiredService<DiagnosticService>().PruneAsync(stoppingToken);
            }
            catch (NpgsqlException)
            {
                logger.LogError("Diagnostic retention failed: postgres_unavailable. Trace {TraceId}.", activity.TraceId);
            }
            catch (DbUpdateException)
            {
                logger.LogError("Diagnostic retention failed: storage_update_failed. Trace {TraceId}.", activity.TraceId);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
