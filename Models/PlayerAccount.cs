using System.ComponentModel.DataAnnotations;

namespace TennisIntelligence.Models;

/// <summary>Private sign-in and practice preferences. The original owner still uses the configured password.</summary>
internal sealed class PlayerAccount
{
    internal const string OwnerName = "owner";
    internal static readonly Guid OwnerId = new("00000000-0000-0000-0000-000000000001");

    public Guid Id { get; set; }
    [MaxLength(32)]
    public required string Username { get; init; }
    public string? PasswordHash { get; set; }
    [MaxLength(24)]
    public string? Level { get; set; }
    public int? SessionsPerWeek { get; set; }
    [MaxLength(24)]
    public string? PracticeStyle { get; set; }
}

/// <summary>Only the digest of an unused invitation is kept.</summary>
internal sealed class PlayerInvitation
{
    [Key, MaxLength(64)]
    public required string Digest { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
}
