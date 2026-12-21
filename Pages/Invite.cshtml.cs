using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TennisIntelligence.Security;
using TennisIntelligence.Services;

namespace TennisIntelligence.Pages;

/// <summary>Only the original owner can issue an invitation.</summary>
[Authorize(Policy = PlayerAuthentication.OwnerOnly)]
public sealed class InviteModel(PlayerAccountService accounts) : PageModel
{
    public string? Code { get; private set; }

    /// <summary>Creates a single-use code on explicit submission.</summary>
    public async Task OnPostAsync(CancellationToken ct) =>
        Code = await accounts.InviteAsync(HttpContext.TraceIdentifier, ct);
}
