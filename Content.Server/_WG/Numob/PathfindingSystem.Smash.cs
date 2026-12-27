using Content.Server._WG.Numob;

namespace Content.Server.NPC.Pathfinding;

/// <summary>Prices smashing through an obstacle by how long the numob takes to break it.</summary>
public sealed partial class PathfindingSystem
{
    /// <summary>Longest a numob plans to spend breaking one obstacle, in seconds.</summary>
    private const float WgSmashLimit = 15f;

    /// <summary>Path cost per second spent breaking: about the tiles a mob walks in that time.</summary>
    private const float WgSmashTilesPerSecond = 4f;

    /// <summary>Path cost of stopping to break anything at all.</summary>
    private const float WgSmashBase = 2f;

    /// <summary>The requester's smash rate, or 0 for an NPC that keeps the upstream price.</summary>
    private float WgSmashRate(EntityUid entity)
    {
        return TryComp<NumobComponent>(entity, out var ai) ? ai.SmashRate : 0f;
    }

    /// <summary>The cost of breaking through the poly at the request's rate, or null when it is a wall to it.</summary>
    private float? WgSmashCost(PathRequest request, PathPoly end)
    {
        var seconds = end.Data.Damage / request.WgSmashRate;
        return seconds > WgSmashLimit ? null : WgSmashBase + seconds * WgSmashTilesPerSecond;
    }
}
