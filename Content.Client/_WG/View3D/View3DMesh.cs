using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client._WG.View3D;

/// <summary>
/// Collects the flat faces of one frame, grouped by picture, and draws them.
/// </summary>
public sealed class View3DMesh
{
    /// <summary>
    /// The player's own floor picture, never thinned. Where it has no floor the levels below show through, or black
    /// where the light picture says the spot is out of sight. Pass FullBright to leave out that check.
    /// </summary>
    public const float Floor = 0f;

    /// <summary>
    /// A wall face or upper floor: pixels under half alpha are holes.
    /// </summary>
    public const float Solid = 1f;

    /// <summary>
    /// Window glass: only the half-clear pixels of a wall face, blended over what is behind.
    /// </summary>
    public const float Glass = 2f;

    /// <summary>
    /// A face of a View3DShape: like Solid, and hidden where no light reaches.
    /// </summary>
    public const float Shape = 3f;

    /// <summary>
    /// A flat sprite stood up: like Shape, plus its unshaded layers glow.
    /// </summary>
    public const float Card = 4f;

    /// <summary>
    /// A stood-up sprite that is part see-through: this number plus its alpha times FadeSpan.
    /// </summary>
    public const float Faded = 5f;

    /// <summary>
    /// The top or a side of a low block: like Card, but never thinned out in front of the player.
    /// </summary>
    public const float Block = 6.25f;

    /// <summary>
    /// A face that gives off light, such as a light: like Shape, but drawn at the picture's own brightness however
    /// dark it is there. It is still hidden where no light reaches, which is how things out of sight are hidden.
    /// </summary>
    public const float Lit = 7f;

    /// <summary>
    /// The half-clear pixels of a stood-up sprite's unshaded layers, such as a halo or a force field, blended over
    /// what is behind: this number plus the sprite's alpha times FadeSpan.
    /// </summary>
    public const float SoftGlow = 8f;

    /// <summary>
    /// The see-through pixels of a standing sprite, such as the game's outline round the thing under the mouse.
    /// </summary>
    public const float Rim = 10f;

    /// <summary>
    /// The shade given to a Rim face that is an outline: drawn at full strength wherever any light reaches.
    /// </summary>
    public const float OutlineShade = 0f;

    /// <summary>
    /// Room left above Faded and SoftGlow for the alpha, kept under 1 so the number stays one kind.
    /// </summary>
    public const float FadeSpan = 0.9f;

    /// <summary>
    /// A sprite with at least this alpha is drawn as a plain Card.
    /// </summary>
    public const float Opaque = 0.999f;

    /// <summary>
    /// Passed as a light position to draw a face at full brightness.
    /// </summary>
    public static readonly Vector2 FullBright = new(-1000f, -1000f);

    /// <summary>
    /// The part of a picture that means all of it.
    /// </summary>
    public static readonly Box2 Whole = new(0f, 0f, 1f, 1f);

    private const int MaxQuads = 13000;
    private const int MaxBatches = 96;
    private const int Corners = 4;
    private const int IndicesPerQuad = 6;

    private const int MostCorners = MaxQuads * Corners;

    private const int MostNumbers = MaxQuads * IndicesPerQuad;
    private static readonly int[] TwoTriangles = { 0, 1, 2, 0, 2, 3 };

    /// <summary>
    /// How many pixels a picture taken from a sheet is cut in at each edge, so its neighbour never shows.
    /// </summary>
    private const float Inset = 0.02f;

    /// <summary>
    /// The faces that share one picture, as one draw call. Once it is full, the rest go in Next.
    /// </summary>
    private sealed class Batch
    {
        public DrawVertexUV2DColor[] Vertices = new DrawVertexUV2DColor[64 * Corners];
        public ushort[] Indices = new ushort[64 * IndicesPerQuad];
        public int Used;
        public int Numbers;
        public Batch? Next;
    }

    private readonly Dictionary<Texture, Batch> _batches = new();

    /// <summary>
    /// Height in tiles added to every face, used to lift an upper floor.
    /// </summary>
    public float Base;

    /// <summary>
    /// Empties the mesh for a new frame.
    /// </summary>
    public void Clear()
    {
        if (_batches.Count > MaxBatches)
        {
            _batches.Clear();
            return;
        }

        foreach (var first in _batches.Values)
        {
            for (var batch = first; batch != null; batch = batch.Next)
            {
                batch.Used = 0;
                batch.Numbers = 0;
            }
        }
    }

    /// <summary>
    /// Adds one face: a picture, or part of one, stretched between four world corners.
    /// </summary>
    public void Quad(
        Texture texture,
        in View3DCamera camera,
        Vector3 bottomLeft,
        Vector3 bottomRight,
        Vector3 topRight,
        Vector3 topLeft,
        Box2 part,
        Vector2 lightLeft,
        Vector2 lightRight,
        float shade,
        float kind,
        float bias = 0f,
        bool oneSided = false,
        bool mirrored = false)
    {
        var lift = new Vector3(0f, 0f, Base);
        var a = camera.Project(bottomLeft + lift);
        var b = camera.Project(bottomRight + lift);
        var c = camera.Project(topRight + lift);
        var d = camera.Project(topLeft + lift);
        if (!a.Valid || !b.Valid || !c.Valid || !d.Valid || camera.Misses(a, b, c, d))
            return;

        if (oneSided)
        {
            var across = b.Pixel - a.Pixel;
            var up = d.Pixel - a.Pixel;
            if (across.X * up.Y - across.Y * up.X > 0f)
                return;
        }

        var whole = Whole;
        if (texture is AtlasTexture atlas)
        {
            var region = atlas.SubRegion;
            Vector2 full = atlas.SourceTexture.Size;
            whole = new Box2(
                (region.Left + Inset) / full.X,
                1f - (region.Bottom - Inset) / full.Y,
                (region.Right - Inset) / full.X,
                1f - (region.Top + Inset) / full.Y);
            texture = atlas.SourceTexture;
        }

        var left = MathHelper.Lerp(whole.Left, whole.Right, mirrored ? part.Right : part.Left);
        var right = MathHelper.Lerp(whole.Left, whole.Right, mirrored ? part.Left : part.Right);
        var bottom = MathHelper.Lerp(whole.Bottom, whole.Top, part.Bottom);
        var top = MathHelper.Lerp(whole.Bottom, whole.Top, part.Top);

        Append(
            texture,
            Vertex(a, new Vector2(left, bottom), lightLeft, shade, kind, bias),
            Vertex(b, new Vector2(right, bottom), lightRight, shade, kind, bias),
            Vertex(c, new Vector2(right, top), lightRight, shade, kind, bias),
            Vertex(d, new Vector2(left, top), lightLeft, shade, kind, bias));
    }

    private void Append(
        Texture texture, DrawVertexUV2DColor a, DrawVertexUV2DColor b, DrawVertexUV2DColor c, DrawVertexUV2DColor d)
    {
        var batch = Room(texture, Corners, IndicesPerQuad);
        var first = batch.Used;
        batch.Vertices[first] = a;
        batch.Vertices[first + 1] = b;
        batch.Vertices[first + 2] = c;
        batch.Vertices[first + 3] = d;

        for (var corner = 0; corner < IndicesPerQuad; corner++)
            batch.Indices[batch.Numbers + corner] = (ushort) (first + TwoTriangles[corner]);

        batch.Used += Corners;
        batch.Numbers += IndicesPerQuad;
    }

    /// <summary>
    /// The draw call of a picture that still has room for this many corners and corner numbers.
    /// </summary>
    private Batch Room(Texture texture, int corners, int numbers)
    {
        if (!_batches.TryGetValue(texture, out var batch))
        {
            batch = new Batch();
            _batches[texture] = batch;
        }

        while (batch.Used + corners > MostCorners || batch.Numbers + numbers > MostNumbers)
        {
            batch.Next ??= new Batch();
            batch = batch.Next;
        }

        if (batch.Used + corners > batch.Vertices.Length)
            Array.Resize(ref batch.Vertices, Math.Max(batch.Vertices.Length * 2, batch.Used + corners));

        if (batch.Numbers + numbers > batch.Indices.Length)
            Array.Resize(ref batch.Indices, Math.Max(batch.Indices.Length * 2, batch.Numbers + numbers));

        return batch;
    }

    private static DrawVertexUV2DColor Vertex(
        View3DPoint point, Vector2 uv, Vector2 light, float shade, float kind, float bias)
    {
        return new DrawVertexUV2DColor
        {
            Position = point.Pixel,
            UV = uv * point.InvW,
            UV2 = new Vector2(point.InvW, point.Z - bias),
            Color = new Color(light.X, light.Y, shade, kind),
        };
    }

    /// <summary>
    /// Draws every face added since Clear.
    /// </summary>
    public void Draw(DrawingHandleScreen handle)
    {
        foreach (var (texture, first) in _batches)
        {
            for (var batch = first; batch != null; batch = batch.Next)
            {
                if (batch.Numbers == 0)
                    continue;

                handle.DrawPrimitives(
                    DrawPrimitiveTopology.TriangleList,
                    texture,
                    batch.Indices.AsSpan(0, batch.Numbers),
                    batch.Vertices.AsSpan(0, batch.Used));
            }
        }
    }
}
