using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TennisIntelligence.Connectors;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Tests;

/// <summary>Exercises diagnostics through production HTTP, auth, validation, and persistence.</summary>
public sealed class DiagnosticEndpointTests
{
    private const string Route = "/api/connectors/diagnostics";
    private const string BatchId = "11111111-2222-3333-4444-555555555555";

    /// <summary>Verifies the shared Android envelope through real HTTP, durable receipt, and retry.</summary>
    [Fact]
    public async Task Upload_SharedAndroidFixture_PersistsAndAcknowledgesExactProtocol()
    {
        var payload = await File.ReadAllTextAsync(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "diagnostics-batch-v1.json"));
        var input = JsonNode.Parse(payload)!.AsObject();
        var batchId = input["batchId"]!.GetValue<string>();
        var eventCount = input["events"]!.AsArray().Count;
        Assert.Equal(4, eventCount);
        await using var host = await ConnectorTestHost.StartAsync();
        host.Client.DefaultRequestHeaders.Add("X-Client-Trace-Id", batchId);
        using var response = await PostAsync(host.Client, payload);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new DiagnosticReceipt(batchId, eventCount, false),
            await response.Content.ReadFromJsonAsync<DiagnosticReceipt>());
        Assert.NotEmpty(Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        var saved = Assert.Single(await StoredAsync(host));
        Assert.True(JsonNode.DeepEquals(input, JsonNode.Parse(saved.Payload)));
        using var repeated = await PostAsync(host.Client, payload);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(new DiagnosticReceipt(batchId, eventCount, true),
            await repeated.Content.ReadFromJsonAsync<DiagnosticReceipt>());
    }

    /// <summary>Verifies matching client metadata correlates with the authoritative response trace.</summary>
    [Fact]
    public async Task Upload_ClientTrace_MatchesVerifiedBatchAndServerTrace()
    {
        using var logs = new CapturedLogs();
        await using var host = await ConnectorTestHost.StartAsync(loggerProvider: logs);
        host.Client.DefaultRequestHeaders.Add("X-Client-Trace-Id", BatchId);
        host.Client.DefaultRequestHeaders.Add("X-Trace-Id", "DO_NOT_TRUST");
        using var response = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var traceId = Assert.Single(response.Headers.GetValues("X-Trace-Id"));
        Assert.NotEmpty(traceId);
        Assert.NotEqual("DO_NOT_TRUST", traceId);
        Assert.Contains(logs.Messages, m => m.Contains($"Diagnostic client batch {BatchId}") && m.Contains(traceId));
        Assert.Contains(logs.Messages, m => m.Contains("Diagnostic receipt") && m.Contains(traceId));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("DO_NOT_TRUST"));
        host.Client.DefaultRequestHeaders.Remove("X-Client-Trace-Id");
        using var repeated = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(new DiagnosticReceipt(BatchId, 1, true), await repeated.Content.ReadFromJsonAsync<DiagnosticReceipt>());
    }

    /// <summary>Verifies untrusted tracing values cannot poison logs or invalidate a safe upload.</summary>
    [Theory]
    [InlineData("DO_NOT_STORE", null)]
    [InlineData("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", null)]
    [InlineData("AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE", null)]
    [InlineData(BatchId, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")]
    public async Task Upload_UntrustedClientTrace_IgnoresWithoutEcho(string first, string? second)
    {
        using var logs = new CapturedLogs();
        await using var host = await ConnectorTestHost.StartAsync(loggerProvider: logs);
        host.Client.DefaultRequestHeaders.TryAddWithoutValidation("X-Client-Trace-Id",
            second is null ? [first] : [first, second]);
        using var response = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var traceId = Assert.Single(response.Headers.GetValues("X-Trace-Id"));
        Assert.Contains(logs.Messages, m => m.Contains("invalid_client_trace_id") && m.Contains(traceId));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("Diagnostic client batch"));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("DO_NOT_STORE") || m.Contains("aaaaaaaa-bbbb")
            || m.Contains("AAAAAAAA-BBBB"));
        Assert.DoesNotContain("X-Client-Trace-Id", Assert.Single(await StoredAsync(host)).Payload);
    }

    /// <summary>Verifies a committed sanitized batch is discoverable without a media or free-text payload.</summary>
    [Fact]
    public async Task Upload_ValidBatch_CommitsAndRetrievesWithoutCaching()
    {
        using var logs = new CapturedLogs();
        await using var host = await ConnectorTestHost.StartAsync(loggerProvider: logs);
        var input = Batch();
        Fields(input)["deviceModel"] = "SyntheticPhone";
        using var response = await PostAsync(host.Client, input.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var receipt = await response.Content.ReadFromJsonAsync<DiagnosticReceipt>();
        Assert.Equal(new DiagnosticReceipt(BatchId, 1, false), receipt);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
        var saved = await db.DiagnosticBatches.SingleAsync();
        Assert.Equal(Guid.Parse(BatchId), saved.BatchId);
        Assert.Equal(ConnectorTestHost.Now, saved.ReceivedAt);
        Assert.Equal(1, saved.EventCount);
        Assert.InRange(Encoding.UTF8.GetByteCount(saved.Payload), 1, DiagnosticService.MaximumBatchBytes);
        using var get = await host.Client.GetAsync($"{Route}/{BatchId}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.True(get.Headers.CacheControl?.NoStore);
        Assert.Equal(saved.Payload, await get.Content.ReadAsStringAsync());

        using var list = await host.Client.GetAsync(Route);
        Assert.True(list.Headers.CacheControl?.NoStore);
        var summaries = await list.Content.ReadFromJsonAsync<JsonElement>();
        var summary = Assert.Single(summaries.GetProperty("batches").EnumerateArray());
        Assert.Equal(BatchId, summary.GetProperty("batchId").GetString());
        Assert.Equal(1, summary.GetProperty("eventCount").GetInt32());
        Assert.False(summary.TryGetProperty("payload", out _));
        Assert.Contains(logs.Messages, m => m.Contains("Diagnostic receipt") && m.Contains(BatchId));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("SyntheticPhone") || m.Contains(ConnectorTestHost.ApiKey));
    }

    /// <summary>Verifies missing and incorrect keys never read or write diagnostics.</summary>
    [Theory]
    [InlineData("POST", null)]
    [InlineData("POST", "wrong-key")]
    [InlineData("GET", null)]
    [InlineData("GET", "wrong-key")]
    [InlineData("DETAIL", null)]
    [InlineData("DETAIL", "wrong-key")]
    public async Task Diagnostics_Unauthorized_Returns401(string operation, string? key)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        host.Client.DefaultRequestHeaders.Remove(ConnectorOptions.ApiKeyHeader);
        if (key is not null) host.Client.DefaultRequestHeaders.Add(ConnectorOptions.ApiKeyHeader, key);
        using var response = operation == "POST" ? await PostAsync(host.Client, Batch().ToJsonString())
            : await host.Client.GetAsync(operation == "GET" ? Route : $"{Route}/{BatchId}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.NotEmpty(Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies all diagnostic routes fail closed when no connector secret is configured.</summary>
    [Theory]
    [InlineData("POST")]
    [InlineData("GET")]
    [InlineData("DETAIL")]
    public async Task Diagnostics_Disabled_Returns503(string operation)
    {
        await using var host = await ConnectorTestHost.StartAsync(configuredKey: null);
        using var response = operation == "POST" ? await PostAsync(host.Client, Batch().ToJsonString())
            : await host.Client.GetAsync(operation == "GET" ? Route : $"{Route}/{BatchId}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotEmpty(Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies malformed or privacy-unsafe shapes are rejected before auth without logging input.</summary>
    [Theory]
    [MemberData(nameof(RejectedPayloads))]
    public async Task Upload_InvalidShape_Returns400WithoutStorage(string body)
    {
        using var logs = new CapturedLogs();
        await using var host = await ConnectorTestHost.StartAsync(loggerProvider: logs);
        host.Client.DefaultRequestHeaders.Remove(ConnectorOptions.ApiKeyHeader);
        using var response = await PostAsync(host.Client, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEmpty(Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        Assert.Empty(await StoredAsync(host));
        Assert.Contains(logs.Messages, m => m.Contains("Rejected diagnostics:") && m.Contains("Trace"));
        Assert.DoesNotContain(logs.Messages, m => m.Contains("DO_NOT_STORE") || m.Contains(ConnectorTestHost.ApiKey));
    }

    /// <summary>Supplies invalid envelopes, duplicate properties, timestamps, and exception text.</summary>
    public static IEnumerable<object[]> RejectedPayloads()
    {
        yield return ["{"];
        yield return ["null"];
        yield return ["[]"];
        foreach (var value in new[] { "2", "\"1\"", "1.0", "null", "true" })
            yield return [Batch().ToJsonString().Replace("\"schemaVersion\":1", $"\"schemaVersion\":{value}")];
        yield return [Batch().ToJsonString().Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1")];
        yield return [Batch().ToJsonString().Replace("\"version\":1", "\"version\":1,\"version\":1")];
        yield return [Batch().ToJsonString().Replace("\"positionMs\":1234", "\"positionMs\":1234,\"positionMs\":1234")];
        var root = Batch();
        root["note"] = "DO_NOT_STORE";
        yield return [root.ToJsonString()];
        foreach (var id in new[] { "not-a-uuid", "11111111222233334444555555555555", "AAAAAAAA-2222-3333-4444-555555555555" })
        {
            root = Batch();
            root["batchId"] = id;
            yield return [root.ToJsonString()];
        }
        foreach (var count in new[] { 0, 101 })
        {
            root = Batch();
            root["events"] = new JsonArray(Enumerable.Range(0, count).Select(_ => Entry(Batch()).DeepClone()).ToArray());
            yield return [root.ToJsonString()];
        }
        foreach (var property in new[] { "version", "at", "event", "fields", "causes" })
        {
            root = Batch();
            Entry(root).Remove(property);
            yield return [root.ToJsonString()];
        }
        root = Batch();
        Entry(root)["message"] = "DO_NOT_STORE";
        yield return [root.ToJsonString()];
        root = Batch();
        Entry(root)["event"] = "DO_NOT_STORE";
        yield return [root.ToJsonString()];
        root = Batch();
        Entry(root)["version"] = 2;
        yield return [root.ToJsonString()];
        foreach (var at in new[] { "DO_NOT_STORE", "2026-09-15", "2026-09-15T05:20:00", "2026-02-30T05:20:00Z" })
        {
            root = Batch();
            Entry(root)["at"] = at;
            yield return [root.ToJsonString()];
        }
        foreach (var fieldShape in new[] { "null", "[]", "\"DO_NOT_STORE\"" })
        {
            root = Batch();
            Entry(root)["fields"] = JsonNode.Parse(fieldShape);
            yield return [root.ToJsonString()];
        }
        foreach (var cause in new[]
        {
            "java.lang.IllegalStateException: DO_NOT_STORE", "java.lang.DO_NOT_STORE\n",
            "file:///DO_NOT_STORE", "org.example.Failure", "java." + new string('A', 156)
        })
        {
            root = Batch();
            Entry(root)["causes"] = new JsonArray(cause);
            yield return [root.ToJsonString()];
        }
        foreach (var causeShape in new[] { "null", "{}", "[123]", "[null]" })
        {
            root = Batch();
            Entry(root)["causes"] = JsonNode.Parse(causeShape);
            yield return [root.ToJsonString()];
        }
        root = Batch();
        Entry(root)["causes"] = new JsonArray(Enumerable.Range(0, 9).Select(_ => JsonValue.Create("java.lang.Exception")).ToArray());
        yield return [root.ToJsonString()];
        root = Batch();
        Entry(root)["fields"] = new JsonObject(NumericKeys().Take(33).Select(k =>
            new KeyValuePair<string, JsonNode?>(k, JsonValue.Create(1))));
        yield return [root.ToJsonString()];
    }

    /// <summary>Verifies field types, enum values, numeric bounds, and newline-safe patterns.</summary>
    [Theory]
    [InlineData("thread", "\"DO_NOT_STORE\"")]
    [InlineData("sourceUri", "\"content://DO_NOT_STORE\"")]
    [InlineData("target", "\"DO_NOT_STORE\"")]
    [InlineData("frames", "\"DO_NOT_STORE\"")]
    [InlineData("notes", "\"DO_NOT_STORE\"")]
    [InlineData("positionMs", "-2")]
    [InlineData("positionMs", "9007199254740992")]
    [InlineData("positionMs", "1.2")]
    [InlineData("positionMs", "1e3")]
    [InlineData("positionMs", "\"123\"")]
    [InlineData("positionMs", "null")]
    [InlineData("positionMs", "true")]
    [InlineData("disabled", "1")]
    [InlineData("disabled", "\"true\"")]
    [InlineData("phase", "\"failed\"")]
    [InlineData("mode", "\"STREAM\"")]
    [InlineData("kind", "\"OTHER\"")]
    [InlineData("aspect", "\"TECHNIQUE\"")]
    [InlineData("movementKind", "\"MOTION\"")]
    [InlineData("status", "\"BROKEN\"")]
    [InlineData("status", "-2")]
    [InlineData("statusCode", "\"DO_NOT_STORE: ERROR\"")]
    [InlineData("statusCode", "\"ERROR_123\"")]
    [InlineData("statusCode", "\"INTERNAL\\n\"")]
    [InlineData("reason", "\"CRASH\\n\"")]
    [InlineData("runId", "\"AAAAAAAA-2222-3333-4444-555555555555\"")]
    [InlineData("codecMime", "\"audio/mp3\"")]
    [InlineData("codecMime", "\"video/avc\\n\"")]
    [InlineData("containerMime", "\"video/mp4?DO_NOT_STORE\"")]
    [InlineData("appVersion", "\"https://DO_NOT_STORE\"")]
    [InlineData("manufacturer", "\"DO_NOT_STORE@domain\"")]
    [InlineData("deviceModel", "\"DO_NOT_STORE\\\\path\"")]
    [InlineData("modelName", "\"DO_NOT_STORE\\n\"")]
    [InlineData("modelName", "\"<script>DO_NOT_STORE</script>\"")]
    [InlineData("modelName", "\"T\u00e9l\u00e9phone\"")]
    public async Task Upload_UnsafeField_Returns400(string name, string value)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var body = Batch();
        Fields(body)[name] = JsonNode.Parse(value);
        using var response = await PostAsync(host.Client, body.ToJsonString());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies string byte-safe syntax also enforces each field's length bound.</summary>
    [Theory]
    [InlineData("appVersion", "", 121)]
    [InlineData("manufacturer", "", 121)]
    [InlineData("deviceModel", "", 121)]
    [InlineData("modelName", "", 121)]
    [InlineData("codecMime", "video/", 81)]
    [InlineData("containerMime", "video/", 81)]
    [InlineData("statusCode", "", 65)]
    [InlineData("reason", "", 65)]
    public async Task Upload_OverlongField_Returns400(string key, string prefix, int length)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var input = Batch();
        Fields(input)[key] = prefix + new string('A', length);
        using var response = await PostAsync(host.Client, input.ToJsonString());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies every declared primitive field and boundary survives the real ingestion path.</summary>
    [Fact]
    public async Task Upload_AllowedFieldsAndLimits_Accepts()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var input = Batch();
        var events = new JsonArray();
        foreach (var group in NumericKeys().Chunk(32))
        {
            var entry = Entry(Batch()).DeepClone().AsObject();
            entry["fields"] = new JsonObject(group.Select(k =>
                new KeyValuePair<string, JsonNode?>(k, JsonValue.Create(9_007_199_254_740_991L))));
            events.Add(entry);
        }
        var fields = new JsonObject
        {
            ["positionMs"] = -1, ["disabled"] = true, ["status"] = -1,
            ["runId"] = BatchId, ["codecMime"] = "video/avc", ["containerMime"] = "",
            ["reason"] = "UNRECOGNIZED_123", ["statusCode"] = "INTERNAL",
            ["appVersion"] = "1.0 (debug)+build_1", ["manufacturer"] = "",
            ["deviceModel"] = new string('a', 120), ["modelName"] = "pose-landmarker"
        };
        var boundary = Entry(Batch()).DeepClone().AsObject();
        boundary["fields"] = fields;
        boundary["causes"] = new JsonArray("java.lang.Exception", "javax.crypto.Exception", "android.media.Exception",
            "androidx.core.Exception", "com.google.mediapipe.Exception", "com.tennisintelligence.Exception",
            "kotlin.Exception", "kotlinx.coroutines.Exception");
        events.Add(boundary);
        foreach (var (key, values) in new Dictionary<string, string[]>
        {
            ["phase"] = ["IDLE", "CHECKING", "DOWNLOADING", "SCANNING", "REVIEWING", "PAUSED", "COMPLETE", "FAILED"],
            ["mode"] = ["IMAGE", "VIDEO", "LIVE_STREAM"],
            ["kind"] = ["POSITIVE", "REVIEW", "UNCLEAR"],
            ["aspect"] = ["PREPARATION", "SPACING", "BALANCE", "FOLLOW_THROUGH", "RECOVERY", "GENERAL", "UNCLEAR"],
            ["movementKind"] = ["VISUAL_CHANGE", "OVERHEAD_ACTION", "SWING_ACTION", "COURT_MOVEMENT", "GENERAL_MOTION"],
            ["status"] = ["UNKNOWN", "UNAVAILABLE", "DOWNLOADABLE", "DOWNLOADING", "AVAILABLE"]
        })
        foreach (var value in values)
        {
            var entry = Entry(Batch()).DeepClone().AsObject();
            entry["fields"] = new JsonObject { [key] = value };
            events.Add(entry);
        }
        while (events.Count < 100)
        {
            var entry = Entry(Batch()).DeepClone().AsObject();
            entry["fields"] = new JsonObject();
            entry["causes"] = new JsonArray();
            entry["at"] = "2026-09-15T05:20:00.123456789Z";
            events.Add(entry);
        }
        input["events"] = events;
        using var response = await PostAsync(host.Client, input.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100, (await response.Content.ReadFromJsonAsync<DiagnosticReceipt>())?.AcceptedEvents);
    }

    /// <summary>Verifies numeric field coverage is independent of which event emitted the counter.</summary>
    private static string[] NumericKeys() =>
    [
        "durationMs", "width", "height", "rotation", "positionMs", "frames", "requests", "unscaledFrames",
        "timestampMs", "attempt", "cropIndex", "poses", "attempts", "successes", "topHits", "bottomHits",
        "leftHits", "centerHits", "rightHits", "sampleIndex", "decodeFailures", "samples", "intervalMs",
        "completed", "total", "decoded", "poseDetected", "tracked", "reacquisitions", "windows",
        "trackedPoints", "windowIndex", "evidenceFrames", "processingMs", "errorCode", "versionCode",
        "androidSdk", "timestamp", "importance", "pssKb", "rssKb"
    ];

    /// <summary>Verifies chunked and declared lengths share the exact 64 KiB admission boundary.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_ByteLimit_BoundsKnownAndUnknownLengths(bool chunked)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var body = Batch().ToJsonString().PadRight(DiagnosticService.MaximumBatchBytes);
        using var accepted = await PostAsync(host.Client, body, chunked);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var tooLarge = await PostAsync(host.Client, body + " ", chunked);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.True(tooLarge.Headers.CacheControl?.NoStore);
        Assert.NotEmpty(Assert.Single(tooLarge.Headers.GetValues("X-Trace-Id")));
        Assert.Single(await StoredAsync(host));
    }

    /// <summary>Verifies opaque and encoded HTTP bodies cannot bypass the JSON-only byte boundary.</summary>
    [Fact]
    public async Task Upload_UnsupportedContent_Returns415()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var text = await host.Client.PostAsync(Route, new StringContent(Batch().ToJsonString()));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
        using var content = new StringContent(Batch().ToJsonString(), Encoding.UTF8, "application/json");
        content.Headers.ContentEncoding.Add("gzip");
        using var compressed = await host.Client.PostAsync(Route, content);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, compressed.StatusCode);
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies canonical property order retries succeed while changed content conflicts.</summary>
    [Fact]
    public async Task Upload_Retry_IsIdempotentButNeverOverwrites()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var first = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var original = Assert.Single(await StoredAsync(host));
        var input = Batch();
        Fields(input).Remove("positionMs");
        Fields(input)["positionMs"] = 1234;
        var reordered = new JsonObject
        {
            ["events"] = input["events"]!.DeepClone(), ["batchId"] = BatchId, ["schemaVersion"] = 1
        };
        using var repeated = await PostAsync(host.Client, reordered.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(new DiagnosticReceipt(BatchId, 1, true), await repeated.Content.ReadFromJsonAsync<DiagnosticReceipt>());
        Fields(input)["positionMs"] = 1235;
        using var conflict = await PostAsync(host.Client, input.ToJsonString());
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var saved = Assert.Single(await StoredAsync(host));
        Assert.Equal(original.Payload, saved.Payload);
        Assert.Equal(original.ReceivedAt, saved.ReceivedAt);
    }

    /// <summary>Verifies retention is global, bounded before insertion, and based on server receipt time.</summary>
    [Fact]
    public async Task Retention_KeepsLatestHundredAndExpiresAfterSevenDays()
    {
        var clock = new AdjustableClock();
        await using var host = await ConnectorTestHost.StartAsync(timeProvider: clock);
        using var first = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var mostRecent = "";
        for (var index = 0; index < 101; index++)
        {
            var input = Batch(Guid.NewGuid().ToString("D"));
            mostRecent = input["batchId"]!.GetValue<string>();
            Entry(input)["at"] = "2000-01-01T00:00:00Z";
            using var response = await PostAsync(host.Client, input.ToJsonString());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.InRange((await StoredAsync(host)).Count, 1, 100);
        }
        var stored = await StoredAsync(host);
        Assert.Equal(100, stored.Count);
        Assert.DoesNotContain(stored, b => b.BatchId.ToString("D") == BatchId);
        using var list = await host.Client.GetAsync(Route);
        var page = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(20, page.GetProperty("batches").GetArrayLength());
        Assert.Equal(mostRecent, page.GetProperty("batches").EnumerateArray().First().GetProperty("batchId").GetString());
        using var limited = await host.Client.GetAsync($"{Route}?limit=3");
        Assert.Equal(3, (await limited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("batches").GetArrayLength());
        clock.Now = ConnectorTestHost.Now.AddDays(7).AddTicks(-1);
        using var before = await host.Client.GetAsync($"{Route}/{mostRecent}");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        clock.Now = ConnectorTestHost.Now.AddDays(7);
        using var expired = await host.Client.GetAsync($"{Route}/{mostRecent}");
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
        Assert.Empty(await StoredAsync(host));
        using var replayAfterExpiry = await PostAsync(host.Client, Batch(mostRecent).ToJsonString());
        Assert.Equal(HttpStatusCode.OK, replayAfterExpiry.StatusCode);
        Assert.False((await replayAfterExpiry.Content.ReadFromJsonAsync<DiagnosticReceipt>())?.Duplicate);
        Assert.Equal(clock.Now, Assert.Single(await StoredAsync(host)).ReceivedAt);
    }

    /// <summary>Verifies the registered background sweep deletes idle expired data without a retrieval request.</summary>
    [Fact]
    public async Task Retention_IdleServer_ScheduledSweepRemovesExpiredBatches()
    {
        var clock = new ScheduledClock();
        await using var host = await ConnectorTestHost.StartAsync(timeProvider: clock);
        await clock.Created.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var response = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        clock.AdvanceTo(ConnectorTestHost.Now.AddDays(7));
        for (var attempt = 0; attempt < 100 && (await StoredAsync(host)).Count != 0; attempt++)
            await Task.Delay(50);
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies invalid retrieval selectors are rejected before auth.</summary>
    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=-1")]
    [InlineData("?limit=21")]
    [InlineData("?limit=not-a-number")]
    [InlineData("?limit=1&limit=2")]
    [InlineData("/not-a-uuid")]
    [InlineData("/AAAAAAAA-2222-3333-4444-555555555555")]
    public async Task Retrieval_InvalidSelector_Returns400(string suffix)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        host.Client.DefaultRequestHeaders.Remove(ConnectorOptions.ApiKeyHeader);
        using var response = await host.Client.GetAsync(Route + suffix);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    /// <summary>Verifies a missing retained batch is not a success-shaped response.</summary>
    [Fact]
    public async Task Retrieval_MissingBatch_Returns404()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var response = await host.Client.GetAsync($"{Route}/{BatchId}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.NotEmpty(Assert.Single(response.Headers.GetValues("X-Trace-Id")));
    }

    /// <summary>Verifies canceled HTTP reads and writes reach EF cancellation without saving a batch.</summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task Diagnostics_CanceledRequest_CancelsDatabaseOperation(string method)
    {
        var interceptor = new CanceledSave();
        await using var host = await ConnectorTestHost.StartAsync(interceptor: interceptor);
        using var ready = await host.Client.GetAsync(Route);
        interceptor.Enabled = true;
        using var cancellation = new CancellationTokenSource();
        using var request = new HttpRequestMessage(new HttpMethod(method), Route);
        if (method == "POST") request.Content = new StringContent(Batch().ToJsonString(), Encoding.UTF8, "application/json");
        var response = host.Client.SendAsync(request, cancellation.Token);
        await interceptor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => response);
        await interceptor.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies storage failures never return a durable receipt.</summary>
    [Fact]
    public async Task Upload_DatabaseFailure_Returns500WithoutAcknowledgment()
    {
        await using var host = await ConnectorTestHost.StartAsync(interceptor: new FailingDiagnosticSave());
        using var response = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.NotEmpty(Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        Assert.Empty(await StoredAsync(host));
    }

    /// <summary>Verifies the Razor page requires cookie login even in Development and HTML-encodes details.</summary>
    [Fact]
    public async Task RazorPage_RequiresLoginAndShowsSavedDataWithoutConnectorKey()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        using var post = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = host.Client.BaseAddress
        };
        using var unauthorized = await browser.GetAsync("/Diagnostics");
        Assert.Equal(HttpStatusCode.Redirect, unauthorized.StatusCode);
        var options = host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "synthetic-owner")], CookieAuthenticationDefaults.AuthenticationScheme));
        var ticket = new AuthenticationTicket(principal,
            new AuthenticationProperties
            {
                IssuedUtc = ConnectorTestHost.Now, ExpiresUtc = ConnectorTestHost.Now.AddYears(100)
            }, CookieAuthenticationDefaults.AuthenticationScheme);
        browser.DefaultRequestHeaders.Add("Cookie", $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}");
        using var page = await browser.GetAsync($"/Diagnostics?batchId={BatchId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.True(page.Headers.CacheControl?.NoStore);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("video_frame_decode_failed", html);
        Assert.Contains("&quot;schemaVersion&quot;", html);
        Assert.DoesNotContain(ConnectorTestHost.ApiKey, html);
        Assert.DoesNotContain(ConnectorOptions.ApiKeyHeader, html);
        using var apiWithCookieOnly = await browser.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, apiWithCookieOnly.StatusCode);
    }

    /// <summary>Verifies migrated PostgreSQL storage serializes identical concurrent retries.</summary>
    [PostgresFact]
    public async Task Postgres_ConcurrentRetries_CommitExactlyOnce()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => PostAsync(host.Client, Batch().ToJsonString())));
        try
        {
            var receipts = new List<DiagnosticReceipt>();
            foreach (var response in responses)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                receipts.Add((await response.Content.ReadFromJsonAsync<DiagnosticReceipt>())!);
            }
            Assert.Single(receipts, r => !r.Duplicate);
            Assert.Equal(11, receipts.Count(r => r.Duplicate));
            Assert.Single(await StoredAsync(host));
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TennisDbContext>();
            var migrations = await db.Database.GetAppliedMigrationsAsync();
            Assert.Contains(migrations, m => m.EndsWith("_AddDiagnosticBatches", StringComparison.Ordinal));
            Assert.Contains("20260910214431_SessionFeedbackProvenance", migrations);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    /// <summary>Verifies simultaneous distinct uploads cannot exceed global retention.</summary>
    [PostgresFact]
    public async Task Postgres_ConcurrentDistinctUploads_KeepGlobalCap()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var inputs = Enumerable.Range(0, 105).Select(_ => Batch(Guid.NewGuid().ToString("D")).ToJsonString());
        foreach (var group in inputs.Chunk(15))
        {
            var responses = await Task.WhenAll(group.Select(body => PostAsync(host.Client, body)));
            foreach (var response in responses)
            {
                using (response) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
            Assert.InRange((await StoredAsync(host)).Count, 1, 100);
        }
        Assert.Equal(100, (await StoredAsync(host)).Count);
    }

    /// <summary>Verifies a same-ID race with different content acknowledges only the winning commit.</summary>
    [PostgresFact]
    public async Task Postgres_ConcurrentConflictingUploads_NeverOverwrite()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var different = Batch();
        Fields(different)["positionMs"] = 9999;
        var responses = await Task.WhenAll(PostAsync(host.Client, Batch().ToJsonString()),
            PostAsync(host.Client, different.ToJsonString()));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Single(await StoredAsync(host));
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    /// <summary>Verifies failed insertion rolls back the retention deletion in the same transaction.</summary>
    [PostgresFact]
    public async Task Postgres_FailedInsertion_PreservesRetainedBatches()
    {
        var interceptor = new FailingDiagnosticSave { Enabled = false };
        await using var host = await ConnectorTestHost.StartAsync(interceptor: interceptor);
        for (var index = 0; index < 100; index++)
        {
            using var response = await PostAsync(host.Client, Batch(Guid.NewGuid().ToString("D")).ToJsonString());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        var before = (await StoredAsync(host)).Select(b => b.BatchId).ToHashSet();
        interceptor.Enabled = true;
        using var failure = await PostAsync(host.Client, Batch().ToJsonString());
        Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
        Assert.True(before.SetEquals((await StoredAsync(host)).Select(b => b.BatchId)));
    }

    /// <summary>Creates only synthetic operational metadata with a deterministic timestamp.</summary>
    private static JsonObject Batch(string batchId = BatchId) => new()
    {
        ["schemaVersion"] = 1,
        ["batchId"] = batchId,
        ["events"] = new JsonArray(new JsonObject
        {
            ["version"] = 1, ["at"] = "2026-09-15T05:20:00Z", ["event"] = "video_frame_decode_failed",
            ["fields"] = new JsonObject { ["positionMs"] = 1234, ["width"] = 1920 },
            ["causes"] = new JsonArray("java.lang.IllegalStateException")
        })
    };

    /// <summary>Returns the synthetic event for targeted invalid-input cases.</summary>
    private static JsonObject Entry(JsonObject batch) => batch["events"]![0]!.AsObject();

    /// <summary>Returns the synthetic fields for targeted validation cases.</summary>
    private static JsonObject Fields(JsonObject batch) => Entry(batch)["fields"]!.AsObject();

    /// <summary>Posts the exact test bytes through loopback HTTP.</summary>
    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string body, bool chunked = false)
    {
        using HttpContent content = chunked ? new ChunkedContent(Encoding.UTF8.GetBytes(body))
            : new StringContent(body, Encoding.UTF8, "application/json");
        return await client.PostAsync(Route, content);
    }

    /// <summary>Inspects persistence only at the database boundary.</summary>
    private static async Task<List<DiagnosticBatch>> StoredAsync(ConnectorTestHost host)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<TennisDbContext>().DiagnosticBatches.AsNoTracking().ToListAsync();
    }

    /// <summary>Allows retention boundaries to advance without wall-clock sleeps.</summary>
    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = ConnectorTestHost.Now;

        /// <summary>Returns the deterministic operation time.</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Drives the actual hosted retention timer without waiting fifteen minutes.</summary>
    private sealed class ScheduledClock : TimeProvider
    {
        private DateTimeOffset _now = ConnectorTestHost.Now;
        private TriggeredTimer? _timer;
        public TaskCompletionSource Created { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Returns deterministic server time.</summary>
        public override DateTimeOffset GetUtcNow() => _now;

        /// <summary>Captures the production periodic callback at the clock boundary.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _timer = new TriggeredTimer(callback, state);
            Created.TrySetResult();
            return _timer;
        }

        /// <summary>Advances time and delivers a periodic sweep tick.</summary>
        public void AdvanceTo(DateTimeOffset now)
        {
            _now = now;
            _timer!.Fire();
        }
    }

    /// <summary>Implements the timer boundary used by the real periodic retention loop.</summary>
    private sealed class TriggeredTimer(TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;

        /// <summary>Delivers one deterministic timer tick.</summary>
        public void Fire()
        {
            if (!_disposed) callback(state);
        }

        /// <summary>Accepts timer schedule updates while the fixture remains active.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period) => !_disposed;

        /// <summary>Stops subsequent callbacks.</summary>
        public void Dispose() => _disposed = true;

        /// <summary>Stops callbacks without allocating an asynchronous cleanup task.</summary>
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>Exercises the server byte cap without a Content-Length header.</summary>
    private sealed class ChunkedContent : HttpContent
    {
        private readonly byte[] _bytes;

        /// <summary>Declares JSON while leaving length unknown to the HTTP transport.</summary>
        public ChunkedContent(byte[] bytes)
        {
            _bytes = bytes;
            Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        /// <summary>Forces chunked transfer encoding.</summary>
        protected override bool TryComputeLength(out long length) { length = 0; return false; }

        /// <summary>Writes the synthetic body to the loopback connection.</summary>
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_bytes).AsTask();
    }

    /// <summary>Holds an EF save until the originating HTTP request is canceled.</summary>
    private sealed class CanceledSave : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Observes cancellation at the real persistence boundary.</summary>
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Enabled) return result;
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Canceled.TrySetResult();
                throw;
            }
            return result;
        }
    }

    /// <summary>Fails only diagnostic insertion, leaving fixture and cleanup operations intact.</summary>
    private sealed class FailingDiagnosticSave : SaveChangesInterceptor
    {
        public bool Enabled { get; set; } = true;

        /// <summary>Injects a known database failure instead of a successful write.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<DiagnosticBatch>().Any(e => e.State == EntityState.Added))
                throw new DbUpdateException("Synthetic diagnostic write failure.");
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Captures only formatted log messages to assert the input is never echoed.</summary>
    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        /// <summary>Captures messages from the production services and endpoint guard.</summary>
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Messages);

        /// <summary>Owns no unmanaged resources.</summary>
        public void Dispose() { }
    }

    /// <summary>Captures logger output rather than mocking diagnostic behavior.</summary>
    private sealed class CaptureLogger(ConcurrentQueue<string> messages) : ILogger
    {
        /// <summary>Does not create additional logging scopes.</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>Captures normal receipt and rejection levels.</summary>
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        /// <summary>Records the same formatted message a sink would receive.</summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
    }
}
