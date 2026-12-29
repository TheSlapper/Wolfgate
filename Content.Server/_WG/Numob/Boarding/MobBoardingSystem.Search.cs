using System.Linq;
using Content.Server._DV.Execution;
using Content.Server.Bed.Components;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.DoAfter;
using Content.Shared.Execution;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Whitelist;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._WG.Numob.Boarding;

/// <summary>What boarders do aboard: rooms, things to take and people to bring back.</summary>
public sealed partial class MobBoardingSystem
{
    [Dependency] private ExecutionSystem _gunExecution = default!;
    [Dependency] private MobLootSystem _loot = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedExecutionSystem _execution = default!;
    [Dependency] private SharedHandsSystem _hands = default!;

    private static readonly EntityWhitelist Medicine = new() { Components = new[] { "Healing" } };

    private static readonly Vector2i[] Around = { new(0, 0), new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

    /// <summary>How long one treatment takes at most.</summary>
    private static readonly TimeSpan TreatTime = TimeSpan.FromSeconds(4);

    /// <summary>Treatments before someone is taken home as they are.</summary>
    private const int MaxTreatments = 3;

    /// <summary>How long a target the mob could not reach is left.</summary>
    private static readonly TimeSpan LeaveTime = TimeSpan.FromMinutes(3);

    /// <summary>Tries at killing someone who is down before the mob moves on.</summary>
    private const int FinishTries = 4;

    /// <summary>How near an enemy keeps a party on its way out from fetching one of its own.</summary>
    private const float ContestedRange = 8f;

    private readonly List<EntityUid> _aboard = new() { default };

    /// <summary>
    /// Sends the mob after the next thing its party wants in the rooms it knows, else to the next room, else home.
    /// </summary>
    private void Next(Entity<MobBoardingComponent> ent)
    {
        DropTarget(ent);
        if (TryFetchOwn(ent))
            return;

        var party = ent.Comp.Party;
        if (ent.Comp.Taken.Count < party.Purpose.MaxItems)
        {
            foreach (var goal in party.Purpose.Goals)
            {
                if (Pick(ent, goal) is not { } target)
                    continue;

                if (!_errands.TryClaim(ent, target, party.Purpose.MaxTime))
                    continue;

                ent.Comp.Target = target;
                ent.Comp.Treatments = 0;
                Note(ent, $"goes for {goal} {ToPrettyString(target)}");
                SetStage(ent, goal == MobBoardingGoal.Finish ? MobBoardingStage.Finish : MobBoardingStage.Take);
                return;
            }

            if (PickRoom(ent) is { } room)
            {
                ent.Comp.Room = room;
                Note(ent, $"searches the room at {room}");
                SetStage(ent, MobBoardingStage.Search);
                return;
            }
        }

        // With its hands full it comes back for the rest, as it does for rooms cut off from its way in. Else it is
        // done.
        if (ent.Comp.Taken.Count < party.Purpose.MaxItems)
        {
            ent.Comp.CutOff = ent.Comp.Group is { Entry.Docked: false } && RoomsLeft(party);
            if (!ent.Comp.CutOff)
                ent.Comp.Trips = party.Purpose.MaxTrips;
            else if (ent.Comp.Taken.Count == 0 && TryElsewhere(ent))
                return;
        }

        TurnBack(ent);
    }

    /// <summary>
    /// Sends a mob that has nothing to bring home and can't reach the other rooms round to another way in.
    /// </summary>
    private bool TryElsewhere(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        if (party.Recalled != null || ent.Comp.Trips >= party.Purpose.MaxTrips || !Aboard(ent)
            || ent.Comp.Group is not { } group || !HasAir(ent, party)
            || _gear.ThrustLeft(ent.Owner) < LeastThrust * 2f || !TryNewEntry(ent, group))
            return false;

        ent.Comp.Trips++;
        SetStage(ent, MobBoardingStage.Cross);
        return true;
    }

    /// <summary>
    /// Gives the group another way in once the one the mob used leads no farther, unless it has moved on already.
    /// False with none left.
    /// </summary>
    private bool TryNewEntry(Entity<MobBoardingComponent> ent, MobBoardingGroup group)
    {
        if (ent.Comp.WentIn != group.Entry.Inside)
            return true;

        Swap(ent.Comp.Party, group, "the rest is cut off from it");
        return !ent.Comp.Party.Shut.Contains(group.Entry.Inside);
    }

    private bool RoomsLeft(MobBoardingParty party)
    {
        _samples.Clear();
        _rooms.TryGetRooms(party.Target, _samples);
        foreach (var room in _samples)
        {
            if (!IsSearched(party, room))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Sends the mob to bring home one of its party who is down or dead aboard the target, if there is one.
    /// </summary>
    private bool TryFetchOwn(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        if (TerminatingOrDeleted(party.Target) || Transform(ent).GridUid != party.Target || _ai.IsAdrift(ent)
            || _ai.IsDowned(ent)
            || _motives.UnderWay(party.Target) || _motives.UnderWay(party.Home))
            return false;

        foreach (var own in party.Members.Concat(party.Dead))
        {
            if (own == ent.Owner || TerminatingOrDeleted(own) || !_ai.IsDowned(own)
                || Transform(own).GridUid != party.Target || _errands.Rejected(ent, own)
                || party.Recalled != null && Contested(party, own) || _wrecks.CrossesAlone(own)
                || !_errands.TryClaim(ent, own, party.Purpose.MaxTime))
                continue;

            DropTarget(ent);
            ent.Comp.Target = own;
            ent.Comp.Treatments = 0;
            Note(ent, $"goes for its own {ToPrettyString(own)}");
            SetStage(ent, MobBoardingStage.Rescue);
            return true;
        }

        return false;
    }

    /// <summary>Whether an enemy on its feet is near the fallen, so a party on its way out leaves them.</summary>
    private bool Contested(MobBoardingParty party, EntityUid fallen)
    {
        foreach (var hostile in party.Hostiles)
        {
            if (!TerminatingOrDeleted(hostile) && !TerminatingOrDeleted(fallen)
                && _transform.InRange(Transform(hostile).Coordinates, Transform(fallen).Coordinates, ContestedRange))
                return true;
        }

        return false;
    }

    /// <summary>Whether the mob is on its way to one of its own party.</summary>
    private static bool FetchesOwn(Entity<MobBoardingComponent> ent)
    {
        return ent.Comp is { Stage: MobBoardingStage.Rescue, Target: { } target }
               && (ent.Comp.Party.Members.Contains(target) || ent.Comp.Party.Dead.Contains(target));
    }

    private EntityUid? Pick(Entity<MobBoardingComponent> ent, MobBoardingGoal goal)
    {
        var party = ent.Comp.Party;
        switch (goal)
        {
            case MobBoardingGoal.Finish:
                foreach (var body in party.Fallen)
                {
                    if (!_mobState.IsDead(body) && Free(ent, body) && !party.Members.Contains(body)
                        && !_ai.IsAlly(ent, body))
                        return body;
                }

                return null;
            case MobBoardingGoal.Items when TryComp<MobLootComponent>(ent, out var loot):
                _aboard[0] = party.Target;
                return _loot.FindOn((ent, loot), _aboard, item => Free(ent, item))
                       ?? _loot.FindInSight((ent, loot), item => Free(ent, item));
            case MobBoardingGoal.Bodies when TryComp<MobLootComponent>(ent, out var loot):
                foreach (var body in party.Fallen)
                {
                    if (Free(ent, body) && _loot.CanLoot((ent, loot), body))
                        return body;
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>Whether the thing lies in a searched room and nobody else is after it.</summary>
    private bool Free(EntityUid mob, EntityUid thing)
    {
        return !TerminatingOrDeleted(thing) && !_errands.Rejected(mob, thing) && !_errands.ClaimedByOther(mob, thing)
               && Knows(Comp<MobBoardingComponent>(mob).Party, _items.ReachPoint(thing));
    }

    /// <summary>Whether the thing is in, or beside the floor of, a room the party has searched.</summary>
    private bool Knows(MobBoardingParty party, EntityUid thing)
    {
        if (!TryComp<MapGridComponent>(party.Target, out var map) || Transform(thing).GridUid != party.Target)
            return false;

        var tile = _map.TileIndicesFor(party.Target, map, Transform(thing).Coordinates);
        foreach (var side in Around)
        {
            if (IsSearched(party, tile + side))
                return true;
        }

        return false;
    }

    private bool IsSearched(MobBoardingParty party, Vector2i tile)
    {
        foreach (var room in party.Searched)
        {
            if (_rooms.DoorsBetween(party.Target, room, tile) == 0)
                return true;
        }

        return false;
    }

    /// <summary>The unsearched room the fewest doors away that no other group is on its way to.</summary>
    private Vector2i? PickRoom(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        if (!TryComp<MapGridComponent>(party.Target, out var map))
            return null;

        var here = _map.TileIndicesFor(party.Target, map, Transform(ent).Coordinates);
        _samples.Clear();
        _rooms.TryGetRooms(party.Target, _samples);
        Vector2i? best = null;
        var least = float.MaxValue;
        foreach (var room in _samples)
        {
            if (_rooms.DoorsBetween(party.Target, here, room) is not { } doors || doors == int.MaxValue
                || IsSearched(party, room) || TakenByOther(party, ent.Comp.Group, room))
                continue;

            // Doors first, then the walk.
            var cost = doors * 100f + (room - here).Length;
            if (cost >= least)
                continue;

            least = cost;
            best = room;
        }

        return best;
    }

    private bool TakenByOther(MobBoardingParty party, MobBoardingGroup? group, Vector2i room)
    {
        foreach (var other in party.Groups)
        {
            if (other == group)
                continue;

            foreach (var mob in other.Members)
            {
                if (CompOrNull<MobBoardingComponent>(mob) is { Stage: MobBoardingStage.Search, Room: { } going }
                    && _rooms.DoorsBetween(party.Target, going, room) == 0)
                    return true;
            }
        }

        return false;
    }

    /// <summary>One go at taking from the target. True while there is more to do.</summary>
    private bool Take(Entity<MobBoardingComponent> ent, EntityUid target)
    {
        if (!TryComp<MobLootComponent>(ent, out var loot))
            return false;

        if (!_mobQuery.HasComp(target))
        {
            if (_loot.TakeItem((ent, loot), target))
                ent.Comp.Taken.Add(target);
            return false;
        }

        var now = _timing.CurTime;
        if (ent.Comp.BusyUntil is not { } busy)
        {
            ent.Comp.BusyUntil = now + _loot.Begin((ent, loot), target);
            return true;
        }

        if (now < busy)
            return true;

        ent.Comp.BusyUntil = null;
        var item = loot.Pending;
        if (!_loot.TakeOne((ent, loot), target))
            return false;

        if (item is { } taken && _items.IsCarried(ent, taken))
            ent.Comp.Taken.Add(taken);
        return ent.Comp.Taken.Count < ent.Comp.Party.Purpose.MaxItems;
    }

    /// <summary>
    /// Executes someone who is down with the weapon in hand, as a player does. True while there is more to do.
    /// </summary>
    private bool Finish(Entity<MobBoardingComponent> ent, EntityUid foe)
    {
        if (_mobState.IsDead(foe) || !_ai.IsDowned(foe))
            return false;

        var now = _timing.CurTime;
        if (ent.Comp.BusyUntil is { } busy && now < busy || HasComp<ActiveDoAfterComponent>(ent))
            return true;

        if (ent.Comp.Treatments++ >= FinishTries)
        {
            Note(ent, $"can't finish {ToPrettyString(foe)}");
            _errands.Reject(ent, foe, LeaveTime);
            return false;
        }

        _inventory.TryDraw(ent);
        // The tool in its hand would count as drawn, with a gun still in the bag.
        if (!_hands.EnumerateHeld(ent.Owner).Any(held => HasComp<GunComponent>(held))
            && _items.FindStored(ent, HasComp<GunComponent>) is { } stowed)
            _items.TryTake(ent, stowed);

        ent.Comp.BusyUntil = now + TimeSpan.FromSeconds(1);
        if (Execute(ent, foe, ent.Comp.Treatments >= FinishTries) is { } weapon)
            Note(ent, $"finishes {ToPrettyString(foe)} with {ToPrettyString(weapon)}");

        return true;
    }

    /// <summary>
    /// Starts an execution with a gun in hand, else with anything else in hand that will do, or null. With a loaded gun
    /// that can't shoot yet it waits, unless this is the last try.
    /// </summary>
    private EntityUid? Execute(EntityUid mob, EntityUid foe, bool last)
    {
        var loaded = false;
        foreach (var held in _hands.EnumerateHeld(mob).ToArray())
        {
            if (!TryComp<GunComponent>(held, out var gun))
                continue;

            // One carried in a bag has its bolt open.
            _inventory.Ready(mob, held);
            if (_inventory.IsEmpty(held))
                continue;

            if (_gunExecution.StartConfirmedExecution((held, gun), foe, mob))
                return held;
            loaded = true;
        }

        if (loaded && !last)
            return null;

        foreach (var held in _hands.EnumerateHeld(mob))
        {
            if (!HasComp<GunComponent>(held) && _execution.StartConfirmedExecution(held, foe, mob))
                return held;
        }

        return null;
    }

    /// <summary>Treats the person with what the mob carries, then takes hold of them.</summary>
    private void Help(Entity<MobBoardingComponent> ent, EntityUid body)
    {
        var now = _timing.CurTime;
        if (ent.Comp.BusyUntil is { } busy && now < busy)
            return;

        if (!_mobState.IsDead(body) && ent.Comp.Treatments++ < MaxTreatments
            && _items.TryFindItem(ent, new MobItemQuery(Medicine, MobItemSources.Carried, Patient: body),
                out var medicine)
            && _items.TryTake(ent, medicine))
        {
            Note(ent, $"treats {ToPrettyString(body)} with {ToPrettyString(medicine)}");
            _interaction.InteractUsing(ent, medicine, body, Transform(body).Coordinates);
            ent.Comp.BusyUntil = now + TreatTime;
            return;
        }

        if (CompOrNull<BuckleComponent>(body) is { Buckled: true } buckle)
            _buckle.Unbuckle((body, buckle), ent);

        if (!_pulling.TryStartPull(ent, body))
        {
            GiveUp(ent, "no hold");
            return;
        }

        ent.Comp.Bed = FreeBed(ent.Comp.Party.Home);
        SetStage(ent, MobBoardingStage.Tow);
    }

    private EntityUid? FreeBed(EntityUid grid)
    {
        var beds = EntityQueryEnumerator<HealOnBuckleComponent, StrapComponent, TransformComponent>();
        while (beds.MoveNext(out var uid, out _, out var strap, out var xform))
        {
            if (xform.GridUid == grid && strap.BuckledEntities.Count == 0)
                return uid;
        }

        return null;
    }

    private bool Tows(EntityUid mob, EntityUid body) => CompOrNull<PullableComponent>(body)?.Puller == mob;

    /// <summary>Leaves the target a while and goes on to the next thing.</summary>
    private void GiveUp(Entity<MobBoardingComponent> ent, string why)
    {
        if (ent.Comp.Target is { } target)
        {
            Note(ent, $"gives up on {ToPrettyString(target)}: {why}");
            _errands.Reject(ent, target, LeaveTime);
        }

        Next(ent);
    }

    private void DropTarget(Entity<MobBoardingComponent> ent)
    {
        if (ent.Comp.Target is { } target && !TerminatingOrDeleted(target))
        {
            _errands.Release(ent, target);
            if (TryComp<PullableComponent>(target, out var pullable) && pullable.Puller == ent.Owner)
                _pulling.TryStopPull(target, pullable, ent);
        }

        ent.Comp.Target = null;
        ent.Comp.Bed = null;
        ent.Comp.Room = null;
    }

    /// <summary>Puts down at home what the mob took.</summary>
    private void Unload(Entity<MobBoardingComponent> ent)
    {
        var count = 0;
        foreach (var item in ent.Comp.Taken)
        {
            if (!ent.Comp.Party.Purpose.Unloads || TerminatingOrDeleted(item) || !_items.IsCarried(ent, item))
                continue;

            _container.TryRemoveFromContainer(item);
            _transform.SetCoordinates(item, Transform(ent).Coordinates);
            count++;
        }

        ent.Comp.Taken.Clear();
        Note(ent, $"home, puts down {count}");
    }
}
