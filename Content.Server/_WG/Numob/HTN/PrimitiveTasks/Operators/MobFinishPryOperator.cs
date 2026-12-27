using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Shared.DoAfter;
using Content.Shared.Prying.Systems;

namespace Content.Server._WG.Numob.HTN.PrimitiveTasks.Operators;

/// <summary>Stands still while a door the mob pries with a tool gives way, unless it sees a hostile.</summary>
[NumobRequires]
public sealed partial class MobFinishPryOperator : MobOperator
{
    [Dependency] private IEntityManager _entities = default!;

    protected override Task<(bool Valid, Dictionary<string, object>? Effects)> PlanMob(NPCBlackboard blackboard,
        CancellationToken cancelToken) => Plan(Pries(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner)), null);

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        return Pries(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner))
            ? HTNOperatorStatus.Continuing
            : HTNOperatorStatus.Finished;
    }

    private bool Pries(EntityUid owner)
    {
        if (!_entities.HasComponent<ActiveDoAfterComponent>(owner)
            || !_entities.TryGetComponent<DoAfterComponent>(owner, out var doAfters)
            || _entities.GetComponentOrNull<MobSensesComponent>(owner)?.HostileVisible == true)
            return false;

        foreach (var doAfter in doAfters.DoAfters.Values)
        {
            if (doAfter is { Completed: false, Cancelled: false } && doAfter.Args.Event is DoorPryDoAfterEvent
                && doAfter.Args.Used is { } tool && tool != owner)
                return true;
        }

        return false;
    }
}
