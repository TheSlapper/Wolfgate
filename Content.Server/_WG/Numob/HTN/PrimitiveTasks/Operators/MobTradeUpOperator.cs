using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob.HTN.PrimitiveTasks.Operators;

/// <summary>Swaps the mob's gun or armour for the one it walked to.</summary>
[NumobRequires(typeof(MobTradeUpComponent))]
public sealed partial class MobTradeUpOperator : MobOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;
    private MobTradeUpSystem _tradeUp = default!;

    /// <summary>Blackboard key of the item.</summary>
    [DataField]
    public string Key = "TradeUpTarget";

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _tradeUp = sysManager.GetEntitySystem<MobTradeUpSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (_entManager.TryGetComponent<MobTradeUpComponent>(owner, out var comp)
            && blackboard.TryGetValue<EntityUid>(Key, out var target, _entManager))
            _tradeUp.Begin((owner, comp), target);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<MobTradeUpComponent>(owner, out var comp)
            || !blackboard.TryGetValue<EntityUid>(Key, out var target, _entManager))
            return HTNOperatorStatus.Failed;

        if (_timing.CurTime < comp.SwapAt)
            return HTNOperatorStatus.Continuing;

        return _tradeUp.Swap((owner, comp), target) ? HTNOperatorStatus.Finished : HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        blackboard.Remove<EntityUid>(Key);
    }
}
