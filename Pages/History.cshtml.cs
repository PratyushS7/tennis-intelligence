using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

public sealed class HistoryModel : PageModel
{
    private readonly TennisDbContext _db;
    private readonly InteractionService _interaction;

    public HistoryModel(TennisDbContext db, InteractionService interaction)
    {
        _db = db;
        _interaction = interaction;
    }

    public List<Session> Sessions { get; set; } = [];

    /// <summary>Shows check-ins and explicit skips in playing order, newest entry first.</summary>
    public async Task OnGetAsync(CancellationToken ct)
    {
        var history = _db.Sessions
            .Include(session => session.SkippedGoal)
            .Include(session => session.GoalCheckIns)
                .ThenInclude(checkIn => checkIn.Goal);
        Sessions = await PracticeService.CalendarAsync(history, UserTimeZone.Resolve(Request), ct);
    }

    /// <summary>Deletes only a session visible in this player's journal.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(int id, CancellationToken ct)
    {
        if (id <= 0) return NotFound();
        var session = await _db.Sessions.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (session is null) return NotFound();

        _db.Sessions.Remove(session);
        await _db.SaveChangesAsync(ct);
        await _interaction.LogAsync(PageNames.History, InteractionActions.SessionDeleted);
        TempData["Success"] = "Session deleted.";
        return RedirectToPage();
    }
}
