namespace Content.Server._WG.Numob.HTN;

/// <summary>1 when everything in the target is food or drink to the mob.</summary>
public sealed partial class MobRefreshmentCon : MobUtilityConsideration
{
    public override float GetScore(IEntityManager entMan, EntityUid owner, EntityUid target)
    {
        return entMan.System<MobItemUseSystem>().IsRefreshment(owner, target) ? 1f : 0f;
    }
}
