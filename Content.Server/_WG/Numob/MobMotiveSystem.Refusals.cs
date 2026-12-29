using Content.Server.Cuffs;
using Content.Shared.ActionBlocker;
using Content.Shared.Cuffs.Components;
using Content.Shared.DoAfter;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.NPC.Systems;
using Content.Shared.Strip.Components;
using Content.Shared._WG.Numob;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>Refusals: how a mob answers being cuffed, stripped or dragged, by its motives.</summary>
public sealed partial class MobMotiveSystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private CuffableSystem _cuffs = default!;
    [Dependency] private MobAggroSystem _aggro = default!;
    [Dependency] private MobJobSystem _jobs = default!;
    [Dependency] private MobMoraleSystem _morale = default!;
    [Dependency] private MobSensesSystem _senses = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private PullingSystem _pulling = default!;

    private static readonly string[] RefuseNames =
        Array.ConvertAll(Enum.GetNames<MobRefusal>(), name => $"MotiveRefuse{name}");

    /// <summary>How often do-afters on mobs are looked for.</summary>
    private static readonly TimeSpan DoAfterScan = TimeSpan.FromSeconds(0.25);

    /// <summary>How often each mob is checked for a drag, cuffs to slip and being stranded.</summary>
    private static readonly TimeSpan MobScan = TimeSpan.FromSeconds(1);

    /// <summary>Slots the mob checks are spread over, by entity id, so they don't all fall in one tick.</summary>
    private const int ScanSlots = 30;

    /// <summary>How long a mob steps away from the one it refuses.</summary>
    private static readonly TimeSpan StepAwayTime = TimeSpan.FromSeconds(2);

    /// <summary>How long a mob that fights a refusal holds the grudge.</summary>
    private static readonly TimeSpan FightGrudge = TimeSpan.FromMinutes(2);

    /// <summary>A mob cuffed by the same one again within this time of stepping away fights instead.</summary>
    private static readonly TimeSpan PersistTime = TimeSpan.FromSeconds(5);

    /// <summary>Wait between tries at the cuffs, in which a cuffed mob runs for cover.</summary>
    private static readonly TimeSpan BreakoutRetry = TimeSpan.FromSeconds(15);

    /// <summary>How long a cuffed mob stands still for a try to start, as moving breaks it off.</summary>
    private static readonly TimeSpan BreakoutHold = TimeSpan.FromSeconds(3);

    /// <summary>Speed in m/s above which a dragged mob can't work at its cuffs.</summary>
    private const float DraggedSpeed = 0.1f;

    private TimeSpan _nextDoAfterScan;
    private EntityQuery<HandcuffComponent> _handcuffQuery;
    private EntityQuery<PullableComponent> _pullableQuery;

    private void InitializeRefusals()
    {
        _handcuffQuery = GetEntityQuery<HandcuffComponent>();
        _pullableQuery = GetEntityQuery<PullableComponent>();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        if (now >= _nextDoAfterScan)
        {
            _nextDoAfterScan = now + DoAfterScan;
            ScanDoAfters(now);
        }

        ScanMobs(now);
    }

    /// <summary>Whether the mob is stepping away from one it refuses (<see cref="NumobSystem.PlanRoot"/>).</summary>
    public bool Refusing(EntityUid mob)
    {
        return _query.TryComp(mob, out var motive) && motive.RefuseFrom != null && _timing.CurTime < motive.RefuseUntil;
    }

    /// <summary>The one the mob is stepping away from, while it refuses.</summary>
    public EntityUid? RefusingFrom(EntityUid mob)
    {
        return _query.TryComp(mob, out var motive) && _timing.CurTime < motive.RefuseUntil ? motive.RefuseFrom : null;
    }

    /// <summary>Cuffings and strippings under way. Few do-afters run at once, so they are walked, not mobs.</summary>
    private void ScanDoAfters(TimeSpan now)
    {
        var doing = EntityQueryEnumerator<ActiveDoAfterComponent, DoAfterComponent>();
        while (doing.MoveNext(out var user, out _, out var doAfters))
        {
            foreach (var doAfter in doAfters.DoAfters.Values)
            {
                if (doAfter.Completed || doAfter.Cancelled || doAfter.Args.Target is not { } target || target == user
                    || !_query.TryComp(target, out var motive))
                    continue;

                if (doAfter.Args.Event is StrippableDoAfterEvent)
                    Refuse((target, motive), MobRefusal.Stripped, user, now);
                else if (doAfter.Args.Used is { } used && _handcuffQuery.HasComp(used) && !_ai.IsRestrained(target))
                    Refuse((target, motive), MobRefusal.Cuffed, user, now);
            }
        }
    }

    /// <summary>Drags on mobs that are not cuffed, cuffs to slip, and being stranded: each mob once a second.</summary>
    private void ScanMobs(TimeSpan now)
    {
        var mobs = EntityQueryEnumerator<MobMotiveComponent, NumobComponent>();
        while (mobs.MoveNext(out var uid, out var motive, out var ai))
        {
            if (motive.NextScan == TimeSpan.Zero)
            {
                motive.NextScan = now + MobScan * (uid.Id % ScanSlots) / ScanSlots;
                continue;
            }

            if (now < motive.NextScan)
                continue;

            motive.NextScan = now + MobScan;
            if (!ai.Live)
                continue;

            UpdateOutside((uid, motive));
            var restrained = _ai.IsRestrained(uid);
            if (!restrained && _pullableQuery.TryComp(uid, out var pullable) && pullable.Puller is { } puller)
                Refuse((uid, motive), MobRefusal.Dragged, puller, now);
            else if (restrained)
                UpdateBreakout((uid, motive), now);

            if (!restrained && _mobState.IsAlive(uid))
                UpdateStranded((uid, motive), now);
        }
    }

    /// <summary>Answers a refusal as the mob's motives say, once per stretch of it.</summary>
    private void Refuse(Entity<MobMotiveComponent> mob, MobRefusal refusal, EntityUid by, TimeSpan now)
    {
        if (mob.Comp.Profile.Refuses[(int) refusal] is not { } response
            || mob.Comp.RefuseFrom == by && now < mob.Comp.AnsweredUntil
            || !_mobState.IsAlive(mob) || _faction.IsEntityFriendly(mob.Owner, by)
            || _morale.GetActingState(mob) == MobMoraleState.Surrender)
            return;

        var stuck = !_blocker.CanMove(mob);
        if (stuck && !_blocker.CanInteract(mob, by))
            return;

        // One in a seat or at a helm can't step away, and stepping away didn't stop one who goes on.
        if (refusal == MobRefusal.Cuffed && response == MobRefusalResponse.BreakFree
            && (stuck || mob.Comp.RefuseFrom == by && now - mob.Comp.RefuseUntil < PersistTime))
            response = MobRefusalResponse.Fight;

        mob.Comp.RefuseFrom = by;
        mob.Comp.RefuseUntil = now + StepAwayTime;
        mob.Comp.AnsweredUntil = now + StepAwayTime;
        _ai.Log(mob, RefuseNames[(int) refusal]);
        if (_ai.Tracing)
            _ai.TraceNote(mob, "motive", $"refuses {refusal} by {ToPrettyString(by)}: {response}");

        switch (response)
        {
            case MobRefusalResponse.Fight:
                mob.Comp.RefuseUntil = now;
                _aggro.Grudge(mob, by, now + FightGrudge);
                _senses.Rethink(mob);
                break;
            case MobRefusalResponse.BreakFree when refusal == MobRefusal.Dragged:
                mob.Comp.RefuseUntil = now;
                if (_pullableQuery.TryComp(mob, out var pullable))
                    _pulling.TryStopPull(mob, pullable, mob);
                break;
            default:
                _jobs.DropPlan(mob, "numob-motive-refuse");
                break;
        }
    }

    /// <summary>Whether the mob stands still to work at its cuffs (<see cref="NumobSystem.PlanRoot"/>).</summary>
    public bool BreakingOut(EntityUid mob)
    {
        return _query.TryComp(mob, out var motive) && motive.Profile.Refuses[(int) MobRefusal.Cuffed] != null
               && (_timing.CurTime < motive.BreakoutUntil || HasComp<ActiveDoAfterComponent>(mob));
    }

    /// <summary>Tries the player's own breakout from cuffs: the mob stops, then starts it on its next check.</summary>
    private void UpdateBreakout(Entity<MobMotiveComponent> mob, TimeSpan now)
    {
        if (mob.Comp.Profile.Refuses[(int) MobRefusal.Cuffed] != MobRefusalResponse.BreakFree
            || !_mobState.IsAlive(mob) || HasComp<ActiveDoAfterComponent>(mob)
            || _pullableQuery.TryComp(mob, out var pullable) && pullable.BeingPulled
            && _physicsQuery.TryComp(mob, out var body)
            && body.LinearVelocity.LengthSquared() > DraggedSpeed * DraggedSpeed)
            return;

        if (now >= mob.Comp.BreakoutUntil)
        {
            if (now < mob.Comp.NextBreakout)
                return;

            mob.Comp.NextBreakout = now + BreakoutRetry;
            mob.Comp.BreakoutUntil = now + BreakoutHold;
            _jobs.DropPlan(mob, "numob-motive-breakout");
            return;
        }

        mob.Comp.BreakoutUntil = now;
        _ai.Log(mob, RefuseNames[(int) MobRefusal.Cuffed]);
        if (_ai.Tracing)
            _ai.TraceNote(mob, "motive", "tries its cuffs");

        _cuffs.TryUncuff(mob, mob);
    }
}
