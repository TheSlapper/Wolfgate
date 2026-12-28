using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.View3D;
using Content.Shared.Movement.Components;
using Content.Shared.Projectiles;
using Content.Shared.Stealth;
using Content.Shared.Stealth.Components;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Shared.Graphics;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Client._WG.View3D;

/// <summary>
/// What an entity's own state changes about its card: the part of its sprite offset that is really height, how high
/// it is off the floor in tiles, how solid it is, the colour laid over it, and whether it is cloaked. Way is the
/// direction a shot flies in, or null for a sprite that stands, and Turn is how its picture is turned from that way.
/// </summary>
public readonly record struct View3DCardLook(
    Vector2 Slide, float Height, float Opacity, Color Paint, bool Cloaked, Vector2? Way, Angle Turn);

/// <summary>
/// Reads how high, how solid and what colour a stood-up sprite is from the components the game already has for that.
/// Anything new that should change every card belongs in <see cref="Read"/>.
/// </summary>
public sealed partial class View3DCardLookSystem : EntitySystem
{
    /// <summary>
    /// Closest to zero a lowest visibility may be, so nothing is divided by zero.
    /// </summary>
    private const float LeastHidden = -0.001f;

    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SharedStealthSystem _stealth = default!;
    [Dependency] private EntityQuery<CEZPhysicsComponent> _raised = default!;
    [Dependency] private EntityQuery<ContentEyeComponent> _contentEyes = default!;
    [Dependency] private EntityQuery<EyeComponent> _eyes = default!;
    [Dependency] private EntityQuery<StealthComponent> _cloaks = default!;
    [Dependency] private EntityQuery<ProjectileComponent> _shots = default!;
    [Dependency] private EntityQuery<PhysicsComponent> _bodies = default!;

    /// <summary>
    /// Works out the look of one entity's card for this frame.
    /// </summary>
    public View3DCardLook Read(EntityUid uid, SpriteComponent sprite, Angle rotation, View3DSettingsPrototype view)
    {
        var slide = Vector2.Zero;
        var height = 0f;
        if (_raised.TryComp(uid, out var air) && air.LocalPosition > 0f)
        {
            var up = sprite.NoRotation ? Vector2.UnitY : (-rotation).RotateVec(Vector2.UnitY);
            var moved = Vector2.Dot(sprite.Offset - air.SpriteOffsetDefault, up);
            slide = up * moved;
            height = air.LocalPosition * (view.Walls.StoreyHeight - CESharedZLevelsSystem.ZLevelOffset) + moved;
        }

        Vector2? way = null;
        var turn = Angle.Zero;
        if (_shots.TryComp(uid, out var shot)
            && _bodies.TryComp(uid, out var body)
            && body.BodyStatus == BodyStatus.InAir
            && body.LinearVelocity != Vector2.Zero)
        {
            var flown = Vector2.Normalize(body.LinearVelocity);
            way = flown;
            turn = rotation - flown.ToAngle();
            height += view.Flying.Height;
            if (shot.Shooter is { } shooter && !Deleted(shooter) && Transform(shooter).MapUid == Transform(uid).MapUid)
                height += Raised(shooter, view);
        }

        if (_cloaks.TryComp(uid, out var cloak) && cloak.Enabled)
            return new View3DCardLook(slide, height, Cloaked(uid, cloak, view.Stealth), Color.White, true, way, turn);

        var color = sprite.Color;
        return new View3DCardLook(slide, height, Math.Clamp(color.A, 0f, 1f), color.WithAlpha(1f), false, way, turn);
    }

    /// <summary>
    /// How many tiles off its level's floor an entity is, 0 unless it is flying or falling.
    /// </summary>
    public float Raised(EntityUid uid, View3DSettingsPrototype view)
    {
        return _raised.TryComp(uid, out var air) ? MathF.Max(air.LocalPosition, 0f) * view.Walls.StoreyHeight : 0f;
    }

    /// <summary>
    /// How high in tiles the camera rides with the player's own body. Gives back the part of the eye's offset that
    /// stands for that height in the flat view, which must be taken off the point the camera looks at.
    /// </summary>
    public float ViewHeight(IEye eye, View3DSettingsPrototype view, out Vector2 slide)
    {
        slide = Vector2.Zero;
        if (_player.LocalEntity is not { } self
            || !_contentEyes.HasComp(self)
            || !_eyes.TryComp(self, out var seeing)
            || !ReferenceEquals(seeing.Eye, eye)
            || !_raised.TryComp(self, out var air)
            || air.LocalPosition <= 0f)
        {
            return 0f;
        }

        slide = (-eye.Rotation).RotateVec(new Vector2(0f, air.LocalPosition * CESharedZLevelsSystem.ZLevelOffset));
        return seeing.Target == null ? air.LocalPosition * view.Walls.StoreyHeight : 0f;
    }

    private float Cloaked(EntityUid uid, StealthComponent cloak, View3DStealthSettings settings)
    {
        var shown = _stealth.GetVisibility(uid, cloak);
        var opacity = shown >= 0f
            ? MathHelper.Lerp(settings.Shimmer, 1f, MathF.Min(shown, 1f))
            : settings.Shimmer * Math.Clamp(1f - shown / MathF.Min(cloak.MinVisibility, LeastHidden), 0f, 1f);
        return uid == _player.LocalEntity ? MathF.Max(opacity, settings.OwnBody) : opacity;
    }
}
