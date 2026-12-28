using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared._WG.View3D;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Graphics.RSI;

namespace Content.Client._WG.View3D;

/// <summary>
/// Turns tables, couches, beds and other things drawn from above into low blocks: the picture lies on top and its
/// bottom strip goes round the sides.
/// </summary>
public sealed partial class View3DCards
{
    private const float EdgeSlack = 2f / EyeManager.PixelsPerMeter;
    private const float TouchSlack = 1f / EyeManager.PixelsPerMeter;
    private const float HalfTile = 0.5f;
    private const float PlainStrip = 3f / EyeManager.PixelsPerMeter;
    private const float SameEdge = 8f / EyeManager.PixelsPerMeter;
    private const int LongestRow = 16;
    private const int SouthSide = 0;
    private static readonly Vector2i[] Sides = { new(0, -1), new(1, 0), new(0, 1), new(-1, 0) };

    /// <summary>
    /// A block found this frame. Frame is the way its picture lies in the world, and Turn is that seen from the grid.
    /// </summary>
    private readonly record struct Block(
        Standing Item,
        Box2 Box,
        Angle Frame,
        Angle Turn,
        View3DBlockRule Rule,
        string Prototype);

    /// <summary>
    /// A block whose picture has its place in the sheet. Strip is the height of its legs in the picture, or 0.
    /// Joined has a bit for each entry of Sides that has a matching block next to it. Body is the floor it covers.
    /// </summary>
    private readonly record struct LaidBlock(Block Block, Box2 Sheet, Box2 Part, float Strip, int Joined, Box2 Body);

    private readonly List<Block> _blocks = new();
    private readonly List<LaidBlock> _laid = new();
    private readonly Dictionary<(EntityUid Grid, Vector2i Tile), Block> _blockTiles = new();
    private readonly Dictionary<string, Box2> _strips = new();
    private readonly Dictionary<string, View3DBlockRule?> _rules = new();
    private View3DSettingsPrototype? _rulesOf;

    /// <summary>
    /// Finds the block rule an entity falls under, if any. The answer is kept for its prototype.
    /// </summary>
    private bool TryBlock(
        EntityUid uid,
        SpriteComponent sprite,
        View3DSettingsPrototype view,
        [NotNullWhen(true)] out View3DBlockRule? rule,
        out string prototype)
    {
        rule = null;
        prototype = string.Empty;
        if (_rulesOf != view)
        {
            _rulesOf = view;
            _rules.Clear();
        }

        if (!_entities.TryGetComponent(uid, out MetaDataComponent? meta) || meta.EntityPrototype is not { } entity)
            return false;

        prototype = entity.ID;
        if (_rules.TryGetValue(prototype, out rule))
            return rule != null;

        foreach (var candidate in view.Blocks)
        {
            if (!candidate.With.TrueForAll(entity.Components.ContainsKey)
                || candidate.Without.Exists(entity.Components.ContainsKey)
                || candidate.TouchesEdge && !TouchesEdge(sprite))
            {
                continue;
            }

            rule = candidate;
            break;
        }

        _rules[prototype] = rule;
        return rule != null;
    }

    /// <summary>
    /// True when the picture reaches the left or right edge of its tile, as pieces that join into a row do.
    /// </summary>
    private bool TouchesEdge(SpriteComponent sprite)
    {
        return Drawn(sprite, Direction.South) is { } box
            && (box.Left <= -HalfTile + TouchSlack || box.Right >= HalfTile - TouchSlack);
    }

    /// <summary>
    /// The part of a sprite that is not empty, in tiles from its middle.
    /// </summary>
    private Box2? Drawn(SpriteComponent sprite, Direction facing)
    {
        Box2? all = null;
        foreach (var other in sprite.AllLayers)
        {
            if (other is not SpriteComponent.Layer { Visible: true, ActualState: { } state, ActualRsi: { } rsi } layer)
                continue;

            var direction = facing.Convert(state.RsiDirections).OffsetRsiDir(layer.DirOffset);
            if (!_lookup.TryGetDrawn(rsi, state, out var drawn, direction))
                continue;

            var size = (Vector2) rsi.Size / EyeManager.PixelsPerMeter * layer.Scale * sprite.Scale;
            var middle = sprite.Offset + layer.Offset * sprite.Scale;
            var half = new Vector2(HalfTile, HalfTile);
            var a = middle + (drawn.BottomLeft - half) * size;
            var b = middle + (drawn.TopRight - half) * size;
            var box = new Box2(Vector2.Min(a, b), Vector2.Max(a, b));
            all = all?.Union(box) ?? box;
        }

        return all;
    }

    /// <summary>
    /// Notes an object as a block when a rule covers it. Turned is its rotation on the grid.
    /// </summary>
    private bool TryAddBlock(
        EntityUid uid,
        SpriteComponent sprite,
        Vector2 position,
        Angle gridRotation,
        Angle turned,
        (EntityUid Grid, Vector2i Tile)? tile,
        View3DSettingsPrototype view)
    {
        if (!TryBlock(uid, sprite, view, out var rule, out var prototype))
            return false;

        var way = turned.GetCardinalDir();
        var fixedPicture = sprite.NoRotation || HasDirections(sprite);
        var facing = fixedPicture ? way : Direction.South;
        var turn = fixedPicture ? Angle.Zero : way.ToAngle();
        if (Drawn(sprite, facing) is not { } box || box.Width <= Tiny || box.Height <= Tiny)
            return false;

        var look = _looks.Read(uid, sprite, gridRotation + turned, view);
        var item = Measure(uid, sprite, position, facing, tile, true, look);
        _blocks.Add(new Block(item, box, gridRotation + turn, turn, rule, prototype));
        return true;
    }

    private static bool HasDirections(SpriteComponent sprite)
    {
        foreach (var other in sprite.AllLayers)
        {
            if (other is SpriteComponent.Layer { Visible: true, ActualState: { } state }
                && state.RsiDirections != RsiDirectionType.Dir1)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Draws the blocks found so far and forgets them.
    /// </summary>
    private void LayBlocks(
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        bool lit,
        View3DMesh solid,
        View3DMesh clear,
        View3DPicker? picker)
    {
        _laid.Clear();
        _strips.Clear();
        foreach (var block in _blocks)
        {
            if (!TryPlaceBlock(block, view, out var laid))
                break;

            _laid.Add(laid);
            if (laid.Strip > 0f)
                _strips.TryAdd(block.Prototype, Part(laid, StripOf(laid, laid.Strip)));
        }

        foreach (var laid in _laid)
            LayBlock(laid, camera, view, ground, lit, solid, clear, picker);

        _blocks.Clear();
    }

    private bool TryPlaceBlock(Block block, View3DSettingsPrototype view, out LaidBlock laid)
    {
        laid = default;
        var pixels = EyeManager.PixelsPerMeter;
        var edge = Math.Max(view.Sprites.Border, 0) / (float) pixels;
        var low = block.Box.BottomLeft - new Vector2(edge, edge);
        var high = block.Box.TopRight + new Vector2(edge, edge);
        var width = (int) MathF.Ceiling((high.X - low.X) * pixels);
        var height = (int) MathF.Ceiling((high.Y - low.Y) * pixels);
        if (!TrySlot(block.Item, low, high, width, height, Math.Max(view.Sprites.SheetGap, 0), out var part, out _))
            return false;

        var joined = 0;
        for (var side = 0; side < Sides.Length; side++)
        {
            if (Joins(block, Sides[side], out _))
                joined |= 1 << side;
        }

        // The sheet place is filled from its top left corner, so a rounded up size grows to the right and down.
        var sheet = new Box2(low.X, high.Y - height / (float) pixels, low.X + width / (float) pixels, high.Y);
        var body = Body(block);
        var strip = (joined & 1 << SouthSide) != 0
            ? 0f
            : MathF.Max(body.Height * (1f - block.Rule.TopShare) - (block.Box.Bottom - body.Bottom), 0f);
        laid = new LaidBlock(block, sheet, part, strip, joined, body);
        return true;
    }

    private bool Joins(Block block, Vector2i side, out Block other)
    {
        other = default;
        if (block.Item.Tile is not { } tile)
            return false;

        var reach = side.X > 0 ? block.Box.Right : side.X < 0 ? -block.Box.Left
            : side.Y > 0 ? block.Box.Top : -block.Box.Bottom;
        if (reach < HalfTile - EdgeSlack)
            return false;

        var beside = block.Turn.RotateVec(side);
        var next = new Vector2i((int) MathF.Round(beside.X), (int) MathF.Round(beside.Y));
        return _blockTiles.TryGetValue((tile.Grid, tile.Tile + next), out other) && other.Rule == block.Rule;
    }

    /// <summary>
    /// The floor a block covers. Its edges line up with those of the row it stands in, where the pictures of the
    /// pieces differ by a few pixels.
    /// </summary>
    private Box2 Body(Block block)
    {
        var body = block.Box;
        for (var side = 0; side < Sides.Length; side++)
        {
            var across = Sides[side].X != 0;
            var beside = block;
            for (var step = 0; step < LongestRow && Joins(beside, Sides[side], out var next); step++)
            {
                if (next.Turn != block.Turn || next.Item.Facing != block.Item.Facing)
                    break;

                beside = next;
                var other = next.Box;
                body = across
                    ? new Box2(
                        body.Left,
                        Further(body.Bottom, other.Bottom, -1f),
                        body.Right,
                        Further(body.Top, other.Top, 1f))
                    : new Box2(
                        Further(body.Left, other.Left, -1f),
                        body.Bottom,
                        Further(body.Right, other.Right, 1f),
                        body.Top);
            }
        }

        return body;
    }

    private static float Further(float own, float other, float way)
    {
        var gain = (other - own) * way;
        return gain > 0f && gain <= SameEdge ? other : own;
    }

    private void LayBlock(
        LaidBlock laid,
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        bool lit,
        View3DMesh solid,
        View3DMesh clear,
        View3DPicker? picker)
    {
        if (_atlas == null)
            return;

        var (block, _, _, strip, joined, body) = laid;
        var item = block.Item;
        var box = block.Box;
        var height = block.Rule.Height / EyeManager.PixelsPerMeter;
        var fade = item.Look.Opacity;
        var faded = fade < View3DMesh.Opaque;
        var kind = faded ? View3DMesh.Faded + fade * View3DMesh.FadeSpan : View3DMesh.Block;
        var mesh = faded ? clear : solid;
        var bias = item.Sprite.DrawDepth * view.Sprites.DrawDepthStep;
        var ahead = new Vector2(camera.Ahead.X, camera.Ahead.Y);

        var top = new Box2(box.Left, box.Bottom + strip, box.Right, box.Top);
        var a = Corner(body.Left, body.Bottom, height);
        var b = Corner(body.Right, body.Bottom, height);
        var c = Corner(body.Right, body.Top, height);
        var d = Corner(body.Left, body.Top, height);
        var lightLeft = Light(new Vector2(body.Left, body.Center.Y));
        var lightRight = Light(new Vector2(body.Right, body.Center.Y));
        var part = Part(laid, top);
        mesh.Quad(_atlas.Texture, camera, a, b, c, d, part, lightLeft, lightRight, 1f, kind, bias);
        clear.Quad(_atlas.Texture, camera, a, b, c, d, part, lightLeft, lightRight, 1f, View3DMesh.Rim, bias);
        Pick(top, a, b, c, d, camera);

        var own = StripOf(laid, strip > 0f ? strip : MathF.Min(PlainStrip, box.Height));
        var legs = strip <= 0f && _strips.TryGetValue(block.Prototype, out var borrowed) ? borrowed : Part(laid, own);
        var gap = strip > 0f ? box.Bottom - body.Bottom : 0f;
        var foot = height * gap / (gap + own.Height);
        for (var side = 0; side < Sides.Length; side++)
        {
            if ((joined & 1 << side) != 0)
                continue;

            Vector2 outward = Sides[side];
            var along = new Vector2(-outward.Y, outward.X);
            var half = body.Size / 2f;
            var from = body.Center + outward * half - along * half;
            var to = body.Center + outward * half + along * half;
            a = Corner(from.X, from.Y, foot);
            b = Corner(to.X, to.Y, foot);
            c = Corner(to.X, to.Y, height);
            d = Corner(from.X, from.Y, height);
            var facing = Vector2.Dot(block.Frame.RotateVec(outward), ahead);
            var shade = facing < -view.Shading.FacingTurn ? 1f
                : facing > view.Shading.FacingTurn ? view.Shading.Away
                : view.Shading.Side;
            mesh.Quad(_atlas.Texture, camera, a, b, c, d, legs, Light(from), Light(to), shade, kind, bias);
            Pick(own, a, b, c, d, camera);
        }

        Vector3 Corner(float x, float y, float up)
        {
            return new Vector3(item.Position + block.Frame.RotateVec(new Vector2(x, y)), up);
        }

        Vector2 Light(Vector2 spot)
        {
            return lit ? ground.Uv(item.Position + block.Frame.RotateVec(spot)) : View3DMesh.FullBright;
        }

        void Pick(Box2 drawn, Vector3 one, Vector3 two, Vector3 three, Vector3 four, in View3DCamera seen)
        {
            picker?.Add(
                new View3DPiece
                {
                    Uid = item.Uid,
                    Kind = View3DPieceKind.Block,
                    Bias = bias,
                    FootLeft = item.Position,
                    FootRight = item.Position,
                    Sprite = item.Sprite,
                    Facing = item.Facing,
                    Low = drawn.BottomLeft,
                    Size = drawn.Size,
                },
                seen,
                one,
                two,
                three,
                four);
        }
    }

    private static Box2 StripOf(in LaidBlock laid, float strip)
    {
        var box = laid.Block.Box;
        return new Box2(box.Left, box.Bottom, box.Right, box.Bottom + strip);
    }

    /// <summary>
    /// Where a part of a block's picture lies in the sheet.
    /// </summary>
    private static Box2 Part(in LaidBlock laid, Box2 drawn)
    {
        var (sheet, part) = (laid.Sheet, laid.Part);
        var scale = part.Size / sheet.Size;
        return new Box2(
            part.BottomLeft + (drawn.BottomLeft - sheet.BottomLeft) * scale,
            part.BottomLeft + (drawn.TopRight - sheet.BottomLeft) * scale);
    }
}
