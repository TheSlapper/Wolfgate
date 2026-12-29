using System.Linq;
using System.Numerics;
using Content.Server.Destructible;
using Content.Shared.Doors.Components;
using Content.Shared.Explosion.Components;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Prying.Systems;
using Content.Shared.Sticky.Components;
using Content.Shared.Sticky.Systems;
using Content.Shared.Whitelist;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Numob.Boarding;

/// <summary>Ways in: which there are, who takes which, and what is done about a shut one.</summary>
public sealed partial class MobBoardingSystem
{
    [Dependency] private MobDoorSystem _doors = default!;
    [Dependency] private MobItemUseSystem _items = default!;
    [Dependency] private MobNeedSystem _needs = default!;
    [Dependency] private MobRoomsSystem _rooms = default!;
    [Dependency] private PryingSystem _prying = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private StickySystem _sticky = default!;
    [Dependency] private TurfSystem _turf = default!;

    private static readonly ProtoId<MobNeedPrototype> PryNeed = "PryOpen";

    /// <summary>A charge that is stuck on and goes off by a timer.</summary>
    private static readonly EntityWhitelist Charges = new()
    {
        Components = new[] { "Sticky", "OnUseTimerTrigger", "Explosive" },
        RequireAll = true,
    };

    private const int MaxGroups = 3;

    private static readonly Vector2i[] Sides = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

    /// <summary>Two ways in nearer than this are one.</summary>
    private const float EntryGap = 3f;

    /// <summary>How far in past the edge of the hull a group goes.</summary>
    private const float EntryDepth = 2f;

    /// <summary>How far off the hull a group keeps clear of its charge.</summary>
    private const float ClearDistance = 9f;

    /// <summary>Tries at prying a door before the group blows it or goes elsewhere.</summary>
    private const int PryTries = 3;

    /// <summary>The longest one try at prying takes.</summary>
    private static readonly TimeSpan PryTime = TimeSpan.FromSeconds(12);

    private readonly List<MobBoardingEntry> _entries = new();
    private readonly List<(EntityUid Door, EntityCoordinates Outside)> _hull = new();
    private readonly List<(EntityUid Port, EntityUid Mate)> _ports = new();
    private readonly List<Vector2i> _samples = new();

    /// <summary>Fills the list with the ways into the target nobody has given up on: docked ports first.</summary>
    private void FindEntries(MobBoardingParty party)
    {
        _entries.Clear();
        _ports.Clear();
        _navigation.Ports(party.Home, party.Target, _ports);
        foreach (var (port, mate) in _ports)
        {
            var xform = Transform(mate);
            // A port faces along its local -Y, so the ship lies the other way.
            var inward = xform.LocalRotation.RotateVec(new Vector2(0f, EntryDepth));
            Add(party, new MobBoardingEntry(mate, Transform(port).Coordinates, xform.Coordinates.Offset(inward), true));
        }

        if (!TryComp<MapGridComponent>(party.Target, out var map))
            return;

        _hull.Clear();
        _navigation.HullEntries(party.Target, _hull);
        foreach (var (door, outside) in _hull)
        {
            if (Inward(party.Target, map, outside, Transform(door).Coordinates) is { } inside)
                Add(party, new MobBoardingEntry(door, outside, inside, false));
        }

        _samples.Clear();
        _rooms.TryGetRooms(party.Target, _samples);
        FindOpenings(party, map, false);
        // A hull shot to pieces may have no two rooms left with a door between them. Any opening will do then.
        if (_entries.Count == 0)
            FindOpenings(party, map, true);
        FindHull(party, map);
    }

    /// <summary>
    /// Adds the holes and plain airlocks: the opening nearest each room on foot, only where it leads farther in unless
    /// any will do.
    /// </summary>
    private void FindOpenings(MobBoardingParty party, MapGridComponent map, bool any)
    {
        foreach (var room in _samples)
        {
            var spot = _map.GridTileToLocal(party.Target, map, room);
            if (!_navigation.TryWayIn(party.Target, spot, out var outside, out var inside)
                || !any && !LeadsIn(party.Target, _map.TileIndicesFor(party.Target, map, inside)))
                continue;

            var door = DoorAt(party.Target, map, inside);
            Add(party, new MobBoardingEntry(door, outside, door == null ? inside
                : Inward(party.Target, map, outside, inside) ?? inside, false));
        }
    }

    /// <summary>Adds the pieces of outer hull with a room right behind them.</summary>
    private void FindHull(MobBoardingParty party, MapGridComponent map)
    {
        var tiles = _map.GetAllTiles(party.Target, map);
        while (tiles.MoveNext(out var tile))
        {
            var at = tile.Value.GridIndices;
            if (!_turf.IsTileBlocked(party.Target, at, CollisionGroup.MobMask, map))
                continue;

            foreach (var side in Sides)
            {
                // Only floor a mob can stand on is in a room.
                if (_map.TryGetTileRef(party.Target, map, at - side, out var beyond) && !beyond.Tile.IsEmpty
                    || _rooms.Breathable(party.Target, at + side) != true
                    || HullAt(party.Target, map, at) is not { } hull)
                    continue;

                Add(party, new MobBoardingEntry(hull, _map.GridTileToLocal(party.Target, map, at - side),
                    _map.GridTileToLocal(party.Target, map, at + side), false, true));
                break;
            }
        }
    }

    /// <summary>
    /// The one thing that closes the tile, if a charge will do for it: no door, and nothing else in the way.
    /// </summary>
    private EntityUid? HullAt(EntityUid grid, MapGridComponent map, Vector2i tile)
    {
        EntityUid? hull = null;
        var anchored = _map.GetAnchoredEntities(grid, map, tile);
        while (anchored.MoveNext(out var uid))
        {
            if (HasComp<DoorComponent>(uid))
                return null;
            if (HasComp<OccluderComponent>(uid) && HasComp<DestructibleComponent>(uid))
                hull = uid;
        }

        return hull;
    }

    private bool HasCharge(EntityUid mob)
    {
        return _items.TryFindItem(mob, new MobItemQuery(Charges, MobItemSources.Carried), out _);
    }

    /// <summary>
    /// The floor straight in past the edge, as far as <see cref="EntryDepth"/>. Null when a wall or a hole is behind
    /// it.
    /// </summary>
    private EntityCoordinates? Inward(EntityUid grid, MapGridComponent map, EntityCoordinates outside,
        EntityCoordinates edge)
    {
        EntityCoordinates? found = null;
        for (var depth = 1; depth <= EntryDepth; depth++)
        {
            var at = edge.Offset((edge.Position - outside.Position) * depth);
            if (_turf.IsTileBlocked(grid, _map.TileIndicesFor(grid, map, at), CollisionGroup.MobMask, map))
                break;
            if (HasFloor(grid, at))
                found = at;
        }

        return found;
    }

    private void Add(MobBoardingParty party, MobBoardingEntry entry)
    {
        foreach (var known in _entries)
        {
            if (_transform.InRange(known.Inside, entry.Inside, EntryGap))
                return;
        }

        foreach (var shut in party.Shut)
        {
            if (_transform.InRange(shut, entry.Inside, EntryGap))
                return;
        }

        _entries.Add(entry);
    }

    /// <summary>Whether a tile leads to another room. Plating outside the walls leads nowhere.</summary>
    private bool LeadsIn(EntityUid grid, Vector2i tile)
    {
        foreach (var room in _samples)
        {
            if (_samples.Count == 1 || _rooms.DoorsBetween(grid, tile, room) is > 0 and < int.MaxValue)
                return true;
        }

        return false;
    }

    private EntityUid? DoorAt(EntityUid grid, MapGridComponent map, EntityCoordinates at)
    {
        var anchored = _map.GetAnchoredEntities(grid, map, _map.TileIndicesFor(grid, map, at));
        while (anchored.MoveNext(out var uid))
        {
            if (HasComp<DoorComponent>(uid))
                return uid;
        }

        return null;
    }

    /// <summary>Puts the party in groups, each with a way in as far from the others as there is.</summary>
    private void Split(MobBoardingParty party, List<EntityUid> dockedOnly)
    {
        FindEntries(party);
        var free = party.Members.Except(dockedOnly).ToList();
        // With someone who can't cross open space and a port to use, the first group takes the port.
        var count = Math.Clamp(party.Members.Count / Math.Max(1, party.Purpose.GroupSize), 1, MaxGroups);
        var breach = party.Purpose.GroupKit.Count > 0;
        for (var i = 0; i < count && TryPickEntry(party, free.Count == 0, breach, out var entry); i++)
        {
            party.Groups.Add(new MobBoardingGroup { Entry = entry });
        }

        if (party.Groups.Count == 0)
            return;

        foreach (var mob in dockedOnly.Concat(free))
        {
            var stuck = dockedOnly.Contains(mob);
            var group = party.Groups.Where(group => group.Entry.Docked || !stuck).MinBy(group => group.Members.Count);
            if (group == null)
                continue;

            group.Members.Add(mob);
            Comp<MobBoardingComponent>(mob).Group = group;
        }

        party.Groups.RemoveAll(group => group.Members.Count == 0);
        foreach (var mob in party.Members.ToArray())
        {
            var comp = Comp<MobBoardingComponent>(mob);
            if (comp.Group == null)
                Leave((mob, comp));
            else
                Note(mob, $"group {party.Groups.IndexOf(comp.Group)} of {party.Groups.Count}, "
                          + $"in by {comp.Group.Entry.Inside.Position}, docked {comp.Group.Entry.Docked}");
        }
    }

    /// <summary>
    /// The first docked port not taken, else the way in farthest from those taken, or nearest home with none.
    /// </summary>
    private bool TryPickEntry(MobBoardingParty party, bool docked, bool breach, out MobBoardingEntry picked)
    {
        picked = default;
        var best = float.MinValue;
        var found = false;
        var home = _transform.GetWorldPosition(party.Home);
        foreach (var entry in _entries)
        {
            if (docked && !entry.Docked || entry.Hull && !breach)
                continue;

            var at = _transform.ToMapCoordinates(entry.Inside).Position;
            var score = party.Groups.Count == 0 ? -Vector2.Distance(at, home) : float.MaxValue;
            foreach (var group in party.Groups)
            {
                score = MathF.Min(score,
                    Vector2.Distance(at, _transform.ToMapCoordinates(group.Entry.Inside).Position));
            }

            if (party.Groups.Count > 0 && score < EntryGap)
                continue;

            if (entry.Docked)
                score += 10000f;
            if (entry.Hull)
                score -= 10000f;

            if (score <= best)
                continue;

            best = score;
            picked = entry;
            found = true;
        }

        return found;
    }

    /// <summary>
    /// The nearest opening the mob can walk to that it hasn't tried to leave by and that isn't bolted. Null with none
    /// left, after which it starts over.
    /// </summary>
    private MobBoardingEntry? OtherWayOut(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        if (!TryComp<MapGridComponent>(party.Target, out var map))
            return null;

        if ((ent.Comp.WayOut ?? ent.Comp.Group?.Entry) is { } last)
            ent.Comp.TriedOut.Add(last.Inside);

        // A way in given up as leading nowhere still leads out.
        var shut = party.Shut.ToArray();
        party.Shut.Clear();
        FindEntries(party);
        party.Shut.AddRange(shut);

        var here = _map.TileIndicesFor(party.Target, map, Transform(ent).Coordinates);
        MobBoardingEntry? best = null;
        var least = float.MaxValue;
        foreach (var entry in _entries)
        {
            if (entry.Hull || entry.Docked || entry.Door is { } door && IsBolted(door)
                || ent.Comp.TriedOut.Any(tried => _transform.InRange(tried, entry.Inside, EntryGap)))
                continue;

            var inside = _map.TileIndicesFor(party.Target, map, entry.Inside);
            if (_rooms.DoorsBetween(party.Target, here, inside) is not { } doors || doors == int.MaxValue)
                continue;

            var cost = doors * 100f + (inside - here).Length;
            if (cost >= least)
                continue;

            least = cost;
            best = entry;
        }

        if (best is { } way)
            Note(ent, $"leaves by another way out, {way.Inside.Position}");
        else
            ent.Comp.TriedOut.Clear();
        return best;
    }

    private bool IsBolted(EntityUid door)
    {
        return CompOrNull<DoorBoltComponent>(door)?.BoltsDown == true
               && CompOrNull<DoorComponent>(door)?.State != DoorState.Open;
    }

    /// <summary>Gives the group another way in, or sends it home when there is none.</summary>
    private void Swap(MobBoardingParty party, MobBoardingGroup group, string why)
    {
        party.Shut.Add(group.Entry.Inside);
        FindEntries(party);
        var docked = group.Members.Any(mob => !CanCross(mob, party));
        var found = TryPickEntry(party, docked, group.Members.Any(HasCharge), out var entry);
        if (found)
            group.Entry = entry;

        group.Ready = false;
        group.Entered = false;
        group.Opener = null;
        group.Tries = 0;
        foreach (var mob in group.Members.ToArray())
        {
            Note(mob, $"way in given up: {why}. {(found ? $"Next {entry.Inside.Position}" : "No other")}");
            if (!TryComp<MobBoardingComponent>(mob, out var comp)
                || comp.Stage is not (MobBoardingStage.Cross or MobBoardingStage.Wait or MobBoardingStage.Enter))
                continue;

            if (found)
                SetStage((mob, comp), MobBoardingStage.Cross);
            else
            {
                comp.Trips = party.Purpose.MaxTrips;
                TurnBack((mob, comp));
            }
        }
    }

    /// <summary>Whether every group is at its way in, or has waited long enough.</summary>
    private bool MayGoIn(MobBoardingParty party)
    {
        party.GoAt ??= _timing.CurTime + party.Purpose.WaitTime;
        if (_timing.CurTime >= party.GoAt)
            return true;

        foreach (var group in party.Groups)
        {
            if (!group.Ready && group.Members.Count > 0)
                return false;
        }

        return true;
    }

    /// <summary>Whether it is this mob that opens the group's door: the first at it, until it goes in.</summary>
    private bool Opens(EntityUid mob, MobBoardingGroup group)
    {
        if (group.Opener is not { } opener
            || CompOrNull<MobBoardingComponent>(opener) is not { Stage: MobBoardingStage.Wait } comp
            || comp.Group != group)
            group.Opener = mob;

        return group.Opener == mob;
    }

    private bool IsOpen(MobBoardingEntry entry) => ShutBy(entry) == null;

    /// <summary>
    /// What still closes the way in: the hull to blow, its door, or another door on the same tile, such as a firelock.
    /// </summary>
    private EntityUid? ShutBy(MobBoardingEntry entry)
    {
        if (entry.Door is not { } door || TerminatingOrDeleted(door))
            return null;
        if (entry.Hull || TryComp<DoorComponent>(door, out var comp) && comp.State != DoorState.Open)
            return door;

        var xform = Transform(door);
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var map))
            return null;

        var anchored = _map.GetAnchoredEntities(grid, map, _map.TileIndicesFor(grid, map, xform.Coordinates));
        while (anchored.MoveNext(out var uid))
        {
            if (uid != door && TryComp<DoorComponent>(uid, out var other) && other.State != DoorState.Open)
                return uid;
        }

        return null;
    }

    /// <summary>
    /// Works on the group's shut door: opens it with its access, then pries it, then blows it. Swaps the way in when
    /// nothing is left to try.
    /// </summary>
    private void Force(Entity<MobBoardingComponent> ent, MobBoardingGroup group)
    {
        var now = _timing.CurTime;
        if (ent.Comp.BusyUntil is { } busy && now < busy || now < group.ClearUntil
            || ShutBy(group.Entry) is not { } door)
            return;

        ent.Comp.BusyUntil = now + TimeSpan.FromSeconds(1);
        if (!group.Entry.Hull && (Comp<DoorComponent>(door).State != DoorState.Closed
            || door == group.Entry.Door && _doors.OpenDoorAt(ent, Transform(door).Coordinates)))
            return;

        if (!group.Entry.Hull && group.Tries++ < PryTries && _needs.TryMeet(ent, PryNeed, door, out var met, false))
        {
            var pries = met.Item is { } tool
                ? _items.TryTake(ent, tool) && _prying.TryPry(door, ent, out _, tool)
                : _prying.TryPry(door, ent, out _);
            Note(ent, $"pries {ToPrettyString(door)} with "
                + $"{(met.Item is { } used ? ToPrettyString(used) : "bare hands")}: {pries}");
            if (pries)
            {
                ent.Comp.BusyUntil = now + PryTime;
                return;
            }
        }

        var coming = false;
        foreach (var mob in group.Members)
        {
            if (!_items.TryFindItem(mob, new MobItemQuery(Charges, MobItemSources.Carried), out var charge)
                || !TryComp<StickyComponent>(charge, out var sticky))
                continue;

            coming |= CompOrNull<MobBoardingComponent>(mob)?.Stage == MobBoardingStage.Cross;
            if (!_interaction.InRangeUnobstructed(mob, door, SharedInteractionSystem.InteractionRange * 2f)
                || !_items.TryTake(mob, charge))
                continue;

            _sticky.StickToEntity((charge, sticky), door, mob);
            var fuse = CompOrNull<OnUseTimerTriggerComponent>(charge)?.Delay ?? 10f;
            group.ClearUntil = now + TimeSpan.FromSeconds(fuse + 2f);
            Note(mob, $"sets {ToPrettyString(charge)} on {ToPrettyString(door)}");
            foreach (var member in group.Members)
            {
                if (TryComp<MobBoardingComponent>(member, out var comp))
                {
                    comp.Revision++;
                    _jobs.Invalidate(member);
                }
            }

            return;
        }

        // The one with the charge may still be on the way.
        if (!coming)
            Swap(ent.Comp.Party, group, "shut");
    }

    /// <summary>Where the mob waits by its way in, well off the hull while a charge is on it.</summary>
    private EntityCoordinates WaitSpot(MobBoardingGroup group)
    {
        var entry = group.Entry;
        if (entry.Docked)
            return entry.Outside;
        if (_timing.CurTime >= group.ClearUntil)
            return _navigation.InOpenSpace(entry.Outside);

        var outward = (entry.Outside.Position - entry.Inside.Position).Normalized();
        return _navigation.InOpenSpace(entry.Outside.Offset(outward * ClearDistance));
    }
}
