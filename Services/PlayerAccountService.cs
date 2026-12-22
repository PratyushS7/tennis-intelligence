using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using TennisIntelligence.Data;
using TennisIntelligence.Models;
using TennisIntelligence.Security;

namespace TennisIntelligence.Services;

/// <summary>Editable practice preferences; the actual focus stays in the goal list.</summary>
public sealed class PlayerPreferences
{
    internal const string Beginner = "Beginner";
    internal const string Advanced = "Advanced";
    internal const string Solo = "Solo drills";
    internal const string Partner = "Partner rallies";
    internal const string Coached = "Coached practice";
    internal const string Match = "Match play";
    internal static readonly string[] Levels = [Beginner, "Intermediate", Advanced];
    internal static readonly string[] Styles = [Solo, Partner, Coached, Match];

    [Required(ErrorMessage = "Choose your playing level.")]
    public string? Level { get; set; }

    [Required(ErrorMessage = "Choose how often you play.")]
    [Range(1, 7, ErrorMessage = "Choose 1 to 7 sessions a week.")]
    public int? SessionsPerWeek { get; set; }

    [Required(ErrorMessage = "Choose how you prefer to practise.")]
    public string? PracticeStyle { get; set; }

    internal PracticeDrills Drills => new(Level, PracticeStyle);
}

/// <summary>Handles private enrollment and sign-in without sharing the original owner's password.</summary>
public sealed class PlayerAccountService(
    TennisDbContext db,
    IOptions<AppAuthOptions> owner,
    IOptions<PasswordHasherOptions> hashing,
    PracticeService practice,
    TimeProvider clock,
    ILogger<PlayerAccountService> logger)
{
    internal const string UsernamePattern = @"[a-zA-Z0-9][a-zA-Z0-9._-]{2,31}";
    internal const int InviteHours = 24;
    private readonly PasswordHasher<PlayerAccount> _hasher = new(hashing);

    /// <summary>Displays a random code once; no URL or database row contains the code itself.</summary>
    internal async Task<string> InviteAsync(string traceId, CancellationToken ct)
    {
        if (!db.IsOwner) throw new UnauthorizedAccessException("Only the owner can invite players.");

        var now = clock.GetUtcNow();
        var code = RandomNumberGenerator.GetHexString(32);
        db.Invitations.Add(new PlayerInvitation { Digest = Digest(code), ExpiresAt = now.AddHours(InviteHours) });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Created a player invitation. Trace {TraceId}.", traceId);
        return code;
    }

    /// <summary>Consumes the invitation and creates the account in one database save.</summary>
    internal async Task<PlayerAccount?> JoinAsync(
        string username, string password, string code, string traceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var digest = Digest(code);
        var invite = await db.Invitations.SingleOrDefaultAsync(i => i.Digest == digest && i.ExpiresAt > now, ct);
        if (invite is null) return Reject("invalid_or_expired_invite", traceId);

        var name = username.ToLowerInvariant();
        if (name == PlayerAccount.OwnerName || await db.Players.IgnoreQueryFilters().AnyAsync(p => p.Username == name, ct))
            return Reject("name_unavailable", traceId);

        var player = new PlayerAccount { Id = Guid.NewGuid(), Username = name };
        player.PasswordHash = _hasher.HashPassword(player, password);
        db.Invitations.Remove(invite);
        db.Players.Add(player);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is PlayerInvitation))
        {
            return Reject("invite_already_used", traceId);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Players_Username" })
        {
            return Reject("name_unavailable", traceId);
        }

        logger.LogInformation("A player joined. Trace {TraceId}.", traceId);
        return player;
    }

    /// <summary>Only account lookup runs before the request has a player identity.</summary>
    internal async Task<PlayerAccount?> AuthenticateAsync(string username, string password, string traceId, CancellationToken ct)
    {
        var name = username.Trim().ToLowerInvariant();
        var player = await db.Players.IgnoreQueryFilters().SingleOrDefaultAsync(p => p.Username == name, ct);
        if (player?.Id == PlayerAccount.OwnerId)
        {
            var expected = owner.Value.Password;
            return !string.IsNullOrWhiteSpace(expected) &&
                CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(password))
                ? player : Reject("invalid_credentials", traceId);
        }

        if (player?.PasswordHash is null)
            return Reject("invalid_credentials", traceId);

        var result = _hasher.VerifyHashedPassword(player, player.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed) return Reject("invalid_credentials", traceId);
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            player.PasswordHash = _hasher.HashPassword(player, password);
            await db.SaveChangesAsync(ct);
        }
        return player;
    }

    /// <summary>Projects preferences for the signed-in player without loading credentials.</summary>
    internal Task<PlayerPreferences> PreferencesAsync(CancellationToken ct) =>
        db.Players.AsNoTracking().Select(p => new PlayerPreferences
        {
            Level = p.Level,
            PracticeStyle = p.PracticeStyle,
            SessionsPerWeek = p.SessionsPerWeek
        }).SingleAsync(ct);

    /// <summary>Onboarding attaches a real starter goal; later profile edits leave existing goals alone.</summary>
    internal async Task<ValidationResult?> SaveProfileAsync(
        PlayerPreferences preferences, string? drillId, string? cue, string traceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (!PlayerPreferences.Levels.Contains(preferences.Level) ||
            !PlayerPreferences.Styles.Contains(preferences.PracticeStyle) ||
            preferences.SessionsPerWeek is not (>= 1 and <= 7))
        {
            logger.LogWarning("Rejected unsupported practice preferences. Trace {TraceId}.", traceId);
            return new ValidationResult("Choose your level, weekly sessions and practice style from the lists.");
        }

        var player = await db.Players.SingleAsync(ct);
        var onboarding = !db.IsOwner && player.SessionsPerWeek is null;
        player.Level = preferences.Level;
        player.PracticeStyle = preferences.PracticeStyle;
        player.SessionsPerWeek = preferences.SessionsPerWeek;

        if (onboarding && !await practice.ActiveGoals.AnyAsync(ct))
        {
            if (drillId == PracticeDrills.Suggested) drillId = preferences.Drills.Starter.Id;
            return await practice.ChooseAsync(null, drillId, cue, now, ct);
        }

        await db.SaveChangesAsync(ct);
        return ValidationResult.Success;
    }

    /// <summary>Compares invitation codes without retaining their plaintext.</summary>
    private static string Digest(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code.Trim().ToUpperInvariant())));

    /// <summary>Never log account names, passwords or invitation codes.</summary>
    private PlayerAccount? Reject(string reason, string traceId)
    {
        logger.LogWarning("Rejected player account request: {Reason}. Trace {TraceId}.", reason, traceId);
        return null;
    }
}
