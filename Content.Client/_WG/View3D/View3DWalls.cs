using System.Numerics;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.View3D;
using Content.Shared.Examine;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._WG.View3D;

/// <summary>
/// Builds the faces of walls, doors, windows and wall-mounted things, and cuts down walls that hide the player.
/// </summary>
public sealed class View3DWalls
{
    private static readonly Vector2i[] Directions = { new(0, -1), new(1, 0), new(0, 1), new(-1, 0) };
    private static readonly List<EntityUid> Empty = new();
    private const float AnyRange = 0f;
    private const float SquareOn = 0.1f;
    private const float Tiny = 0.001f;
    private const float Half = 0.5f;
    private const float FootInset = 0.05f;
    private readonly IEntityManager _entities;
    private readonly View3DWallLookupSystem _lookup;
    private readonly CESharedZLevelsSystem _zLevels;
    private readonly View3DOpeningsSystem _openings;
    private readonly SharedTransformSystem _transform;
    private readonly SharedMapSystem _map;
    private readonly ExamineSystemShared _examine;
    private readonly View3DShapeSystem _shapes;
    private readonly List<View3DShapeSystem.Quad> _laid = new();
    private readonly Dictionary<(EntityUid, Vector2i), float> _cuts = new();
    private readonly HashSet<(EntityUid, Vector2i)> _wanted = new();
    private readonly Dictionary<(EntityUid, Vector2i), bool> _seen = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private TimeSpan _nextCheck;
    private bool _checking;
    private float _frame;
    private MapId _mapId;

    private View3DCamera _camera;
    private View3DSettingsPrototype _view = default!;
    private View3DGround _light = default!;
    private View3DMesh _solid = default!;
    private View3DMesh _clear = default!;
    private View3DGround _ownLight = default!;
    private View3DMesh _ownSolid = default!;
    private View3DMesh _ownClear = default!;
    private View3DGround? _openLight;
    private View3DMesh? _openSolid;
    private View3DMesh? _openClear;
    private Texture _cap = default!;
    private EntityUid? _above;
    private Vector2 _viewer;
    private Vector2 _ahead;
    private Kept? _recorded;
    private readonly List<(Vector2i Tile, EntityUid Wall)> _walls = new();
    private bool _lit;
    private int _level;
    private bool _upper;
    private View3DStoreys _storeys = default!;
    private View3DPicker? _picker;
    private readonly Dictionary<int, Kept> _kept = new();
    private List<Stored>? _record;
    private TimeSpan _renewed;
    private bool _loose;

    public View3DWalls(IEntityManager entities)
    {
        _entities = entities;
        _lookup = entities.System<View3DWallLookupSystem>();
        _zLevels = entities.System<CESharedZLevelsSystem>();
        _openings = entities.System<View3DOpeningsSystem>();
        _transform = entities.System<SharedTransformSystem>();
        _map = entities.System<SharedMapSystem>();
        _examine = entities.System<ExamineSystemShared>();
        _shapes = entities.System<View3DShapeSystem>();
    }

    /// <summary>
    /// Drops everything kept from earlier frames.
    /// </summary>
    public void Forget()
    {
        _kept.Clear();
    }

    /// <summary>
    /// Adds the faces of every wall of one level that is on screen.
    /// </summary>
    public void Build(
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        View3DGround light,
        MapId mapId,
        EntityUid mapUid,
        Vector2 viewer,
        bool lit,
        Texture cap,
        View3DMesh solid,
        View3DMesh clear,
        TimeSpan now,
        float frame,
        int level,
        View3DStoreys storeys,
        bool upper,
        View3DGround? openLight = null,
        View3DMesh? openSolid = null,
        View3DMesh? openClear = null,
        View3DPicker? picker = null,
        int moved = 0,
        int? keep = null)
    {
        _picker = level == 0 ? picker : null;
        _ownLight = light;
        _ownSolid = solid;
        _ownClear = clear;
        _openLight = openLight;
        _openSolid = openSolid;
        _openClear = openClear;
        _upper = upper;
        _frame = frame;
        _mapId = mapId;
        _level = level;
        _storeys = storeys;
        _checking = level == 0 && now >= _nextCheck;
        if (_checking)
        {
            _nextCheck = now + TimeSpan.FromSeconds(view.Speed.SightCheckSeconds);
            _wanted.Clear();
            _seen.Clear();
        }

        _camera = camera;
        _view = view;
        _light = light;
        _solid = solid;
        _clear = clear;
        _cap = cap;
        _viewer = viewer;
        _ahead = new Vector2(camera.Ahead.X, camera.Ahead.Y);
        _lit = lit;
        _above = _zLevels.TryMapOffset(mapUid, 1, out var above) ? above.Owner : null;

        var bounds = ground.Bounds;
        if (level != 0 && view.Speed.UpperWallReuseSeconds > 0f)
        {
            var slot = keep ?? level;
            if (!_kept.TryGetValue(slot, out var kept))
                _kept[slot] = kept = new Kept();

            var same = kept.View == view
                && kept.Moved == moved
                && kept.Cap == cap
                && kept.Map == mapId
                && kept.Storeys == storeys.Version
                && kept.Lookup == _lookup.Version
                && kept.Region.Encloses(bounds);
            var held = now < kept.Until && (
                kept.Ahead == _ahead || Vector2.Dot(kept.Ahead, _ahead) > MathF.Cos(kept.Turn));
            if (same && (held || _renewed == now))
            {
                for (var index = 0; index < kept.Quads.Count; index++)
                {
                    var quad = kept.Quads[index];
                    (quad.Glass ? clear : solid).Quad(
                        quad.Picture,
                        camera,
                        quad.A,
                        quad.B,
                        quad.C,
                        quad.D,
                        quad.Part,
                        Light(quad.LightLeft),
                        Light(quad.LightRight),
                        quad.Shade,
                        quad.Kind,
                        0f,
                        quad.OneSided,
                        quad.Mirrored);
                }

                return;
            }

            if (same)
                _renewed = now;

            bounds = bounds.Enlarged(MathF.Max(view.Speed.UpperWallReuseMargin, 0f));
            kept.View = view;
            kept.Moved = moved;
            kept.Cap = cap;
            kept.Map = mapId;
            kept.Ahead = _ahead;
            kept.Turn = MathF.PI;
            _recorded = kept;
            kept.Storeys = storeys.Version;
            kept.Lookup = _lookup.Version;
            kept.Region = bounds;
            kept.Until = now + TimeSpan.FromSeconds(view.Speed.UpperWallReuseSeconds);
            kept.Quads.Clear();
            _record = kept.Quads;
        }

        _grids.Clear();
        _map.FindGridsIntersecting(mapId, bounds, ref _grids);

        foreach (var grid in _grids)
        {
            var matrix = _transform.GetWorldMatrix(grid.Owner);
            var local = _transform.GetInvWorldMatrix(grid.Owner).TransformBox(bounds);
            var size = grid.Comp.TileSize;
            var maxX = (int) MathF.Ceiling(local.Right / size);
            var maxY = (int) MathF.Ceiling(local.Top / size);
            var from = new Vector2i((int) MathF.Floor(local.Left / size), (int) MathF.Floor(local.Bottom / size));
            _lookup.GetWalls(grid, from, new Vector2i(maxX, maxY), _walls);
            foreach (var (tile, wall) in _walls)
            {
                AddWall(grid, matrix, tile, wall);
            }
        }

        _record = null;
        _recorded = null;
    }

    /// <summary>
    /// Adds a wall that is not on the map yet, as it would stand on a tile: at full height, never
    /// cut away, with nothing kept for clicks. Call it after <see cref="Build"/> for the player's level.
    /// </summary>
    public void AddGhost(Entity<MapGridComponent> grid, Vector2i tile, EntityUid wall, View3DMesh mesh)
    {
        Loose(mesh);
        AddWall(grid, _transform.GetWorldMatrix(grid.Owner), tile, wall);
        _loose = false;
    }

    /// <summary>
    /// Adds a wall-hung thing that is not on the map yet, on the wall it would hang on when placed on a tile
    /// facing a direction. Returns false when no wall is there. Call it after <see cref="Build"/> for the
    /// player's level.
    /// </summary>
    public bool AddGhostMounted(
        Entity<MapGridComponent> grid, Vector2i tile, Vector2i direction, EntityUid uid, View3DMesh mesh)
    {
        var at = tile;
        var forward = 0f;
        if (!_lookup.TryGetWall(grid, at, out var wall))
        {
            at = tile - direction;
            forward = 1f;
            if (!_lookup.TryGetWall(grid, at, out wall))
                return false;
        }

        Loose(mesh);
        var matrix = _transform.GetWorldMatrix(grid.Owner);
        Side(
            grid, matrix, at, direction, out var size, out var normal, out var along, out var middle, out var left,
            out var right, out var outward);
        var origin = Vector2.Transform(middle + normal * _view.Walls.MountGap * size, matrix);
        var across = Vector2.TransformNormal(along, matrix);
        var height = Storey(grid, wall);
        AddMounted(
            uid, matrix, middle, normal, along, origin, across, outward, size, height, true, left, right,
            Shade(outward), forward);
        _loose = false;
        return true;
    }

    private void Loose(View3DMesh mesh)
    {
        _loose = true;
        _picker = null;
        _record = null;
        _lit = false;
        _ownSolid = mesh;
        _ownClear = mesh;
        _openLight = null;
        _openSolid = null;
        _openClear = null;
        _solid = mesh;
        _clear = mesh;
    }

    private float Storey(Entity<MapGridComponent> grid, EntityUid wall)
    {
        if (_lookup.GetDoor(wall) != null)
            return grid.Comp.TileSize;

        var pixels = _lookup.GetFace(wall, 0)?.Height ?? EyeManager.PixelsPerMeter;
        return pixels / (float) EyeManager.PixelsPerMeter * grid.Comp.TileSize;
    }

    private void AddWall(Entity<MapGridComponent> grid, Matrix3x2 matrix, Vector2i tile, EntityUid wall)
    {
        var centre = Vector2.Transform(new Vector2(tile.X + 0.5f, tile.Y + 0.5f) * grid.Comp.TileSize, matrix);
        if (_level != 0 && _storeys.Hidden(centre, _level))
            return;

        var storey = Storey(grid, wall);
        var cut = _level == 0 && !_loose ? Cut(grid, matrix, tile, storey) : 0f;
        var low = MathF.Min(_view.Cutaway.Height * grid.Comp.TileSize, storey);
        var height = MathHelper.Lerp(storey, low, Easings.InOutQuad(cut));
        var door = _lookup.GetDoor(wall);
        var seeThrough = _lookup.IsSeeThrough(wall);

        foreach (var direction in Directions)
        {
            if (!_lookup.TryGetWall(grid, tile + direction, out var beside))
            {
                AddFace(grid, matrix, tile, wall, direction, height, storey, door, false);
                continue;
            }

            if (StandsLower(grid, tile + direction, cut) || !seeThrough && _lookup.IsSeeThrough(beside))
                AddFace(grid, matrix, tile, wall, direction, height, storey, door, true);
        }

        var roofed = _above is { } above && !_openings.IsOpen(above, centre);
        Use(!roofed);
        if (cut <= 0f && !(_upper && roofed && !_storeys.Hidden(centre, _level + 1)))
            AddCap(grid, matrix, tile, wall, height);
    }

    /// <summary>
    /// True when the wall on a tile is cut lower than this one, so the side between them shows.
    /// </summary>
    private bool StandsLower(Entity<MapGridComponent> grid, Vector2i tile, float cut)
    {
        return _level == 0 && _cuts.GetValueOrDefault((grid.Owner, tile)) > cut + Tiny;
    }

    private float Cut(Entity<MapGridComponent> grid, Matrix3x2 matrix, Vector2i tile, float storey)
    {
        var key = (grid.Owner, tile);
        if (_checking && Hides(grid, matrix, tile, storey))
            _wanted.Add(key);

        var value = _cuts.GetValueOrDefault(key);
        var step = _view.Cutaway.FadeSeconds > 0f ? _frame / _view.Cutaway.FadeSeconds : 1f;
        value = _wanted.Contains(key) ? MathF.Min(value + step, 1f) : MathF.Max(value - step, 0f);
        if (value > 0f)
            _cuts[key] = value;
        else
            _cuts.Remove(key);

        return value;
    }

    /// <summary>
    /// True when a wall stands between the camera and floor the player can see. A wall covers the floor behind it as
    /// far as its height reaches at the camera's angle, so every tile along that line is tried.
    /// </summary>
    private bool Hides(Entity<MapGridComponent> grid, Matrix3x2 matrix, Vector2i tile, float storey)
    {
        var size = grid.Comp.TileSize;
        var centre = Vector2.Transform(new Vector2(tile.X + 0.5f, tile.Y + 0.5f) * size, matrix);
        var away = centre - _viewer;
        if (away.LengthSquared() > _view.Cutaway.Range * _view.Cutaway.Range)
            return false;

        var inverse = _transform.GetInvWorldMatrix(grid.Owner);
        if (Vector2.Dot(away, _ahead) > -_view.Cutaway.NearerBy && !Faces(grid, inverse, tile))
            return false;

        if (_upper && _above is { } above && !_openings.IsOpen(above, centre) && !_storeys.Hidden(centre, 1))
            return false;

        var down = -_camera.Forward.Z;
        var reach = down > Tiny
            ? MathF.Max(storey * _camera.Lift * MathF.Sqrt(MathF.Max(1f - down * down, 0f)) / down, size) : size;
        var last = tile;
        for (var along = size * Half; along <= reach + size * Half; along += size * Half)
        {
            var local = Vector2.Transform(centre + _ahead * along, inverse) / size;
            var beyond = new Vector2i((int) MathF.Floor(local.X), (int) MathF.Floor(local.Y));
            if (beyond == last)
                continue;

            last = beyond;
            if (!_lookup.TryGetWall(grid, beyond, out _) && Sees(grid, matrix, beyond))
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when a wall has its open side away from the camera and the player is on that side of it, such as the far
    /// end of the front wall of the room they are in.
    /// </summary>
    private bool Faces(Entity<MapGridComponent> grid, Matrix3x2 inverse, Vector2i tile)
    {
        var size = grid.Comp.TileSize;
        var ahead = Vector2.TransformNormal(_ahead, inverse);
        var toward = Vector2.Transform(_viewer, inverse) / size - new Vector2(tile.X + 0.5f, tile.Y + 0.5f);
        foreach (var direction in Directions)
        {
            if (Vector2.Dot(ahead, direction) > SquareOn
                && Vector2.Dot(toward, direction) * size > _view.Cutaway.NearerBy
                && !_lookup.TryGetWall(grid, tile + direction, out _))
                return true;
        }

        return false;
    }

    private bool Sees(Entity<MapGridComponent> grid, Matrix3x2 matrix, Vector2i tile)
    {
        var key = (grid.Owner, tile);
        if (_seen.TryGetValue(key, out var sees))
            return sees;

        var spot = Vector2.Transform(new Vector2(tile.X + 0.5f, tile.Y + 0.5f) * grid.Comp.TileSize, matrix);
        sees = _examine.InRangeUnOccluded(
            new MapCoordinates(_viewer, _mapId), new MapCoordinates(spot, _mapId), AnyRange, null);
        _seen[key] = sees;
        return sees;
    }

    /// <summary>
    /// Adds one side of a wall and what hangs on it. SideOnly is for a side that another wall stands against.
    /// </summary>
    private void AddFace(
        Entity<MapGridComponent> grid,
        Matrix3x2 matrix,
        Vector2i tile,
        EntityUid wall,
        Vector2i direction,
        float height,
        float storey,
        (Texture Picture, Box2 Part)? door,
        bool sideOnly)
    {
        Side(
            grid, matrix, tile, direction, out var size, out var normal, out var along, out var middle, out var left,
            out var right, out var outward);
        var front = Vector2.Transform(middle + normal * 0.5f * size, matrix);
        Use(_above is not { } above || _openings.IsOpen(above, front));

        var step = new Vector2i(-direction.Y, direction.X);
        var edges = 0;
        if (!_lookup.TryGetWall(grid, tile - step, out _))
            edges |= View3DWallLookupSystem.OpenLeft;
        if (!_lookup.TryGetWall(grid, tile + step, out _))
            edges |= View3DWallLookupSystem.OpenRight;

        var face = door?.Picture ?? _lookup.GetFace(wall, edges) ?? _lookup.GetSpritePicture(wall);
        var picture = face ?? _cap;
        var shade = Shade(outward);
        var reach = outward * _view.Shading.LightReach;
        var lightLeft = left + reach;
        var lightRight = right + reach;

        if (height > Tiny)
        {
            var full = face != null && door == null ? face.Height / (float) EyeManager.PixelsPerMeter * size : storey;
            var part = door is { } shown
                ? new Box2(
                    shown.Part.Left, shown.Part.Bottom, shown.Part.Right,
                    MathHelper.Lerp(shown.Part.Bottom, shown.Part.Top, height / storey))
                : new Box2(0f, 0f, 1f, height / MathF.Max(full, storey));
            var a = new Vector3(left, 0f);
            var b = new Vector3(right, 0f);
            var c = new Vector3(right, height);
            var d = new Vector3(left, height);
            _picker?.Add(
                new View3DPiece
                {
                    Uid = wall,
                    Kind = View3DPieceKind.WallFace,
                    FootLeft = left - outward * (FootInset * size),
                    FootRight = right - outward * (FootInset * size),
                },
                _camera,
                a,
                b,
                c,
                d,
                true);
            Put(_solid, picture, a, b, c, d, part, lightLeft, lightRight, shade, View3DMesh.Solid, true);
            if (door == null && _lookup.IsGlass(wall))
                Put(_clear, picture, a, b, c, d, part, lightLeft, lightRight, shade, View3DMesh.Glass, true);
        }

        if (sideOnly || _loose)
            return;

        Hang(
            grid, matrix, tile, direction, middle, normal, along, outward, size, height, height >= storey - Tiny,
            lightLeft, lightRight, shade);
    }

    /// <summary>
    /// Adds everything that hangs on one side of a wall, from the wall's own tile and from the tile in front of it.
    /// </summary>
    private void Hang(
        Entity<MapGridComponent> grid,
        Matrix3x2 matrix,
        Vector2i tile,
        Vector2i direction,
        Vector2 middle,
        Vector2 normal,
        Vector2 along,
        Vector2 outward,
        float size,
        float height,
        bool whole,
        Vector2 lightLeft,
        Vector2 lightRight,
        float shade)
    {
        var origin = Vector2.Transform(middle + normal * _view.Walls.MountGap * size, matrix);
        var across = Vector2.TransformNormal(along, matrix);
        foreach (var uid in _lookup.GetMounted(grid, tile) ?? Empty)
        {
            if (ShowsOn(grid, tile, uid, direction))
                AddMounted(
                    uid, matrix, middle, normal, along, origin, across, outward, size, height, whole, lightLeft,
                    lightRight, shade, 0f);
        }

        var front = tile + direction;
        if (_lookup.TryGetWall(grid, front, out _) || _lookup.GetMounted(grid, front) is not { } ahead)
            return;

        foreach (var uid in ahead)
        {
            if (Faces(uid, direction))
                AddMounted(
                    uid, matrix, middle, normal, along, origin, across, outward, size, height, whole, lightLeft,
                    lightRight, shade, 1f);
        }
    }

    private static void Side(
        Entity<MapGridComponent> grid,
        Matrix3x2 matrix,
        Vector2i tile,
        Vector2i direction,
        out float size,
        out Vector2 normal,
        out Vector2 along,
        out Vector2 middle,
        out Vector2 left,
        out Vector2 right,
        out Vector2 outward)
    {
        size = grid.Comp.TileSize;
        normal = new Vector2(direction.X, direction.Y);
        along = new Vector2(-normal.Y, normal.X);
        middle = (new Vector2(tile.X + 0.5f, tile.Y + 0.5f) + normal * Half) * size;
        left = Vector2.Transform(middle - along * 0.5f * size, matrix);
        right = Vector2.Transform(middle + along * 0.5f * size, matrix);
        outward = Vector2.TransformNormal(normal, matrix);
    }

    private float Shade(Vector2 outward)
    {
        var facing = Vector2.Dot(outward, _ahead);
        if (_recorded != null)
            _recorded.Turn = MathF.Min(
                _recorded.Turn, MathF.Min(Turn(facing), Turn(Vector2.Dot(outward, new Vector2(-_ahead.Y, _ahead.X)))));

        return facing < -_view.Shading.FacingTurn ? 1f
            : facing > _view.Shading.FacingTurn ? _view.Shading.Away
            : _view.Shading.Side;
    }

    /// <summary>
    /// How far, in radians, the camera can turn before a side that faces it this much changes shade.
    /// </summary>
    private float Turn(float facing)
    {
        var at = MathF.Acos(Math.Clamp(MathF.Abs(facing), 0f, 1f));
        return MathF.Abs(at - MathF.Acos(Math.Clamp(_view.Shading.FacingTurn, 0f, 1f)));
    }

    private bool Faces(EntityUid uid, Vector2i direction)
    {
        return _lookup.IsShown(uid) && _lookup.HangDirection(uid) == direction;
    }

    /// <summary>
    /// True when a thing on the wall's own tile shows on this side: the side it faces, or every open side when it
    /// can be reached from all round or faces into another wall.
    /// </summary>
    private bool ShowsOn(Entity<MapGridComponent> grid, Vector2i tile, EntityUid uid, Vector2i direction)
    {
        if (!_lookup.IsShown(uid))
            return false;

        var facing = _lookup.HangDirection(uid);
        return facing == direction || _lookup.HangsAllRound(uid) || _lookup.TryGetWall(grid, tile + facing, out _);
    }

    private void AddMounted(
        EntityUid uid,
        Matrix3x2 matrix,
        Vector2 middle,
        Vector2 normal,
        Vector2 along,
        Vector2 origin,
        Vector2 across,
        Vector2 outward,
        float size,
        float height,
        bool whole,
        Vector2 lightLeft,
        Vector2 lightRight,
        float shade,
        float forward)
    {
        if (!_shapes.TryGet(uid, out var shape))
        {
            AddOwn(uid, matrix, middle, normal, along, size, height, whole, lightLeft, lightRight, shade, forward);
            return;
        }

        var unit = size / EyeManager.PixelsPerMeter;
        if (!whole && shape.Tall * unit > height)
            return;

        _laid.Clear();
        _shapes.Lay(shape, origin, across, outward, unit, unit, size, _ahead, _view, _laid);
        var foot = _picker != null ? _transform.GetWorldPosition(uid) : default;
        foreach (var quad in _laid)
        {
            Put(
                _solid, quad.Picture, quad.A, quad.B, quad.C, quad.D, quad.Part, quad.LightLeft, quad.LightRight,
                quad.Shade, View3DMesh.Solid, true, quad.Mirrored);
            _picker?.Add(View3DShapeSystem.Piece(uid, quad, foot), _camera, quad.A, quad.B, quad.C, quad.D, true);
        }
    }

    private void AddOwn(
        EntityUid uid,
        Matrix3x2 matrix,
        Vector2 middle,
        Vector2 normal,
        Vector2 along,
        float size,
        float height,
        bool whole,
        Vector2 lightLeft,
        Vector2 lightRight,
        float shade,
        float forward)
    {
        if (_lookup.GetHungPictures(uid) is not { } own)
            return;

        var tall = own.Picture.Height / (float) EyeManager.PixelsPerMeter * size;
        if (!whole && tall > height)
            return;

        var half = own.Picture.Width / (float) EyeManager.PixelsPerMeter * size / 2f;
        var raise = forward > 0f ? (own.Offset.Y - forward + 0.5f) * size - tall / 2f : own.Offset.Y * size;
        var bottom = Math.Clamp(raise, 0f, MathF.Max(height - tall, 0f));
        var centre = middle + normal * _view.Walls.MountGap * size + along * own.Offset.X * size;
        var from = Vector2.Transform(centre - along * half, matrix);
        var to = Vector2.Transform(centre + along * half, matrix);
        var a = new Vector3(from, bottom);
        var b = new Vector3(to, bottom);
        var c = new Vector3(to, bottom + tall);
        var d = new Vector3(from, bottom + tall);
        Put(_solid, own.Picture, a, b, c, d, View3DMesh.Whole, lightLeft, lightRight, shade, View3DMesh.Solid, true);
        if (own.Glow is { } glow && !_loose)
        {
            var ahead = Vector2.TransformNormal(normal * _view.Walls.MountGap * size, matrix);
            var lift = new Vector3(ahead, 0f);
            Put(
                _solid, glow, a + lift, b + lift, c + lift, d + lift, View3DMesh.Whole, lightLeft, lightRight, 1f,
                View3DMesh.Lit, true);
        }

        if (_picker == null || !_lookup.TryGetSpriteState(uid, out var art, out var state, out var frame))
            return;

        var foot = _transform.GetWorldPosition(uid);
        _picker.Add(
            new View3DPiece
            {
                Uid = uid,
                Kind = View3DPieceKind.Panel,
                FootLeft = foot,
                FootRight = foot,
                Rsi = art,
                State = state,
                Frame = frame,
                Part = View3DMesh.Whole,
            },
            _camera,
            a,
            b,
            c,
            d,
            true);
    }

    private void AddCap(Entity<MapGridComponent> grid, Matrix3x2 matrix, Vector2i tile, EntityUid wall, float height)
    {
        var size = grid.Comp.TileSize;
        var light = Nearest(grid, matrix, tile);
        var a = Vector2.Transform(new Vector2(tile.X, tile.Y) * size, matrix);
        var b = Vector2.Transform(new Vector2(tile.X + 1, tile.Y) * size, matrix);
        var c = Vector2.Transform(new Vector2(tile.X + 1, tile.Y + 1) * size, matrix);
        var d = Vector2.Transform(new Vector2(tile.X, tile.Y + 1) * size, matrix);
        var middle = (a + c) / 2f;
        _picker?.Add(
            new View3DPiece
            {
                Uid = wall,
                Kind = View3DPieceKind.WallTop,
                FootLeft = middle,
                FootRight = middle,
            },
            _camera,
            new Vector3(a, height),
            new Vector3(b, height),
            new Vector3(c, height),
            new Vector3(d, height));
        Put(
            _solid,
            _cap,
            new Vector3(a, height),
            new Vector3(b, height),
            new Vector3(c, height),
            new Vector3(d, height),
            View3DMesh.Whole,
            light,
            light,
            1f,
            View3DMesh.Solid);
    }

    private Vector2 Nearest(Entity<MapGridComponent> grid, Matrix3x2 matrix, Vector2i tile)
    {
        var size = grid.Comp.TileSize;
        var best = Vector2.Transform(new Vector2(tile.X + 0.5f, tile.Y + 0.5f) * size, matrix);
        var found = false;
        foreach (var direction in Directions)
        {
            if (_lookup.TryGetWall(grid, tile + direction, out _))
                continue;

            var beside = Vector2.Transform(
                new Vector2(tile.X + 0.5f + direction.X, tile.Y + 0.5f + direction.Y) * size, matrix);
            if (found && (beside - _viewer).LengthSquared() >= (best - _viewer).LengthSquared())
                continue;

            best = beside;
            found = true;
        }

        return best;
    }

    private void Use(bool outdoors)
    {
        var open = (outdoors || _view.Shading.OpenWallLightIndoors) && _openLight != null && _openSolid != null
            && _openClear != null;
        _light = open ? _openLight! : _ownLight;
        _solid = open ? _openSolid! : _ownSolid;
        _clear = open ? _openClear! : _ownClear;
    }

    private Vector2 Light(Vector2 world)
    {
        if (!_lit)
            return View3DMesh.FullBright;

        return _light.Uv(world);
    }

    private void Put(
        View3DMesh mesh,
        Texture picture,
        Vector3 a,
        Vector3 b,
        Vector3 c,
        Vector3 d,
        Box2 part,
        Vector2 lightLeft,
        Vector2 lightRight,
        float shade,
        float kind,
        bool oneSided = false,
        bool mirrored = false)
    {
        _record?.Add(
            new Stored(picture, a, b, c, d, part, lightLeft, lightRight, shade, kind, mesh == _clear, oneSided,
                mirrored));
        mesh.Quad(
            picture, _camera, a, b, c, d, part, Light(lightLeft), Light(lightRight), shade, kind, 0f, oneSided,
            mirrored);
    }

    /// <summary>
    /// One face kept from an earlier frame.
    /// </summary>
    private readonly record struct Stored(
        Texture Picture,
        Vector3 A,
        Vector3 B,
        Vector3 C,
        Vector3 D,
        Box2 Part,
        Vector2 LightLeft,
        Vector2 LightRight,
        float Shade,
        float Kind,
        bool Glass,
        bool OneSided,
        bool Mirrored);

    /// <summary>
    /// An upper floor's wall faces, kept for reuse while nothing changed.
    /// </summary>
    private sealed class Kept
    {
        public readonly List<Stored> Quads = new();
        public View3DSettingsPrototype? View;
        public Texture? Cap;
        public MapId Map;
        public Box2 Region;
        public Vector2 Ahead;
        public float Turn;
        public TimeSpan Until;
        public int Storeys;
        public int Lookup;
        public int Moved;
    }
}
