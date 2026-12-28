using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared._WG.View3D;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations;

namespace Content.Client._WG.View3D;

/// <summary>
/// Turns the View3DShape component of an entity prototype into faces and places them in the world.
/// </summary>
public sealed partial class View3DShapeSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _cache = default!;
    [Dependency] private View3DWallLookupSystem _lookup = default!;

    private const float HalfTile = EyeManager.PixelsPerMeter / 2f;
    private const float Slack = 0.5f;

    private readonly Dictionary<string, Shape?> _shapes = new();
    private EntityQuery<View3DShapeComponent> _shaped;

    private readonly List<Quad> _quads = new();

    /// <summary>
    /// One picture of a shape: which part of the texture, its size in art pixels, which way it faces and where it sits.
    /// </summary>
    public readonly record struct Face(
        Texture Picture, Box2 Part, Vector2 Size, View3DShapeLie Lies, Vector3 At, float Lean, bool Mirrored, RSI Art,
        RSI.StateId State);

    /// <summary>
    /// A face placed in the world, ready to draw. The light points are world positions where its light is read.
    /// </summary>
    public readonly record struct Quad(
        Texture Picture,
        Vector3 A,
        Vector3 B,
        Vector3 C,
        Vector3 D,
        Box2 Part,
        Vector2 LightLeft,
        Vector2 LightRight,
        float Shade,
        bool Mirrored,
        RSI Art,
        RSI.StateId State);

    /// <summary>
    /// A shape worked out once from an entity prototype's View3DShape component.
    /// </summary>
    public sealed class Shape
    {
        /// <summary>
        /// Every face of the shape, ready to place.
        /// </summary>
        public readonly List<Face> Faces = new();

        /// <summary>
        /// What the shape is pushed up against, from its YAML.
        /// </summary>
        public View3DShapeAgainst Against;

        /// <summary>
        /// Height in art pixels that small things rest on, or null when nothing rests on it.
        /// </summary>
        public float? Surface;

        /// <summary>
        /// How many storeys the shape is stretched to span, or null for its drawn height.
        /// </summary>
        public float? Storeys;

        /// <summary>
        /// The shape's drawn height in art pixels.
        /// </summary>
        public float Tall;
    }

    public override void Initialize()
    {
        base.Initialize();
        _shaped = GetEntityQuery<View3DShapeComponent>();
        _prototypes.PrototypesReloaded += OnPrototypesReloaded;
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _prototypes.PrototypesReloaded -= OnPrototypesReloaded;
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<EntityPrototype>())
            _shapes.Clear();
    }

    /// <summary>
    /// The shape of an entity, or false when it has none. Read from the entity's prototype so a saved YAML edit
    /// shows on every such entity at once.
    /// </summary>
    public bool TryGet(EntityUid uid, [NotNullWhen(true)] out Shape? shape)
    {
        shape = null;
        if (!_shaped.HasComp(uid) || MetaData(uid).EntityPrototype is not { } entity)
            return false;

        if (!_shapes.TryGetValue(entity.ID, out shape))
        {
            shape = entity.TryComp<View3DShapeComponent>(out var written, EntityManager.ComponentFactory)
                ? Resolve(entity.ID, written)
                : null;
            _shapes[entity.ID] = shape;
        }

        return shape != null;
    }

    private Shape? Resolve(string entity, View3DShapeComponent written)
    {
        if (!_cache.TryGetResource<RSIResource>(SpriteSpecifierSerializer.TextureRoot / written.Sprite,
            out var resource))
        {
            Log.Error($"View3DShape on {entity}: sprite {written.Sprite} was not found.");
            return null;
        }

        var rsi = resource.RSI;
        var shape = new Shape { Storeys = written.Storeys, Against = written.Against };
        var back = written.Against == View3DShapeAgainst.Back ? -HalfTile : 0f;
        float? surface = null;

        if (written.Box is { } box
            && TryFace(entity, written, rsi, box.Front, View3DShapeLie.Front, default, 0f, false, out var front)
            && TryFace(entity, written, rsi, box.Top, View3DShapeLie.Flat, default, 0f, false, out var top))
        {
            var wide = front.Size.X;
            var tall = front.Size.Y;
            var deep = top.Size.Y;
            var middle = written.Against == View3DShapeAgainst.Back ? back + deep / 2f : 0f;
            surface = tall;

            shape.Faces.Add(front with { At = new Vector3(0f, middle + deep / 2f, 0f) });
            shape.Faces.Add(top with { At = new Vector3(0f, middle, tall) });

            if (TryFace(entity, written, rsi, box.Back ?? box.Front, View3DShapeLie.Back, new Vector3(0f,
                middle - deep / 2f, 0f), 0f, false, out var rear))
                shape.Faces.Add(rear);

            if (box.Side != null)
            {
                if (TryFace(entity, written, rsi, box.Side, View3DShapeLie.Left, new Vector3(-wide / 2f, middle,
                    0f), 0f, false, out var left))
                    shape.Faces.Add(left);

                if (TryFace(entity, written, rsi, box.Side, View3DShapeLie.Right, new Vector3(wide / 2f, middle,
                    0f), 0f, true, out var right))
                    shape.Faces.Add(right);
            }
        }

        foreach (var (name, panel) in written.Panels)
        {
            var at = new Vector3(panel.At.Right, panel.At.Out + back, panel.At.Up);
            if (!TryFace(entity, written, rsi, panel.State, panel.Lies, at, panel.Lean, panel.Flip, out var face))
                continue;

            var step = new Vector3(panel.Step.Right, panel.Step.Out, panel.Step.Up);
            var last = face;
            for (var index = 0; index < Math.Max(panel.Repeat, 1); index++)
            {
                last = face with { At = at + step * index };
                shape.Faces.Add(last);
            }

            if (written.Against != View3DShapeAgainst.Wall && (!Fits(face) || !Fits(last)))
                Log.Warning(
                    $"View3DShape on {entity}: panel {name} reaches off its tile. Move it with 'at' or draw it narrower.");
        }

        foreach (var face in shape.Faces)
        {
            var reach = face.Lies == View3DShapeLie.Flat ? face.At.Z : face.At.Z + Upright(face);
            shape.Tall = MathF.Max(shape.Tall, reach);
        }

        shape.Surface = written.Surface ?? surface;
        if (shape.Faces.Count > 0)
            return shape;

        Log.Error($"View3DShape on {entity}: it has no usable 'box' and no usable 'panels', so nothing is drawn.");
        return null;
    }

    private bool TryFace(
        string entity,
        View3DShapeComponent written,
        RSI rsi,
        string state,
        View3DShapeLie lies,
        Vector3 at,
        float lean,
        bool flip,
        out Face face)
    {
        face = default;
        if (!rsi.TryGetState(state, out var found))
        {
            Log.Error($"View3DShape on {entity}: there is no state '{state}' in {written.Sprite}.");
            return false;
        }

        if (!_lookup.TryGetDrawn(rsi, found, out var drawn))
        {
            Log.Error($"View3DShape on {entity}: the picture '{state}' in {written.Sprite} is empty.");
            return false;
        }

        var size = new Vector2(drawn.Width * rsi.Size.X, drawn.Height * rsi.Size.Y);
        face = new Face(found.Frame0, drawn, size, lies, at, lean, flip, rsi, found.StateId);
        return true;
    }

    private static bool Fits(Face face)
    {
        var half = face.Size.X / 2f;
        var limit = HalfTile + Slack;
        return face.Lies switch
        {
            View3DShapeLie.Front or View3DShapeLie.Back => MathF.Abs(face.At.X) + half <= limit
                && MathF.Abs(face.At.Y) <= limit,
            View3DShapeLie.Left or View3DShapeLie.Right => MathF.Abs(face.At.Y) + half <= limit
                && MathF.Abs(face.At.X) <= limit,
            _ => MathF.Abs(face.At.X) + half <= limit && MathF.Abs(face.At.Y) + face.Size.Y / 2f <= limit,
        };
    }

    /// <summary>
    /// Draws a free-standing shape at an entity's position, turned in quarter turns with the entity.
    /// </summary>
    public void Add(
        Shape shape,
        in View3DCamera camera,
        View3DSettingsPrototype view,
        View3DGround ground,
        View3DMesh mesh,
        Vector2 position,
        Angle rotation,
        float tile,
        float storey,
        bool lit,
        EntityUid uid,
        View3DPicker? picker,
        Angle frame = default)
    {
        var turn = frame + (rotation - frame).GetCardinalDir().ToAngle();
        var right = turn.RotateVec(Vector2.UnitX);
        var front = turn.RotateVec(-Vector2.UnitY);
        var unit = tile / EyeManager.PixelsPerMeter;
        var rise = shape.Storeys is { } storeys && shape.Tall > 0f
            ? storeys * storey / shape.Tall
            : unit;

        _quads.Clear();
        Lay(shape, position, right, front, unit, rise, tile, new Vector2(camera.Ahead.X, camera.Ahead.Y), view, _quads);
        foreach (var quad in _quads)
        {
            mesh.Quad(
                quad.Picture,
                camera,
                quad.A,
                quad.B,
                quad.C,
                quad.D,
                quad.Part,
                lit ? ground.Uv(quad.LightLeft) : View3DMesh.FullBright,
                lit ? ground.Uv(quad.LightRight) : View3DMesh.FullBright,
                quad.Shade,
                View3DMesh.Shape,
                0f,
                true,
                quad.Mirrored);
            picker?.Add(Piece(uid, quad, position), camera, quad.A, quad.B, quad.C, quad.D, true);
        }
    }

    /// <summary>
    /// The pick record for one placed face of a shape. Foot is the floor point a click on it means.
    /// </summary>
    public static View3DPiece Piece(EntityUid uid, in Quad quad, Vector2 foot)
    {
        return new View3DPiece
        {
            Uid = uid,
            Kind = View3DPieceKind.Panel,
            FootLeft = foot,
            FootRight = foot,
            Rsi = quad.Art,
            State = quad.State,
            Part = quad.Part,
            Mirrored = quad.Mirrored,
        };
    }

    /// <summary>
    /// Works out where each face of a shape goes in the world and adds it to a list, without drawing anything.
    /// Origin is the point the shape's positions are measured from, unit is the world length of one art pixel
    /// along the floor and rise is the world height of one art pixel.
    /// </summary>
    public void Lay(
        Shape shape,
        Vector2 origin,
        Vector2 right,
        Vector2 front,
        float unit,
        float rise,
        float tile,
        Vector2 ahead,
        View3DSettingsPrototype view,
        List<Quad> into)
    {
        foreach (var face in shape.Faces)
        {
            var wide = face.Size.X * unit;
            var centre = origin + right * (face.At.X * unit) + front * (face.At.Y * unit);
            var low = face.At.Z * rise;

            if (face.Lies == View3DShapeLie.Flat)
            {
                var deep = face.Size.Y * unit;
                var nearLeft = centre - right * (wide / 2f) + front * (deep / 2f);
                var nearRight = nearLeft + right * wide;
                into.Add(new Quad(
                    face.Picture,
                    new Vector3(nearLeft, low),
                    new Vector3(nearRight, low),
                    new Vector3(nearRight - front * deep, low),
                    new Vector3(nearLeft - front * deep, low),
                    face.Part,
                    centre,
                    centre,
                    1f,
                    face.Mirrored,
                    face.Art,
                    face.State));
                continue;
            }

            var (across, outward) = face.Lies switch
            {
                View3DShapeLie.Back => (-right, -front),
                View3DShapeLie.Left => (front, -right),
                View3DShapeLie.Right => (-front, right),
                _ => (right, front),
            };

            var from = centre - across * (wide / 2f);
            var to = centre + across * (wide / 2f);
            var lean = outward * (-face.Lean * unit);
            var tall = Upright(face) * rise;
            var facing = Vector2.Dot(outward, ahead);
            var shade = facing < -view.Shading.FacingTurn ? 1f
                : facing > view.Shading.FacingTurn ? view.Shading.Away
                : view.Shading.Side;
            var reach = outward * (view.Shading.LightReach * tile);
            into.Add(new Quad(
                face.Picture,
                new Vector3(from, low),
                new Vector3(to, low),
                new Vector3(to + lean, low + tall),
                new Vector3(from + lean, low + tall),
                face.Part,
                from + reach,
                to + reach,
                shade,
                face.Mirrored,
                face.Art,
                face.State));
        }
    }

    private static float Upright(Face face)
    {
        return MathF.Sqrt(MathF.Max(face.Size.Y * face.Size.Y - face.Lean * face.Lean, 0f));
    }
}
