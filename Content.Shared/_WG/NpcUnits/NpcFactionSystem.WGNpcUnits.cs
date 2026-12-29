using Content.Shared.NPC.Components;
using Content.Shared.NPC.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared.NPC.Systems;

public sealed partial class NpcFactionSystem
{
    /// <summary>
    /// Sets who an NPC fights and spares over what its factions say. Any change of its factions undoes this, so the
    /// caller sets it again on <see cref="Content.Shared._WG.Numob.NpcFactionsChangedEvent"/>.
    /// </summary>
    public void WgSetStandings(Entity<NpcFactionMemberComponent?> ent, List<ProtoId<NpcFactionPrototype>> hostile,
        List<ProtoId<NpcFactionPrototype>> friendly)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        ent.Comp.FriendlyFactions.ExceptWith(hostile);
        ent.Comp.HostileFactions.UnionWith(hostile);
        ent.Comp.HostileFactions.ExceptWith(friendly);
        ent.Comp.FriendlyFactions.UnionWith(friendly);
    }
}
