namespace TennisIntelligence.Models;

/// <summary>A bounded, validated operational diagnostic receipt, never raw device logs.</summary>
public sealed class DiagnosticBatch
{
    public long Id { get; set; }
    public Guid BatchId { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public int EventCount { get; set; }
    public string Payload { get; set; } = string.Empty;
}
