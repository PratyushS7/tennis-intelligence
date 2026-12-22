using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>Edits an existing visit in the signed-in player's journal.</summary>
[Authorize]
public sealed class EditSessionModel(SessionEditService editor, ILogger<EditSessionModel> logger) : PageModel
{
    [BindProperty]
    public SessionEdit Edit { get; set; } = new();

    /// <summary>Loads the original date and goal names from the journal, never the form.</summary>
    public async Task<IActionResult> OnGetAsync([FromRoute] int id, CancellationToken ct)
    {
        var entry = await editor.LoadAsync(id, UserTimeZone.Resolve(Request), ct);
        if (entry is null) return Unavailable();
        Edit = entry;
        return Page();
    }

    /// <summary>Returns to Journal on success and keeps the submitted draft on validation errors.</summary>
    public async Task<IActionResult> OnPostAsync([FromRoute] int id, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid journal edit form. Trace {TraceId}.", HttpContext.TraceIdentifier);
            return await OnGetAsync(id, ct);
        }

        var outcome = await editor.SaveAsync(id, Edit, HttpContext.TraceIdentifier, ct);
        switch (outcome)
        {
            case SessionEditOutcome.Saved:
                TempData["Success"] = "Session updated.";
                return RedirectToPage("/History");
            case SessionEditOutcome.NotFound:
                return Unavailable();
            case SessionEditOutcome.Invalid:
                ModelState.AddModelError(string.Empty, "Choose a valid feeling for each recorded focus.");
                break;
            case SessionEditOutcome.Conflict:
                Response.StatusCode = StatusCodes.Status409Conflict;
                ModelState.AddModelError(string.Empty, "This session changed in another tab. Copy any notes you want to keep, then reload.");
                break;
        }
        return await OnGetAsync(id, ct);
    }

    /// <summary>Keep a route back to Journal even when the visit is gone.</summary>
    private IActionResult Unavailable()
    {
        Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }
}
