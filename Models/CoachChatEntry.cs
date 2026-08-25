using System.ComponentModel.DataAnnotations;

namespace TennisIntelligence.Models;

public sealed class CoachChatEntry
{
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string Role { get; set; } = string.Empty;

    [Required, MaxLength(16000)]
    public string Content { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; }
}
