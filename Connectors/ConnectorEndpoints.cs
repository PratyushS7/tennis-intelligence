using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TennisIntelligence.Models;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

namespace TennisIntelligence.Connectors;

public static class ConnectorEndpoints
{
    public static IEndpointRouteBuilder MapConnectorEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapDiagnosticEndpoints();
        endpoints.MapGet(
            "/api/connectors/workouts",
            async (
                HttpRequest request,
                int? offset,
                [FromServices] WorkoutHistoryService history,
                IOptions<ConnectorOptions> connectorOptions,
                TimeProvider timeProvider,
                ILogger<WorkoutHistoryService> logger,
                CancellationToken cancellationToken) =>
            {
                request.HttpContext.Response.Headers.CacheControl = "no-store";
                if (offset is < 0)
                {
                    logger.LogWarning("Rejected workout history: negative offset. Trace {TraceId}.",
                        request.HttpContext.TraceIdentifier);
                    return Results.BadRequest(new { error = "Offset must be zero or greater." });
                }
                if (Reject(request, connectorOptions.Value) is IResult refusal) return refusal;

                return Results.Ok(await history.GetAsync(
                    offset ?? 0, timeProvider.GetUtcNow(), cancellationToken));
            })
            .WithName("GetConnectorWorkouts");

        endpoints.MapPost(
            "/api/connectors/workouts",
            async (
                HttpRequest request,
                WearableImportPackage package,
                WearableImportService importService,
                IOptions<ConnectorOptions> connectorOptions,
                CancellationToken cancellationToken) =>
            {
                if (Reject(request, connectorOptions.Value) is IResult refusal) return refusal;

                try
                {
                    var result = await importService.ImportPackageAsync(
                        package,
                        $"connector-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.json",
                        cancellationToken);

                    return Results.Ok(new ConnectorSyncResponse(
                        result.Batch.Id,
                        result.Batch.Status,
                        result.Batch.InsertedRecords,
                        result.Batch.UpdatedRecords,
                        result.Batch.UnchangedRecords,
                        result.Batch.RejectedRecords,
                        result.Errors));
                }
                catch (WearableImportValidationException ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            })
            .WithName("SyncConnectorWorkouts")
            .DisableAntiforgery();

        endpoints.MapGet(
            "/api/connectors/training-load",
            async (
                HttpRequest request,
                TrainingLoadService trainingLoad,
                ActivityGuidanceService activityGuidance,
                IOptions<ConnectorOptions> connectorOptions,
                CancellationToken cancellationToken) =>
            {
                if (Reject(request, connectorOptions.Value) is IResult refusal) return refusal;

                var report = await trainingLoad.GetReportAsync(cancellationToken);
                var lines = TrainingLoadNarrative.Describe(report);
                var activity = await activityGuidance.GetAsync(cancellationToken);

                // The server renders the sentences so the wording can improve without a new APK.
                return Results.Ok(new ConnectorTrainingLoadResponse(
                    lines.Count > 0,
                    lines,
                    new ConnectorActivityGuidanceResponse(
                        activity.HasData,
                        activity.Headline,
                        activity.Lines)));
            })
            .WithName("GetConnectorTrainingLoad");

        endpoints.MapGet(
            "/api/connectors/pending-log",
            async (
                HttpRequest request,
                SessionLogService sessionLog,
                IOptions<ConnectorOptions> connectorOptions,
                TimeProvider timeProvider,
                CancellationToken cancellationToken) =>
            {
                if (Reject(request, connectorOptions.Value) is IResult refusal) return refusal;

                var pending = await sessionLog.GetPendingAsync(timeProvider.GetUtcNow(), cancellationToken);
                return Results.Ok(new ConnectorPendingLogResponse(pending is not null, pending));
            })
            .WithName("GetConnectorPendingLog");

        endpoints.MapGet(
            "/api/connectors/session-log-options",
            async (
                HttpRequest request,
                int? offset,
                SessionLogService sessionLog,
                IOptions<ConnectorOptions> connectorOptions,
                TimeProvider timeProvider,
                ILogger<SessionLogService> logger,
                CancellationToken cancellationToken) =>
            {
                if (offset is < 0)
                {
                    logger.LogWarning("Rejected session log options: negative offset. Trace {TraceId}.",
                        request.HttpContext.TraceIdentifier);
                    return Results.BadRequest(new { error = "Offset must be zero or greater." });
                }
                if (Reject(request, connectorOptions.Value) is IResult refusal) return refusal;

                var page = await sessionLog.GetOptionsAsync(
                    offset ?? 0, timeProvider.GetUtcNow(), cancellationToken);
                return Results.Ok(page);
            })
            .WithName("GetConnectorSessionLogOptions");

        endpoints.MapPost(
            "/api/connectors/session-log",
            async (
                HttpRequest request,
                SessionLogRequest body,
                SessionLogService sessionLog,
                IOptions<ConnectorOptions> connectorOptions,
                TimeProvider timeProvider,
                ILogger<SessionLogService> logger,
                CancellationToken cancellationToken) =>
            {
                if (SessionLogService.Validate(body) is { } invalid)
                {
                    logger.LogWarning("Rejected session log payload: {Outcome}. Trace {TraceId}.",
                        invalid, request.HttpContext.TraceIdentifier);
                    return SessionLogResponse(new SessionLogResult(invalid));
                }
                if (Reject(request, connectorOptions.Value) is IResult refusal) return refusal;

                var result = await sessionLog.LogAsync(body, timeProvider.GetUtcNow(), cancellationToken);
                return SessionLogResponse(result);
            })
            .WithName("PostConnectorSessionLog")
            .DisableAntiforgery();

        return endpoints;
    }

    /// <summary>Uses the same response contract for early validation and persisted feedback.</summary>
    private static IResult SessionLogResponse(SessionLogResult result) => result.Outcome switch
    {
        SessionLogOutcome.Created => Results.Ok(new { sessionId = result.SessionId }),
        SessionLogOutcome.AlreadyLogged => Results.Conflict(new
        {
            error = "That session has already been logged.",
            sessionId = result.SessionId
        }),
        SessionLogOutcome.InvalidRating => Results.BadRequest(new { error = "Rating must be between 1 and 5." }),
        SessionLogOutcome.InvalidWorkoutId => Results.BadRequest(new { error = "Workout id must be positive." }),
        SessionLogOutcome.WorkoutNotFound => Results.NotFound(new { error = "No finished tennis workout with that id." }),
        _ => Results.Problem("Unhandled session log outcome.")
    };

    /// <summary>
    /// Rejects a request that is not from the paired device. Returns null when the caller may
    /// proceed, so every connector endpoint refuses in exactly the same way.
    /// </summary>
    internal static IResult? Reject(HttpRequest request, ConnectorOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            LogAuthorizationRejection(request, "Connector disabled");
            return Results.Problem(
                title: "Connector synchronization is disabled.",
                detail: "Configure Connector:ApiKey before accepting device synchronization.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!request.Headers.TryGetValue(ConnectorOptions.ApiKeyHeader, out var suppliedKey)
            || !KeysMatch(options.ApiKey, suppliedKey.ToString()))
        {
            LogAuthorizationRejection(request, "Missing or invalid connector key");
            return Results.Unauthorized();
        }

        if (!request.HttpContext.RequestServices.GetRequiredService<PlayerScope>().TryBind(PlayerAccount.OwnerId))
        {
            LogAuthorizationRejection(request, "Device and signed-in player do not match");
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return null;
    }

    /// <summary>Includes a trace identifier without exposing the connector key.</summary>
    private static void LogAuthorizationRejection(HttpRequest request, string reason)
    {
        var logger = request.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(ConnectorEndpoints));
        logger.LogWarning("Rejected connector request: {Reason}. Trace {TraceId}.",
            reason, request.HttpContext.TraceIdentifier);
    }

    private static bool KeysMatch(string expected, string supplied)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);

        return expectedBytes.Length == suppliedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }
}

public sealed class ConnectorOptions
{
    public const string SectionName = "Connector";
    public const string ApiKeyHeader = "X-Connector-Key";

    public string? ApiKey { get; set; }
    public string? PairingServerUrl { get; set; }
}

public sealed record ConnectorSyncResponse(
    int ImportBatchId,
    string Status,
    int Inserted,
    int Updated,
    int Unchanged,
    int Rejected,
    IReadOnlyList<string> Errors);

/// <summary>The training picture as ready-to-display sentences, for the phone to show after a sync.</summary>
public sealed record ConnectorTrainingLoadResponse(
    bool HasData,
    IReadOnlyList<string> Lines,
    ConnectorActivityGuidanceResponse Activity);

/// <summary>Step-based activity context that avoids presenting a medical readiness score.</summary>
public sealed record ConnectorActivityGuidanceResponse(
    bool HasData,
    string Headline,
    IReadOnlyList<string> Lines);

/// <summary>A session the watch recorded that has not been described yet, if there is one.</summary>
public sealed record ConnectorPendingLogResponse(
    bool HasPending,
    PendingSessionLog? Pending);
