using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>Shows retained operational diagnostics to the signed-in owner, including in Development.</summary>
[Authorize(Policy = PlayerAuthentication.OwnerOnly)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DiagnosticsModel(DiagnosticService diagnostics) : PageModel
{
    public IReadOnlyList<DiagnosticSummary> Batches { get; private set; } = [];
    public string? Payload { get; private set; }

    /// <summary>Loads a capped list and optionally one validated, HTML-encoded payload.</summary>
    public async Task<IActionResult> OnGetAsync(string? batchId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        if (batchId is not null)
        {
            if (!diagnostics.TryId(batchId, HttpContext.TraceIdentifier, out var id)) return BadRequest();
            var payload = await diagnostics.GetAsync(id, HttpContext.TraceIdentifier, cancellationToken);
            if (payload is null) return NotFound();
            using var document = JsonDocument.Parse(payload);
            Payload = JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        Batches = await diagnostics.ListAsync(DiagnosticService.MaximumListSize, cancellationToken);
        return Page();
    }
}
