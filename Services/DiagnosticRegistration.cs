namespace TennisIntelligence.Services;

/// <summary>Shares production and functional-host diagnostic registrations.</summary>
public static class DiagnosticRegistration
{
    /// <summary>Adds validation, durable storage, and scheduled retention cleanup.</summary>
    public static IServiceCollection AddConnectorDiagnostics(this IServiceCollection services)
    {
        services.AddScoped<DiagnosticService>();
        services.AddHostedService<DiagnosticRetentionService>();
        return services;
    }
}
