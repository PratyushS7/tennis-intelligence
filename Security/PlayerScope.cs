using TennisIntelligence.Models;

namespace TennisIntelligence.Security;

/// <summary>A request starts without access to any journal.</summary>
public sealed class PlayerScope
{
    internal Guid Id { get; private set; }
    internal bool IsOwner => Id == PlayerAccount.OwnerId;

    /// <summary>Only for explicitly owner-scoped work outside a browser request.</summary>
    public static PlayerScope ForOwner() => new() { Id = PlayerAccount.OwnerId };

    /// <summary>Never replace a signed-in player's scope with a different identity.</summary>
    internal bool TryBind(Guid id)
    {
        if (id == Guid.Empty || (Id != Guid.Empty && Id != id)) return false;
        Id = id;
        return true;
    }
}
