using System.Numerics;
using Content.Shared._WG.View3D;
using Content.Shared.Examine;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._WG.View3D;

/// <summary>
/// Stands flat sprites up: draws each one into a shared sheet, then places it in the scene as an upright card.
/// </summary>
public sealed partial class View3DCards
{
    private const int MaxSeen = 4096;
    private const float AnyRange = 0f;
    private const float Tiny = 0.001f;
    private const float SmallestSize = 0.01f;
    private const int MinSheet = 256;
    private const int MaxSheet = 4096;
    private const int TieMask = 15;
    private const float TieShare = 1f / 32f;
    private const float FeetBelowMiddle = 0.5f;
    private static readonly ProtoId<ShaderPrototype> GlowShader = "WGView3DGlowMask";

    private readonly IEntityManager _entities;
    private readonly IClyde _clyde;
    private readonly SpriteSystem _sprites;
    private readonly SpriteTreeSystem _tree;
    private readonly SharedTransformSystem _transform;
    private readonly SharedMapSystem _map;
    private readonly View3DWallLookupSystem _lookup;
    private readonly ExamineSystemShared _examine;
    private readonly View3DShapeSystem _shapes;
    private readonly View3DCardLookSystem _looks;
    private readonly ShaderInstance _mask;
    private readonly Action _paint;
    private readonly Action _paintGlow;

    private readonly List<Entity<SpriteComponent, TransformComponent>> _found = new();
    private readonly List<Card> _cards = new();
    private readonly List<SpriteComponent.PostShaderEntry> _usable = new();
    private readonly Dictionary<EntityUid, (bool Seen, TimeSpan Until)> _seen = new();
    private IRenderTexture? _atlas;
    private IRenderTexture? _glow;
    private DrawingHandleScreen? _handle;
    private bool _anyGlow;
    private bool _full;
    private int _sheet;
    private Vector2i _cursor;
    private int _row;

    /// <summary>
    /// A sprite waiting to be drawn into the sheet.
    /// </summary>
    private readonly record struct Card(
        EntityUid Uid, SpriteComponent Sprite, Direction Facing, Vector2 Origin, bool Glow, View3DCardLook Look);

    /// <summary>
    /// A sprite found this frame, before it is given a place in the sheet.
    /// </summary>
    private readonly record struct Standing(
        EntityUid Uid,
        SpriteComponent Sprite,
        Vector2 Position,
        Direction Facing,
        Vector2 Low,
        Vector2 High,
        float Foot,
        (EntityUid Grid, Vector2i Tile)? Tile,
        bool Anchored,
        View3DCardLook Look);

    /// <summary>
    /// Where a card stands, kept so clicks and speech bubbles can find it.
    /// </summary>
    private readonly record struct Placed(
        EntityUid Uid,
        SpriteComponent Sprite,
        Vector2 Position,
        Vector2 Low,
        Vector2 High,
        float Back,
        float Bottom,
        float Stretch,
        bool Anchored);

    private readonly List<Standing> _standing = new();
    private readonly List<Placed> _placed = new();
    private float _reach;
    private readonly Dictionary<(EntityUid Grid, Vector2i Tile), (float Hinge, int Depth)> _supports = new();
    private readonly Dictionary<(EntityUid Grid, Vector2i Tile), (float Height, int Depth)> _surfaces = new();

    /// <summary>
    /// The sheet holding only the unshaded layers of the cards, or null when nothing glows.
    /// </summary>
    public Texture? Glow => _glow?.Texture;

    public View3DCards(IEntityManager entities, IClyde clyde, IPrototypeManager prototypes)
    {
        _entities = entities;
        _clyde = clyde;
        _sprites = entities.System<SpriteSystem>();
        _tree = entities.System<SpriteTreeSystem>();
        _transform = entities.System<SharedTransformSystem>();
        _map = entities.System<SharedMapSystem>();
        _lookup = entities.System<View3DWallLookupSystem>();
        _examine = entities.System<ExamineSystemShared>();
        _shapes = entities.System<View3DShapeSystem>();
        _looks = entities.System<View3DCardLookSystem>();
        _mask = prototypes.Index(GlowShader).InstanceUnique();
        _paint = Paint;
        _paintGlow = PaintGlow;
    }

    /// <summary>
    /// Frees the sheets when the 3D view is switched off.
    /// </summary>
    public void Release()
    {
        _atlas?.Dispose();
        _atlas = null;
        _glow?.Dispose();
        _glow = null;
        _cards.Clear();
        _seen.Clear();
    }

    /// <summary>
    /// Starts a frame: empties the sheet and reads the sprite settings.
    /// </summary>
    public void Begin(View3DSettingsPrototype view)
    {
        _sheet = Math.Clamp(view.Sprites.SheetSize, MinSheet, MaxSheet);
        _reach = view.Sprites.AttachReach;
        if (_atlas == null || _glow == null || _atlas.Size.X != _sheet)
        {
            _atlas?.Dispose();
            _glow?.Dispose();
            _atlas = Sheet(_sheet, "view3d-cards");
            _glow = Sheet(_sheet, "view3d-cards-glow");
        }

        var padding = Math.Max(view.Sprites.SheetGap, 0);
        _cards.Clear();
        _placed.Clear();
        _anyGlow = false;
        _full = false;
        _cursor = new Vector2i(padding, padding);
        _row = 0;
        if (_seen.Count > MaxSeen)
            _seen.Clear();
    }

    /// <summary>
    /// Finds the sprites of one level that should stand up and adds them to the mesh.
    /// </summary>
    public void Add(
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        MapCoordinates viewer,
        Angle eyeRotation,
        bool lit,
        bool sight,
        TimeSpan now,
        View3DMesh solid,
        View3DMesh clear,
        int level,
        View3DStoreys storeys,
        View3DPicker? picker = null)
    {
        if (_atlas == null || _full)
            return;

        _found.Clear();

        _tree.QueryAabb(_found, viewer.MapId, ground.Bounds);

        var ahead = new Vector2(camera.Ahead.X, camera.Ahead.Y);
        var margin = view.Sprites.OffscreenMargin;
        var pixels = EyeManager.PixelsPerMeter;
        var raised = solid.Base;
        var ceiling = view.Walls.StoreyHeight;

        _standing.Clear();
        _supports.Clear();
        _surfaces.Clear();
        _blocks.Clear();
        _blockTiles.Clear();

        foreach (var (uid, sprite, xform) in _found)
        {
            if (!sprite.Visible || Skipped(uid, xform, out var tile))
                continue;

            var shaped = _shapes.TryGet(uid, out var shape);
            if (!shaped && sprite.DrawDepth <= view.Sprites.FlatUpTo)
                continue;

            var (position, rotation) = _transform.GetWorldPositionRotation(xform);
            if (level > 0 && storeys.Hidden(position, level))
                continue;

            var foot = camera.Project(new Vector3(position, raised));
            if (!foot.Valid
                || foot.Pixel.X < -margin
                || foot.Pixel.X > camera.Size.X + margin
                || foot.Pixel.Y < -margin
                || foot.Pixel.Y > camera.Size.Y + view.Sprites.OffscreenMarginBelow)
            {
                continue;
            }

            if (sight && !Seen(uid, viewer, position, view, now))
                continue;

            if (shaped && shape != null)
            {
                var size = tile is { } spot && _entities.TryGetComponent(spot.Grid, out MapGridComponent? grid)
                    ? grid.TileSize : 1f;
                _shapes.Add(
                    shape, camera, view, ground, solid, position, rotation, size, ceiling, lit, uid, picker,
                    rotation - xform.LocalRotation);
                if (tile is { } rest
                    && shape.Surface is { } top
                    && (!_surfaces.TryGetValue(rest, out var other) || top / pixels > other.Height))
                {
                    _surfaces[rest] = (top / pixels, sprite.DrawDepth);
                }

                continue;
            }

            if (tile is { } on
                && xform.Anchored
                && TryAddBlock(uid, sprite, position, rotation - xform.LocalRotation, xform.LocalRotation, tile, view))
            {
                var block = _blocks[^1];
                var height = block.Rule.Height / pixels;
                _blockTiles[on] = block;
                if (!_surfaces.TryGetValue(on, out var below) || height > below.Height)
                    _surfaces[on] = (height, sprite.DrawDepth);

                continue;
            }

            var look = _looks.Read(uid, sprite, rotation, view);
            var facing = look.Way == null ? (rotation + eyeRotation).GetDir() : Direction.South;
            var found = Measure(uid, sprite, position, facing, tile, xform.Anchored, look);
            _standing.Add(found);

            if (!view.Sprites.StandOnFurniture || !xform.Anchored || tile is not { } under)
                continue;

            var hinge = Vector2.Dot(position, ahead) + found.Low.Y + found.Foot;
            if (!_supports.TryGetValue(under, out var known) || hinge < known.Hinge)
                _supports[under] = (hinge, sprite.DrawDepth);
        }

        LayBlocks(camera, view, ground, lit, solid, clear, picker);
        Stand(camera, view, ground, lit, solid, clear, level == 0, false, picker);
    }

    /// <summary>
    /// Stands one sprite that is not on the map yet at each of the given spots, as <see cref="Add"/> would if
    /// the object stood there. Only spots whose Valid matches are used. Call it after <see cref="Add"/> for the
    /// player's level, so the sprite rests on that level's furniture.
    /// </summary>
    public void AddGhost(
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        Entity<SpriteComponent> ghost,
        List<View3DGhostSpot> spots,
        bool valid,
        Angle eyeRotation,
        View3DMesh mesh)
    {
        if (_atlas == null || _full)
            return;

        _standing.Clear();
        Standing? measured = null;
        foreach (var spot in spots)
        {
            if (spot.Valid != valid)
                continue;

            var under = spot.Tile is { } on ? _transform.GetWorldRotation(on.Grid) : Angle.Zero;
            if (TryAddBlock(ghost.Owner, ghost.Comp, spot.Position, under, spot.Rotation - under, spot.Tile, view))
                continue;

            measured ??= Measure(
                ghost.Owner, ghost.Comp, spot.Position, (spot.Rotation + eyeRotation).GetDir(), spot.Tile, true,
                _looks.Read(ghost.Owner, ghost.Comp, spot.Rotation, view));
            _standing.Add(measured.Value with { Position = spot.Position, Tile = spot.Tile });
        }

        LayBlocks(camera, view, ground, false, mesh, mesh, null);
        Stand(camera, view, ground, false, mesh, mesh, false, true, null);
    }

    private Standing Measure(
        EntityUid uid,
        SpriteComponent sprite,
        Vector2 position,
        Direction facing,
        (EntityUid Grid, Vector2i Tile)? tile,
        bool anchored,
        in View3DCardLook look)
    {
        var box = _sprites.CalculateBounds((uid, sprite), Vector2.Zero, Angle.Zero, Angle.Zero);
        var a = box.BottomLeft;
        var b = box.BottomRight;
        var c = box.TopRight;
        var d = box.TopLeft;
        var low = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)) - look.Slide;
        var high = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d)) - look.Slide;
        return new Standing(uid, sprite, position, facing, low, high, Foot(sprite), tile, anchored, look);
    }

    /// <summary>
    /// Where the camera sees the middle of a body that stands at a spot, for something at a height above the floor
    /// there. Sprites stand on their feet, which is half a tile nearer the camera than the spot the game has for them.
    /// </summary>
    private static Vector3 Middle(in View3DCamera camera, Vector2 position, float height)
    {
        return new Vector3(position - new Vector2(camera.Ahead.X, camera.Ahead.Y) * FeetBelowMiddle, height);
    }

    private bool TrySlot(
        in Standing item, Vector2 low, Vector2 high, int width, int height, int padding, out Box2 part, out bool glows)
    {
        glows = false;
        if (!TryPlace(width, height, padding, out var place, out part))
            return false;

        var pixels = EyeManager.PixelsPerMeter;
        var slide = item.Look.Slide;
        var origin = new Vector2(place.X - (low.X + slide.X) * pixels, place.Y + (high.Y + slide.Y) * pixels);
        glows = Glows(item.Sprite);
        _anyGlow |= glows;
        _cards.Add(new Card(item.Uid, item.Sprite, item.Facing, origin, glows, item.Look));
        return true;
    }

    private bool TryPlace(int width, int height, int padding, out Vector2i place, out Box2 part)
    {
        place = default;
        part = default;
        if (_cursor.X + width + padding > _sheet)
        {
            _cursor = new Vector2i(padding, _cursor.Y + _row + padding);
            _row = 0;
        }

        if (_cursor.Y + height + padding > _sheet)
        {
            _full = true;
            return false;
        }

        _row = Math.Max(_row, height);
        place = _cursor;
        part = new Box2(
            _cursor.X / (float) _sheet,
            1f - (_cursor.Y + height) / (float) _sheet,
            (_cursor.X + width) / (float) _sheet,
            1f - _cursor.Y / (float) _sheet);
        _cursor = new Vector2i(_cursor.X + width + padding, _cursor.Y);
        return true;
    }

    private void Stand(
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        bool lit,
        View3DMesh solid,
        View3DMesh clear,
        bool record,
        bool oneSlot,
        View3DPicker? picker)
    {
        if (_atlas == null)
            return;

        var right = new Vector2(camera.Right.X, camera.Right.Y);
        var ahead = new Vector2(camera.Ahead.X, camera.Ahead.Y);
        var padding = Math.Max(view.Sprites.SheetGap, 0);
        var pixels = EyeManager.PixelsPerMeter;
        var raised = solid.Base;
        var ceiling = view.Walls.StoreyHeight;
        var edge = Math.Max(view.Sprites.Border, 0);
        var grow = new Vector2(edge, edge) / pixels;
        var rise = MathF.Max(camera.Rise, SmallestSize);
        var part = default(Box2);
        var glows = false;
        var slotted = false;

        foreach (var item in _standing)
        {
            var low = item.Low - grow;
            var high = item.High + grow;
            var width = (int) MathF.Ceiling((high.X - low.X) * pixels);
            var height = (int) MathF.Ceiling((high.Y - low.Y) * pixels);
            if (width <= 0 || height <= 0 || width > view.Sprites.LargestSprite || height > view.Sprites.LargestSprite)
                continue;

            if (!oneSlot || !slotted)
            {
                if (!TrySlot(item, low, high, width, height, padding, out part, out glows))
                    break;

                slotted = true;
            }

            var lift = 0f;
            if (item.Tile is { } on
                && _supports.TryGetValue(on, out var support)
                && item.Sprite.DrawDepth > support.Depth)
            {
                lift = MathF.Max(Vector2.Dot(item.Position, ahead) + item.Low.Y + item.Foot - support.Hinge, 0f);
            }

            var footing = item.Foot + grow.Y;
            var tall = height / (float) pixels;
            var wide = width / (float) pixels;
            var back = low.Y + footing - lift;
            var bottom = lift / rise - footing;
            var hung = false;
            if (_entities.TryGetComponent(item.Uid, out View3DCardComponent? placement)
                && placement.Mount == View3DMount.Ceiling)
            {
                back = 0f;
                bottom = 0f;
                hung = true;
            }
            else if (item.Tile is { } resting
                && _surfaces.TryGetValue(resting, out var surface)
                && item.Sprite.DrawDepth > surface.Depth)
            {
                back = 0f;
                bottom = surface.Height - footing;
            }

            var from = item.Position + right * low.X + ahead * back;
            var to = from + right * wide;
            var stretch = Stretch(camera, from + right * (wide / 2f), right, raised, view.Sprites);
            tall *= stretch;
            bottom = hung ? MathF.Max(ceiling - tall, 0f) : MathF.Max(
                bottom * stretch, item.Look.Height - footing * stretch);
            var a = new Vector3(from, bottom);
            var b = new Vector3(to, bottom);
            var c = new Vector3(to, bottom + tall);
            var d = new Vector3(from, bottom + tall);
            if (item.Look.Way is { } way)
                Fly(
                    camera, item, way, raised, low, low + new Vector2(wide, height / (float) pixels), out a, out b,
                    out c, out d);
            else if (record)
                _placed.Add(
                    new Placed(item.Uid, item.Sprite, item.Position, low, high, back, bottom, stretch, item.Anchored));

            var lightLeft = lit ? ground.Uv(item.Position + right * low.X) : View3DMesh.FullBright;
            var lightRight = lit ? ground.Uv(item.Position + right * high.X) : View3DMesh.FullBright;
            var bias = (item.Sprite.DrawDepth + (item.Uid.Id & TieMask) * TieShare) * view.Sprites.DrawDepthStep;

            var fade = item.Look.Opacity;
            var faded = fade < View3DMesh.Opaque;
            (faded ? clear : solid).Quad(
                _atlas.Texture,
                camera,
                a,
                b,
                c,
                d,
                part,
                lightLeft,
                lightRight,
                1f,
                faded ? View3DMesh.Faded + fade * View3DMesh.FadeSpan : View3DMesh.Card,
                bias);

            if (glows && !oneSlot && view.Sprites.SoftGlow)
            {
                clear.Quad(
                    _atlas.Texture,
                    camera,
                    a,
                    b,
                    c,
                    d,
                    part,
                    lightLeft,
                    lightRight,
                    1f,
                    View3DMesh.SoftGlow + fade * View3DMesh.FadeSpan,
                    bias);
            }

            if (!item.Look.Cloaked && _sprites.GetPostShaders(item.Sprite).Count > 0)
            {
                clear.Quad(
                    _atlas.Texture,
                    camera,
                    a,
                    b,
                    c,
                    d,
                    part,
                    lightLeft,
                    lightRight,
                    View3DMesh.OutlineShade,
                    View3DMesh.Rim,
                    bias);
            }

            picker?.Add(
                new View3DPiece
                {
                    Uid = item.Uid,
                    Kind = View3DPieceKind.Card,
                    Bias = bias,
                    FootLeft = item.Position,
                    FootRight = item.Position,
                    Sprite = item.Sprite,
                    Facing = item.Facing,
                    Low = low + item.Look.Slide,
                    Size = new Vector2(wide, height / (float) pixels),
                },
                camera,
                a,
                b,
                c,
                d);
        }
    }

    /// <summary>
    /// Lays a shot's sprite along the way it flies in, at its height, with its flat side to the camera.
    /// </summary>
    private static void Fly(
        in View3DCamera camera,
        in Standing item,
        Vector2 way,
        float raised,
        Vector2 low,
        Vector2 high,
        out Vector3 a,
        out Vector3 b,
        out Vector3 c,
        out Vector3 d)
    {
        var middle = Middle(camera, item.Position, item.Look.Height);
        var along = new Vector3(way, 0f);
        var across = camera.Across(middle + new Vector3(0f, 0f, raised), along);
        if (Vector2.Dot(new Vector2(across.X, across.Y), new Vector2(-way.Y, way.X)) < 0f)
            across = -across;

        var turn = item.Look.Turn;
        a = Corner(low);
        b = Corner(new Vector2(high.X, low.Y));
        c = Corner(high);
        d = Corner(new Vector2(low.X, high.Y));

        Vector3 Corner(Vector2 spot)
        {
            var turned = turn.RotateVec(spot);
            return middle + along * turned.X + across * turned.Y;
        }
    }

    /// <summary>
    /// How much taller a flat sprite is drawn at a spot to make up for the camera's tilt, as the view's cameraSquash
    /// says.
    /// </summary>
    private static float Stretch(
        in View3DCamera camera, Vector2 foot, Vector2 right, float raised, View3DSpriteSettings sprites)
    {
        if (camera.Projection == View3DProjection.Oblique || MathF.Abs(sprites.CameraSquash - 1f) < Tiny)
            return 1f;

        var middle = new Vector2(camera.Target.X, camera.Target.Y);
        var ahead = new Vector2(camera.Ahead.X, camera.Ahead.Y);
        foot = middle + ahead * Vector2.Dot(foot - middle, ahead);

        var a = camera.Project(new Vector3(foot, raised));
        var b = camera.Project(new Vector3(foot + right, raised));
        var c = camera.Project(new Vector3(foot, raised + 1f));
        if (!a.Valid || !b.Valid || !c.Valid)
            return 1f;

        var wide = (b.Pixel - a.Pixel).Length();
        var tall = (c.Pixel - a.Pixel).Length();
        if (wide < SmallestSize || tall < SmallestSize)
            return 1f;

        return Math.Clamp(MathF.Pow(tall / wide, sprites.CameraSquash - 1f), sprites.StretchMin, sprites.StretchMax);
    }

    /// <summary>
    /// How far back from its position an entity's card stands, for the see-through patch.
    /// </summary>
    public bool TryBack(EntityUid uid, out float back)
    {
        foreach (var card in _placed)
        {
            if (card.Uid != uid)
                continue;

            back = card.Back;
            return true;
        }

        back = 0f;
        return false;
    }

    /// <summary>
    /// Finds the point on a card that a world spot belongs to, so bubbles and markers sit on the card.
    /// </summary>
    public bool TryAnchor(in View3DCamera camera, Vector2 world, out Vector3 point)
    {
        point = default;
        var right = new Vector2(camera.Right.X, camera.Right.Y);
        var ahead = new Vector2(camera.Ahead.X, camera.Ahead.Y);
        var best = float.MaxValue;
        var bestFixed = true;
        var found = false;

        foreach (var card in _placed)
        {
            var away = world - card.Position;
            var across = Vector2.Dot(away, right);
            var up = Vector2.Dot(away, ahead);
            if (across < card.Low.X || across > card.High.X || up < card.Low.Y || up > card.High.Y + _reach)
                continue;

            var score = away.LengthSquared();
            if (found && (card.Anchored && !bestFixed || card.Anchored == bestFixed && score >= best))
                continue;

            best = score;
            bestFixed = card.Anchored;
            found = true;
            var ground = card.Position + right * across + ahead * card.Back;
            point = new Vector3(ground, card.Bottom + (up - card.Low.Y) * card.Stretch);
        }

        return found;
    }

    private IRenderTexture Sheet(int size, string name)
    {
        return _clyde.CreateRenderTarget(
            new Vector2i(size, size),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
            new TextureSampleParameters { Filter = false },
            name);
    }

    private bool Seen(
        EntityUid uid, MapCoordinates viewer, Vector2 position, View3DSettingsPrototype view, TimeSpan now)
    {
        if (_seen.TryGetValue(uid, out var known) && known.Until > now)
            return known.Seen;

        var seen = _examine.InRangeUnOccluded(viewer, new MapCoordinates(position, viewer.MapId), AnyRange, null);
        _seen[uid] = (seen, now + TimeSpan.FromSeconds(view.Speed.SightCheckSeconds));
        return seen;
    }

    /// <summary>
    /// How far above the bottom of its picture a sprite touches the floor. Layers that glow, such as a halo round a
    /// body, only count when there is nothing else.
    /// </summary>
    private float Foot(SpriteComponent sprite)
    {
        if (sprite.Rotation != Angle.Zero)
            return 0f;

        var pixels = (float) EyeManager.PixelsPerMeter;
        var lowest = float.MaxValue;
        var glowing = float.MaxValue;
        var edge = float.MaxValue;
        foreach (var other in sprite.AllLayers)
        {
            if (other is not SpriteComponent.Layer { Visible: true } layer)
                continue;

            if (layer.ActualState is not { } state || layer.ActualRsi is not { } rsi)
                continue;

            var span = rsi.Size.Y / pixels * layer.Scale.Y;
            var bottom = layer.Offset.Y - span / 2f;
            edge = MathF.Min(edge, bottom);
            var empty = _lookup.TryGetDrawn(rsi, state, out var drawn) ? drawn.Bottom : 1f;
            if (layer.ShaderPrototype == SpriteSystem.UnshadedId)
                glowing = MathF.Min(glowing, bottom + empty * span);
            else
                lowest = MathF.Min(lowest, bottom + empty * span);
        }

        if (lowest == float.MaxValue)
            lowest = glowing;

        return lowest > edge && lowest < float.MaxValue ? (lowest - edge) * sprite.Scale.Y : 0f;
    }

    private static bool Glows(SpriteComponent sprite)
    {
        foreach (var layer in sprite.AllLayers)
        {
            if (layer is SpriteComponent.Layer { Visible: true } real
                && real.ShaderPrototype == SpriteSystem.UnshadedId)
                return true;
        }

        return false;
    }

    /// <summary>
    /// True for a sprite that the walls draw: a wall itself, or a thing that hangs on one.
    /// </summary>
    private bool Skipped(EntityUid uid, TransformComponent xform, out (EntityUid Grid, Vector2i Tile)? tile)
    {
        tile = null;
        if (xform.GridUid is not { } gridUid || !_entities.TryGetComponent(gridUid, out MapGridComponent? grid))
            return false;

        var indices = _map.TileIndicesFor(gridUid, grid, xform.Coordinates);
        tile = (gridUid, indices);
        if (!xform.Anchored)
            return false;

        return _lookup.TryGetWall((gridUid, grid), indices, out _) && _lookup.CountsAsWall(uid)
            || _lookup.IsHung((gridUid, grid), indices, uid);
    }

    /// <summary>
    /// Draws every card's sprite into the sheet. Called once per frame after all levels were added.
    /// </summary>
    public void Render(DrawingHandleScreen handle)
    {
        if (_atlas == null || _glow == null)
            return;

        _handle = handle;
        handle.RenderInRenderTarget(_atlas, _paint, Color.Transparent);
        handle.RenderInRenderTarget(_glow, _paintGlow, Color.Black.WithAlpha(0f));
        _handle = null;
    }

    private void Paint()
    {
        if (_handle is not { } handle)
            return;

        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(null);
        foreach (var card in _cards)
        {
            if (_entities.Deleted(card.Uid))
                continue;

            var shaders = card.Look.Cloaked ? WithoutScreen(card.Sprite) : _sprites.GetPostShaders(card.Sprite);
            Whole(handle, card, shaders.Count > 0 ? shaders : null);
        }
    }

    /// <summary>
    /// A sprite's shaders without those that redraw the screen behind it, such as the stealth one. In the sheet there
    /// is no screen behind a sprite, so they would paint it solid.
    /// </summary>
    private IReadOnlyList<SpriteComponent.PostShaderEntry> WithoutScreen(SpriteComponent sprite)
    {
        var all = _sprites.GetPostShaders(sprite);
        _usable.Clear();
        for (var index = 0; index < all.Count; index++)
        {
            if (!all[index].GetScreenTexture)
                _usable.Add(all[index]);
        }

        return _usable;
    }

    private void Whole(DrawingHandleScreen handle, Card card, IReadOnlyList<SpriteComponent.PostShaderEntry>? shaders)
    {
        var color = card.Sprite.Color;
        var repaint = color != card.Look.Paint;
        if (repaint)
            _sprites.SetColor((card.Uid, card.Sprite), card.Look.Paint);

        handle.DrawEntity(
            card.Uid, card.Origin, Vector2.One, Angle.Zero, Angle.Zero, card.Facing, card.Sprite, null, null, shaders);

        if (repaint)
            _sprites.SetColor((card.Uid, card.Sprite), color);
    }

    private void PaintGlow()
    {
        if (_handle is not { } handle || !_anyGlow)
            return;

        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(_mask);
        foreach (var card in _cards)
        {
            if (!card.Glow || _entities.Deleted(card.Uid))
                continue;

            Whole(handle, card, null);
        }

        handle.UseShader(null);
    }
}
