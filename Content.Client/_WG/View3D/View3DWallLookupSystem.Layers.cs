using System.Numerics;
using System.Text;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Graphics.RSI;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._WG.View3D;

public sealed partial class View3DWallLookupSystem
{
    private const int MaxHung = 4096;
    private const int MaxFlattened = 2048;
    private const char LayerEnd = ';';
    private const char FrameMark = '#';
    private const char ShinesMark = '*';
    private const char PlainMark = '.';

    private readonly Dictionary<EntityUid, (int Stamp, (Texture Picture, Texture? Glow)? Pictures)> _hung = new();
    private readonly Dictionary<string, (Texture Picture, Texture? Glow)?> _flattened = new();
    private readonly Dictionary<(RSI.State State, int Frame), Color[]?> _frames = new();
    private readonly List<(SpriteComponent.Layer Layer, RSI Art, RSI.State State)> _shown = new();
    private readonly StringBuilder _name = new();

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (_flattened.Count >= MaxFlattened)
            ClearPictures();
    }

    private void ClearLayers()
    {
        _hung.Clear();
        _flattened.Clear();
        _frames.Clear();
    }

    /// <summary>
    /// The pictures of a thing hung on a wall as it looks right now, with its sprite's offset. Picture is all its
    /// visible layers that take the light of the room, flattened into one. Glow is its visible layers that shine by
    /// themselves (drawn unshaded, such as a lit bulb), flattened into a second picture, or null when it has none.
    /// Layers keep their colour. A layer's own offset, scale and turn are not read, and a layer whose art has
    /// another size than the first layer's is left out.
    /// </summary>
    public (Texture Picture, Texture? Glow, Vector2 Offset)? GetHungPictures(EntityUid uid)
    {
        if (!TryComp<SpriteComponent>(uid, out var sprite))
            return null;

        _shown.Clear();
        var stamp = new HashCode();
        stamp.Add(sprite.Color);
        foreach (var other in sprite.AllLayers)
        {
            if (other is not SpriteComponent.Layer { Visible: true, ActualState: { } state, ActualRsi: { } art } layer)
                continue;

            _shown.Add((layer, art, state));
            stamp.Add(state);
            stamp.Add(layer.AnimationFrame);
            stamp.Add(layer.Color);
            stamp.Add(Shines(layer));
        }

        if (_shown.Count == 0)
            return null;

        if (_shown.Count == 1 && _shown[0].Layer.Color * sprite.Color == Color.White)
        {
            var (only, _, shown) = _shown[0];
            var frame = shown.GetFrame(RsiDirection.South, only.AnimationFrame);
            return (frame, Shines(only) ? frame : null, sprite.Offset);
        }

        var code = stamp.ToHashCode();
        if (!_hung.TryGetValue(uid, out var known) || known.Stamp != code)
        {
            if (_hung.Count >= MaxHung)
                _hung.Clear();

            known = (code, Flatten(sprite));
            _hung[uid] = known;
        }

        if (known.Pictures is { } both)
            return (both.Picture, both.Glow, sprite.Offset);

        var first = _shown[0];
        return (first.State.GetFrame(RsiDirection.South, first.Layer.AnimationFrame), null, sprite.Offset);
    }

    private static bool Shines(SpriteComponent.Layer layer)
    {
        return layer.ShaderPrototype == SpriteSystem.UnshadedId;
    }

    private (Texture Picture, Texture? Glow)? Flatten(SpriteComponent sprite)
    {
        _name.Clear();
        foreach (var (layer, art, state) in _shown)
        {
            _name.Append(art.Path.ToString())
                .Append(LayerEnd)
                .Append(state.StateId.Name)
                .Append(FrameMark)
                .Append(layer.AnimationFrame)
                .Append(Shines(layer) ? ShinesMark : PlainMark)
                .Append((layer.Color * sprite.Color).ToHex())
                .Append(LayerEnd);
        }

        var key = _name.ToString();
        if (_flattened.TryGetValue(key, out var known))
            return known;

        var size = _shown[0].Art.Size;
        var count = size.X * size.Y;
        Color[]? lit = null;
        Color[]? glow = null;
        foreach (var (layer, art, state) in _shown)
        {
            if (art.Size != size || Frame(art, state, layer.AnimationFrame) is not { } pixels || pixels.Length != count)
                continue;

            var tint = layer.Color * sprite.Color;
            var plain = tint == Color.White;
            var linear = Color.FromSrgb(tint);
            var onto = Shines(layer) ? (glow ??= new Color[count]) : (lit ??= new Color[count]);
            for (var index = 0; index < count; index++)
            {
                var front = plain ? pixels[index] : Color.ToSrgb(Color.FromSrgb(pixels[index]) * linear);
                var back = onto[index];
                var alpha = front.A + back.A * (1f - front.A);
                var share = alpha > 0f ? front.A / alpha : 0f;
                onto[index] = new Color(
                    MathHelper.Lerp(back.R, front.R, share),
                    MathHelper.Lerp(back.G, front.G, share),
                    MathHelper.Lerp(back.B, front.B, share),
                    alpha);
            }
        }

        (Texture Picture, Texture? Glow)? result = null;
        if (lit != null || glow != null)
        {
            var shining = glow != null ? Upload(size, Packed(glow), $"hung-glow-{key}") : null;
            var picture = lit != null ? Upload(size, Packed(lit), $"hung-{key}") : shining;
            if (picture != null)
                result = (picture, shining);
        }

        _flattened[key] = result;
        return result;
    }

    private Color[]? Frame(RSI art, RSI.State state, int frame)
    {
        var key = (state, frame);
        if (_frames.TryGetValue(key, out var known))
            return known;

        known = state.StateId.Name is { } name && TryRead(art.Path, name, out var pixels, out _, frame) ? pixels : null;
        _frames[key] = known;
        return known;
    }

    private static Rgba32[] Packed(Color[] pixels)
    {
        var packed = new Rgba32[pixels.Length];
        for (var index = 0; index < pixels.Length; index++)
        {
            var pixel = pixels[index];
            packed[index] = new Rgba32(pixel.R, pixel.G, pixel.B, pixel.A);
        }

        return packed;
    }
}
