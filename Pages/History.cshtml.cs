using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>Shows the signed-in player's journal and handles deletions.</summary>
public sealed class HistoryModel(TennisDbContext db, SessionEditService editor) : PageModel
{
    public List<Session> Sessions { get; set; } = [];

    /// <summary>Shows check-ins and explicit skips in playing order, newest entry first.</summary>
    public async Task OnGetAsync(CancellationToken ct)
    {
        var history = db.Sessions
            .Include(session => session.SkippedGoal)
            .Include(session => session.GoalCheckIns)
                .ThenInclude(checkIn => checkIn.Goal);
        Sessions = await PracticeService.CalendarAsync(history, UserTimeZone.Resolve(Request), ct);
    }

    /// <summary>Deletes only a session visible in this player's journal.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(int id, int revision, CancellationToken ct)
    {
        if (id <= 0) return NotFound();
        if (!ModelState.IsValid || revision < 0) return BadRequest();
        var outcome = await editor.DeleteAsync(id, revision, HttpContext.TraceIdentifier, ct);
        switch (outcome)
        {
            case SessionEditOutcome.NotFound:
                return NotFound();
            case SessionEditOutcome.Invalid:
                return BadRequest();
            case SessionEditOutcome.Conflict:
                TempData["Error"] = "This session changed and was not deleted. Review the latest entry first.";
                break;
            case SessionEditOutcome.Saved:
                TempData["Success"] = "Session deleted.";
                break;
        }
        return RedirectToPage();
    }
}
