using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server._WG.Numob.Boarding;

// A boarder shut in by debris clears its way, and one that can't get out doesn't keep the rest waiting.
public sealed partial class MobBoardingSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    /// <summary>
    /// How long a boarder stays within <see cref="StuckRange"/> tiles before it clears its way, and before it is given
    /// up on.
    /// </summary>
    private static readonly TimeSpan StuckTime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LostTime = TimeSpan.FromSeconds(150);
    private const float StuckRange = 1f;

    /// <summary>Tiles from an opening within which debris counts as in the way, and how far out it is heaved.</summary>
    private const float DebrisRange = 1.5f;
    private const float HeaveDistance = 3f;
    private const float HeaveSpeed = 1.5f;

    /// <summary>Tiles a wedged mob looks for open space in.</summary>
    private const int ClimbRange = 2;

    private readonly HashSet<Entity<PhysicsComponent>> _debris = new();

    /// <summary>
    /// Looks after a boarder on its way through a hull that gets nowhere. False once it is out of the party.
    /// </summary>
    private bool WatchStuck(Entity<MobBoardingComponent> ent, TimeSpan now)
    {
        var comp = ent.Comp;
        var here = Transform(ent).Coordinates;
        var aboard = comp.Stage is MobBoardingStage.Search or MobBoardingStage.Take or MobBoardingStage.Finish
            or MobBoardingStage.Rescue;
        if (comp.Stage is not (MobBoardingStage.Cross or MobBoardingStage.Enter or MobBoardingStage.Home
                or MobBoardingStage.Tow)
            && !(aboard && _ai.IsAdrift(ent)) || _ai.IsDowned(ent) || comp.StuckAt is not { } at
                || !_transform.InRange(here, at, StuckRange))
        {
            comp.StuckAt = here;
            comp.StuckSince = comp.HeavedAt = now;
            return true;
        }

        var stuck = now - comp.StuckSince;
        if (stuck >= LostTime && comp.Stage == MobBoardingStage.Home)
        {
            Note(ent, "can't get out, the rest go without it");
            Leave(ent);
            return false;
        }

        if (stuck >= StuckTime && now - comp.HeavedAt >= StuckTime)
        {
            comp.HeavedAt = now;
            if (!ClimbOut(ent) && comp.Stage != MobBoardingStage.Cross && !aboard)
                HeaveDebris(ent);
        }

        return true;
    }

    /// <summary>
    /// Gets a mob wedged in with something solid on its tile, such as a turret, out into the open beside it, and one in
    /// a hole in a hull's floor back onto the floor.
    /// </summary>
    private bool ClimbOut(EntityUid mob)
    {
        if (_ai.IsAdrift(mob) && _navigation.OutOfHole(mob) is { } floor)
        {
            if (!Near(mob, floor, ClimbRange + 0.5f))
                return false;

            _transform.SetCoordinates(mob, floor);
            Note(mob, "climbs out of a hole in the floor");
            return true;
        }

        if (_navigation.HullUnder(mob) is not { } grid || !TryComp<MapGridComponent>(grid, out var map))
            return false;

        var tile = _map.TileIndicesFor(grid, map, _transform.GetMapCoordinates(mob));
        if (!_turf.IsTileBlocked(grid, tile, CollisionGroup.MobMask, map)
            || !_ai.TryNearestOpenSpace((grid, map), tile, ClimbRange, out var open))
            return false;

        _transform.SetCoordinates(mob, _navigation.InOpenSpace(open));
        Note(mob, "climbs out of where it is wedged in");
        return true;
    }

    /// <summary>Heaves loose wreckage in the nearest opening of the hull the mob is in out into open space.</summary>
    private void HeaveDebris(EntityUid mob)
    {
        if (Transform(mob).GridUid is not { } grid
            || !_navigation.TryWayIn(grid, Transform(mob).Coordinates, out var outside, out var inside)
                || outside == inside)
            return;

        var centre = _transform.ToMapCoordinates(outside);
        var way = (centre.Position - _transform.ToMapCoordinates(inside).Position).Normalized();
        _debris.Clear();
        _lookup.GetEntitiesInRange(centre, DebrisRange, _debris, LookupFlags.Dynamic | LookupFlags.Sundries);
        foreach (var (uid, body) in _debris)
        {
            if (body.BodyType != BodyType.Dynamic || !body.CanCollide || !body.Hard || Transform(uid).Anchored
                || (body.CollisionLayer & (int) CollisionGroup.MobMask) == 0 || HasComp<MobStateComponent>(uid))
                continue;

            _popup.PopupEntity(Loc.GetString("wg-numob-shove", ("user", mob), ("crate", uid)), mob);
            _transform.SetCoordinates(uid, _navigation.InOpenSpace(outside).Offset(way * HeaveDistance));
            _physics.SetLinearVelocity(uid, _physics.GetMapLinearVelocity(grid) + way * HeaveSpeed, body: body);
            Note(mob, $"heaves {ToPrettyString(uid)} out of its way");
        }
    }
}
