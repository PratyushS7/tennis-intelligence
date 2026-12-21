using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>Redeems an owner's invitation and starts the new player's setup.</summary>
[AllowAnonymous]
[EnableRateLimiting(PlayerAuthentication.SignInLimit)]
public sealed class JoinModel(PlayerAccountService accounts) : PageModel
{
    [BindProperty, Required, RegularExpression("[a-fA-F0-9]{32}", ErrorMessage = "Enter the 32-character invitation code.")]
    public string Code { get; set; } = string.Empty;

    [BindProperty, Required, RegularExpression(PlayerAccountService.UsernamePattern,
        ErrorMessage = "Use 3–32 letters, numbers, dots, dashes or underscores. Start with a letter or number.")]
    public string Username { get; set; } = string.Empty;

    [BindProperty, Required, StringLength(128, MinimumLength = 15), DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [BindProperty, Required, Compare(nameof(Password), ErrorMessage = "The passwords don't match."), DataType(DataType.Password)]
    public string ConfirmPassword { get; set; } = string.Empty;

    /// <summary>Never replace a signed-in identity during enrollment.</summary>
    public IActionResult OnGet() => User.Identity?.IsAuthenticated == true ? RedirectToPage("/Index") : Page();

    /// <summary>Signs in only after the new account and invitation redemption are committed.</summary>
    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated == true) return RedirectToPage("/Index");
        if (!ModelState.IsValid) return Page();
        var player = await accounts.JoinAsync(Username, Password, Code, HttpContext.TraceIdentifier, ct);
        if (player is null)
        {
            ModelState.AddModelError(string.Empty, "Check the invitation code or choose a different username.");
            return Page();
        }

        TempData.Clear();
        await HttpContext.SignInPlayerAsync(player);
        return RedirectToPage("/Profile");
    }
}
