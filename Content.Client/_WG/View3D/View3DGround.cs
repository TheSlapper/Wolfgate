using System.Numerics;
using Content.Client.Viewport;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;

namespace Content.Client._WG.View3D;

/// <summary>
/// Takes a straight-down picture of one level's floor and its light, which the 3D view then lays flat.
/// </summary>
public sealed class View3DGround
{
    /// <summary>
    /// Pixels per tile in the floor picture, the same as the art.
    /// </summary>
    public const int PixelsPerTile = 32;

    private const int MinTiles = 8;
    private const int MaxTiles = 96;

    private static readonly View3DGroundOverlay Shared = new();

    private readonly IClyde _clyde;
    private readonly IOverlayManager _overlays;
    private readonly Robust.Shared.Graphics.Eye _eye;
    private readonly bool _lightOnly;

    private IClydeViewport? _viewport;
    private IRenderTexture? _copy;
    private bool _captured;
    private Vector2 _fromAnchor;

    /// <summary>
    /// Size of the floor picture in tiles.
    /// </summary>
    public Vector2i Tiles { get; private set; }

    /// <summary>
    /// World position of the middle of the floor picture.
    /// </summary>
    public Vector2 Centre { get; private set; }

    /// <summary>
    /// How far the floor picture is turned from the world's directions. It is turned with the grid it was taken of,
    /// so that a turned grid's floor is drawn dot for dot.
    /// </summary>
    public Angle Turn { get; private set; }

    /// <summary>
    /// The world area the floor picture covers. For a turned picture, the upright box that holds it.
    /// </summary>
    public Box2 Bounds => Turn == Angle.Zero
        ? Box2.CenteredAround(Centre, Tiles)
        : new Box2Rotated(Box2.CenteredAround(Centre, Tiles), Turn, Centre).CalcBoundingBox();

    /// <summary>
    /// The floor picture, or null before the first one is taken.
    /// </summary>
    public Texture? Picture => _captured ? _copy?.Texture : null;

    /// <summary>
    /// The light of the same area, read by every face to shade itself.
    /// </summary>
    public Texture? Light => _viewport?.LightRenderTarget.Texture;

    /// <summary>
    /// The engine viewport the picture is taken through.
    /// </summary>
    public IClydeViewport? Viewport => _viewport;

    public View3DGround(IClyde clyde, IOverlayManager overlays, int level, bool lightOnly = false)
    {
        _clyde = clyde;
        _overlays = overlays;
        _lightOnly = lightOnly;
        _eye = level != 0
            ? new ScalingViewport.ZEye(0f, Math.Abs(level), Math.Abs(level)) { DrawParallax = false,
                Zoom = Vector2.One }
            : new Robust.Shared.Graphics.Eye { Zoom = Vector2.One };
    }

    /// <summary>
    /// Sets the highest draw depth that is still part of the floor picture. Sprites above it are left out.
    /// </summary>
    public static void CaptureUpTo(int drawDepth)
    {
        Shared.ZIndex = drawDepth + 1;
    }

    /// <summary>
    /// Where a world position falls in the floor picture, as shares of its width and height.
    /// </summary>
    public Vector2 Uv(Vector2 world)
    {
        var from = Turn == Angle.Zero ? world - Centre : (-Turn).RotateVec(world - Centre);
        return new Vector2(from.X / Tiles.X + 0.5f, from.Y / Tiles.Y + 0.5f);
    }

    /// <summary>
    /// The world position of a spot in the floor picture, given in tiles from its middle.
    /// </summary>
    public Vector2 World(Vector2 fromMiddle)
    {
        return Centre + Turn.RotateVec(fromMiddle);
    }

    /// <summary>
    /// True when <see cref="SetSize"/> with this size would remake the picture.
    /// </summary>
    public bool Differs(Vector2i tiles)
    {
        return _viewport == null || Within(tiles) != Tiles;
    }

    private static Vector2i Within(Vector2i tiles)
    {
        return new Vector2i(Math.Clamp(tiles.X, MinTiles, MaxTiles), Math.Clamp(tiles.Y, MinTiles, MaxTiles));
    }

    /// <summary>
    /// Sets the size in tiles, remaking the picture when it changed. Returns true when it was remade.
    /// </summary>
    public bool SetSize(Vector2i tiles)
    {
        if (!Differs(tiles))
            return false;

        tiles = Within(tiles);

        Release();
        Tiles = tiles;

        var size = tiles * PixelsPerTile;
        var sharp = new TextureSampleParameters { Filter = false };

        _viewport = _clyde.CreateViewport(size, sharp, "view3d-ground");
        _viewport.AutomaticRender = false;
        _viewport.RenderScale = Vector2.One;
        _viewport.Eye = _eye;
        _viewport.ClearWhenMissingEye = true;
        _viewport.ClearColor = new Color(0f, 0f, 0f, 0f);

        if (_lightOnly)
            return true;

        _copy = _clyde.CreateRenderTarget(
            size,
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
            sharp,
            "view3d-ground-copy");

        if (Shared.Count == 0)
            _overlays.AddOverlay(Shared);

        Shared.Add(_viewport, _copy);
        return true;
    }

    /// <summary>
    /// Takes the picture around a centre, with or without the player's sight cut out. The picture's dots line up
    /// with the anchor and turn: the world position and rotation of the grid in the picture. That way the floor
    /// of a grid that moves or turns is drawn dot for dot and holds still.
    /// </summary>
    public void Render(
        MapCoordinates origin, Vector2 centre, IEye source, bool fov, Vector2 anchor = default, Angle turn = default)
    {
        if (_viewport == null)
            return;

        var from = (-turn).RotateVec(centre - anchor);
        _fromAnchor = new Vector2(
            MathF.Round(from.X * PixelsPerTile) / PixelsPerTile,
            MathF.Round(from.Y * PixelsPerTile) / PixelsPerTile);
        var snapped = anchor + turn.RotateVec(_fromAnchor);

        Turn = turn;
        _eye.Position = origin;
        _eye.Rotation = -turn;
        _eye.Zoom = Vector2.One;
        _eye.Offset = snapped - origin.Position;
        _eye.DrawFov = fov && source.DrawFov;
        _eye.DrawLight = source.DrawLight;
        Centre = snapped;

        Shared.Reset(_viewport);
        _viewport.Render();
        _captured = !_lightOnly && Shared.Captured(_viewport);
    }

    /// <summary>
    /// Moves the picture already taken to where its grid is now, without taking it again. Only right for a picture
    /// that shows nothing but that one grid.
    /// </summary>
    public void Follow(Vector2 anchor, Angle turn)
    {
        Turn = turn;
        Centre = anchor + turn.RotateVec(_fromAnchor);
    }

    /// <summary>
    /// Frees the picture when the 3D view is switched off.
    /// </summary>
    public void Release()
    {
        if (_viewport != null && !_lightOnly)
        {
            Shared.Remove(_viewport);
            if (Shared.Count == 0)
                _overlays.RemoveOverlay(Shared);
        }

        _viewport?.Dispose();
        _viewport = null;
        _copy?.Dispose();
        _copy = null;
        _captured = false;
    }
}

/// <summary>
/// Copies the screen while a floor picture is being drawn, after floor sprites and before standing ones.
/// </summary>
public sealed class View3DGroundOverlay : Overlay
{
    private readonly Dictionary<IClydeViewport, IRenderTexture> _copies = new();
    private readonly HashSet<IClydeViewport> _captured = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    /// <summary>
    /// How many floor pictures are being copied.
    /// </summary>
    public int Count => _copies.Count;

    public View3DGroundOverlay()
    {
        RequestScreenTexture = true;
    }

    /// <summary>
    /// Starts copying a viewport's floor into a picture.
    /// </summary>
    public void Add(IClydeViewport viewport, IRenderTexture copy)
    {
        _copies[viewport] = copy;
    }

    /// <summary>
    /// Stops copying a viewport.
    /// </summary>
    public void Remove(IClydeViewport viewport)
    {
        _copies.Remove(viewport);
        _captured.Remove(viewport);
    }

    /// <summary>
    /// Marks a viewport as not yet copied this frame.
    /// </summary>
    public void Reset(IClydeViewport viewport)
    {
        _captured.Remove(viewport);
    }

    /// <summary>
    /// True once a viewport was copied this frame.
    /// </summary>
    public bool Captured(IClydeViewport viewport)
    {
        return _captured.Contains(viewport);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _copies.ContainsKey(args.Viewport);
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture is not { } screen || !_copies.TryGetValue(args.Viewport, out var copy))
            return;

        var handle = args.RenderHandle.DrawingHandleScreen;
        handle.RenderInRenderTarget(copy, () =>
        {
            handle.SetTransform(Matrix3x2.Identity);
            handle.UseShader(null);
            handle.DrawTextureRect(screen, new UIBox2(Vector2.Zero, copy.Size));
        }, Color.Transparent);

        _captured.Add(args.Viewport);
    }
}
