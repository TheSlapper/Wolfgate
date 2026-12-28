using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared._WG.View3D;
using Content.Shared.Doors.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.Utility;
using Robust.Shared.Graphics;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._WG.View3D;

public sealed partial class View3DWallLookupSystem
{
    private const int MaxDoorways = 1024;

    private readonly Dictionary<(ResPath Icon, string State, int Edges), Texture?> _faces = new();
    private readonly HashSet<(ResPath Icon, string State)> _glass = new();
    private readonly List<OwnedTexture> _owned = new();
    private readonly Dictionary<(RSI.State State, RsiDirection Direction), Box2?> _drawn = new();
    private readonly Dictionary<EntityUid, Box2> _doorways = new();

    private void ClearPictures()
    {
        foreach (var texture in _owned)
            texture.Dispose();

        Version++;
        _drawn.Clear();
        _doorways.Clear();
        ClearLayers();
        _owned.Clear();
        _faces.Clear();
        _glass.Clear();
    }

    /// <summary>
    /// The picture for one face of a wall. Edges says which ends of the face are open.
    /// </summary>
    public Texture? GetFace(EntityUid wall, int edges)
    {
        if (TryComp<View3DWallComponent>(wall, out var marked) && marked.SpriteIsFront)
            return TryComp<SpriteComponent>(wall, out var sprite) ? GetLive(sprite) : null;

        if (_view == null || !TryComp<IconComponent>(wall, out var icon))
            return null;

        var key = (icon.Icon.RsiPath, icon.Icon.RsiState, edges);
        if (!_faces.TryGetValue(key, out var face))
            _faces[key] = face = Build(icon.Icon, edges, _view.GeneratedFaces);

        return face;
    }

    /// <summary>
    /// True for a wall whose built face is glass in a frame.
    /// </summary>
    public bool IsGlass(EntityUid wall)
    {
        return GetFace(wall, 0) != null
            && TryComp<IconComponent>(wall, out var icon)
            && _glass.Contains((icon.Icon.RsiPath, icon.Icon.RsiState));
    }

    /// <summary>
    /// The frame an entity's sprite shows right now.
    /// </summary>
    public Texture? GetSpritePicture(EntityUid uid)
    {
        return TryComp<SpriteComponent>(uid, out var sprite) ? GetLive(sprite) : null;
    }

    private static Texture? GetLive(SpriteComponent sprite)
    {
        foreach (var other in sprite.AllLayers)
        {
            if (other is SpriteComponent.Layer { ActualState: { } state } layer)
                return state.GetFrame(RsiDirection.South, layer.AnimationFrame);
        }

        return null;
    }

    /// <summary>
    /// The frame a door shows right now and the part of it that is drawn, or null for anything that is not a door.
    /// </summary>
    public (Texture Picture, Box2 Part)? GetDoor(EntityUid uid)
    {
        if (!TryComp<DoorComponent>(uid, out var door)
            || TryComp<View3DWallComponent>(uid, out var marked) && marked.SpriteIsFront
            || !TryComp<SpriteComponent>(uid, out var sprite))
        {
            return null;
        }

        foreach (var other in sprite.AllLayers)
        {
            if (other is not SpriteComponent.Layer { ActualState: { } state, ActualRsi: { } rsi } layer)
                continue;

            if (!_doorways.TryGetValue(uid, out var part))
            {
                part = TryGetDrawn(rsi, state, out var drawn) ? drawn : new Box2(0f, 0f, 1f, 1f);
                if (door.State == DoorState.Closed)
                {
                    if (_doorways.Count >= MaxDoorways)
                        _doorways.Clear();

                    _doorways[uid] = part;
                }
            }

            return (state.GetFrame(RsiDirection.South, layer.AnimationFrame), part);
        }

        return null;
    }

    /// <summary>
    /// Finds the part of a picture that is not empty, as shares of the picture.
    /// </summary>
    public bool TryGetDrawn(
        RSI rsi, RSI.State state, out Box2 drawn, RsiDirection direction = RsiDirection.South)
    {
        if (!_drawn.TryGetValue((state, direction), out var known))
        {
            known = Measure(rsi, state, direction);
            _drawn[(state, direction)] = known;
        }

        drawn = known ?? default;
        return known != null;
    }

    private Box2? Measure(RSI rsi, RSI.State state, RsiDirection direction)
    {
        if (state.StateId.Name is not { } name
            || !TryRead(rsi.Path, name, out var pixels, out var size, direction: direction))
            return null;

        var empty = _view?.Sprites.EmptyBelowAlpha ?? 0f;
        var left = size.X;
        var right = -1;
        var top = size.Y;
        var bottom = -1;
        for (var y = 0; y < size.Y; y++)
        {
            for (var x = 0; x < size.X; x++)
            {
                if (pixels[y * size.X + x].A < empty)
                    continue;

                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }

        if (right < left || bottom < top)
            return null;

        return new Box2(
            left / (float) size.X,
            1f - (bottom + 1) / (float) size.Y,
            (right + 1) / (float) size.X,
            1f - top / (float) size.Y);
    }

    /// <summary>
    /// The art, state and frame an entity's sprite shows right now.
    /// </summary>
    public bool TryGetSpriteState(EntityUid uid, [NotNullWhen(true)] out RSI? art, out RSI.StateId state, out int frame)
    {
        art = null;
        state = default;
        frame = 0;
        if (!TryComp<SpriteComponent>(uid, out var sprite))
            return false;

        foreach (var other in sprite.AllLayers)
        {
            if (other is not SpriteComponent.Layer { ActualState: { } shown, ActualRsi: { } rsi } layer)
                continue;

            art = rsi;
            state = shown.StateId;
            frame = layer.AnimationFrame;
            return true;
        }

        return false;
    }

    private Texture Upload(Vector2i size, Rgba32[] pixels, string name)
    {
        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = false, WrapMode = TextureWrapMode.None },
            Srgb = true,
        };

        var texture = _clyde.CreateBlankTexture<Rgba32>(size, name, parameters);
        texture.SetSubImage<Rgba32>(Vector2i.Zero, size, pixels);
        _owned.Add(texture);
        return texture;
    }

    private bool TryRead(
        ResPath full,
        string name,
        [NotNullWhen(true)] out Color[]? pixels,
        out Vector2i size,
        int number = 0,
        RsiDirection direction = RsiDirection.South)
    {
        pixels = null;
        size = default;
        if (!_cache.TryGetResource<RSIResource>(full, out var resource)
            || !resource.RSI.TryGetState(name, out var state))
        {
            return false;
        }

        size = resource.RSI.Size;
        using (var sheet = Load(full / $"{name}.png"))
        {
            if (sheet != null)
            {
                var columns = Math.Max(sheet.Width / Math.Max(size.X, 1), 1);
                var place = number;
                for (var before = RsiDirection.South; before < direction; before++)
                    place += state.GetFrames(before).Length;

                pixels = Crop(sheet, place % columns * size.X, place / columns * size.Y, size);
                return pixels != null;
            }
        }

        using var atlas = Load(full.WithExtension("rsic"));
        if (atlas == null)
            return false;

        var corners = new List<Vector2i>();
        foreach (var other in resource.RSI)
        {
            foreach (var frame in other.GetFrames(RsiDirection.South))
                corners.Add(Corner(frame));
        }

        var corner = Corner(state.GetFrame(direction, number)) - Origin(corners);
        pixels = Crop(atlas, corner.X, corner.Y, size);
        return pixels != null;
    }
    /// <summary>
    /// The top left corner of an RSI's own block in the shared atlas.
    /// </summary>
    private static Vector2i Origin(List<Vector2i> corners)
    {
        var origin = corners[0];
        foreach (var corner in corners)
        {
            origin = Vector2i.ComponentMin(origin, corner);
        }

        return origin;
    }
    private static Vector2i Corner(Texture texture)
    {
        return texture is AtlasTexture atlas
            ? new Vector2i((int) atlas.SubRegion.Left, (int) atlas.SubRegion.Top)
            : Vector2i.Zero;
    }

    private Image<Rgba32>? Load(ResPath path)
    {
        if (!_resources.TryContentFileRead(path, out var stream))
            return null;

        using (stream)
            return SixLabors.ImageSharp.Image.Load<Rgba32>(stream);
    }

    private static Color[]? Crop(Image<Rgba32> image, int left, int top, Vector2i size)
    {
        if (left < 0 || top < 0 || left + size.X > image.Width || top + size.Y > image.Height)
            return null;

        var span = image.GetPixelSpan();
        var result = new Color[size.X * size.Y];
        for (var y = 0; y < size.Y; y++)
        {
            for (var x = 0; x < size.X; x++)
            {
                var p = span[(top + y) * image.Width + left + x];
                result[y * size.X + x] = new Color(p.R, p.G, p.B, p.A);
            }
        }

        return result;
    }
}
