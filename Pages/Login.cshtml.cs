using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using TennisIntelligence.Models;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>Signs in the original owner or an invited player.</summary>
[AllowAnonymous]
[EnableRateLimiting(PlayerAuthentication.SignInLimit)]
public sealed class LoginModel(PlayerAccountService accounts) : PageModel
{
    [BindProperty, Required, StringLength(32)]
    public string Username { get; set; } = string.Empty;

    [BindProperty, Required, DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    /// <summary>Switching accounts requires an explicit sign-out.</summary>
    public IActionResult OnGet() => User.Identity?.IsAuthenticated == true ? RedirectToPage("/Index") : Page();

    /// <summary>Returns players to local pages only.</summary>
    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated == true) return RedirectToPage("/Index");
        if (!ModelState.IsValid) return Page();
        var player = await accounts.AuthenticateAsync(Username, Password, HttpContext.TraceIdentifier, ct);
        if (player is null)
        {
            ModelState.AddModelError(string.Empty, "The username or password is incorrect.");
            return Page();
        }

        TempData.Clear();
        await HttpContext.SignInPlayerAsync(player);
        if (player.Id != PlayerAccount.OwnerId && player.SessionsPerWeek is null)
            return RedirectToPage("/Profile");
        return Url.IsLocalUrl(ReturnUrl)
            ? LocalRedirect(ReturnUrl)
            : RedirectToPage("/Index");
    }
}
