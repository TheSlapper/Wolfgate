using System.Numerics;
using Content.Shared._WG.View3D;

namespace Content.Client._WG.View3D;

/// <summary>
/// A point on screen: its pixel, one over its distance for texture correction, and its depth.
/// </summary>
public readonly record struct View3DPoint(Vector2 Pixel, float InvW, float Z)
{
    /// <summary>
    /// False for a point behind the camera, which must not be drawn.
    /// </summary>
    public bool Valid => InvW > 0f;
}

/// <summary>
/// The 3D view's camera for one frame: turns world points into screen pixels and back.
/// </summary>
public struct View3DCamera
{
    private const float MinPitch = 10f;
    private const float MaxPitch = 80f;
    private const float MinFieldOfView = 1f;
    private const float MaxFieldOfView = 120f;
    private const float MinNearCut = 0.01f;
    private const float MaxNearCut = 0.9f;
    private const float DepthEdge = 0.999f;
    private const float Level = 0.0001f;
    private const float Horizon = 100000f;

    /// <summary>
    /// Perspective or Oblique, from the view settings.
    /// </summary>
    public View3DProjection Projection;

    /// <summary>
    /// Size of the picture in pixels.
    /// </summary>
    public Vector2 Size;

    /// <summary>
    /// The world point at the middle of the screen.
    /// </summary>
    public Vector3 Target;

    /// <summary>
    /// World direction that runs to the right on screen.
    /// </summary>
    public Vector3 Right;

    /// <summary>
    /// World direction along the ground that runs up the screen.
    /// </summary>
    public Vector3 Ahead;

    /// <summary>
    /// Direction the camera looks, Perspective only.
    /// </summary>
    public Vector3 Forward;

    /// <summary>
    /// Direction that runs up the screen as the camera sees it, Perspective only.
    /// </summary>
    public Vector3 Up;

    /// <summary>
    /// Where the camera is, Perspective only.
    /// </summary>
    public Vector3 Position;

    /// <summary>
    /// Screen pixels per tile at the middle of the screen.
    /// </summary>
    public float Scale;

    /// <summary>
    /// The view's heightScale: how tall one tile of height is drawn.
    /// </summary>
    public float Rise;

    /// <summary>
    /// Height is multiplied by this before projecting, so heightScale holds at the view's own pitch. It does not
    /// follow the player's tilt, so things keep their shape when the camera tilts.
    /// </summary>
    public float Lift;

    /// <summary>
    /// Distance to the screen plane in pixels, Perspective only.
    /// </summary>
    public float Focal;

    /// <summary>
    /// Nothing nearer the camera than this many tiles is drawn, Perspective only.
    /// </summary>
    public float Near;

    /// <summary>
    /// Tiles of depth the Oblique view can sort.
    /// </summary>
    public float Far;

    /// <summary>
    /// Makes the camera for this frame from the view settings and the player's eye. Height is how many tiles above
    /// the floor the point in the middle of the screen is, for a player who is off the ground. Tilt is how many
    /// degrees the player tilted the camera away from the view's own pitch.
    /// </summary>
    public static View3DCamera Create(
        View3DSettingsPrototype view, Vector2 focus, Angle rotation, Vector2 size, float scale, float height = 0f,
        float tilt = 0f)
    {
        var cos = (float) Math.Cos(rotation.Theta);
        var sin = (float) Math.Sin(rotation.Theta);

        var camera = new View3DCamera
        {
            Projection = view.Camera.Projection,
            Size = size,
            Target = new Vector3(focus, height),
            Right = new Vector3(cos, -sin, 0f),
            Ahead = new Vector3(sin, cos, 0f),
            Scale = scale,
            Rise = view.Camera.HeightScale,
            Lift = 1f,
            Far = MathF.Max(view.Camera.DepthRange, 1f),
        };

        if (view.Camera.Projection == View3DProjection.Oblique)
        {
            if (!view.Camera.SnapToPixels || scale <= 0f)
                return camera;

            var right = new Vector2(cos, -sin);
            var ahead = new Vector2(sin, cos);
            var across = MathF.Round(Vector2.Dot(focus, right) * scale) / scale;
            var along = MathF.Round(Vector2.Dot(focus, ahead) * scale) / scale;
            camera.Target = new Vector3(right * across + ahead * along, height);
            return camera;
        }

        var own = view.Camera.Pitch.GetValueOrDefault();
        var pitch = MathHelper.DegreesToRadians(Math.Clamp(own + tilt, MinPitch, MaxPitch));
        var untilted = MathHelper.DegreesToRadians(Math.Clamp(own, MinPitch, MaxPitch));
        var half = MathHelper.DegreesToRadians(Math.Clamp(view.Camera.FieldOfView.GetValueOrDefault(),
            MinFieldOfView, MaxFieldOfView)) / 2f;
        camera.Forward = camera.Ahead * MathF.Cos(pitch) - Vector3.UnitZ * MathF.Sin(pitch);
        camera.Up = camera.Ahead * MathF.Sin(pitch) + Vector3.UnitZ * MathF.Cos(pitch);
        camera.Focal = size.Y / 2f / MathF.Tan(half);
        camera.Lift = view.Camera.HeightScale > 0f ? view.Camera.HeightScale / MathF.Cos(untilted) : 1f;

        var distance = camera.Focal / scale;
        camera.Position = new Vector3(focus, height * camera.Lift) - camera.Forward * distance;
        camera.Near = distance * Math.Clamp(view.Camera.NearCut, MinNearCut, MaxNearCut);
        return camera;
    }

    /// <summary>
    /// Where a world point (x, y, height in tiles) lands on screen.
    /// </summary>
    public readonly View3DPoint Project(Vector3 point)
    {
        if (Projection == View3DProjection.Oblique)
        {
            var offset = point - Target;
            var across = Vector3.Dot(offset, Right);
            var along = Vector3.Dot(offset, Ahead);
            var flat = new Vector2(Size.X / 2f + across * Scale, Size.Y / 2f - (along + offset.Z * Rise) * Scale);
            return new View3DPoint(flat, 1f, Math.Clamp((along * Rise - point.Z) / Far, -DepthEdge, DepthEdge));
        }

        var from = new Vector3(point.X, point.Y, point.Z * Lift) - Position;
        var depth = Vector3.Dot(from, Forward);
        if (depth < Near)
            return default;

        var inv = 1f / depth;
        var pixel = new Vector2(
            Size.X / 2f + Vector3.Dot(from, Right) * inv * Focal,
            Size.Y / 2f - Vector3.Dot(from, Up) * inv * Focal);
        return new View3DPoint(pixel, inv, 1f - 2f * Near * inv);
    }

    /// <summary>
    /// True when four screen points all lie past the same edge of the screen, so nothing between them can show.
    /// </summary>
    public readonly bool Misses(in View3DPoint a, in View3DPoint b, in View3DPoint c, in View3DPoint d)
    {
        return a.Pixel.X < 0f && b.Pixel.X < 0f && c.Pixel.X < 0f && d.Pixel.X < 0f
            || a.Pixel.Y < 0f && b.Pixel.Y < 0f && c.Pixel.Y < 0f && d.Pixel.Y < 0f
            || a.Pixel.X > Size.X && b.Pixel.X > Size.X && c.Pixel.X > Size.X && d.Pixel.X > Size.X
            || a.Pixel.Y > Size.Y && b.Pixel.Y > Size.Y && c.Pixel.Y > Size.Y && d.Pixel.Y > Size.Y;
    }

    /// <summary>
    /// The direction, one tile long, that runs across a line on screen: up for a line that runs to the right. A flat
    /// picture laid along the line and this direction faces the camera.
    /// </summary>
    public readonly Vector3 Across(Vector3 point, Vector3 way)
    {
        if (Projection == View3DProjection.Oblique)
        {
            var up = Vector3.Dot(way, Ahead) + way.Z * Rise;
            var turned = Ahead * Vector3.Dot(way, Right) - Right * up;
            return turned.LengthSquared() > Level ? Vector3.Normalize(turned) : Right;
        }

        var from = new Vector3(point.X, point.Y, point.Z * Lift) - Position;
        var across = Vector3.Cross(new Vector3(way.X, way.Y, way.Z * Lift), from);
        if (across.LengthSquared() <= Level)
            return Right;

        across = Vector3.Normalize(across);
        across.Z /= Lift;
        return across;
    }

    /// <summary>
    /// The world spot at a given height that a screen pixel shows, kept within range tiles of the target.
    /// </summary>
    public readonly Vector2 Ground(Vector2 pixel, float height, float range)
    {
        var centre = new Vector2(Target.X, Target.Y);
        Vector2 hit;

        if (Projection == View3DProjection.Oblique)
        {
            var across = (pixel.X - Size.X / 2f) / Scale;
            var along = (Size.Y / 2f - pixel.Y) / Scale - (height - Target.Z) * Rise;
            hit = centre + new Vector2(Right.X, Right.Y) * across + new Vector2(Ahead.X, Ahead.Y) * along;
        }
        else
        {
            var ray = Right * ((pixel.X - Size.X / 2f) / Focal) + Up * ((Size.Y / 2f - pixel.Y) / Focal) + Forward;
            var reach = ray.Z < -Level ? (Position.Z - height * Lift) / -ray.Z : Horizon;
            var end = Position + ray * reach;
            hit = new Vector2(end.X, end.Y);
        }

        var away = hit - centre;
        var length = away.Length();
        return length > range ? centre + away * (range / length) : hit;
    }
}
