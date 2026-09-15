using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TennisIntelligence.Data;
using TennisIntelligence.Models;

namespace TennisIntelligence.Services;

/// <summary>Metadata for one retained batch; events are retrieved separately.</summary>
public sealed record DiagnosticSummary(Guid BatchId, DateTimeOffset ReceivedAt, int EventCount);

/// <summary>Acknowledges only a committed batch, including an identical retry.</summary>
public sealed record DiagnosticReceipt(string BatchId, int AcceptedEvents, bool Duplicate);

/// <summary>A canonical payload constructed only after the entire batch passes validation.</summary>
internal sealed record ValidatedDiagnosticBatch(Guid BatchId, int EventCount, string Payload);

/// <summary>Separates a rejected input code from validated data.</summary>
internal sealed record DiagnosticValidation(ValidatedDiagnosticBatch? Batch, string? Error);

/// <summary>Reports either a durable receipt or an idempotency conflict.</summary>
internal sealed record DiagnosticWriteResult(DiagnosticReceipt? Receipt, string? Error = null);

/// <summary>Validates, normalizes, and retains only allowlisted operational diagnostics.</summary>
public sealed class DiagnosticService(
    TennisDbContext db, TimeProvider clock, ILogger<DiagnosticService> logger)
{
    public const int MaximumBatchBytes = 64 * 1024;
    public const int MaximumEvents = 100;
    public const int MaximumBatches = 100;
    public const int MaximumListSize = 20;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private const long MaximumNumber = 9_007_199_254_740_991;

    private static readonly HashSet<string> EventNames = new(StringComparer.Ordinal)
    {
        "diagnostics_session_started", "previous_exit_read_failed", "uncaught_java_failure",
        "previous_process_exit", "exit_checkpoint_save_failed", "video_metadata_read",
        "video_source_open_failed", "decoder_unscaled_fallback_used", "decoder_unscaled_fallback_progress",
        "decoder_scaled_path_recovered", "video_frame_decode_failed", "decoder_summary",
        "extractor_metadata_failed", "video_mime_read_failed", "analysis_open_started",
        "analysis_video_opened", "analysis_paused", "analysis_run_started", "analysis_media_ready",
        "pose_scan_started", "pose_scan_completed", "nano_window_started", "nano_window_completed",
        "analysis_runtime_paused", "analysis_failed", "analysis_library_failed", "analysis_unexpected_failed",
        "diagnostics_copy_failed", "pose_crop_fallback", "pose_frame_failed", "pose_frame_rejected",
        "pose_frame_state_failed", "pose_crop_summary", "pose_model_close_failed",
        "pose_crop_model_close_failed", "pose_crop_disabled", "pose_model_opened", "pose_model_open_failed",
        "pose_model_config_failed", "pose_model_state_failed", "nano_model_status",
        "nano_model_download_completed", "nano_timeout", "nano_runtime_failed", "pose_selector_started",
        "pose_source_sample_failed", "pose_selector_progress", "pose_selector_completed"
    };
    private static readonly HashSet<string> NumericFields = new(StringComparer.Ordinal)
    {
        "durationMs", "width", "height", "rotation", "positionMs", "frames", "requests", "unscaledFrames",
        "timestampMs", "attempt", "cropIndex", "poses", "attempts", "successes", "topHits", "bottomHits",
        "leftHits", "centerHits", "rightHits", "sampleIndex", "decodeFailures", "samples", "intervalMs",
        "completed", "total", "decoded", "poseDetected", "tracked", "reacquisitions", "windows",
        "trackedPoints", "windowIndex", "evidenceFrames", "processingMs", "errorCode", "versionCode",
        "androidSdk", "timestamp", "importance", "pssKb", "rssKb"
    };
    private static readonly Dictionary<string, HashSet<string>> EnumFields = new(StringComparer.Ordinal)
    {
        ["phase"] = ["IDLE", "CHECKING", "DOWNLOADING", "SCANNING", "REVIEWING", "PAUSED", "COMPLETE", "FAILED"],
        ["mode"] = ["IMAGE", "VIDEO", "LIVE_STREAM"],
        ["kind"] = ["POSITIVE", "REVIEW", "UNCLEAR"],
        ["aspect"] = ["PREPARATION", "SPACING", "BALANCE", "FOLLOW_THROUGH", "RECOVERY", "GENERAL", "UNCLEAR"],
        ["movementKind"] = ["VISUAL_CHANGE", "OVERHEAD_ACTION", "SWING_ACTION", "COURT_MOVEMENT", "GENERAL_MOTION"],
        ["status"] = ["UNKNOWN", "UNAVAILABLE", "DOWNLOADABLE", "DOWNLOADING", "AVAILABLE"]
    };
    private static readonly Regex CausePattern = Pattern(
        @"(java|javax|android|androidx|com\.google|com\.tennisintelligence|kotlin|kotlinx)\.[A-Za-z0-9_.$]+");
    private static readonly Regex LabelPattern = Pattern(@"[A-Za-z0-9 ._+()\-]{0,120}");
    private static readonly Regex MimePattern = Pattern(@"video/[A-Za-z0-9.+\-]{1,80}");
    private static readonly Regex StatusPattern = Pattern("[A-Z_]{1,64}");
    private static readonly Regex ReasonPattern = Pattern("[A-Z0-9_]{1,64}");
    private static readonly Regex TimestampPattern = Pattern(
        @"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,9})?(Z|[+-][0-9]{2}:[0-9]{2})");

    /// <summary>Rejects the entire batch on unknown properties, duplicate keys, or unsafe values.</summary>
    internal DiagnosticValidation Validate(ReadOnlyMemory<byte> body, string traceId)
    {
        if (body.Length > MaximumBatchBytes) return Invalid("body_too_large", traceId);
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (!ExactProperties(root, "schemaVersion", "batchId", "events")
                || !IsVersion(root.GetProperty("schemaVersion")))
                return Invalid("invalid_envelope", traceId);

            var batchId = root.GetProperty("batchId");
            if (batchId.ValueKind != JsonValueKind.String || !CanonicalId(batchId.GetString(), out var id))
                return Invalid("invalid_batch_id", traceId);
            var events = root.GetProperty("events");
            if (events.ValueKind != JsonValueKind.Array || events.GetArrayLength() is < 1 or > MaximumEvents)
                return Invalid("invalid_event_count", traceId);

            foreach (var entry in events.EnumerateArray())
            {
                if (!ExactProperties(entry, "version", "at", "event", "fields", "causes")
                    || !IsVersion(entry.GetProperty("version")))
                    return Invalid("invalid_event_shape", traceId);
                var name = entry.GetProperty("event");
                if (name.ValueKind != JsonValueKind.String || !EventNames.Contains(name.GetString()!))
                    return Invalid("invalid_event_name", traceId);
                var at = entry.GetProperty("at");
                if (at.ValueKind != JsonValueKind.String || !TimestampPattern.IsMatch(at.GetString()!)
                    || !at.TryGetDateTimeOffset(out _))
                    return Invalid("invalid_timestamp", traceId);

                var fields = entry.GetProperty("fields");
                if (fields.ValueKind != JsonValueKind.Object) return Invalid("invalid_fields", traceId);
                var names = new HashSet<string>(32, StringComparer.Ordinal);
                foreach (var field in fields.EnumerateObject())
                {
                    if (names.Count == 32 || !names.Add(field.Name) || !AllowedField(field))
                        return Invalid("invalid_fields", traceId);
                }
                var causes = entry.GetProperty("causes");
                if (causes.ValueKind != JsonValueKind.Array || causes.GetArrayLength() > 8)
                    return Invalid("invalid_causes", traceId);
                foreach (var cause in causes.EnumerateArray())
                {
                    if (cause.ValueKind != JsonValueKind.String || cause.GetString() is not { Length: <= 160 } text
                        || !CausePattern.IsMatch(text))
                        return Invalid("invalid_causes", traceId);
                }
            }

            // Strings have already passed strict ASCII allowlists; minimal JSON escaping keeps the byte cap.
            using var output = new MemoryStream(body.Length);
            using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 1);
                writer.WriteString("batchId", id.ToString("D"));
                writer.WriteStartArray("events");
                foreach (var entry in events.EnumerateArray()) WriteEvent(writer, entry);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            if (output.Length > MaximumBatchBytes) return Invalid("body_too_large", traceId);
            var payload = Encoding.UTF8.GetString(output.GetBuffer(), 0, checked((int)output.Length));
            return new(new(id, events.GetArrayLength(), payload), null);
        }
        catch (JsonException)
        {
            return Invalid("invalid_json", traceId);
        }
    }

    /// <summary>Commits insertion, idempotency, and global retention in one serialized transaction.</summary>
    internal async Task<DiagnosticWriteResult> SaveAsync(
        ValidatedDiagnosticBatch batch, string traceId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await BeginOperationAsync(cancellationToken);
        await RemoveExpiredAsync(now, cancellationToken);
        var existing = await db.DiagnosticBatches.AsNoTracking()
            .SingleOrDefaultAsync(b => b.BatchId == batch.BatchId, cancellationToken);
        if (existing is not null)
        {
            await TrimAsync(MaximumBatches, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            if (!string.Equals(existing.Payload, batch.Payload, StringComparison.Ordinal))
            {
                Reject("batch_conflict", traceId);
                return new(null, "batch_conflict");
            }
            return Receipt(batch, true, traceId);
        }

        await TrimAsync(MaximumBatches - 1, cancellationToken);
        db.DiagnosticBatches.Add(new DiagnosticBatch
        {
            BatchId = batch.BatchId, ReceivedAt = now, EventCount = batch.EventCount, Payload = batch.Payload
        });
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return Receipt(batch, false, traceId);
    }

    /// <summary>Lists a bounded newest-first page after removing expired or excess batches.</summary>
    public async Task<IReadOnlyList<DiagnosticSummary>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumListSize);
        await using var transaction = await BeginOperationAsync(cancellationToken);
        await PruneAsync(now, cancellationToken);
        var summaries = await Newest().Take(limit)
            .Select(b => new DiagnosticSummary(b.BatchId, b.ReceivedAt, b.EventCount))
            .ToListAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return summaries;
    }

    /// <summary>Retrieves only retained validated JSON, never an expired payload.</summary>
    public async Task<string?> GetAsync(Guid batchId, string traceId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await BeginOperationAsync(cancellationToken);
        await PruneAsync(now, cancellationToken);
        var payload = await db.DiagnosticBatches.AsNoTracking().Where(b => b.BatchId == batchId)
            .Select(b => b.Payload).SingleOrDefaultAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        if (payload is null) Reject("batch_not_found", traceId);
        return payload;
    }

    /// <summary>Runs periodic physical cleanup even when no device sends new batches.</summary>
    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await BeginOperationAsync(cancellationToken);
        await PruneAsync(now, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Validates pagination before connector authorization without logging its value.</summary>
    internal bool TryLimit(string? value, string traceId, out int limit)
    {
        limit = MaximumListSize;
        if (value is null) return true;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out limit)
            && limit is >= 1 and <= MaximumListSize) return true;
        Reject("invalid_limit", traceId);
        return false;
    }

    /// <summary>Rejects noncanonical identifiers before authorization or database access.</summary>
    internal bool TryId(string? value, string traceId, out Guid id)
    {
        if (CanonicalId(value, out id)) return true;
        Reject("invalid_batch_id", traceId);
        return false;
    }

    /// <summary>Correlates authenticated uploads only when the header matches the validated batch.</summary>
    internal void CorrelateClientTrace(string? value, Guid batchId, string traceId)
    {
        if (value is not { Length: 36 } || !CanonicalId(value, out var id) || id != batchId)
        {
            logger.LogWarning("Ignored diagnostic client trace: invalid_client_trace_id. Trace {TraceId}.", traceId);
            return;
        }
        logger.LogInformation("Diagnostic client batch {ClientBatchId}. Trace {TraceId}.", id, traceId);
    }

    /// <summary>Logs only a fixed rejection code and the server-generated trace identifier.</summary>
    internal void Reject(string code, string traceId) =>
        logger.LogWarning("Rejected diagnostics: {Code}. Trace {TraceId}.", code, traceId);

    /// <summary>Uses a database lock so retries and retention agree across server instances.</summary>
    private async Task<IDbContextTransaction?> BeginOperationAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!db.Database.IsRelational()) return null;
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "LOCK TABLE \"DiagnosticBatches\" IN EXCLUSIVE MODE", cancellationToken);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>Removes expired and excess entries within the caller's transaction.</summary>
    private async Task PruneAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await RemoveExpiredAsync(now, cancellationToken);
        await TrimAsync(MaximumBatches, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Expires batches by server receipt time, not a device-controlled timestamp.</summary>
    private async Task RemoveExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - Retention;
        var expired = db.DiagnosticBatches.Where(b => b.ReceivedAt <= cutoff);
        if (db.Database.IsRelational()) await expired.ExecuteDeleteAsync(cancellationToken);
        else
        {
            db.DiagnosticBatches.RemoveRange(await expired.ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Makes room before insertion so a committed store never exceeds its global cap.</summary>
    private async Task TrimAsync(int keep, CancellationToken cancellationToken)
    {
        var excess = Newest().Skip(keep);
        if (db.Database.IsRelational()) await excess.ExecuteDeleteAsync(cancellationToken);
        else db.DiagnosticBatches.RemoveRange(await excess.ToListAsync(cancellationToken));
    }

    /// <summary>Breaks equal receipt timestamps using insertion order.</summary>
    private IOrderedQueryable<DiagnosticBatch> Newest() => db.DiagnosticBatches.AsNoTracking()
        .OrderByDescending(b => b.ReceivedAt).ThenByDescending(b => b.Id);

    /// <summary>Logs only bounded receipt metadata after the database commit.</summary>
    private DiagnosticWriteResult Receipt(ValidatedDiagnosticBatch batch, bool duplicate, string traceId)
    {
        logger.LogInformation(
            "Diagnostic receipt {BatchId}: {EventCount} events, duplicate {Duplicate}. Trace {TraceId}.",
            batch.BatchId, batch.EventCount, duplicate, traceId);
        return new(new(batch.BatchId.ToString("D"), batch.EventCount, duplicate));
    }

    /// <summary>Builds a rejection without retaining any part of the input.</summary>
    private DiagnosticValidation Invalid(string code, string traceId)
    {
        Reject(code, traceId);
        return new(null, code);
    }

    /// <summary>Requires each allowed property exactly once and disallows every other property.</summary>
    private static bool ExactProperties(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(names.Length, StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (seen.Count == names.Length || !names.Contains(property.Name, StringComparer.Ordinal)
                || !seen.Add(property.Name)) return false;
        return seen.Count == names.Length;
    }

    /// <summary>Accepts only the integer schema version, not numeric strings or fractions.</summary>
    private static bool IsVersion(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var version) && version == 1;

    /// <summary>Restricts every field to its declared primitive type and allowlist.</summary>
    private static bool AllowedField(JsonProperty field)
    {
        var value = field.Value;
        if (NumericFields.Contains(field.Name) || field.Name == "status" && value.ValueKind == JsonValueKind.Number)
            return value.ValueKind == JsonValueKind.Number
                && value.TryGetInt64(out var number) && number is >= -1 and <= MaximumNumber;
        if (field.Name == "disabled") return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        if (value.ValueKind != JsonValueKind.String) return false;
        var text = value.GetString()!;
        if (EnumFields.TryGetValue(field.Name, out var allowed)) return allowed.Contains(text);
        return field.Name switch
        {
            "reason" => ReasonPattern.IsMatch(text),
            "statusCode" => StatusPattern.IsMatch(text),
            "runId" => CanonicalId(text, out _),
            "codecMime" or "containerMime" => text.Length == 0 || MimePattern.IsMatch(text),
            "appVersion" or "manufacturer" or "deviceModel" or "modelName" => LabelPattern.IsMatch(text),
            _ => false
        };
    }

    /// <summary>Requires the lowercase, hyphenated UUID spelling shared with Android.</summary>
    private static bool CanonicalId(string? value, out Guid id) =>
        Guid.TryParseExact(value, "D", out id) && string.Equals(id.ToString("D"), value, StringComparison.Ordinal);

    /// <summary>Uses full-string anchors, including rejecting trailing newline characters.</summary>
    private static Regex Pattern(string expression) =>
        new(@"\A" + expression + @"\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>Canonicalizes object ordering and integers while preserving event and cause order.</summary>
    private static void WriteEvent(Utf8JsonWriter writer, JsonElement entry)
    {
        writer.WriteStartObject();
        writer.WriteNumber("version", 1);
        writer.WriteString("at", entry.GetProperty("at").GetString());
        writer.WriteString("event", entry.GetProperty("event").GetString());
        writer.WriteStartObject("fields");
        foreach (var field in entry.GetProperty("fields").EnumerateObject().OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            writer.WritePropertyName(field.Name);
            if (field.Value.ValueKind == JsonValueKind.Number) writer.WriteNumberValue(field.Value.GetInt64());
            else field.Value.WriteTo(writer);
        }
        writer.WriteEndObject();
        writer.WritePropertyName("causes");
        entry.GetProperty("causes").WriteTo(writer);
        writer.WriteEndObject();
    }
}
