using System.Numerics;
using Content.Shared.Doors.Components;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._WG.Numob;

/// <summary>
/// Trips outside, one leg at a time: off a hull, across open space, into another hull and home again.
/// </summary>
public sealed partial class MobNavigationSystem
{
    [Dependency] private MobDoorSystem _doors = default!;
    [Dependency] private NumobSystem _ai = default!;
    [Dependency] private TurfSystem _turf = default!;

    /// <summary>How near the airlock a mob on its way out counts as at it, then heads out past it.</summary>
    private const float ExitReach = 1.3f;

    /// <summary>Where the walk to the airlock ends. A shut airlock keeps the mob a tile from its centre.</summary>
    private const float DoorStop = 1.1f;

    /// <summary>How far past the tile outside the airlock a mob heading out aims, so it ends off the hull.</summary>
    private const float ExitDistance = 2f;

    /// <summary>How near the tile outside a way in counts as there, so the way in runs straight through it.</summary>
    private const float EntryReach = 0.8f;

    /// <summary>How near the end of a leg in the open the mob stops.</summary>
    private const float LegReach = 0.5f;

    /// <summary>
    /// How near the middle of a narrow gap in a hull a leg into it ends, so the mob is off the floor.
    /// </summary>
    private const float GapReach = 0.2f;

    /// <summary>Most tiles searched for a way out of a wreck.</summary>
    private const int WayInMaxTiles = 1500;

    /// <summary>How near another hull has to be for the way home to go round it.</summary>
    private const float BesideRange = 6f;

    private List<Entity<MapGridComponent>> _beside = new();

    /// <summary>Empty cells searched from a hole in a hull before it counts as open space.</summary>
    private const int HoleMaxCells = 400;

    private readonly HashSet<Vector2i> _holeSeen = new();
    private readonly Queue<Vector2i> _holeQueue = new();
    private readonly Dictionary<Vector2i, Vector2i> _wayFrom = new();
    private readonly Queue<Vector2i> _wayQueue = new();

    /// <summary>
    /// The opening of a broken hull nearest a spot in it on foot: the last floor tile and the open space beside it.
    /// False when walls shut the spot in.
    /// </summary>
    public bool TryWayIn(EntityUid grid, EntityCoordinates spot, out EntityCoordinates outside,
        out EntityCoordinates inside)
    {
        outside = default;
        inside = default;
        if (!TryComp<MapGridComponent>(grid, out var map))
            return false;

        var start = _maps.TileIndicesFor(grid, map, spot);
        if (!Filled(grid, map, start) && LeadsOut(grid, map, start))
        {
            outside = inside = _maps.GridTileToLocal(grid, map, start);
            return true;
        }

        _wayFrom.Clear();
        _wayQueue.Clear();
        _wayFrom[start] = start;
        _wayQueue.Enqueue(start);
        while (_wayQueue.TryDequeue(out var tile))
        {
            foreach (var side in Sides)
            {
                var next = tile + side;
                if (_wayFrom.ContainsKey(next))
                    continue;

                if (!Filled(grid, map, next))
                {
                    // A hole in the floor with hull all round it is no way out.
                    if (!LeadsOut(grid, map, next))
                        continue;

                    outside = _maps.GridTileToLocal(grid, map, next);
                    inside = _maps.GridTileToLocal(grid, map, tile);
                    return true;
                }

                if (_wayFrom.Count >= WayInMaxTiles || !Passable(grid, map, next))
                    continue;

                _wayFrom[next] = tile;
                _wayQueue.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>Whether an empty cell is open to the space round the hull, and not a hole in its floor.</summary>
    private bool LeadsOut(EntityUid grid, MapGridComponent map, Vector2i cell)
    {
        var size = map.TileSize;
        var min = Cell(map.LocalAABB.BottomLeft, size);
        var max = Cell(map.LocalAABB.TopRight, size);
        _holeSeen.Clear();
        _holeQueue.Clear();
        _holeSeen.Add(cell);
        _holeQueue.Enqueue(cell);
        while (_holeQueue.TryDequeue(out var at))
        {
            // A hole this big is open space for all a mob cares.
            if (at.X <= min.X || at.Y <= min.Y || at.X >= max.X || at.Y >= max.Y || _holeSeen.Count > HoleMaxCells)
                return true;

            foreach (var side in Sides)
            {
                var next = at + side;
                if (!Filled(grid, map, next) && _holeSeen.Add(next))
                    _holeQueue.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>
    /// The floor nearest a mob that hangs in a hole in a hull's floor, to climb back onto. Null when it isn't in one.
    /// </summary>
    public EntityCoordinates? OutOfHole(EntityUid mob)
    {
        var at = _transform.GetMapCoordinates(mob);
        _beside.Clear();
        _maps.FindGridsIntersecting(at.MapId, Box2.CenteredAround(at.Position, Vector2.One), ref _beside, approx: true,
            includeMap: false);
        foreach (var hull in _beside)
        {
            var cell = _maps.TileIndicesFor(hull.Owner, hull.Comp, at);
            if (Filled(hull.Owner, hull.Comp, cell) || LeadsOut(hull.Owner, hull.Comp, cell))
                continue;

            // The whole hole was just walked, so every floor tile on its edge is known.
            EntityCoordinates? nearest = null;
            var least = float.MaxValue;
            foreach (var part in _holeSeen)
            {
                foreach (var side in Sides)
                {
                    var edge = part + side;
                    if (!Filled(hull.Owner, hull.Comp, edge)
                        || _turf.IsTileBlocked(hull.Owner, edge, CollisionGroup.MobMask, hull.Comp))
                        continue;

                    var floor = _maps.GridTileToLocal(hull.Owner, hull.Comp, edge);
                    var distance = Vector2.Distance(_transform.ToMapCoordinates(floor).Position, at.Position);
                    if (distance >= least)
                        continue;

                    least = distance;
                    nearest = floor;
                }
            }

            return nearest;
        }

        return null;
    }

    /// <summary>The hull with a tile where the mob is, even when the mob floats free of it.</summary>
    public EntityUid? HullUnder(EntityUid mob)
    {
        if (Transform(mob).GridUid is { } on)
            return on;

        var at = _transform.GetMapCoordinates(mob);
        _beside.Clear();
        _maps.FindGridsIntersecting(at.MapId, Box2.CenteredAround(at.Position, Vector2.One), ref _beside, approx: true,
            includeMap: false);
        foreach (var hull in _beside)
        {
            if (Filled(hull.Owner, hull.Comp, _maps.TileIndicesFor(hull.Owner, hull.Comp, at)))
                return hull.Owner;
        }

        return null;
    }

    /// <summary>Whether a mob can walk the tile, or could with its door open.</summary>
    private bool Passable(EntityUid grid, MapGridComponent map, Vector2i tile)
    {
        if (!_turf.IsTileBlocked(grid, tile, CollisionGroup.MobMask, map))
            return true;

        var anchored = _maps.GetAnchoredEntities(grid, map, tile);
        while (anchored.MoveNext(out var uid))
        {
            if (HasComp<DoorComponent>(uid))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The next leg of a trip from the mob's home to something in open space or on another grid.
    /// <paramref name="range"/> is how near the leg ends, <paramref name="reach"/> for the last one. It leaves its
    /// hull by the airlock nearest the target, or with <paramref name="onFoot"/> by the opening nearest on foot.
    /// </summary>
    public EntityCoordinates LegOut(EntityUid mob, EntityUid? home, EntityCoordinates target, float reach,
        out float range, bool onFoot = false)
    {
        range = reach;
        var xform = Transform(mob);
        var there = _transform.GetGrid(target);
        if (!_ai.IsAdrift(mob) && xform.GridUid is { } grid)
        {
            var walks = there is { } on
                && (grid == on ? on != home : TryNextGrid(grid, on, out var next) && next == on);
            if (walks)
                return target;
            if (onFoot && LegOutOnFoot(mob, grid, out var near) is { } way)
            {
                range = near;
                return way;
            }

            return LegOff(mob, grid, target, reach, out range);
        }

        if (OutOfHole(mob) is { } floor)
        {
            range = LegReach;
            return InOpenSpace(floor);
        }

        if (there is { } wreck && wreck != home && TryWayIn(wreck, target, out var outside, out var inside))
        {
            range = LegReach;
            if (!_transform.InRange(xform.Coordinates, outside, EntryReach))
                return LegAcross(mob, home, wreck, outside);

            _doors.OpenDoorAt(mob, inside);
            return InOpenSpace(inside);
        }

        var step = home is { } hull ? OpenSpaceStep(mob, hull, target) : InOpenSpace(target);
        if (!_transform.InRange(step, target, 0.5f))
            range = LegReach;
        return step;
    }

    /// <summary>
    /// The next leg of a trip home: off the wreck, to the way in nearest the mob, in, then to the spot.
    /// </summary>
    public EntityCoordinates LegHome(EntityUid mob, EntityCoordinates spot, out float range)
    {
        range = LegReach;
        var xform = Transform(mob);
        var adrift = _ai.IsAdrift(mob);
        if (_transform.GetGrid(spot) is not { } home || !adrift && xform.GridUid == home)
            return spot;

        if (!adrift && xform.GridUid is { } grid)
        {
            if (TryNextGrid(grid, home, out var next) && next == home)
                return spot;

            return LegOutOnFoot(mob, grid, out range) ?? LegOff(mob, grid, spot, LegReach, out range);
        }

        if (OutOfHole(mob) is { } floor)
            return InOpenSpace(floor);

        // An airlock that opens, else a hole in the hull, else an airlock that may have to be forced.
        var near = _transform.GetWorldPosition(xform);
        if (!TryHullInside(home, near, out var door, out var outside, out var inside, mustOpen: true))
        {
            if (TryWayIn(home, spot, out outside, out inside))
                door = inside;
            else if (!TryHullInside(home, near, out door, out outside, out inside))
                return spot;
        }

        if (!_transform.InRange(xform.Coordinates, outside, EntryReach))
            return RoundOthers(mob, home, outside) ?? OpenSpaceStep(mob, home, outside);

        // Straight in through the doorway first: the spot may lie to one side of it.
        _doors.OpenDoorAt(mob, door);
        return inside;
    }

    /// <summary>
    /// The way round a hull right beside the mob, other than the two it already goes round, that is between it and a
    /// point. Null: none is.
    /// </summary>
    private EntityCoordinates? RoundOthers(EntityUid mob, EntityUid? home, EntityCoordinates outside,
        EntityUid? wreck = null)
    {
        var at = _transform.GetMapCoordinates(mob);
        var direct = InOpenSpace(outside);
        _beside.Clear();
        _maps.FindGridsIntersecting(at.MapId, Box2.CenteredAround(at.Position, new Vector2(BesideRange * 2f)),
            ref _beside, approx: true, includeMap: false);
        foreach (var hull in _beside)
        {
            if (hull.Owner == home || hull.Owner == wreck)
                continue;

            var step = OpenSpaceStep(mob, hull, outside);
            if (Vector2.Distance(step.Position, direct.Position) > 0.1f)
                return step;
        }

        return null;
    }

    /// <summary>
    /// The next leg off another hull through the hole or airlock nearest on foot. Null when walls shut the mob in.
    /// </summary>
    private EntityCoordinates? LegOutOnFoot(EntityUid mob, EntityUid grid, out float range)
    {
        range = LegReach;
        var here = Transform(mob).Coordinates;
        if (!TryWayIn(grid, here, out var outside, out var inside) || outside == inside
            || !TryComp<MapGridComponent>(grid, out var map))
            return null;

        // A shut airlock keeps the mob a tile from its centre.
        var door = _turf.IsTileBlocked(grid, _maps.TileIndicesFor(grid, map, inside), CollisionGroup.MobMask, map);
        if (!_transform.InRange(here, inside, door ? ExitReach : LegReach + 0.2f))
        {
            range = door ? DoorStop : LegReach;
            return inside;
        }

        _doors.OpenDoorAt(mob, inside);
        return PastOpening(grid, map, inside, outside, 1f, ref range);
    }

    /// <summary>
    /// A point some tiles straight out past an opening. In a gap with more hull across from it, the gap itself, or a
    /// mob would only cross from one side to the other.
    /// </summary>
    private EntityCoordinates PastOpening(EntityUid grid, MapGridComponent map, EntityCoordinates inside,
        EntityCoordinates outside, float tiles, ref float range)
    {
        var way = outside.Position - inside.Position;
        for (var i = 1; i <= tiles; i++)
        {
            if (!Filled(grid, map, _maps.TileIndicesFor(grid, map, outside.Offset(way * i))))
                continue;

            range = GapReach;
            return InOpenSpace(outside);
        }

        return InOpenSpace(outside.Offset(way * tiles));
    }

    /// <summary>
    /// The next leg off a hull: to its airlock, or to an opening where it has none, then out past it.
    /// </summary>
    private EntityCoordinates LegOff(EntityUid mob, EntityUid grid, EntityCoordinates target, float reach,
        out float range)
    {
        range = LegReach;
        var here = Transform(mob).Coordinates;
        if (TryHullEntry(grid, _transform.ToMapCoordinates(target).Position, out var door, out var outside))
        {
            if (!_transform.InRange(here, door, ExitReach))
            {
                range = DoorStop;
                return door;
            }

            // The walk out past it is a straight line with no path, so nothing else opens the airlock.
            _doors.OpenDoorAt(mob, door);
            return PastOpening(grid, Comp<MapGridComponent>(grid), door, outside, ExitDistance, ref range);
        }

        if (TryWayIn(grid, here, out outside, out var inside))
        {
            return _transform.InRange(here, inside, LegReach + 0.2f)
                ? PastOpening(grid, Comp<MapGridComponent>(grid), inside, outside, 1f, ref range)
                : inside;
        }

        range = reach;
        return target;
    }

    /// <summary>
    /// Across open space to a point beside another hull: round the mob's home first, then pieces adrift, then that
    /// hull.
    /// </summary>
    private EntityCoordinates LegAcross(EntityUid mob, EntityUid? home, EntityUid wreck, EntityCoordinates outside)
    {
        var direct = InOpenSpace(outside);
        if (home is { } hull && OpenSpaceStep(mob, hull, outside) is var round
            && Vector2.Distance(round.Position, direct.Position) > 0.1f)
            return round;

        return RoundOthers(mob, home, outside, wreck) ?? OpenSpaceStep(mob, wreck, outside);
    }
}
