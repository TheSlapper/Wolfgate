using System.Numerics;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.View3D;
using Robust.Shared.Map.Components;

namespace Content.Client._WG.View3D;

/// <summary>
/// Works out which levels below the player can be seen through open air or holes in the floors above them.
/// </summary>
public sealed class View3DLowerFloors
{
    private const float Middle = 0.5f;

    private readonly CESharedZLevelsSystem _zLevels;
    private readonly View3DOpeningsSystem _openings;
    private readonly SharedMapSystem _maps;
    private readonly SharedTransformSystem _xforms;
    private readonly List<(MapGridComponent Grid, Matrix3x2 Inverse)> _floors = new();
    private readonly List<EntityUid> _seen = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private EntityUid _map;
    private TimeSpan _next;

    /// <summary>
    /// The maps to draw below the player, nearest first.
    /// </summary>
    public IReadOnlyList<EntityUid> Seen => _seen;

    public View3DLowerFloors(IEntityManager entities)
    {
        _zLevels = entities.System<CESharedZLevelsSystem>();
        _openings = entities.System<View3DOpeningsSystem>();
        _maps = entities.System<SharedMapSystem>();
        _xforms = entities.System<SharedTransformSystem>();
    }

    /// <summary>
    /// Looks again when the player changed level or enough time has passed. A level counts as seen when the
    /// level above it, itself seen or the player's own, has an open tile somewhere in the area on screen.
    /// </summary>
    public void Update(EntityUid map, Box2 area, View3DSettingsPrototype view, TimeSpan now)
    {
        if (map == _map && now < _next)
            return;

        _map = map;
        _next = now + TimeSpan.FromSeconds(view.Speed.BuildingCheckSeconds);
        _seen.Clear();
        var above = map;
        for (var down = 1; down <= view.LowerFloors.Shown; down++)
        {
            if (!_zLevels.TryMapOffset(map, -down, out var below) || !AnyOpen(above, area))
                return;

            above = below.Owner;
            _seen.Add(above);
        }
    }

    private bool AnyOpen(EntityUid map, Box2 area)
    {
        _grids.Clear();
        _floors.Clear();
        _maps.FindGridsIntersecting(map, area, ref _grids);
        foreach (var grid in _grids)
        {
            _floors.Add((grid.Comp, _xforms.GetInvWorldMatrix(grid.Owner)));
        }

        for (var y = MathF.Floor(area.Bottom); y < area.Top; y++)
        {
            for (var x = MathF.Floor(area.Left); x < area.Right; x++)
            {
                if (!Floored(new Vector2(x + Middle, y + Middle)))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when one of the grids found has a floor at this spot that cannot be seen through.
    /// </summary>
    private bool Floored(Vector2 spot)
    {
        foreach (var (grid, inverse) in _floors)
        {
            var local = Vector2.Transform(spot, inverse) / grid.TileSize;
            var tile = new Vector2i((int) MathF.Floor(local.X), (int) MathF.Floor(local.Y));
            if (_maps.TryGetTile(grid, tile, out var found) && !_openings.IsOpeningTile(found))
                return true;
        }

        return false;
    }
}
