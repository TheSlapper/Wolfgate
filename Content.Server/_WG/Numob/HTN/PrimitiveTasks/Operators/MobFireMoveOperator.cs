using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Movement.Components;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob.HTN.PrimitiveTasks.Operators;

/// <summary>Move while firing at a visible target.</summary>
[NumobRequires]
public sealed partial class MobFireMoveOperator : MobOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;
    private NumobSystem _ai = default!;
    private MobAimSystem _aim = default!;
    private MobCombatSystem _combat = default!;
    private NPCSteeringSystem _steering = default!;
    private SharedTransformSystem _transform = default!;

    private static readonly TimeSpan SightHold = TimeSpan.FromSeconds(0.5);

    /// <summary>Blackboard key set while this move added the mob's <see cref="NoRotateOnMoveComponent"/>.</summary>
    private const string NoRotateKey = "FireMoveNoRotate";

    /// <summary>Blackboard key set while the move keeps combat mode on with its firing stopped.</summary>
    private const string CombatKey = "FireMoveCombatOn";

    /// <summary>When the move's steering stops.</summary>
    [DataField]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.TaskFinished;

    /// <summary>Blackboard key of the coordinates to move to.</summary>
    [DataField(required: true)]
    public string TargetKey = default!;

    /// <summary>Blackboard key of a path found while planning.</summary>
    [DataField]
    public string PathfindKey = NPCBlackboard.PathfindKey;

    /// <summary>Blackboard key of how close counts as arrived.</summary>
    [DataField]
    public string RangeKey = NumobBlackboard.MovementRange;

    /// <summary>Blackboard key of the time spent walking.</summary>
    [DataField]
    public string TimerKey = "FireMoveTimer";

    /// <summary>Blackboard key set when the target is reached by moving straight at it, off a grid.</summary>
    [DataField]
    public string DirectMoveKey = NumobBlackboard.DirectMoveTarget;

    /// <summary>Ends the move once the mob sees its target.</summary>
    [DataField]
    public bool StopOnLineOfSight;

    /// <summary>Removes the target coordinates from the blackboard when the move ends.</summary>
    [DataField]
    public bool RemoveKeyOnFinish = true;

    /// <summary>The walk fails after this many seconds.</summary>
    [DataField]
    public float Timeout = 12f;

    /// <summary>The decision written to the mob's log when the walk starts.</summary>
    [DataField]
    public MobDecisionKind Decision = MobDecisionKind.None;

    /// <summary>Walks to where the hostile is while the mob sees it or just lost it, not to the planned spot.</summary>
    [DataField]
    public bool FollowHostile;

    /// <summary>How far the hostile moves from the walk's end before the walk is turned towards it.</summary>
    [DataField]
    public float FollowGap = 2f;

    /// <summary>Fires as fast as the gun allows, full auto if it has it, with no wait and a wide aim.</summary>
    [DataField]
    public bool Magdump;

    /// <summary>How far off the hostile the gun may point for a magdump shot.</summary>
    [DataField]
    public Angle MagdumpAccuracy = Angle.FromDegrees(60);

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _ai = sysManager.GetEntitySystem<NumobSystem>();
        _aim = sysManager.GetEntitySystem<MobAimSystem>();
        _combat = sysManager.GetEntitySystem<MobCombatSystem>();
        _steering = sysManager.GetEntitySystem<NPCSteeringSystem>();
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        blackboard.SetValue(TimerKey, _timing.CurTime + TimeSpan.FromSeconds(Timeout));
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var coordinates, _entManager)
            || _entManager.Deleted(coordinates.EntityId))
            return;

        var steering = _steering.Register(owner, coordinates);
        steering.ArriveOnLineOfSight = StopOnLineOfSight;
        if (blackboard.TryGetValue<float>(RangeKey, out var range, _entManager))
            steering.Range = range;

        if (blackboard.TryGetValue<PathResultEvent>(PathfindKey, out var result, _entManager))
        {
            steering.DirectMove = false;
            var own = _transform.GetMapCoordinates(owner);
            _steering.PrunePath(owner, own, _transform.ToMapCoordinates(coordinates).Position - own.Position,
                result.Path);
            steering.CurrentPath = new Queue<PathPoly>(result.Path);
        }
        else if (blackboard.TryGetValue<bool>(DirectMoveKey, out var direct, _entManager) && direct)
        {
            steering.DirectMove = true;
        }

        if (Decision != MobDecisionKind.None)
            _ai.Log(owner, Decision);
    }

    /// <summary>Stops walking and firing and clears the operator's keys.</summary>
    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _steering.Unregister(owner);
        StopFiring(owner, blackboard, true);
        blackboard.Remove<TimeSpan>(TimerKey);
        blackboard.Remove<bool>(DirectMoveKey);
        blackboard.Remove<PathResultEvent>(PathfindKey);
        if (RemoveKeyOnFinish)
            blackboard.Remove<EntityCoordinates>(TargetKey);
    }

    /// <summary>
    /// Stops firing. Combat mode stays on while <paramref name="leave"/> is off, as each toggle is networked.
    /// </summary>
    private void StopFiring(EntityUid owner, NPCBlackboard blackboard, bool leave)
    {
        if (blackboard.TryGetValue<bool>(NoRotateKey, out var added, _entManager) && added)
        {
            _entManager.RemoveComponent<NoRotateOnMoveComponent>(owner);
            blackboard.Remove<bool>(NoRotateKey);
        }

        // A magdump's wide aim and lack of any wait end with it.
        if (leave && !Magdump && _aim.KeepFiring(owner))
        {
            blackboard.Remove<bool>(CombatKey);
            return;
        }

        var stopped = _entManager.RemoveComponent<NPCRangedCombatComponent>(owner);
        if (!leave)
        {
            if (stopped)
                blackboard.SetValue(CombatKey, true);
            return;
        }

        if (stopped || blackboard.TryGetValue<bool>(CombatKey, out var kept, _entManager) && kept)
            _entManager.System<SharedCombatModeSystem>().SetInCombatMode(owner, false);
        blackboard.Remove<bool>(CombatKey);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entManager.TryGetComponent<NPCSteeringComponent>(owner, out var steering))
        {
            _ai.TraceNote(owner, "move", "no steering");
            return HTNOperatorStatus.Failed;
        }

        if (_timing.CurTime >= blackboard.GetValueOrDefault<TimeSpan>(TimerKey, _entManager))
        {
            _ai.TraceNote(owner, "move", "timed out");
            return HTNOperatorStatus.Failed;
        }

        var armed = _combat.HasGun(owner) && !_combat.HasEmptyGun(owner);
        if (_entManager.TryGetComponent<MobSensesComponent>(owner, out var senses)
            && senses.Hostile is { } hostile
            && senses.HostileVisible
            && armed)
        {
            var fresh = !_entManager.HasComponent<NPCRangedCombatComponent>(owner);
            var ranged = _entManager.EnsureComponent<NPCRangedCombatComponent>(owner);
            ranged.Target = hostile;
            if (blackboard.TryGetValue<float>(NPCBlackboard.RotateSpeed, out var rotSpeed, _entManager))
                ranged.RotationSpeed = new Angle(rotSpeed);

            if (Magdump)
            {
                if (fresh)
                    _combat.SelectFullAuto(owner);

                // Set each tick, as the aim system adds a reaction wait to the delay when it engages.
                ranged.ShootDelay = 0f;
                ranged.AccuracyThreshold = MagdumpAccuracy;
            }

            // The aim turns it at its target, so its steps must not turn it back each tick: both turns are sent.
            if (!_entManager.HasComponent<NoRotateOnMoveComponent>(owner))
            {
                _entManager.AddComponent<NoRotateOnMoveComponent>(owner);
                blackboard.SetValue(NoRotateKey, true);
            }
        }
        else if (!armed || senses == null || _timing.CurTime - senses.LastSeen > SightHold)
        {
            StopFiring(owner, blackboard, !armed || senses?.Hostile == null);
        }

        if (FollowHostile && senses != null)
            Follow(owner, senses, steering);

        if (steering.Status == SteeringStatus.NoPath)
        {
            if (_ai.Tracing)
                _ai.TraceNote(owner, "move", $"no path to {steering.Coordinates}, path {steering.CurrentPath.Count}, "
                    + $"pathfind {steering.Pathfind}, direct {steering.DirectMove}");
            Refuse(owner, blackboard);
            return HTNOperatorStatus.Failed;
        }

        return steering.Status == SteeringStatus.InRange ? HTNOperatorStatus.Finished : HTNOperatorStatus.Continuing;
    }

    /// <summary>Turns the walk towards the hostile's place once it has moved far enough from the walk's end.</summary>
    private void Follow(EntityUid owner, MobSensesComponent senses, NPCSteeringComponent steering)
    {
        if (senses.Hostile == null
            || !senses.HostileVisible && _timing.CurTime - senses.LastSeen > senses.Intuition)
            return;

        var hostile = _ai.ToMap(senses.HostilePosition);
        var end = _transform.ToMapCoordinates(steering.Coordinates);
        if (hostile.MapId != end.MapId || (hostile.Position - end.Position).Length() <= FollowGap
            || !_ai.IsInsideLeash(owner, _transform.GetGrid(senses.HostilePosition), hostile))
            return;

        // A new end drops the planned path, so steering finds its own way there.
        _steering.Register(owner, senses.HostilePosition, steering);
        if (_ai.Tracing)
            _ai.TraceNote(owner, "move", $"follows hostile to {senses.HostilePosition}");
    }

    /// <summary>Keeps a cover point the mob found no way to out of its next picks.</summary>
    private void Refuse(EntityUid owner, NPCBlackboard blackboard)
    {
        if (!_entManager.TryGetComponent<MobCoverComponent>(owner, out var cover)
            || !blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var coordinates, _entManager))
            return;

        if (cover.Refused.Count >= cover.MaxRefused)
            cover.Refused.Clear();

        cover.Refused[coordinates.Position.Floored()] = _timing.CurTime + cover.RefuseTime;
    }
}
