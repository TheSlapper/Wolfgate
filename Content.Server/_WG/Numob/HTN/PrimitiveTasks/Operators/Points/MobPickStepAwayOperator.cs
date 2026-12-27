using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Robust.Shared.Random;

namespace Content.Server._WG.Numob.HTN.PrimitiveTasks.Operators.Points;

/// <summary>A short step away from the one the mob refuses (<see cref="MobMotiveSystem.RefusingFrom"/>).</summary>
[NumobRequires(typeof(MobMotiveComponent))]
public sealed partial class MobPickStepAwayOperator : MobPointOperator
{
    [Dependency] private IRobustRandom _random = default!;
    private MobMotiveSystem _motives = default!;

    /// <summary>How far the mob steps.</summary>
    [DataField]
    public float Step = 3f;

    /// <summary>Headings in degrees, off straight away, tried in order.</summary>
    [DataField]
    public List<float> Angles = new() { 0, 45, -45, 90, -90 };

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _motives = sysManager.GetEntitySystem<MobMotiveSystem>();
    }

    protected override async Task<(bool Valid, Dictionary<string, object>? Effects)> PlanMob(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (_motives.RefusingFrom(owner) is not { } from
            || !EntManager.TryGetComponent(from, out TransformComponent? fromXform))
            return (false, null);

        var xform = EntManager.GetComponent<TransformComponent>(owner);
        var own = TransformSystem.GetMapCoordinates(owner, xform);
        var threat = TransformSystem.GetMapCoordinates(from, fromXform);
        if (threat.MapId != own.MapId)
            return (false, null);

        var away = own.Position - threat.Position;
        var distance = away.Length();
        var direction = distance > 0.01f ? away / distance : _random.NextAngle().ToVec();
        var sample = await SampleHeadings(owner, xform.Coordinates, own, direction, Angles, Step, _ => true, threat,
            distance, Pathfinding.GetFlags(blackboard), cancelToken);
        return sample.Stopped ? (sample.Valid, sample.Effects) : (false, null);
    }
}
