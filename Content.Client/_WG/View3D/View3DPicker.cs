using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Client._WG.BodyRig;
using Content.Client._WG.Vehicles.Interaction;
using Content.Client.Clickable;
using Content.Client.Gameplay;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.Utility;
using Robust.Shared.Graphics;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;

namespace Content.Client._WG.View3D;

/// <summary>
/// What kind of drawn piece a pick record is.
/// </summary>
public enum View3DPieceKind : byte
{
    /// <summary>
    /// A flat sprite stood up.
    /// </summary>
    Card,

    /// <summary>
    /// The top or a side of a sprite laid out as a low block.
    /// </summary>
    Block,

    /// <summary>
    /// One picture of a View3DShape or a wall-mounted thing.
    /// </summary>
    Panel,

    /// <summary>
    /// One side of a wall, window or door.
    /// </summary>
    WallFace,

    /// <summary>
    /// The top of a wall.
    /// </summary>
    WallTop,
}

/// <summary>
/// One drawn piece of an entity: where its four corners are on screen and how to tell which of its pixels are solid.
/// </summary>
public struct View3DPiece
{
    /// <summary>
    /// The entity this piece belongs to.
    /// </summary>
    public EntityUid Uid;

    /// <summary>
    /// What kind of piece this is.
    /// </summary>
    public View3DPieceKind Kind;

    /// <summary>
    /// Screen corner at the bottom left of the picture.
    /// </summary>
    public View3DPoint A;

    /// <summary>
    /// Screen corner at the bottom right of the picture.
    /// </summary>
    public View3DPoint B;

    /// <summary>
    /// Screen corner at the top right of the picture.
    /// </summary>
    public View3DPoint C;

    /// <summary>
    /// Screen corner at the top left of the picture.
    /// </summary>
    public View3DPoint D;

    /// <summary>
    /// Depth taken off this piece when sorting, so it wins a tie the same way it does when drawn.
    /// </summary>
    public float Bias;

    /// <summary>
    /// The floor point handed to the game for a hit at the left edge.
    /// </summary>
    public Vector2 FootLeft;

    /// <summary>
    /// The floor point handed to the game for a hit at the right edge.
    /// </summary>
    public Vector2 FootRight;

    /// <summary>
    /// Card only: the sprite whose layers are tested.
    /// </summary>
    public SpriteComponent? Sprite;

    /// <summary>
    /// Card only: the direction the sprite was drawn facing.
    /// </summary>
    public Direction Facing;

    /// <summary>
    /// Card only: the bottom left of the card in tiles from the entity.
    /// </summary>
    public Vector2 Low;

    /// <summary>
    /// Card only: the card's width and unstretched height in tiles.
    /// </summary>
    public Vector2 Size;

    /// <summary>
    /// Panel only: the art whose click map is tested, or null when every pixel is solid.
    /// </summary>
    public RSI? Rsi;

    /// <summary>
    /// Panel only: the state in that art.
    /// </summary>
    public RSI.StateId State;

    /// <summary>
    /// Panel only: the animation frame shown.
    /// </summary>
    public int Frame;

    /// <summary>
    /// Panel only: the part of the picture that is drawn, as shares of it.
    /// </summary>
    public Box2 Part;

    /// <summary>
    /// Panel only: true when the picture is drawn mirrored left to right.
    /// </summary>
    public bool Mirrored;
}

/// <summary>
/// One thing under the mouse.
/// </summary>
public readonly record struct View3DHit(EntityUid Uid, View3DPieceKind Kind, float Depth, Vector2 Foot);

/// <summary>
/// Implemented by a viewport that can say exactly which entities are under a point it handed out.
/// </summary>
public interface IView3DPickSource
{
    /// <summary>
    /// The entities under a point this viewport returned from PixelToMap, nearest first, or false when the point
    /// is not one of its own.
    /// </summary>
    bool TryGetPicked(
        GameplayStateBase state,
        MapCoordinates coordinates,
        IEye eye,
        bool ignoreInteractionTransparency,
        [NotNullWhen(true)] out IEnumerable<EntityUid>? picked);
}

/// <summary>
/// Remembers where every piece of the player's level was drawn this frame and finds what is under the mouse.
/// </summary>
public sealed class View3DPicker
{
    private const int Remembered = 8;
    private const float Edge = 0.0001f;
    private const float Flat = 0.000001f;

    private readonly IEntityManager _entities;
    private readonly IPlayerManager _player;
    private readonly IClickMapManager _clickMaps;
    private readonly ClickableSystem _clickables;
    private readonly SpriteSystem _sprites;
    private readonly BodyRigSystem _bodies;
    private readonly InteractionTransparencySystem _transparency;

    private readonly List<View3DPiece> _pieces = new();
    private readonly HashSet<EntityUid> _standing = new();
    private readonly List<View3DHit> _found = new();
    private readonly Memory[] _memory = new Memory[Remembered];
    private int _next;
    private bool _answering;

    /// <summary>
    /// What was under one point handed to the game.
    /// </summary>
    private sealed class Memory
    {
        public MapCoordinates Coordinates;
        public Vector2 Ground;
        public bool Used;
        public readonly List<View3DHit> Hits = new();
    }

    /// <summary>
    /// Every piece drawn this frame, for whatever outlines or lists them.
    /// </summary>
    public IReadOnlyList<View3DPiece> Pieces => _pieces;

    public View3DPicker(IEntityManager entities, IPlayerManager player, IClickMapManager clickMaps)
    {
        _entities = entities;
        _player = player;
        _clickMaps = clickMaps;
        _clickables = entities.System<ClickableSystem>();
        _sprites = entities.System<SpriteSystem>();
        _bodies = entities.System<BodyRigSystem>();
        _transparency = entities.System<InteractionTransparencySystem>();
        for (var index = 0; index < _memory.Length; index++)
        {
            _memory[index] = new Memory();
        }
    }

    /// <summary>
    /// Forgets the last frame's pieces.
    /// </summary>
    public void Begin()
    {
        _pieces.Clear();
        _standing.Clear();
    }

    /// <summary>
    /// Records a piece. Its world corners go in the order bottom left, bottom right, top right, top left.
    /// A one-sided piece seen from behind is left out, as it is when drawn.
    /// </summary>
    public void Add(
        View3DPiece piece, in View3DCamera camera, Vector3 a, Vector3 b, Vector3 c, Vector3 d, bool oneSided = false)
    {
        piece.A = camera.Project(a);
        piece.B = camera.Project(b);
        piece.C = camera.Project(c);
        piece.D = camera.Project(d);
        if (!piece.A.Valid || !piece.B.Valid || !piece.C.Valid || !piece.D.Valid)
            return;

        if (oneSided)
        {
            var across = piece.B.Pixel - piece.A.Pixel;
            var up = piece.D.Pixel - piece.A.Pixel;
            if (across.X * up.Y - across.Y * up.X > 0f)
                return;
        }

        _pieces.Add(piece);
        _standing.Add(piece.Uid);
    }

    /// <summary>
    /// Fills a list with everything under a screen pixel, nearest first, one entry per entity.
    /// </summary>
    public void Pick(Vector2 pixel, List<View3DHit> into)
    {
        into.Clear();
        foreach (var piece in _pieces)
        {
            if (!Inside(piece, pixel, out var across, out var up, out var depth) || !Solid(piece, across, up))
                continue;

            var foot = Vector2.Lerp(piece.FootLeft, piece.FootRight, across);
            into.Add(new View3DHit(piece.Uid, piece.Kind, depth - piece.Bias, foot));
        }

        into.Sort(static (a, b) => a.Depth.CompareTo(b.Depth));
        for (var index = into.Count - 1; index > 0; index--)
        {
            for (var earlier = 0; earlier < index; earlier++)
            {
                if (into[earlier].Uid != into[index].Uid)
                    continue;

                into.RemoveAt(index);
                break;
            }
        }
    }

    /// <summary>
    /// The point to hand the game for a screen pixel: the foot of the nearest thing under it, or the floor.
    /// What was under it is remembered so the game can ask for it by that point.
    /// </summary>
    public MapCoordinates Resolve(Vector2 pixel, Vector2 ground, MapId map)
    {
        Pick(pixel, _found);
        var coordinates = new MapCoordinates(_found.Count > 0 ? _found[0].Foot : ground, map);

        var memory = _memory[_next];
        foreach (var other in _memory)
        {
            if (other.Used && other.Coordinates == coordinates)
                memory = other;
        }

        if (memory == _memory[_next])
            _next = (_next + 1) % _memory.Length;

        memory.Used = true;
        memory.Coordinates = coordinates;
        memory.Ground = ground;
        memory.Hits.Clear();
        memory.Hits.AddRange(_found);
        return coordinates;
    }

    /// <summary>
    /// The entities under a point Resolve returned: the standing things the mouse was on, nearest first, then
    /// whatever lies flat on the floor behind them. A thing that cannot be clicked hides everything behind it.
    /// </summary>
    public bool TryGetPicked(
        GameplayStateBase state,
        MapCoordinates coordinates,
        IEye eye,
        bool ignoreInteractionTransparency,
        [NotNullWhen(true)] out IEnumerable<EntityUid>? picked)
    {
        picked = null;
        if (_answering)
            return false;

        Memory? memory = null;
        foreach (var other in _memory)
        {
            if (other.Used && other.Coordinates == coordinates)
                memory = other;
        }

        if (memory == null)
            return false;

        var result = new List<EntityUid>(memory.Hits.Count);
        picked = result;
        foreach (var hit in memory.Hits)
        {
            if (_entities.Deleted(hit.Uid))
                continue;

            if (!ignoreInteractionTransparency && _transparency.IsTransparent(hit.Uid, _player.LocalEntity, eye))
                continue;

            if (!_entities.HasComponent<ClickableComponent>(hit.Uid))
                return true;

            result.Add(hit.Uid);
        }

        _answering = true;
        try
        {
            var floor = new MapCoordinates(memory.Ground, coordinates.MapId);
            foreach (var uid in state.GetClickableEntities(floor, eye, ignoreInteractionTransparency))
            {
                if (!_standing.Contains(uid))
                    result.Add(uid);
            }
        }
        finally
        {
            _answering = false;
        }

        return true;
    }

    private static bool Inside(in View3DPiece piece, Vector2 pixel, out float across, out float up, out float depth)
    {
        return Triangle(
            piece.A, piece.B, piece.C, pixel, Vector2.Zero, Vector2.UnitX, Vector2.One, out across, out up, out depth)
            || Triangle(
                piece.A, piece.C, piece.D, pixel, Vector2.Zero, Vector2.One, Vector2.UnitY, out across, out up,
                out depth);
    }

    private static bool Triangle(
        View3DPoint a,
        View3DPoint b,
        View3DPoint c,
        Vector2 pixel,
        Vector2 atA,
        Vector2 atB,
        Vector2 atC,
        out float across,
        out float up,
        out float depth)
    {
        across = 0f;
        up = 0f;
        depth = 0f;

        var area = (b.Pixel.Y - c.Pixel.Y) * (a.Pixel.X - c.Pixel.X) + (c.Pixel.X - b.Pixel.X) * (
            a.Pixel.Y - c.Pixel.Y);
        if (MathF.Abs(area) < Flat)
            return false;

        var shareA = ((b.Pixel.Y - c.Pixel.Y) * (pixel.X - c.Pixel.X) + (c.Pixel.X - b.Pixel.X) * (pixel.Y - c.Pixel.Y)) / area;
        var shareB = ((c.Pixel.Y - a.Pixel.Y) * (pixel.X - c.Pixel.X) + (a.Pixel.X - c.Pixel.X) * (pixel.Y - c.Pixel.Y)) / area;
        var shareC = 1f - shareA - shareB;
        if (shareA < -Edge || shareB < -Edge || shareC < -Edge)
            return false;

        var nearA = shareA * a.InvW;
        var nearB = shareB * b.InvW;
        var nearC = shareC * c.InvW;
        var near = nearA + nearB + nearC;
        if (near <= 0f)
            return false;

        var spot = (atA * nearA + atB * nearB + atC * nearC) / near;
        across = Math.Clamp(spot.X, 0f, 1f);
        up = Math.Clamp(spot.Y, 0f, 1f);
        depth = shareA * a.Z + shareB * b.Z + shareC * c.Z;
        return true;
    }

    private bool Solid(in View3DPiece piece, float across, float up)
    {
        switch (piece.Kind)
        {
            case View3DPieceKind.Card:
            case View3DPieceKind.Block:
                return CardSolid(
                    piece, new Vector2(piece.Low.X + across * piece.Size.X, piece.Low.Y + up * piece.Size.Y));
            case View3DPieceKind.Panel:
                return PanelSolid(piece, across, up);
            default:
                return true;
        }
    }

    private bool PanelSolid(in View3DPiece piece, float across, float up)
    {
        var spot = new Vector2(
            MathHelper.Lerp(piece.Part.Left, piece.Part.Right, piece.Mirrored ? 1f - across : across),
            MathHelper.Lerp(piece.Part.Bottom, piece.Part.Top, up));
        if (piece.Rsi is not { } rsi)
            return true;

        var pixel = new Vector2i((int) (spot.X * rsi.Size.X), (int) ((1f - spot.Y) * rsi.Size.Y));
        return _clickMaps.IsOccluding(rsi, piece.State, RsiDirection.South, piece.Frame, pixel);
    }

    /// <summary>
    /// The game's own click test (ClickableSystem.CheckClick) for a sprite drawn upright and unturned, as cards are.
    /// </summary>
    private bool CardSolid(in View3DPiece piece, Vector2 local)
    {
        if (piece.Sprite is not { Visible: true } sprite
            || _entities.Deleted(piece.Uid)
            || !_entities.TryGetComponent(piece.Uid, out ClickableComponent? clickable))
        {
            return false;
        }

        Matrix3x2.Invert(sprite.LocalMatrix, out var fromSprite);
        var spot = Vector2.Transform(local, fromSprite);
        if (_clickables.CheckDirBound((piece.Uid, clickable, sprite), piece.Facing.ToAngle(), spot))
            return true;

        var flip = new Vector2(1f, -1f);
        foreach (var other in sprite.AllLayers)
        {
            if (other is not SpriteComponent.Layer layer
                || !_sprites.IsVisible(layer)
                || _bodies.IsRefitted(piece.Uid, layer))
                continue;

            if (layer.Texture != null)
            {
                var texel = (Vector2i) (spot * EyeManager.PixelsPerMeter * flip + layer.Texture.Size / 2f);
                if (_clickMaps.IsOccluding(layer.Texture, texel))
                    return true;
            }

            if (layer.ActualRsi is not { } rsi || !rsi.TryGetState(layer.State, out var state))
                continue;

            layer.GetLayerDrawMatrix(RsiDirection.South, out var matrix);
            Matrix3x2.Invert(matrix, out var fromLayer);
            var inLayer = Vector2.Transform(spot, fromLayer);
            var pixel = (Vector2i) (inLayer * EyeManager.PixelsPerMeter * flip + state.Size / 2f);
            var direction = piece.Facing.Convert(state.RsiDirections).OffsetRsiDir(layer.DirOffset);
            if (_clickMaps.IsOccluding(rsi, layer.State, direction, layer.AnimationFrame, pixel))
                return true;
        }

        return false;
    }
}
