using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>First-run setup and later preference changes use the same private profile.</summary>
[Authorize]
public sealed class ProfileModel(PlayerAccountService accounts, PracticeService practice) : PageModel
{
    [BindProperty]
    public PlayerPreferences Preferences { get; set; } = new();

    [BindProperty]
    public string? DrillId { get; set; }

    [BindProperty, StringLength(100, ErrorMessage = "Keep your goal to 100 characters or fewer.")]
    public string? Cue { get; set; }

    public string? CurrentFocus { get; private set; }
    public bool FirstVisit { get; private set; }

    /// <summary>Loads only the signed-in player's profile and focus.</summary>
    public async Task OnGetAsync(CancellationToken ct)
    {
        Preferences = await accounts.PreferencesAsync(ct);
        FirstVisit = Preferences.SessionsPerWeek is null;
        CurrentFocus = await practice.ActiveGoals.Select(g => g.Name).FirstOrDefaultAsync(ct);
    }

    /// <summary>Preserves the draft on validation errors and returns to Today after saving.</summary>
    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            var error = await accounts.SaveProfileAsync(Preferences, DrillId, Cue, HttpContext.TraceIdentifier, ct);
            if (error is null)
            {
                TempData["Success"] = "Your practice profile is saved.";
                return RedirectToPage("/Index");
            }
            ModelState.AddModelError(string.Empty, error.ErrorMessage!);
        }
        FirstVisit = (await accounts.PreferencesAsync(ct)).SessionsPerWeek is null;
        CurrentFocus = await practice.ActiveGoals.Select(g => g.Name).FirstOrDefaultAsync(ct);
        return Page();
    }

    /// <summary>Clears the private browser session and any pending messages.</summary>
    public async Task<IActionResult> OnPostLogoutAsync()
    {
        TempData.Clear();
        await HttpContext.SignOutAsync();
        return RedirectToPage("/Login");
    }
}
