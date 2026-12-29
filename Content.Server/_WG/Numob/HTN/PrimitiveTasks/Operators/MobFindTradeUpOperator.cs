using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Pathfinding;

namespace Content.Server._WG.Numob.HTN.PrimitiveTasks.Operators;

/// <summary>Reads the gun or armour the mob means to swap to and where it is, and drops one it can't reach.</summary>
[NumobRequires(typeof(MobTradeUpComponent))]
public sealed partial class MobFindTradeUpOperator : MobOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private MobHazardSystem _hazards = default!;
    private MobItemUseSystem _items = default!;
    private MobTradeUpSystem _tradeUp = default!;
    private NumobSystem _ai = default!;
    private PathfindingSystem _pathfinding = default!;

    /// <summary>Blackboard key the item goes in.</summary>
    [DataField]
    public string Key = "TradeUpTarget";

    /// <summary>Blackboard key the place to go to goes in.</summary>
    [DataField]
    public string CoordinatesKey = "TradeUpCoordinates";

    /// <summary>How close to the item a path has to get for it to count as reachable.</summary>
    [DataField]
    public float Range = 1.5f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _hazards = sysManager.GetEntitySystem<MobHazardSystem>();
        _items = sysManager.GetEntitySystem<MobItemUseSystem>();
        _tradeUp = sysManager.GetEntitySystem<MobTradeUpSystem>();
        _ai = sysManager.GetEntitySystem<NumobSystem>();
        _pathfinding = sysManager.GetEntitySystem<PathfindingSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (blackboard.TryGetValue<EntityUid>(Key, out var target, _entManager)
            && _entManager.TryGetComponent<MobTradeUpComponent>(owner, out var comp))
            _tradeUp.NoteSeek((owner, comp), target);
    }

    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        base.PlanShutdown(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (PlanFailed(blackboard) && WalkFailed(blackboard, _entManager)
            && blackboard.TryGetValue<EntityUid>(Key, out var target, _entManager)
            && _entManager.TryGetComponent<MobTradeUpComponent>(owner, out var comp))
            _tradeUp.GiveUp((owner, comp), target);
    }

    protected override async Task<(bool Valid, Dictionary<string, object>? Effects)> PlanMob(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<MobTradeUpComponent>(owner, out var comp)
            || comp.Target is not { } target
            || !_tradeUp.Wants((owner, comp), target))
            return (false, null);

        var own = _entManager.GetComponent<TransformComponent>(owner).Coordinates;
        var spot = own;
        if (!_items.IsCarried(owner, target))
        {
            spot = _items.TakeSpot(target);
            if (_hazards.IsHazard(owner, spot))
            {
                _tradeUp.NoteSeek((owner, comp), target);
                return (false, null);
            }

            _ai.Tally(NumobStat.Paths);
            var path = await _pathfinding.GetPath(owner, own, spot, Range, cancelToken,
                _pathfinding.GetFlags(blackboard));
            if (cancelToken.IsCancellationRequested)
                return (false, null);

            if (path.Result != PathResult.Path)
            {
                _tradeUp.GiveUp((owner, comp), target);
                return (false, null);
            }
        }

        return (true, new Dictionary<string, object>
        {
            { Key, target },
            { CoordinatesKey, spot },
        });
    }
}
