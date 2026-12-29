using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._WG.Numob;

/// <summary>Fetching an ally stranded adrift: a rescuer that can fly goes out an airlock and tows it back in.</summary>
public sealed partial class MobRescueSystem
{
    [Dependency] private MobMotiveSystem _motives = default!;
    [Dependency] private MobWreckSystem _wrecks = default!;

    /// <summary>Tiles in past the airlock the ally is towed to, so it trails in aboard behind the rescuer.</summary>
    private const int FetchDepth = 3;

    /// <summary>Traces why the rescuer passes over an ally waiting to be fetched, for working out who goes.</summary>
    private void NoteFetch(EntityUid mob, EntityUid body, string why, bool fetch = true)
    {
        if (fetch && _ai.Tracing)
            _ai.TraceNote(mob, TraceKind, $"fetch {GetNetEntity(body).Id}: {why}");
    }

    /// <summary>The grid the rescuer belongs to: its leash home, else the grid it stands on.</summary>
    private EntityUid? HomeGrid(EntityUid mob)
    {
        return CompOrNull<MobLeashComponent>(mob)?.HomeGrid is { } home && !TerminatingOrDeleted(home)
            ? home
            : Transform(mob).GridUid;
    }

    /// <summary>The next leg in for a rescuer still outside, on its way to something aboard its own grid.</summary>
    private bool TryLegIn(EntityUid mob, EntityUid to, out EntityCoordinates goal, out float? range)
    {
        goal = default;
        range = null;
        if (!_ai.IsAdrift(mob) || HomeGrid(mob) is not { } home || Transform(to).GridUid != home && !Alongside(mob, to))
            return false;

        goal = _navigation.LegHome(mob, Transform(to).Coordinates, out var reach);
        range = reach;
        return true;
    }

    /// <summary>Free floor a few tiles in past the airlock of the rescuer's grid nearest the ally.</summary>
    private bool TryPickInside(Entity<MobRescueComponent> ent, EntityUid body, out EntityCoordinates? spot)
    {
        spot = null;
        if (HomeGrid(ent) is not { } home || !TryComp<MapGridComponent>(home, out var gridComp)
            || !_navigation.TryHullEntry(home, _transform.GetWorldPosition(body), out var door, out var outside)
            || door.EntityId != outside.EntityId)
            return false;

        var deep = door.Offset((door.Position - outside.Position) * FetchDepth);
        var tile = _map.CoordinatesToTile(home, gridComp, deep);
        if (!TryFindFloor(ent, home, gridComp, tile, 2, out var floor))
            return false;

        spot = floor;
        return true;
    }

    /// <summary>
    /// Whether the ally has to be fetched from outside: stranded adrift, or down on a wreck or adrift.
    /// </summary>
    private bool NeedsFetching(EntityUid mob, EntityUid body)
    {
        return !Alongside(mob, body) && (_motives.NeedsFetching(body) || _wrecks.LeftOutside(mob, body));
    }

    /// <summary>Whether the body lies on a ship docked straight to the rescuer's home.</summary>
    private bool Alongside(EntityUid mob, EntityUid body)
    {
        return HomeGrid(mob) is { } home && Transform(body).GridUid is { } on && on != home
               && _navigation.TryNextGrid(on, home, out var next) && next == home;
    }
}
