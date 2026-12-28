using System.Numerics;
using Content.Shared._WG.View3D;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Placement;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._WG.View3D;

/// <summary>
/// One spot the object being placed would go: where, turned how, on which tile, and whether it may go there.
/// </summary>
public readonly record struct View3DGhostSpot(
    Vector2 Position, Angle Rotation, (EntityUid Grid, Vector2i Tile)? Tile, bool Valid);

/// <summary>
/// Stands the engine's placement ghost up in the 3D view, at every spot the placement would put the object,
/// through the same builders that draw objects already on the map.
/// </summary>
public sealed class View3DGhost
{
    private const string Tint = "tint";
    private const string Opacity = "opacity";

    private readonly IEntityManager _entities;
    private readonly PlacementSystem _placement;
    private readonly SpriteSystem _sprites;
    private readonly SharedTransformSystem _transform;
    private readonly SharedMapSystem _map;
    private readonly View3DShapeSystem _shapes;
    private readonly View3DWallLookupSystem _lookup;
    private readonly ShaderInstance _validShader;
    private readonly ShaderInstance _invalidShader;
    private readonly View3DMesh _valid = new();
    private readonly View3DMesh _invalid = new();
    private readonly List<View3DGhostSpot> _spots = new();
    private readonly List<View3DGhostSpot> _upright = new();
    private Entity<SpriteComponent>? _hidden;

    public View3DGhost(IEntityManager entities, ShaderInstance valid, ShaderInstance invalid)
    {
        _entities = entities;
        _placement = entities.System<PlacementSystem>();
        _sprites = entities.System<SpriteSystem>();
        _transform = entities.System<SharedTransformSystem>();
        _map = entities.System<SharedMapSystem>();
        _shapes = entities.System<View3DShapeSystem>();
        _lookup = entities.System<View3DWallLookupSystem>();
        _validShader = valid;
        _invalidShader = invalid;
    }

    /// <summary>
    /// Hides the ghost's sprite when the 3D view will stand it up, so the engine does not also draw it flat on
    /// the floor. Call it before the floor picture is taken and <see cref="Show"/> straight after.
    /// </summary>
    public void Hide(View3DSettingsPrototype view)
    {
        _hidden = null;

        if (!_placement.IsActive
            || _placement.CurrentPlacementOverlayEntity is not { } uid
            || !_entities.TryGetComponent(uid, out SpriteComponent? sprite)
            || !sprite.Visible
            || !Stands(uid, sprite, view))
        {
            return;
        }

        _sprites.SetColor((uid, sprite), Color.White);
        _sprites.SetVisible((uid, sprite), false);
        _hidden = new Entity<SpriteComponent>(uid, sprite);
    }

    /// <summary>
    /// Shows the ghost's sprite again after <see cref="Hide"/>.
    /// </summary>
    public void Show()
    {
        if (_hidden is { } ghost && !_entities.Deleted(ghost.Owner))
            _sprites.SetVisible((ghost.Owner, ghost.Comp), true);
    }

    /// <summary>
    /// True when the object would stand up once placed: it has a 3D shape, is a wall or a wall-hung
    /// thing, or draws above the flat draw depth. A ghost that is only a picture, as the construction menu and
    /// floor tiles use, says nothing about how it stands and stays flat.
    /// </summary>
    private bool Stands(EntityUid uid, SpriteComponent sprite, View3DSettingsPrototype view)
    {
        if (!_entities.TryGetComponent(uid, out MetaDataComponent? meta) || meta.EntityPrototype == null)
            return false;

        return _shapes.TryGet(uid, out _)
            || _lookup.CountsAsWall(uid)
            || _lookup.IsWallMounted(uid)
            || sprite.DrawDepth > view.Sprites.FlatUpTo;
    }

    /// <summary>
    /// Builds the ghost at every spot of the placement in progress. Call it right after the walls and the
    /// standing sprites of the player's level were added.
    /// </summary>
    public void Add(
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        MapId map,
        Angle eyeRotation,
        View3DWalls walls,
        View3DCards cards)
    {
        _valid.Clear();
        _invalid.Clear();
        _valid.Base = 0f;
        _invalid.Base = 0f;
        _spots.Clear();
        _upright.Clear();
        if (_hidden is not { } ghost)
            return;

        if (_placement.CurrentMode is { } mode)
            AddSpots(mode, map);

        var uid = ghost.Owner;
        var mounted = _lookup.IsWallMounted(uid);
        var solid = !mounted && _lookup.CountsAsWall(uid);
        var facing = _placement.Direction.ToIntVec();
        View3DShapeSystem.Shape? shape = null;
        var shaped = !mounted && !solid && _shapes.TryGet(uid, out shape);

        foreach (var spot in _spots)
        {
            var mesh = spot.Valid ? _valid : _invalid;
            Entity<MapGridComponent>? on = null;
            var at = Vector2i.Zero;
            if (spot.Tile is { } tile && _entities.TryGetComponent(tile.Grid, out MapGridComponent? grid))
            {
                on = new Entity<MapGridComponent>(tile.Grid, grid);
                at = tile.Tile;
            }

            if (shaped && shape != null)
            {
                _shapes.Add(
                    shape, camera, view, ground, mesh, spot.Position, spot.Rotation, on?.Comp.TileSize ?? 1f,
                    view.Walls.StoreyHeight, false, uid, null);
            }
            else if (solid && on != null)
            {
                walls.AddGhost(on.Value, at, uid, mesh);
            }
            else if (!mounted || on == null || !walls.AddGhostMounted(on.Value, at, facing, uid, mesh))
            {
                _upright.Add(spot);
            }
        }

        cards.AddGhost(camera, view, ground, ghost, _upright, true, eyeRotation, _valid);
        cards.AddGhost(camera, view, ground, ghost, _upright, false, eyeRotation, _invalid);
    }

    private void AddSpots(PlacementMode mode, MapId map)
    {
        var turn = _placement.Direction.ToAngle();
        foreach (var spot in Spots(mode))
        {
            if (!spot.IsValid(_entities))
                break;

            var world = _transform.ToMapCoordinates(spot);
            if (world.MapId != map)
                continue;

            (EntityUid Grid, Vector2i Tile)? tile = null;
            if (_transform.GetGrid(spot) is { } gridUid
                && _entities.TryGetComponent(gridUid, out MapGridComponent? grid))
                tile = (gridUid, _map.TileIndicesFor(gridUid, grid, spot));

            _spots.Add(
                new View3DGhostSpot(world.Position, _transform.GetWorldRotation(spot.EntityId) + turn, tile,
                    mode.IsValidPosition(spot)));
        }
    }

    private IEnumerable<EntityCoordinates> Spots(PlacementMode mode)
    {
        return _placement.PlacementType switch
        {
            PlacementSystem.PlacementTypes.Line => mode.LineCoordinates(),
            PlacementSystem.PlacementTypes.Grid => mode.GridCoordinates(),
            _ => mode.SingleCoordinate(),
        };
    }

    /// <summary>
    /// Draws the ghost over the finished scene, tinted with the engine's colours for a free and a blocked spot.
    /// </summary>
    public void Draw(DrawingHandleScreen handle, View3DSettingsPrototype view)
    {
        if (_hidden == null || _placement.CurrentMode is not { } mode)
            return;

        var opacity = Math.Clamp(view.Previews.GhostOpacity, 0f, 1f);
        Draw(handle, _valid, _validShader, mode.ValidPlaceColor, opacity);
        Draw(handle, _invalid, _invalidShader, mode.InvalidPlaceColor, opacity);
    }

    private static void Draw(
        DrawingHandleScreen handle, View3DMesh mesh, ShaderInstance shader, Color tint, float opacity)
    {
        shader.SetParameter(Tint, tint);
        shader.SetParameter(Opacity, opacity);
        handle.UseShader(shader);
        mesh.Draw(handle);
        handle.UseShader(null);
    }
}
