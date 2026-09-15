using System.Text;
using Microsoft.Extensions.Options;
using TennisIntelligence.Services;

namespace TennisIntelligence.Connectors;

/// <summary>HTTP and shared connector authorization for operational diagnostic storage.</summary>
internal static class DiagnosticEndpoints
{
    /// <summary>Registers bounded ingest and authenticated, noncacheable retrieval.</summary>
    internal static void MapDiagnosticEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/connectors/diagnostics", UploadAsync)
            .WithName("PostConnectorDiagnostics").DisableAntiforgery();
        endpoints.MapGet("/api/connectors/diagnostics", ListAsync).WithName("GetConnectorDiagnostics");
        endpoints.MapGet("/api/connectors/diagnostics/{batchId}", GetAsync).WithName("GetConnectorDiagnosticBatch");
    }

    /// <summary>Bounds bytes before parsing and authorizes validated data before any database work.</summary>
    private static async Task<IResult> UploadAsync(
        HttpRequest request, DiagnosticService service, IOptions<ConnectorOptions> options,
        CancellationToken cancellationToken)
    {
        var traceId = PrepareResponse(request);
        if (!request.HasJsonContentType() || request.Headers.ContainsKey("Content-Encoding"))
        {
            service.Reject("unsupported_content_type", traceId);
            return Results.Json(new { error = "unsupported_content_type" }, statusCode: StatusCodes.Status415UnsupportedMediaType);
        }
        if (request.ContentLength > DiagnosticService.MaximumBatchBytes)
            return TooLarge(service, traceId);

        var buffer = new byte[DiagnosticService.MaximumBatchBytes + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var count = await request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (count == 0) break;
            length += count;
        }
        if (length > DiagnosticService.MaximumBatchBytes) return TooLarge(service, traceId);
        var validation = service.Validate(buffer.AsMemory(0, length), traceId);
        if (validation.Batch is null) return Results.BadRequest(new { error = validation.Error });
        if (ConnectorEndpoints.Reject(request, options.Value) is { } refusal) return refusal;
        if (request.Headers.TryGetValue("X-Client-Trace-Id", out var clientTrace))
            service.CorrelateClientTrace(clientTrace.Count == 1 ? clientTrace[0] : string.Empty,
                validation.Batch.BatchId, traceId);
        var result = await service.SaveAsync(validation.Batch, traceId, cancellationToken);
        return result.Receipt is { } receipt ? Results.Ok(receipt) : Results.Conflict(new { error = result.Error });
    }

    /// <summary>Returns at most twenty summaries; invalid pagination is rejected before auth.</summary>
    private static async Task<IResult> ListAsync(
        HttpRequest request, DiagnosticService service, IOptions<ConnectorOptions> options,
        CancellationToken cancellationToken)
    {
        var traceId = PrepareResponse(request);
        var value = request.Query.TryGetValue("limit", out var limitText) ? limitText.ToString() : null;
        if (!service.TryLimit(value, traceId, out var limit))
            return Results.BadRequest(new { error = "invalid_limit" });
        if (ConnectorEndpoints.Reject(request, options.Value) is { } refusal) return refusal;
        return Results.Ok(new { batches = await service.ListAsync(limit, cancellationToken) });
    }

    /// <summary>Returns one validated envelope after the same paired-device guard.</summary>
    private static async Task<IResult> GetAsync(
        string batchId, HttpRequest request, DiagnosticService service, IOptions<ConnectorOptions> options,
        CancellationToken cancellationToken)
    {
        var traceId = PrepareResponse(request);
        if (!service.TryId(batchId, traceId, out var id)) return Results.BadRequest(new { error = "invalid_batch_id" });
        if (ConnectorEndpoints.Reject(request, options.Value) is { } refusal) return refusal;
        var payload = await service.GetAsync(id, traceId, cancellationToken);
        return payload is null ? Results.NotFound(new { error = "batch_not_found" })
            : Results.Text(payload, "application/json", Encoding.UTF8);
    }

    /// <summary>Preserves authoritative trace and cache headers even when error handling clears the response.</summary>
    private static string PrepareResponse(HttpRequest request)
    {
        var traceId = request.HttpContext.TraceIdentifier;
        request.HttpContext.Response.OnStarting(() =>
        {
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            request.HttpContext.Response.Headers["X-Trace-Id"] = traceId;
            return Task.CompletedTask;
        });
        return traceId;
    }

    /// <summary>Returns a fixed code without logging any oversized body.</summary>
    private static IResult TooLarge(DiagnosticService service, string traceId)
    {
        service.Reject("body_too_large", traceId);
        return Results.Json(new { error = "body_too_large" }, statusCode: StatusCodes.Status413PayloadTooLarge);
    }
}
