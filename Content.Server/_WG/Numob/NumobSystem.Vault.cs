using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Shared.Movement.Pulling.Components;

namespace Content.Server._WG.Numob;

public sealed partial class NumobSystem
{
    /// <summary>
    /// Lets the pathfinder climb while the mob has <see cref="MobVaultComponent"/> and pulls nothing.
    /// </summary>
    private void SyncVault(Entity<NumobComponent> ent, HTNComponent htn)
    {
        if (!HasComp<MobVaultComponent>(ent))
        {
            RestoreVault(ent, htn);
            return;
        }

        var board = htn.Blackboard;
        if (!ent.Comp.NavClimbSet)
        {
            ent.Comp.NavClimbSet = true;
            ent.Comp.OriginalNavClimb = board.ContainsKey(NPCBlackboard.NavClimb)
                ? board.GetValue<bool>(NPCBlackboard.NavClimb)
                : null;
        }

        var can = !TryComp<PullerComponent>(ent, out var puller) || puller.Pulling == null;
        if (!board.TryGetValue<bool>(NPCBlackboard.NavClimb, out var climbs, EntityManager) || climbs != can)
            board.SetValue(NPCBlackboard.NavClimb, can);
    }

    /// <summary>Puts back the NavClimb numob replaced: the prototype's own, or none.</summary>
    private static void RestoreVault(Entity<NumobComponent> ent, HTNComponent htn)
    {
        if (!ent.Comp.NavClimbSet)
            return;

        ent.Comp.NavClimbSet = false;
        if (ent.Comp.OriginalNavClimb is { } original)
            htn.Blackboard.SetValue(NPCBlackboard.NavClimb, original);
        else
            htn.Blackboard.Remove<bool>(NPCBlackboard.NavClimb);
    }
}
