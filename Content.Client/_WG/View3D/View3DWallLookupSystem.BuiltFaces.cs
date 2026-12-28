using Content.Shared._WG.View3D;
using Robust.Client.Graphics;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using Robust.Shared.Utility;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._WG.View3D;

public sealed partial class View3DWallLookupSystem
{
    private const float RedWeight = 0.2126f;
    private const float GreenWeight = 0.7152f;
    private const float BlueWeight = 0.0722f;

    private Texture? Build(SpriteSpecifier.Rsi source, int edges, View3DGeneratedFaceSettings style)
    {
        if (!TryRead(SpriteSpecifierSerializer.TextureRoot / source.RsiPath, source.RsiState, out var pixels,
            out var size))
            return null;

        var w = size.X;
        var h = size.Y;
        Sample(pixels, w, h, style, out var centre, out var rimLuminance, out var rimColor);

        var glass = centre.A < style.GlassBelowAlpha;
        var mode = style.RowsFrom;
        if (mode == View3DFaceRows.Auto)
            mode = !glass && Luminance(centre) < rimLuminance * style.DarkCentreRatio
                ? View3DFaceRows.Bottom : View3DFaceRows.Middle;

        int start;
        int end;
        if (mode == View3DFaceRows.Bottom)
        {
            start = Math.Clamp(h - style.BottomRows, 0, h - 1);
            end = h;
        }
        else
        {
            start = Math.Clamp((int) (style.MiddleFrom * h), 0, h - 1);
            end = Math.Clamp((int) (style.MiddleTo * h), start + 1, h);
        }

        var band = end - start;
        var output = new Rgba32[w * h];

        for (var y = 0; y < h; y++)
        {
            var sourceRow = start + y % band;
            var rowShade = style.Brightness * MathHelper.Lerp(
                1f, style.BottomBrightness, h > 1 ? y / (float) (h - 1) : 0f);
            for (var x = 0; x < w; x++)
            {
                var c = glass ? GlassPixel(style, centre, rimColor, x, y, w, h) : pixels[sourceRow * w + x];
                var shade = rowShade;
                if ((edges & OpenLeft) != 0 && x < style.EndColumns)
                    shade *= style.EndBrightness;
                if ((edges & OpenRight) != 0 && x >= w - style.EndColumns)
                    shade *= style.EndBrightness;

                var r = c.R * shade;
                var g = c.G * shade;
                var b = c.B * shade;
                if (y < style.TopLineRows && c.A > 0)
                {
                    r = MathHelper.Lerp(r, style.TopLineColor.R, style.TopLineColor.A);
                    g = MathHelper.Lerp(g, style.TopLineColor.G, style.TopLineColor.A);
                    b = MathHelper.Lerp(b, style.TopLineColor.B, style.TopLineColor.A);
                }

                output[y * w + x] = new Rgba32(r, g, b, c.A);
            }
        }

        if (glass)
            _glass.Add((source.RsiPath, source.RsiState));

        return Upload(size, output, $"built-face-{source.RsiPath}-{source.RsiState}-{edges}");
    }

    private static float Luminance(Color c)
    {
        return RedWeight * c.R + GreenWeight * c.G + BlueWeight * c.B;
    }

    private static void Sample(
        Color[] pixels, int w, int h, View3DGeneratedFaceSettings style, out Color centre, out float rimLuminance,
        out Color rimColor)
    {
        var rim = Math.Max(1, (int) (w * style.RimShare));
        var insetX = (int) (w * style.CentreInset);
        var insetY = (int) (h * style.CentreInset);
        float cr = 0, cg = 0, cb = 0, ca = 0, rr = 0, rg = 0, rb = 0;
        var centreCount = 0;
        var rimCount = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var c = pixels[y * w + x];
                var onRim = x < rim || y < rim || x >= w - rim || y >= h - rim;
                var inCentre = x >= insetX && x < w - insetX && y >= insetY && y < h - insetY;
                if (inCentre)
                {
                    cr += c.R * c.A;
                    cg += c.G * c.A;
                    cb += c.B * c.A;
                    ca += c.A;
                    centreCount++;
                }
                else if (onRim && c.A > style.RimAboveAlpha)
                {
                    rr += c.R;
                    rg += c.G;
                    rb += c.B;
                    rimCount++;
                }
            }
        }

        var alpha = centreCount > 0 ? ca / centreCount : 1f;
        centre = ca > 0 ? new Color(cr / ca, cg / ca, cb / ca, alpha) : new Color(0f, 0f, 0f, alpha);
        rimColor = rimCount > 0 ? new Color(rr / rimCount, rg / rimCount, rb / rimCount) : centre.WithAlpha(1f);
        rimLuminance = Luminance(rimColor);
    }

    private static Color GlassPixel(
        View3DGeneratedFaceSettings style, Color glass, Color frame, int x, int y, int w, int h)
    {
        if (y < style.GlassFrameRows || y >= h - style.GlassFrameRows)
            return frame;

        var t = (y - style.GlassFrameRows) / (float) Math.Max(1, h - 2 * style.GlassFrameRows - 1);
        var lift = style.GlassShine * (1f - t);
        if ((x + y) % Math.Max(style.GlassShineEvery, 1) < style.GlassShineWidth)
            lift += style.GlassShine;

        return new Color(
            Math.Min(1f, glass.R + lift),
            Math.Min(1f, glass.G + lift),
            Math.Min(1f, glass.B + lift),
            Math.Max(glass.A, style.GlassMinAlpha));
    }
}
