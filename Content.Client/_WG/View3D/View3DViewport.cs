using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Client.Clickable;
using Content.Client.Gameplay;
using Content.Client.Viewport;
using Content.Client._WG.MappingMode.Modes;
using Content.Client._WG.MappingTools;
using Content.Client._WG.Shuttles.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.View3D;
using Content.Shared.Light.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Placement;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Configuration;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._WG.View3D;

/// <summary>
/// The 3D view itself: each frame it takes the floor pictures, builds walls and cards, and draws the scene.
/// </summary>
public sealed partial class View3DViewport : Control, IViewportControl, IView3DPickSource
{
    private static readonly ProtoId<ShaderPrototype> SurfaceShader = "WGView3DSurface";
    private static readonly ProtoId<ShaderPrototype> GlassShader = "WGView3DGlass";
    private static readonly ProtoId<ShaderPrototype> FlatShader = "WGView3DFlat";
    private static readonly ProtoId<ShaderPrototype> CopyShader = "WGView3DCopy";
    private static readonly ProtoId<ShaderPrototype> GhostShader = "WGView3DGhost";
    private const string LightTexture = "lightTex";
    private const string GlowTexture = "glowTex";
    private const string FlatOpacity = "opacity";
    private const string Sawmill = "view3d";
    private const float SmallestPatch = 0.1f;
    private const float SmallestZoom = 0.01f;
    private const int GapSlot = 1000;
    private const int GapStride = 8;
    private const double StraightTurn = 0.0001;

    [Dependency] private IClickMapManager _clickMaps = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IEyeManager _eyes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private ILogManager _logs = default!;
    [Dependency] private ILightManager _lights = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _player = default!;

    /// <summary>
    /// What is kept for one floor: its floor picture, its faces and its shaders.
    /// </summary>
    private sealed class Level
    {
        public View3DGround Ground = default!;
        public View3DMesh Solid = new();
        public View3DMesh Clear = new();
        public ShaderInstance Surface = default!;
        public ShaderInstance Glass = default!;
        public int Storey;
        public int Slot;
        public int Moved;
        public bool Used;
        public MapId Map;
    }

    private readonly ScalingViewport _host;
    private readonly View3DWalls _walls;
    private readonly View3DCards _cards;
    private readonly View3DCardLookSystem _looks;
    private readonly View3DStoreys _storeys;
    private readonly View3DLowerFloors _lower;
    private readonly View3DPicker _picker;
    private readonly PlacementSystem _placement;
    private readonly SpriteSystem _sprites;
    private readonly View3DFreeLookSystem _freeLook;
    private readonly MappingToolsSystem _mapping;
    private readonly WGMappingBuildModeSystem _modes;
    private readonly ShuttleExternalCameraSystem _ship;
    private readonly View3DPreviews _previews;
    private readonly View3DGhost _ghost;
    private readonly View3DMesh _flat = new();
    private readonly ShaderInstance _flatShader;
    private readonly List<View3DHit> _hover = new();
    private readonly List<Level> _levels = new();
    private readonly List<EntityUid> _above = new();
    private readonly List<MapId> _otherIds = new();
    private readonly List<bool> _otherLit = new();
    private readonly HashSet<int> _slots = new();
    private readonly SharedTransformSystem _xforms;
    private readonly SharedMapSystem _maps;
    private readonly CESharedZLevelsSystem _zLevels;
    private readonly Action _paint;
    private readonly View3DMesh _faces = new();
    private readonly View3DMesh _panes = new();
    private List<Entity<MapGridComponent>> _grids = new();

    private IRenderTexture? _scene;
    private View3DGround? _sight;
    private ShaderInstance? _faceSurface;
    private ShaderInstance? _faceGlass;
    private bool _split;
    private OwnedTexture? _cap;
    private Color _capColor;
    private DrawingHandleScreen? _handle;
    private View3DCamera _camera;
    private MapId _map = MapId.Nullspace;
    private float _range;
    private int _turn;
    private int _pick;
    private Vector2i _need;
    private Vector2i _held;
    private (Vector2 Position, Angle Rotation) _anchor;
    private TimeSpan _needSince;
    private bool _resized;
    private int _queued;
    private string? _reported;

    public View3DViewport(ScalingViewport host)
    {
        IoCManager.InjectDependencies(this);
        _host = host;
        _walls = new View3DWalls(_entities);
        _cards = new View3DCards(_entities, _clyde, _prototypes);
        _looks = _entities.System<View3DCardLookSystem>();
        _storeys = new View3DStoreys(_entities);
        _lower = new View3DLowerFloors(_entities);
        _picker = new View3DPicker(_entities, _player, _clickMaps);
        _placement = _entities.System<PlacementSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _freeLook = _entities.System<View3DFreeLookSystem>();
        _mapping = _entities.System<MappingToolsSystem>();
        _modes = _entities.System<WGMappingBuildModeSystem>();
        _ship = _entities.System<ShuttleExternalCameraSystem>();
        _previews = new View3DPreviews(_clyde, _overlays, _prototypes.Index(CopyShader).InstanceUnique());
        _flatShader = _prototypes.Index(FlatShader).InstanceUnique();
        _ghost = new View3DGhost(
            _entities, _prototypes.Index(GhostShader).InstanceUnique(),
            _prototypes.Index(GhostShader).InstanceUnique());
        _maps = _entities.System<SharedMapSystem>();
        _xforms = _entities.System<SharedTransformSystem>();
        _zLevels = _entities.System<CESharedZLevelsSystem>();
        _paint = Paint;
        RectClipContent = true;
        AlwaysRender = true;
        MouseFilter = MouseFilterMode.Stop;
    }

    /// <summary>
    /// What is kept for one storey, counted from the player's own: 0 is theirs, 1 the one above, -1 the one below.
    /// </summary>
    private Level Get(int storey)
    {
        return Get(storey, storey);
    }

    /// <summary>
    /// What is kept under one slot. A storey's slot is its own number. A grid flying between two storeys gets a
    /// slot of its own past <see cref="GapSlot"/> and is treated as the storey it is nearest to in front of.
    /// </summary>
    private Level Get(int slot, int storey)
    {
        foreach (var known in _levels)
        {
            if (known.Slot == slot)
                return known;
        }

        var level = new Level
        {
            Slot = slot,
            Storey = storey,
            Ground = new View3DGround(_clyde, _overlays, storey),
            Surface = _prototypes.Index(SurfaceShader).InstanceUnique(),
            Glass = _prototypes.Index(GlassShader).InstanceUnique(),
        };
        _levels.Add(level);
        return level;
    }

    /// <summary>
    /// Frees every picture when the 3D view is switched off.
    /// </summary>
    public void Release()
    {
        foreach (var level in _levels)
        {
            level.Ground.Release();
        }

        _sight?.Release();
        _previews.Release();
        _cards.Release();
        _scene?.Dispose();
        _scene = null;
        _cap?.Dispose();
        _cap = null;
        _walls.Forget();
        _map = MapId.Nullspace;
    }

    protected override void Draw(IRenderHandle handle)
    {
        var box = UIBox2i.FromDimensions(GlobalPixelPosition, PixelSize);
        var overlays = Visible && _levels.Count > 0 ? _levels[0].Ground.Viewport : null;
        overlays?.RenderScreenOverlaysBelow(handle, this, box);
        base.Draw(handle);
        overlays?.RenderScreenOverlaysAbove(handle, this, box);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var eye = _eyes.CurrentEye;
        var size = PixelSize;
        var mapId = eye.Position.MapId;
        if (mapId == MapId.Nullspace || size.X <= 0 || size.Y <= 0 || !_maps.TryGetMap(mapId, out var mapUid))
            return;

        if (!_prototypes.TryIndex<View3DSettingsPrototype>(_config.GetCVar(View3DCVars.Settings), out var view)
            || !Usable(view))
            return;

        var aloft = _looks.ViewHeight(eye, view, out var slide);
        var focus = eye.Position.Position + eye.Offset - slide;
        var scale = TileScale(eye, size) * _freeLook.Zoom;
        var tilt = _freeLook.Tilt;
        var camera = View3DCamera.Create(view, focus, eye.Rotation, size, scale, aloft, tilt);
        _camera = _freeLook.ZoomAim < _freeLook.Zoom
            ? View3DCamera.Create(
                view, focus, eye.Rotation, size, scale * _freeLook.ZoomAim / _freeLook.Zoom, aloft, tilt)
            : camera;

        var own = Get(0);
        Frame(view, size, 0f, view.Ground.Margin, out var centre, out var tiles);
        var shown = view.UpperFloors.Shown;
        for (var up = 1; up <= shown; up++)
        {
            Frame(view, size, up * view.Walls.StoreyHeight, view.Ground.Margin, out _, out var reach);
            tiles = Vector2i.ComponentMax(tiles, reach);
        }

        _lower.Update(mapUid.Value, Box2.CenteredAround(centre, tiles), view, _timing.RealTime);
        for (var down = 1; down <= _lower.Seen.Count; down++)
        {
            Frame(view, size, -down * view.Walls.StoreyHeight, view.Ground.Margin, out _, out var reach);
            tiles = Vector2i.ComponentMax(tiles, reach);
        }

        _camera = camera;
        tiles = Hold(tiles, view, _timing.RealTime);
        _resized = own.Ground.SetSize(tiles);
        View3DGround.CaptureUpTo(view.Sprites.FlatUpTo);
        var previews = PreviewsWanted();
        if (previews && own.Ground.Viewport is { } watched)
            _previews.Watch(watched);
        else
            _previews.Stop();

        _grids.Clear();
        var anchor = Anchor(mapId, centre);
        if (_resized || previews || _map != mapId || anchor != _anchor || Due(view, own.Ground, centre))
        {
            _anchor = anchor;
            _ghost.Hide(view);
            try
            {
                own.Ground.Render(eye.Position, centre, eye, true, anchor.Position, anchor.Rotation);
            }
            finally
            {
                _ghost.Show();
                _previews.Done();
            }
        }

        if (own.Ground.Picture is not { } floor || own.Ground.Light is not { } light)
            return;

        if (_scene == null || _scene.Size != size)
        {
            _scene?.Dispose();
            _scene = _clyde.CreateRenderTarget(
                size,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb, true),
                new TextureSampleParameters { Filter = false },
                "view3d-scene");
        }

        _map = mapId;
        _range = view.Ground.Radius;

        var lit = _lights.Enabled
            && eye.DrawLight
            && _entities.TryGetComponent(mapUid, out MapComponent? map)
            && map.LightingEnabled;

        _above.Clear();
        _otherIds.Clear();
        _otherLit.Clear();
        var cap = shown;
        if (eye.DrawFov
            && _zLevels.TryMapOffset(mapUid.Value, 1, out var roof)
            && !_storeys.Open(roof.Owner, eye.Position.Position))
        {
            cap = 0;
        }

        for (var up = 1; up <= cap; up++)
        {
            if (!_zLevels.TryMapOffset(mapUid.Value, up, out var upper, out var upperMap))
                break;

            _above.Add(upper.Owner);
            _otherIds.Add(upperMap.MapId);
            _otherLit.Add(_lights.Enabled && eye.DrawLight && upperMap.LightingEnabled);
        }

        foreach (var below in _lower.Seen)
        {
            var known = _entities.TryGetComponent(below, out MapComponent? lowerMap);
            _otherIds.Add(known && lowerMap != null ? lowerMap.MapId : MapId.Nullspace);
            _otherLit.Add(known && lowerMap != null && _lights.Enabled && eye.DrawLight && lowerMap.LightingEnabled);
        }

        var now = _timing.RealTime;
        var frame = (float) _timing.RealFrameTime.TotalSeconds;
        _storeys.Update(mapUid.Value, _above, focus, view, now);

        foreach (var level in _levels)
        {
            level.Used = false;
            level.Solid.Clear();
            level.Clear.Clear();
        }

        var capTexture = Cap(view.Walls.TopColor);
        _cards.Begin(view);
        _picker.Begin();

        _faces.Clear();
        _panes.Clear();
        _faces.Base = 0f;
        _panes.Base = 0f;
        _split = false;
        if (lit
            && eye.DrawFov
            && view.Speed.WallLightRefreshFrames > 0
            && (view.Shading.OpenWallLightIndoors || _above.Count > 0))
        {
            _sight ??= new View3DGround(_clyde, _overlays, 0, true);
            if (_sight.Viewport == null
                || _turn % view.Speed.WallLightRefreshFrames == view.Speed.WallLightRefreshFrames - 1)
            {
                _sight.SetSize(tiles);
                _sight.Render(eye.Position, centre, eye, false);
            }

            if (_sight.Light is { } open)
            {
                _faceSurface ??= _prototypes.Index(SurfaceShader).InstanceUnique();
                _faceGlass ??= _prototypes.Index(GlassShader).InstanceUnique();
                _faceSurface.SetParameter(LightTexture, open);
                _faceGlass.SetParameter(LightTexture, open);
                _split = true;
            }
        }

        own.Used = true;
        own.Solid.Base = 0f;
        own.Clear.Base = 0f;
        AddFloor(own.Solid, own.Ground, floor, Math.Max(view.Speed.FloorSquareTiles, 1), 0, lit);
        _walls.Build(
            _camera,
            view,
            own.Ground,
            own.Ground,
            mapId,
            mapUid.Value,
            focus,
            lit,
            capTexture,
            own.Solid,
            own.Clear,
            now,
            frame,
            0,
            _storeys,
            _above.Count > 0,
            _split ? _sight : null,
            _split ? _faces : null,
            _split ? _panes : null,
            _picker);
        _cards.Add(
            _camera,
            view,
            own.Ground,
            new MapCoordinates(focus, mapId),
            eye.Rotation,
            lit,
            !lit && eye.DrawFov,
            now,
            own.Solid,
            own.Clear,
            0,
            _storeys,
            _picker);
        _ghost.Add(_camera, view, own.Ground, mapId, eye.Rotation, _walls, _cards);
        own.Surface.SetParameter(LightTexture, light);
        own.Glass.SetParameter(LightTexture, light);

        var every = Math.Max(view.Speed.UpperFloorRefreshFrames, 1);
        var beat = _turn % every == 0;
        _pick = beat ? _turn / every % Math.Max(_queued, 1) : -1;
        _queued = 0;
        _turn++;
        var aboard = Aboard(mapUid.Value, out var rise);
        for (var index = 0; index < _otherIds.Count; index++)
        {
            var higher = index < _above.Count;
            var number = higher ? index + 1 : _above.Count - index - 1;
            var other = higher ? _above[index] : _lower.Seen[index - _above.Count];
            var levels = aboard ? (higher ? number : number + 1) - rise : number;
            Other(
                view, eye, size, tiles, focus, capTexture, now, frame, _otherIds[index], other, _otherLit[index],
                number, number, levels * view.Walls.StoreyHeight, false, true);
        }

        _slots.Clear();
        var gaps = _entities.EntityQueryEnumerator<CEZTransitMapComponent, MapComponent>();
        while (gaps.MoveNext(out var gapUid, out var gap, out var gapMap))
        {
            if (gapUid == mapUid.Value
                || gap.PrimaryGrid is not { } primary
                || !_entities.TryGetComponent(primary, out CEZPhysicsComponent? flight)
                || !Storey(gap, flight.LocalPosition, mapUid.Value, aboard, rise, out var number, out var levels))
            {
                continue;
            }

            var slot = GapSlot + number * GapStride;
            while (!_slots.Add(slot))
            {
                slot++;
            }

            var gapLit = _lights.Enabled && eye.DrawLight && gapMap.LightingEnabled;
            Other(
                view, eye, size, tiles, focus, capTexture, now, frame, gapMap.MapId, gapUid, gapLit, slot, number,
                levels * view.Walls.StoreyHeight, beat, false);
        }

        _cards.Render(handle);
        if (_cards.Glow is not { } glow)
            return;

        var body = eye.Position.Position;
        var feet = _camera.Project(new Vector3(body, aloft));
        var head = _camera.Project(new Vector3(body, aloft + MathF.Max(view.SeeThrough.Height, SmallestPatch)));
        var side = _camera.Project(
            new Vector3(body + new Vector2(_camera.Right.X, _camera.Right.Y) * MathF.Max(view.SeeThrough.Width,
                SmallestPatch), aloft));
        var thinning = _camera.Projection != View3DProjection.Oblique && feet.Valid && head.Valid && side.Valid;
        var seeOpacity = thinning ? Math.Clamp(view.SeeThrough.Opacity, 0f, 1f) : 1f;
        var seeAt = (feet.Pixel + head.Pixel) / 2f;
        var ownSize = new Vector2(
            MathF.Max(MathF.Abs(side.Pixel.X - feet.Pixel.X), 1f),
            MathF.Max(MathF.Abs(head.Pixel.Y - feet.Pixel.Y), 1f));
        var seeView = thinning
            ? new Vector3(
                Vector3.Dot(_camera.Forward, _camera.Ahead), Vector3.Dot(_camera.Up, _camera.Ahead) / _camera.Focal,
                size.Y / 2f)
            : Vector3.Zero;
        var stood = _player.LocalEntity is { } self && _cards.TryBack(self, out var back) ? back : 0f;
        var seePlane = Vector3.Dot(new Vector3(body, 0f) - _camera.Position,
            _camera.Ahead) + stood - view.SeeThrough.Gap;

        foreach (var level in _levels)
        {
            if (!level.Used)
                continue;

            var number = level.Storey;
            var thinned = number < 0 ? 1f : seeOpacity;
            level.Surface.SetParameter(GlowTexture, glow);
            level.Glass.SetParameter(GlowTexture, glow);
            SeeThrough(level.Surface, seeAt, ownSize, seeView, seePlane, thinned, view.SeeThrough, number);
            SeeThrough(level.Glass, seeAt, ownSize, seeView, seePlane, thinned, view.SeeThrough, number);
        }

        if (_split && _faceSurface != null && _faceGlass != null)
        {
            _faceSurface.SetParameter(GlowTexture, glow);
            _faceGlass.SetParameter(GlowTexture, glow);
            SeeThrough(_faceSurface, seeAt, ownSize, seeView, seePlane, seeOpacity, view.SeeThrough, 0);
            SeeThrough(_faceGlass, seeAt, ownSize, seeView, seePlane, seeOpacity, view.SeeThrough, 0);
        }

        _handle = handle;
        handle.RenderInRenderTarget(_scene, _paint, Color.Black);
        _handle = null;

        handle.DrawTextureRect(_scene.Texture, UIBox2.FromDimensions(Vector2.Zero, size));
        Previews(handle, view, own.Ground);
        _ghost.Draw(handle, view);
        Outline(handle, view);
    }

    /// <summary>
    /// True while something may draw a flat preview: the mapping tools are on, something is being placed,
    /// or the wg.view3d.flat_overlays setting asks for it.
    /// </summary>
    private bool PreviewsWanted()
    {
        return _mapping.Enabled || _placement.IsActive || _config.GetCVar(View3DCVars.FlatOverlays);
    }

    /// <summary>
    /// Lays the picture of this frame's flat overlays on the floor, over everything else.
    /// </summary>
    private void Previews(DrawingHandleScreen handle, View3DSettingsPrototype view, View3DGround ground)
    {
        if (_previews.Picture is not { } drawn)
            return;

        _flat.Clear();
        _flat.Base = 0f;
        AddFloor(_flat, ground, drawn, Math.Max(view.Speed.FloorSquareTiles, 1), 0);
        _flatShader.SetParameter(FlatOpacity, Math.Clamp(view.Previews.Opacity, 0f, 1f));
        handle.UseShader(_flatShader);
        _flat.Draw(handle);
        handle.UseShader(null);
    }

    /// <summary>
    /// Draws a line around every piece of the thing under the mouse, when the game is highlighting it or the
    /// show_pick setting is on. Standing sprites already show the game's own highlight.
    /// </summary>
    private void Outline(DrawingHandleScreen handle, View3DSettingsPrototype view)
    {
        if (UserInterfaceManager.CurrentlyHovered != this)
            return;

        _picker.Pick(_input.MouseScreenPosition.Position - GlobalPixelPosition, _hover);
        if (_hover.Count == 0)
            return;

        var uid = _hover[0].Uid;
        var always = _config.GetCVar(View3DCVars.ShowPick);
        if (!always
            && (_hover[0].Kind == View3DPieceKind.Card
                || !_entities.TryGetComponent(uid, out SpriteComponent? sprite)
                || _sprites.GetPostShaders(sprite).Count == 0))
        {
            return;
        }

        foreach (var piece in _picker.Pieces)
        {
            if (piece.Uid != uid)
                continue;

            handle.DrawLine(piece.A.Pixel, piece.B.Pixel, view.Picking.Highlight);
            handle.DrawLine(piece.B.Pixel, piece.C.Pixel, view.Picking.Highlight);
            handle.DrawLine(piece.C.Pixel, piece.D.Pixel, view.Picking.Highlight);
            handle.DrawLine(piece.D.Pixel, piece.A.Pixel, view.Picking.Highlight);
        }
    }

    private static void SeeThrough(
        ShaderInstance shader, Vector2 at, Vector2 size, Vector3 look, float plane, float opacity,
        View3DSeeThroughSettings patch, int number)
    {
        shader.SetParameter("seeAt", at);
        shader.SetParameter("seeSize", size);
        shader.SetParameter("seeView", look);
        shader.SetParameter("seePlane", plane);
        shader.SetParameter("seeOpacity", opacity);
        shader.SetParameter("seeDot", patch.DotSize);
        shader.SetParameter("seeFullShare", patch.FullShare);
        shader.SetParameter("seeUpperFloor", number > 0 ? 1f : 0f);
    }

    private void Paint()
    {
        if (_handle is not { } handle)
            return;

        handle.SetTransform(Matrix3x2.Identity);
        foreach (var level in _levels)
        {
            if (!level.Used)
                continue;

            handle.UseShader(level.Surface);
            level.Solid.Draw(handle);
        }

        if (_split && _faceSurface != null)
        {
            handle.UseShader(_faceSurface);
            _faces.Draw(handle);
        }

        foreach (var level in _levels)
        {
            if (!level.Used)
                continue;

            handle.UseShader(level.Glass);
            level.Clear.Draw(handle);
        }

        if (_split && _faceGlass != null)
        {
            handle.UseShader(_faceGlass);
            _panes.Draw(handle);
        }

        handle.UseShader(null);
    }

    private Texture Cap(Color color)
    {
        if (_cap != null && _capColor == color)
            return _cap;

        _cap?.Dispose();
        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = false },
            Srgb = true,
        };

        var one = new Vector2i(1, 1);
        _cap = _clyde.CreateBlankTexture<Rgba32>(one, "view3d-cap", parameters);
        _cap.SetSubImage<Rgba32>(Vector2i.Zero, one, new[] { new Rgba32(color.R, color.G, color.B, 1f) });
        _capColor = color;
        return _cap;
    }

    private bool Usable(View3DSettingsPrototype view)
    {
        if (view.Camera.Projection != View3DProjection.Perspective
            || view.Camera is { Pitch: not null, FieldOfView: not null })
            return true;

        if (_reported == view.ID)
            return false;

        _reported = view.ID;
        _logs.GetSawmill(Sawmill).Error(
            $"view3DSettings {view.ID}: a Perspective camera needs 'pitch' and 'fieldOfView' under 'camera'.");
        return false;
    }

    /// <summary>
    /// Draws one map that is not the player's own: a storey above or below, or a grid flying between two.
    /// A queued map has its floor picture retaken when its turn comes round. Only maps with something on them
    /// take a turn, so empty levels do not slow the others down.
    /// </summary>
    private void Other(
        View3DSettingsPrototype view,
        IEye eye,
        Vector2i size,
        Vector2i tiles,
        Vector2 focus,
        Texture capTexture,
        TimeSpan now,
        float frame,
        MapId id,
        EntityUid uid,
        bool lit,
        int slot,
        int number,
        float height,
        bool due,
        bool queued)
    {
        Frame(view, size, height, view.Ground.Margin, out var centre, out _);

        _grids.Clear();
        _maps.FindGridsIntersecting(id, Box2.CenteredAround(centre, tiles), ref _grids);
        if (_grids.Count == 0)
            return;

        if (queued)
            due = _queued++ == _pick;

        var moved = Moved(_grids);
        var level = Get(slot, number);

        var fresh = level.Ground.Picture == null || level.Map != id;
        if (level.Ground.Differs(tiles) && (fresh || !_resized))
        {
            level.Ground.SetSize(tiles);
            _resized = true;
            fresh = true;
        }

        var alone = _grids.Count == 1;
        if (fresh || due || moved != level.Moved && !alone)
        {
            level.Map = id;
            level.Moved = moved;
            var (anchor, turn) = Anchor(id, centre);
            level.Ground.Render(new MapCoordinates(eye.Position.Position, id), centre, eye, false, anchor, turn);
        }
        else if (moved != level.Moved)
        {
            level.Moved = moved;
            var (anchor, turn) = Anchor(id, centre);
            level.Ground.Follow(anchor, turn);
        }

        if (level.Ground.Picture is not { } floor || level.Ground.Light is not { } light)
            return;

        level.Used = true;
        level.Solid.Base = height;
        level.Clear.Base = height;
        AddFloor(level.Solid, level.Ground, floor, Math.Max(view.Speed.FloorSquareTiles, 1), number);
        _walls.Build(
            _camera,
            view,
            level.Ground,
            level.Ground,
            id,
            uid,
            focus,
            lit,
            capTexture,
            level.Solid,
            level.Clear,
            now,
            frame,
            number,
            _storeys,
            number < _above.Count,
            moved: moved,
            keep: slot);
        _cards.Add(
            _camera,
            view,
            level.Ground,
            new MapCoordinates(focus, id),
            eye.Rotation,
            lit,
            false,
            now,
            level.Solid,
            level.Clear,
            number,
            _storeys);
        level.Surface.SetParameter(LightTexture, light);
        level.Glass.SetParameter(LightTexture, light);
    }

    /// <summary>
    /// World position and rotation of the grid at a spot, which a floor picture lines its dots up with: failing
    /// that, of the first grid last found on the level. Zero where there is none, and no rotation for a grid that
    /// is as good as straight.
    /// </summary>
    private (Vector2 Position, Angle Rotation) Anchor(MapId map, Vector2 spot)
    {
        if (!_maps.TryFindGridAt(map, spot, out var grid, out _))
        {
            if (_grids.Count == 0)
                return (Vector2.Zero, Angle.Zero);

            grid = _grids[0].Owner;
        }

        var (position, rotation) = _xforms.GetWorldPositionRotation(grid);
        return (position, Math.Abs(rotation.Reduced().Theta) < StraightTurn ? Angle.Zero : rotation);
    }

    /// <summary>
    /// True when the player's own map is a grid flying between two storeys, with how far up the gap it is.
    /// </summary>
    private bool Aboard(EntityUid map, out float rise)
    {
        rise = 0f;
        if (!_entities.TryGetComponent(map, out CEZTransitMapComponent? gap))
            return false;

        if (gap.PrimaryGrid is { } primary && _entities.TryGetComponent(primary, out CEZPhysicsComponent? flight))
            rise = flight.LocalPosition;

        return true;
    }

    /// <summary>
    /// Where a grid flying between two storeys sits: the storey it is drawn with, and its height above the player
    /// in storeys. False when neither storey of its gap is on screen.
    /// </summary>
    private bool Storey(
        CEZTransitMapComponent gap, float share, EntityUid own, bool aboard, float rise, out int number,
        out float levels)
    {
        number = 0;
        levels = 0f;
        if (gap.LowerMap is { } lower && Shown(lower, own, aboard, rise, out var under, out var from))
        {
            number = under >= 0 ? under + 1 : under;
            levels = from + share;
        }
        else if (gap.UpperMap is { } upper && Shown(upper, own, aboard, rise, out var over, out var to))
        {
            number = over > 0 ? over : over - 1;
            levels = to - 1f + share;
        }
        else
        {
            return false;
        }

        return number > 0 ? number <= _above.Count : -number <= _lower.Seen.Count;
    }

    /// <summary>
    /// The number of a storey that is the player's own or drawn this frame, and its height above the player in
    /// storeys.
    /// </summary>
    private bool Shown(EntityUid map, EntityUid own, bool aboard, float rise, out int number, out float levels)
    {
        number = 0;
        levels = 0f;
        if (map == own)
            return true;

        var index = _above.IndexOf(map);
        if (index >= 0)
        {
            number = index + 1;
            levels = aboard ? number - rise : number;
            return true;
        }

        for (var down = 0; down < _lower.Seen.Count; down++)
        {
            if (_lower.Seen[down] != map)
                continue;

            number = -down - 1;
            levels = aboard ? number + 1 - rise : number;
            return true;
        }

        return false;
    }

    /// <summary>
    /// A number that changes whenever one of these grids moves or turns.
    /// </summary>
    private int Moved(List<Entity<MapGridComponent>> grids)
    {
        var mark = 0;
        foreach (var grid in grids)
        {
            var (at, turned) = _xforms.GetWorldPositionRotation(grid.Owner);
            mark = HashCode.Combine(mark, grid.Owner, at, turned);
        }

        return mark;
    }

    private void Frame(
        View3DSettingsPrototype view, Vector2i size, float height, float edge, out Vector2 centre, out Vector2i tiles)
    {
        var a = _camera.Ground(Vector2.Zero, height, view.Ground.Radius);
        var b = _camera.Ground(new Vector2(size.X, 0f), height, view.Ground.Radius);
        var c = _camera.Ground(new Vector2(0f, size.Y), height, view.Ground.Radius);
        var d = _camera.Ground(size, height, view.Ground.Radius);
        var margin = new Vector2(edge, edge);
        var low = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
        var high = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        centre = (low + high) / 2f;
        if (view.Ground.SameAtEveryAngle)
        {
            var far = MathF.Max(
                MathF.Max((a - centre).LengthSquared(), (b - centre).LengthSquared()),
                MathF.Max((c - centre).LengthSquared(), (d - centre).LengthSquared()));
            var half = new Vector2(MathF.Sqrt(far), MathF.Sqrt(far));
            low = centre - half;
            high = centre + half;
        }

        low -= margin;
        high += margin;
        var step = Math.Max(view.Speed.GroundSizeStep, 1);
        tiles = new Vector2i(
            (int) MathF.Ceiling((high.X - low.X) / step) * step,
            (int) MathF.Ceiling((high.Y - low.Y) / step) * step);
    }

    /// <summary>
    /// True when the picture of the player's own level has to be taken this frame: its turn has come, on the frames
    /// the other levels leave free, or the view moved too far from where it was taken.
    /// </summary>
    private bool Due(View3DSettingsPrototype view, View3DGround ground, Vector2 centre)
    {
        var every = Math.Max(view.Speed.GroundRefreshFrames, 1);
        var moved = Vector2.Abs(centre - ground.Centre);
        return _turn % every == every - 1
            || ground.Picture == null
            || MathF.Max(moved.X, moved.Y) > view.Ground.Margin / 2f;
    }

    /// <summary>
    /// The size the floor pictures are given: bigger at once when the view needs it, smaller only after the need
    /// has stayed the same for a while, so that a camera on the move does not have every picture remade.
    /// </summary>
    private Vector2i Hold(Vector2i need, View3DSettingsPrototype view, TimeSpan now)
    {
        if (need != _need)
        {
            _need = need;
            _needSince = now;
        }

        _held = now - _needSince >= TimeSpan.FromSeconds(view.Speed.GroundShrinkSeconds)
            ? need
            : Vector2i.ComponentMax(_held, need);
        return _held;
    }

    private float TileScale(IEye eye, Vector2i size)
    {
        var shown = (Vector2) _host.ViewportSize;
        var fit = _host.IgnoreDimension switch
        {
            ScalingViewportIgnoreDimension.Vertical => size.X / shown.X,
            ScalingViewportIgnoreDimension.Horizontal => size.Y / shown.Y,
            _ => MathF.Min(size.X / shown.X, size.Y / shown.Y),
        };

        if (_host.FixedStretchSize is { } stretch)
            fit = stretch.X / shown.X;

        return View3DGround.PixelsPerTile * fit / MathF.Max(eye.Zoom.Y, SmallestZoom);
    }

    private void AddFloor(
        View3DMesh mesh, View3DGround ground, Texture floor, int step, int number, bool hidden = false)
    {
        Vector2 span = ground.Tiles;
        var corner = ground.Centre - span / 2f;
        var kind = number == 0 ? View3DMesh.Floor : View3DMesh.Solid;
        if (ground.Turn != Angle.Zero)
        {
            var light = hidden ? Vector2.Zero : View3DMesh.FullBright;
            for (var y = 0; y < span.Y; y += step)
            {
                for (var x = 0; x < span.X; x += step)
                {
                    var from = new Vector2(x, y);
                    var to = new Vector2(MathF.Min(x + step, span.X), MathF.Min(y + step, span.Y));
                    mesh.Quad(
                        floor,
                        _camera,
                        new Vector3(ground.World(from - span / 2f), 0f),
                        new Vector3(ground.World(new Vector2(to.X, from.Y) - span / 2f), 0f),
                        new Vector3(ground.World(to - span / 2f), 0f),
                        new Vector3(ground.World(new Vector2(from.X, to.Y) - span / 2f), 0f),
                        new Box2(from.X / span.X, from.Y / span.Y, to.X / span.X, to.Y / span.Y),
                        light,
                        light,
                        1f,
                        kind);
                }
            }

            return;
        }

        for (var y = 0; y < span.Y; y += step)
        {
            for (var x = 0; x < span.X; x += step)
            {
                var low = corner + new Vector2(x, y);
                var high = corner + new Vector2(MathF.Min(x + step, span.X), MathF.Min(y + step, span.Y));
                if (number == 0)
                {
                    FloorQuad(mesh, floor, corner, span, low, high, kind, hidden);
                    continue;
                }

                var first = View3DStoreys.Tile(low);
                var last = View3DStoreys.Tile(high) + Vector2i.One;
                if (!_storeys.AnyHidden(first, last, number))
                {
                    FloorQuad(mesh, floor, corner, span, low, high, kind);
                    continue;
                }

                for (var ty = first.Y; ty < last.Y; ty++)
                {
                    for (var tx = first.X; tx < last.X; tx++)
                    {
                        if (_storeys.Hidden(new Vector2i(tx, ty), number))
                            continue;

                        var from = Vector2.Max(new Vector2(tx, ty), low);
                        var to = Vector2.Min(new Vector2(tx + 1, ty + 1), high);
                        if (to.X > from.X && to.Y > from.Y)
                            FloorQuad(mesh, floor, corner, span, from, to, kind);
                    }
                }
            }
        }
    }

    private void FloorQuad(
        View3DMesh mesh, Texture floor, Vector2 corner, Vector2 span, Vector2 low, Vector2 high, float kind,
        bool hidden = false)
    {
        var part = new Box2(
            (low.X - corner.X) / span.X, (low.Y - corner.Y) / span.Y, (high.X - corner.X) / span.X,
            (high.Y - corner.Y) / span.Y);
        mesh.Quad(
            floor,
            _camera,
            new Vector3(low.X, low.Y, 0f),
            new Vector3(high.X, low.Y, 0f),
            new Vector3(high.X, high.Y, 0f),
            new Vector3(low.X, high.Y, 0f),
            part,
            hidden ? Vector2.Zero : View3DMesh.FullBright,
            hidden ? Vector2.Zero : View3DMesh.FullBright,
            1f,
            kind);
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled)
            return;

        _input.ViewportKeyEvent(this, args);
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Handled)
            return;

        _input.ViewportKeyEvent(this, args);
    }

    /// <summary>
    /// Offers the mouse wheel to the mapping modes, then to the ship camera, as the flat game view does. It zooms
    /// the 3D camera only when neither is in use.
    /// </summary>
    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (args.Handled || args.Delta.Y == 0f)
            return;

        if (_modes.TryWheel(args.Delta.Y) || _ship.TryWheelZoom(args.Delta.Y))
        {
            args.Handle();
            return;
        }

        if (Busy() || !Chosen(out var view))
            return;

        _freeLook.Wheel(args.Delta.Y, view);
        args.Handle();
    }

    /// <summary>
    /// Turns and tilts the 3D camera while the middle mouse button is held and nothing else uses it.
    /// </summary>
    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_input.IsKeyDown(Keyboard.Key.MouseMiddle) && !Busy() && Chosen(out var view))
            _freeLook.Drag(args.Relative, view);
    }

    /// <summary>
    /// True while the ship camera, a mapping mode or a placement has its own use for the wheel and the middle button.
    /// </summary>
    private bool Busy()
    {
        return _placement.IsActive || _ship.Active || _modes.Active;
    }

    private bool Chosen([NotNullWhen(true)] out View3DSettingsPrototype? view)
    {
        return _prototypes.TryIndex(_config.GetCVar(View3DCVars.Settings), out view);
    }

    /// <summary>
    /// True when the control under the mouse shows the game world: the flat game view or the 3D view.
    /// </summary>
    public static bool IsGameView(Control? under, Control flat)
    {
        return under == flat || under is View3DViewport;
    }

    /// <summary>
    /// The picker that knows where every piece of this frame was drawn.
    /// </summary>
    public View3DPicker Picker => _picker;

    /// <summary>
    /// The world spot a screen position means: the foot of the thing drawn there, or the floor when nothing is.
    /// While something is being placed it is always the floor, so things can be put down behind others.
    /// </summary>
    public MapCoordinates ScreenToMap(Vector2 coords)
    {
        if (_map == MapId.Nullspace)
            return default;

        var local = coords - GlobalPixelPosition;
        var ground = _camera.Ground(local, 0f, _range);
        if (_placement.IsActive && !_placement.Eraser)
            return new MapCoordinates(ground, _map);

        return _picker.Resolve(local, ground, _map);
    }

    /// <summary>
    /// The entities drawn under a point this viewport handed out, nearest first.
    /// </summary>
    public bool TryGetPicked(
        GameplayStateBase state,
        MapCoordinates coordinates,
        IEye eye,
        bool ignoreInteractionTransparency,
        [NotNullWhen(true)] out IEnumerable<EntityUid>? picked)
    {
        picked = null;
        return _map != MapId.Nullspace && _picker.TryGetPicked(
            state, coordinates, eye, ignoreInteractionTransparency, out picked);
    }

    /// <summary>
    /// The same as ScreenToMap, as the engine asks for it.
    /// </summary>
    public MapCoordinates PixelToMap(Vector2 point)
    {
        return ScreenToMap(point);
    }

    /// <summary>
    /// Where a world spot is on screen, raised onto a standing sprite when it belongs to one.
    /// </summary>
    public Vector2 WorldToScreen(Vector2 map)
    {
        if (_map == MapId.Nullspace)
            return default;

        if (_cards.TryAnchor(_camera, map, out var point))
            return _camera.Project(point).Pixel + GlobalPixelPosition;

        return _camera.Project(new Vector3(map, 0f)).Pixel + GlobalPixelPosition;
    }

    /// <summary>
    /// A flat stand-in for the camera, exact at the middle of the screen, for code that needs a matrix.
    /// </summary>
    public Matrix3x2 GetWorldToScreenMatrix()
    {
        if (_map == MapId.Nullspace)
            return Matrix3x2.Identity;

        var focus = new Vector2(_camera.Target.X, _camera.Target.Y);
        var origin = _camera.Project(new Vector3(focus, 0f)).Pixel;
        var east = _camera.Project(new Vector3(focus + Vector2.UnitX, 0f)).Pixel - origin;
        var north = _camera.Project(new Vector3(focus + Vector2.UnitY, 0f)).Pixel - origin;
        var shift = origin + GlobalPixelPosition - east * focus.X - north * focus.Y;
        return new Matrix3x2(east.X, east.Y, north.X, north.Y, shift.X, shift.Y);
    }

    /// <summary>
    /// Moves a position inside this control to a position on screen.
    /// </summary>
    public Matrix3x2 GetLocalToScreenMatrix()
    {
        return Matrix3x2.CreateTranslation(GlobalPixelPosition);
    }
}
