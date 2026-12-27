using Content.Shared.Bed.Sleep;
using Robust.Shared.Player;

namespace Content.Server._WG.Numob;

/// <summary>Wakes a numob when what put it to sleep wears off, as a player wakes by hand.</summary>
public sealed partial class MobWakeSystem : EntitySystem
{
    [Dependency] private SleepingSystem _sleeping = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ForcedSleepingComponent, ComponentShutdown>(OnSleepOver);
    }

    private void OnSleepOver(Entity<ForcedSleepingComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent) && HasComp<NumobComponent>(ent) && !HasComp<ActorComponent>(ent))
            _sleeping.TryWaking(ent.Owner, true);
    }
}
