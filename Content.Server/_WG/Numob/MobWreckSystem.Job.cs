using Content.Server.Medical.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC;
using Content.Shared._WG.Numob;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._WG.Numob;

/// <summary>Raised on a mob about to leave its home for a wreck; cancel it to keep the mob aboard.</summary>
[ByRefEvent]
public record struct MobWreckVetoEvent(bool Cancelled = false);

/// <summary>Where a mob's trip to a wreck stands.</summary>
public enum MobWreckStage : byte
{
    None,

    /// <summary>On its way to what it wants, and taking it.</summary>
    Out,

    /// <summary>On its way home.</summary>
    Home,
}

/// <summary>The <c>Wreck</c> job: out to an item or a body on a wreck or adrift, on to the next, then home.</summary>
public sealed partial class MobWreckSystem : IMobJob
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private MobErrandSystem _errands = default!;
    [Dependency] private MobEvaGearSystem _gear = default!;
    [Dependency] private MobEvaSystem _eva = default!;
    [Dependency] private MobInventorySystem _inventory = default!;
    [Dependency] private MobItemUseSystem _items = default!;
    [Dependency] private MobJobSystem _jobs = default!;
    [Dependency] private MobLootSystem _loot = default!;
    [Dependency] private MobMotiveSystem _motives = default!;
    [Dependency] private MobNavigationSystem _navigation = default!;
    [Dependency] private MobSupplySystem _supply = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;

    private static readonly IReadOnlyCollection<string> JobStages = MobJobSystem.StagesOf<MobWreckStage>();

    private static readonly string[] HealingSource = { "Healing" };

    /// <summary>How near an item or a body the mob goes to take from it.</summary>
    private const float TakeReach = 1.2f;

    /// <summary>How hurt a mob may be, from 0 to 1, and still go outside.</summary>
    private const float MostHurt = 0.3f;

    /// <summary>How long a mob has to fetch a suit for a trip before another may try.</summary>
    private static readonly TimeSpan SuitTime = TimeSpan.FromSeconds(90);

    /// <summary>Time between two looks at whether the mob is in its suit yet.</summary>
    private static readonly TimeSpan SuitCheck = TimeSpan.FromSeconds(5);

    private const string TraceKind = "wreck";

    /// <summary>The mob of each ship that is getting into a suit for a trip outside.</summary>
    private readonly Dictionary<EntityUid, (EntityUid Mob, TimeSpan Until)> _suiting = new();

    private readonly HashSet<Entity<MobStateComponent>> _bodies = new();
    private readonly List<EntityUid> _patients = new();
    private readonly List<EntityUid> _places = new();

    string IMobJob.JobName => "Wreck";
    int IMobJob.Priority => 30;
    MobJobCategory IMobJob.Category => MobJobCategory.Routine;
    IReadOnlyCollection<string> IMobJob.Stages => JobStages;
    string IMobJob.Stage(EntityUid mob) => Stage(mob).ToString();
    int IMobJob.Revision(EntityUid mob) => CompOrNull<MobWrecksComponent>(mob)?.Revision ?? 0;

    bool IMobJob.Goal(EntityUid mob, out EntityCoordinates goal, out float? range)
    {
        goal = default;
        range = null;
        if (!TryComp<MobWrecksComponent>(mob, out var comp))
            return false;

        float reach;
        switch (Stage(mob))
        {
            case MobWreckStage.Out when comp.Target is { } target:
                goal = _navigation.LegOut(mob, HomeOf(comp), Spot(target), TakeReach, out reach);
                break;
            case MobWreckStage.Home when !TerminatingOrDeleted(comp.Origin.EntityId):
                goal = _navigation.LegHome(mob, comp.Origin, out reach);
                break;
            default:
                return false;
        }

        range = reach;
        return true;
    }

    HTNOperatorStatus IMobJob.Act(EntityUid mob, string stage)
    {
        if (!TryComp<MobWrecksComponent>(mob, out var comp))
            return HTNOperatorStatus.Failed;

        // The walk outside is over a tank of air, so internals are seen to at the end of each leg.
        _eva.Prepare(mob);
        Entity<MobWrecksComponent> ent = (mob, comp);
        if (stage != nameof(MobWreckStage.Out) || comp.Target is not { } target
            || !_interaction.InRangeUnobstructed(mob, _items.ReachPoint(target)))
            return HTNOperatorStatus.Finished;

        if (comp.Goal != MobWreckGoal.Body)
        {
            var taken = Take(ent, target);
            Note(mob, $"{(taken ? "took" : "could not take")} {ToPrettyString(target)}");
            Next(ent, taken);
            return HTNOperatorStatus.Finished;
        }

        if (!TryComp<MobLootComponent>(mob, out var loot))
        {
            Next(ent, false);
            return HTNOperatorStatus.Finished;
        }

        var now = _timing.CurTime;
        if (comp.TakeAt is not { } at)
        {
            comp.TakeAt = now + _loot.Begin((mob, loot), target);
            return HTNOperatorStatus.Continuing;
        }

        if (now < at)
            return HTNOperatorStatus.Continuing;

        comp.TakeAt = null;
        if (_loot.TakeOne((mob, loot), target) && ++comp.Taken < comp.MaxItems)
            return HTNOperatorStatus.Continuing;

        Note(mob, $"done with body {ToPrettyString(target)}");
        Next(ent, true);
        return HTNOperatorStatus.Finished;
    }

    void IMobJob.GoalStarted(EntityUid mob)
    {
        if (_ai.Tracing && ((IMobJob) this).Goal(mob, out var goal, out var range))
            Note(mob, $"leg to {goal} within {range:0.0}, from {Transform(mob).Coordinates}, "
                + $"adrift {_ai.IsAdrift(mob)}");
    }

    void IMobJob.GoalUnreachable(EntityUid mob, MobJobFailure failure) => Failed(mob, failure.ToString());

    void IMobJob.GoalEnded(EntityUid mob, MobJobEnd end)
    {
        if (end == MobJobEnd.Failed)
            Failed(mob, "walk failed");
    }

    /// <summary>A target it can't get to is left a while. On the way home the next leg is simply tried again.</summary>
    private void Failed(EntityUid mob, string why)
    {
        if (!TryComp<MobWrecksComponent>(mob, out var comp) || comp.Target is not { } target)
            return;

        // The way to the airlock can be blocked for a moment, by a crewmate or a door.
        if (Transform(mob).GridUid == HomeOf(comp) && ++comp.FailedWalks < comp.WalkTries)
        {
            comp.Revision++;
            _jobs.Invalidate(mob);
            return;
        }

        Note(mob, $"gives up on {ToPrettyString(target)}: {why}");
        if (_unreached.Count > 256)
            _unreached.Clear();
        _unreached[target] = _timing.CurTime + comp.LeaveTime;
        Next((mob, comp), false);
    }

    /// <summary>What a mob could not get to, and until when everyone leaves it alone.</summary>
    private readonly Dictionary<EntityUid, TimeSpan> _unreached = new();

    /// <summary>Whether a hostile, a threat or more than a quiet noise calls the mob back.</summary>
    private bool Threatened(EntityUid mob)
    {
        var now = _timing.CurTime;
        return TryComp<MobSensesComponent>(mob, out var senses) && (senses.Hostile != null || now < senses.ThreatUntil
            || now < senses.AlertUntil && senses.AlertKind > MobAlertKind.Quiet);
    }

    private void InitializeJob()
    {
        SubscribeLocalEvent<MobWrecksComponent, MobOutsideReasonEvent>(
            (Entity<MobWrecksComponent> ent, ref MobOutsideReasonEvent args) =>
                args.Needed |= Stage(ent) != MobWreckStage.None);
        SubscribeLocalEvent<MobWrecksComponent, PlayerAttachedEvent>(
            (Entity<MobWrecksComponent> ent, ref PlayerAttachedEvent _) => End(ent));
        SubscribeLocalEvent<MobWrecksComponent, MobTraitsRemovedEvent>(
            (Entity<MobWrecksComponent> ent, ref MobTraitsRemovedEvent _) => End(ent));
        SubscribeLocalEvent<MobWrecksComponent, MobStandDownEvent>(
            (Entity<MobWrecksComponent> ent, ref MobStandDownEvent _) => End(ent));
    }

    /// <summary>Where the mob's trip stands.</summary>
    public MobWreckStage Stage(EntityUid mob)
    {
        if (!TryComp<MobWrecksComponent>(mob, out var comp))
            return MobWreckStage.None;

        if (comp.Returning)
            return MobWreckStage.Home;

        return comp.Target is { } target && !TerminatingOrDeleted(target) ? MobWreckStage.Out : MobWreckStage.None;
    }

    private EntityUid? HomeOf(MobWrecksComponent comp)
    {
        return TerminatingOrDeleted(comp.Origin.EntityId) ? null : comp.Origin.EntityId;
    }

    /// <summary>Where the mob stands to take the thing. One adrift has no grid to give coordinates on.</summary>
    private EntityCoordinates Spot(EntityUid target)
    {
        return Transform(target).GridUid == null ? Transform(_items.ReachPoint(target)).Coordinates
            : _items.TakeSpot(target);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (!_ai.Running)
            return;

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MobWrecksComponent, ActiveNPCComponent, NumobComponent>();
        while (query.MoveNext(out var uid, out var comp, out _, out var ai))
        {
            if (!ai.Live || now < comp.NextSearch)
                continue;

            Entity<MobWrecksComponent> ent = (uid, comp);
            if (Stage(uid) == MobWreckStage.None && comp.Target == null)
            {
                // Spread by the first look, so a crew spawned together does not search in one tick.
                var first = comp.NextSearch == TimeSpan.Zero;
                comp.NextSearch = now + (first ? comp.SearchInterval * ((uid.Id % 20) / 20f)
                    : _ai.Pace(uid, comp.SearchInterval));
                if (!first)
                    SetOut(ent);
                continue;
            }

            comp.NextSearch = now + TimeSpan.FromSeconds(1);
            Watch(ent, now);
        }
    }

    /// <summary>
    /// Turns the mob back for low air, a hostile, its ship under way or a trip too long, and ends the trip aboard.
    /// </summary>
    private void Watch(Entity<MobWrecksComponent> ent, TimeSpan now)
    {
        var comp = ent.Comp;
        var aboard = Transform(ent).GridUid is { } grid && grid == HomeOf(comp) && !_ai.IsAdrift(ent);
        if (comp.Returning)
        {
            if (aboard || HomeOf(comp) == null)
                End(ent);
            return;
        }

        var why = comp.Target is not { } target || TerminatingOrDeleted(target) ? "target gone"
            : Threatened(ent) ? "hostile about"
            : _motives.HomeUnderWay(ent) ? "ship under way"
            : !HasAir(ent) ? "low air"
            : now >= comp.Until ? "out too long"
            : Vetoed(ent) ? "called back"
            : !Allowed(ent, target) ? "target taken or its wreck manned"
            : null;
        if (why == null)
            return;

        Note(ent, $"turns back: {why}");
        if (aboard)
            End(ent);
        else
            TurnBack(ent);
    }

    private bool Vetoed(EntityUid mob)
    {
        if (CompOrNull<BuckleComponent>(mob)?.Buckled == true)
            return true;

        var veto = new MobWreckVetoEvent();
        RaiseLocalEvent(mob, ref veto);
        return veto.Cancelled;
    }

    /// <summary>Whether the target can still be had: nobody else carries it, and its wreck is one still.</summary>
    private bool Allowed(Entity<MobWrecksComponent> ent, EntityUid target)
    {
        return (Transform(target).GridUid is not { } grid || IsWreck(ent, grid))
               && (ent.Comp.Goal == MobWreckGoal.Body || _items.IsFree(ent, target))
               && !_errands.ClaimedByOther(ent, target);
    }

    /// <summary>Whether the mob has the air for a trip. One that vacuum can't hurt always has.</summary>
    private bool HasAir(Entity<MobWrecksComponent> ent)
    {
        return _eva.IsImmune(ent) || _eva.TryGetWornTank(ent, EnsureComp<MobEvaComponent>(ent), out _, out var gas)
            && gas.Air.Pressure >= ent.Comp.LeastAir;
    }

    /// <summary>Looks for something worth a trip from aboard its home, and sets out for it.</summary>
    private void SetOut(Entity<MobWrecksComponent> ent)
    {
        if (!TryHome(ent, out var home) || Transform(ent).GridUid != home.Owner || _ai.IsAdrift(ent)
            || _ai.Hurt(ent) > MostHurt || !_gear.HasJetpack(ent.Owner) || !HasAir(ent) || !_inventory.IsCalm(ent)
            || _motives.HomeUnderWay(ent)
            || _jobs.TryGetActiveJob(ent, out _, out _) || Vetoed(ent)
            || !TryPick(ent, home, out var target, out var goal))
            return;

        if (!SuitedUp(ent))
        {
            Note(ent, $"stays: {_eva.ReadyDetail(ent)}");
            if (WantsSuit(ent))
                ent.Comp.NextSearch = _timing.CurTime + SuitCheck;
            return;
        }

        ent.Comp.Origin = Transform(ent).Coordinates;
        ent.Comp.Until = _timing.CurTime + ent.Comp.MaxTime;
        ent.Comp.Taken = 0;
        GoFor(ent, target, goal);
    }

    /// <summary>
    /// Whether the mob is sealed and has air for a trip outside, its helmet put up if it was down. One with no suit on
    /// gets a reason to fetch one, a single mob of each ship at a time.
    /// </summary>
    public bool SuitedUp(EntityUid mob)
    {
        // The suit's helmet may be down in good air.
        if (_eva.CanPrepare(mob) || _gear.RaiseHelmet(mob) && _eva.CanPrepare(mob))
            return true;

        var suitUp = new MobSuitUpEvent();
        RaiseLocalEvent(mob, ref suitUp);
        if (_eva.CanPrepare(mob))
            return true;

        var now = _timing.CurTime;
        if (_ai.Hurt(mob) <= MostHurt && TryHome(mob, out var home)
            && (!_suiting.TryGetValue(home, out var other) || now >= other.Until))
            _suiting[home] = (mob, now + SuitTime);

        return false;
    }

    /// <summary>Whether the mob is to fetch a suit from its ship for a trip outside.</summary>
    public bool WantsSuit(EntityUid mob)
    {
        return CompOrNull<MobLeashComponent>(mob)?.HomeGrid is { } home && _suiting.TryGetValue(home, out var suiting)
               && suiting.Mob == mob && _timing.CurTime < suiting.Until;
    }

    private void GoFor(Entity<MobWrecksComponent> ent, EntityUid target, MobWreckGoal goal)
    {
        if (!_errands.TryClaim(ent, target, ent.Comp.MaxTime))
            return;

        ent.Comp.Target = target;
        ent.Comp.Goal = goal;
        ent.Comp.FailedWalks = 0;
        ent.Comp.TakeAt = null;
        ent.Comp.Returning = false;
        ent.Comp.Revision++;
        ent.Comp.NextSearch = _timing.CurTime;
        _jobs.Invalidate(ent);
        Note(ent, $"goes for {goal} {ToPrettyString(target)}");
    }

    /// <summary>Lets the target go and takes on the next one near, else turns for home.</summary>
    private void Next(Entity<MobWrecksComponent> ent, bool taken)
    {
        var comp = ent.Comp;
        if (comp.Target is { } old)
        {
            _errands.Release(ent, old);
            if (!taken)
                _errands.Reject(ent, old, comp.LeaveTime);
        }

        comp.Target = null;
        if (taken && comp.Goal != MobWreckGoal.Body)
            comp.Taken++;

        if (comp.Taken < comp.MaxItems && _timing.CurTime < comp.Until && HasAir(ent) && TryHome(ent, out var home)
            && TryPick(ent, home, out var target, out var goal))
        {
            GoFor(ent, target, goal);
            if (comp.Target != null)
                return;
        }

        TurnBack(ent);
    }

    private void TurnBack(Entity<MobWrecksComponent> ent)
    {
        if (ent.Comp.Target is { } target)
            _errands.Release(ent, target);

        ent.Comp.Target = null;
        ent.Comp.TakeAt = null;
        ent.Comp.Returning = true;
        ent.Comp.Revision++;
        _jobs.Invalidate(ent);
    }

    private void End(Entity<MobWrecksComponent> ent)
    {
        if (ent.Comp.Target == null && !ent.Comp.Returning)
            return;

        TurnBack(ent);
        ent.Comp.Returning = false;
        ent.Comp.NextSearch = _timing.CurTime + ent.Comp.SearchInterval;
    }

    private bool Take(Entity<MobWrecksComponent> ent, EntityUid item)
    {
        if (ent.Comp.Goal == MobWreckGoal.Item)
            return TryComp<MobLootComponent>(ent, out var loot) && _loot.TakeItem((ent, loot), item);

        return _items.IsFree(ent, item) && _items.OpenFor(ent, item) && _inventory.TakeInto(ent, item);
    }

    /// <summary>
    /// What the mob wants most out there: medicine for someone hurt, then an item, then a body to search.
    /// </summary>
    private bool TryPick(Entity<MobWrecksComponent> ent, Entity<MapGridComponent> home, out EntityUid target,
        out MobWreckGoal goal)
    {
        target = default;
        goal = MobWreckGoal.Medicine;
        _places.Clear();
        foreach (var wreck in Near(home, ent.Comp.Range))
        {
            if (IsWreck(ent, wreck))
                _places.Add(wreck);
        }

        // Things adrift have the map itself for a parent.
        if (Transform(home).MapUid is { } space)
            _places.Add(space);

        if (NeedsMedicine(ent, home) && FindMedicine(ent, home, _places) is { } medicine)
        {
            target = medicine;
            return true;
        }

        if (!TryComp<MobLootComponent>(ent, out var loot) || !_motives.Worth(ent, MobAct.Loot).Allowed)
            return false;

        goal = MobWreckGoal.Item;
        if (_loot.FindOn((ent, loot), _places, item => Reachable(ent, home, item)) is { } item)
        {
            target = item;
            return true;
        }

        goal = MobWreckGoal.Body;
        var centre = _transform.GetMapCoordinates(home);
        var bounds = _transform.GetWorldMatrix(home).TransformBox(home.Comp.LocalAABB).Enlarged(ent.Comp.Range);
        _bodies.Clear();
        _lookup.GetEntitiesIntersecting(centre.MapId, bounds, _bodies);
        foreach (var body in _bodies)
        {
            var grid = Transform(body).GridUid;
            if (grid == home.Owner || grid != null && !_places.Contains(grid.Value)
                || !_mobState.IsDead(body, body.Comp)
                || !Reachable(ent, home, body) || !_loot.CanLoot((ent, loot), body))
                continue;

            target = body;
            return true;
        }

        return false;
    }

    /// <summary>Whether the thing is near enough, not given up on or claimed, and not walled in.</summary>
    private bool Reachable(Entity<MobWrecksComponent> ent, Entity<MapGridComponent> home, EntityUid thing)
    {
        return InReach(home, _transform.GetWorldPosition(thing), ent.Comp.Range)
               && !_errands.Rejected(ent, thing) && !_errands.ClaimedByOther(ent, thing)
               && !(_unreached.TryGetValue(thing, out var left) && _timing.CurTime < left)
               && (Transform(thing).GridUid is not { } grid || _navigation.TryWayIn(grid, Spot(thing), out _, out _));
    }

    /// <summary>
    /// Whether someone aboard is hurt with nothing aboard that would treat them. Fills the list of the hurt.
    /// </summary>
    private bool NeedsMedicine(Entity<MobWrecksComponent> ent, Entity<MapGridComponent> home)
    {
        _patients.Clear();
        var query = EntityQueryEnumerator<NumobComponent, DamageableComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var damage, out var xform))
        {
            if (xform.GridUid == home.Owner && damage.TotalDamage > 0 && !_mobState.IsDead(uid)
                && (uid == ent.Owner || _ai.IsAlly(ent, uid)))
                _patients.Add(uid);
        }

        if (_patients.Count == 0 || TryComp<MobItemUseComponent>(ent, out var use) && CarriesMedicine((ent, use)))
            return false;

        _aboardOnly[0] = home.Owner;
        return FindMedicine(ent, home, _aboardOnly) == null;
    }

    private readonly List<EntityUid> _aboardOnly = new() { default };

    private bool CarriesMedicine(Entity<MobItemUseComponent> ent)
    {
        foreach (var patient in _patients)
        {
            if (_items.CarriesTreatment(ent, patient))
                return true;
        }

        return false;
    }

    /// <summary>
    /// An item on one of the grids, loose or in storage, that would treat someone on the list of the hurt.
    /// </summary>
    private EntityUid? FindMedicine(Entity<MobWrecksComponent> ent, Entity<MapGridComponent> home,
        List<EntityUid> grids)
    {
        foreach (var grid in grids)
        {
            foreach (var item in _ai.ItemsOnGrid(grid, HealingSource))
            {
                if (!TerminatingOrDeleted(item) && TreatsAny(item) && _items.IsFree(ent, item)
                    && (grid == home.Owner || Reachable(ent, home, item)))
                    return item;
            }

            foreach (var point in _supply.GetPoints(grid))
            {
                if (TerminatingOrDeleted(point) || !_supply.IsPoint(point) || !_supply.MayUse(ent, point)
                    || _items.FindStored(point, TreatsAny) is not { } stored
                    || grid != home.Owner && !Reachable(ent, home, stored))
                    continue;

                return stored;
            }
        }

        return null;
    }

    private bool TreatsAny(EntityUid item)
    {
        if (!TryComp<HealingComponent>(item, out var healing))
            return false;

        foreach (var patient in _patients)
        {
            if (_items.Treats(healing, patient))
                return true;
        }

        return false;
    }

    private void Note(EntityUid mob, string what)
    {
        if (_ai.Tracing)
            _ai.TraceNote(mob, TraceKind, what);
    }
}
