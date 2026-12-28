using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Content.Shared._WG.Numob;

namespace Content.Server._WG.Numob.HTN.Preconditions;

/// <summary>Checks the mob's motives say the act is worth it (<see cref="MobMotiveSystem.Worth"/>).</summary>
[NumobRequires]
public sealed partial class MobWantsPrecondition : HTNPrecondition
{
    private MobMotiveSystem _motives = default!;

    [DataField(required: true)]
    public MobAct Act;

    /// <summary>The act must also be worth at least as much to the mob as this one.</summary>
    [DataField]
    public MobAct? Over;

    /// <summary>Checks against the level where the mob stops, not where it starts, for an act already begun.</summary>
    [DataField]
    public bool Continuing;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _motives = sysManager.GetEntitySystem<MobMotiveSystem>();
    }

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var worth = _motives.Worth(owner, Act, !Continuing);
        return worth.Allowed && (Over is not { } other || worth.Score >= _motives.Worth(owner, other).Score);
    }
}
