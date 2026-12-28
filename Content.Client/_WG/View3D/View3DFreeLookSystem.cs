using System.Numerics;
using Content.Client.Eye;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.Camera;
using Content.Shared._WG.View3D;
using Content.Shared.Input;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._WG.View3D;

/// <summary>
/// The player's own hold on the 3D camera: how far they tilted it and zoomed it, and the turns waiting to be sent
/// to the server. The viewport feeds it mouse drags and wheel notches and reads it back when it makes the camera.
/// The angle on screen follows the mouse itself, so a turn that reaches the server late does not shake the camera.
/// </summary>
public sealed partial class View3DFreeLookSystem : EntitySystem
{
    private const float ZoomArrived = 0.001f;
    private const float QuarterTurn = 90f;
    private const double AngleSlack = 0.01;

    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private EyeSystem _eyes = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WGDefaultNorthSystem _north = default!;

    /// <summary>
    /// How the view left one body's camera, in degrees: the yaw it added, the angle on the grid and in the world.
    /// </summary>
    private readonly record struct Hold(float Yaw, double Target, double Aim);

    private float _turn;
    private bool _dragged;
    private readonly Dictionary<EntityUid, Hold> _holds = new();
    private EntityUid? _shownBody;
    private EntityUid? _shownOn;
    private double _shown;
    private double _goal;
    private double _floor;
    private TimeSpan _turned;

    /// <summary>
    /// Degrees the player tilted the camera away from the view's own pitch.
    /// </summary>
    public float Tilt { get; private set; }

    /// <summary>
    /// How much the player zoomed in, as a multiple of the view's own size. Below 1 is zoomed out.
    /// </summary>
    public float Zoom { get; private set; } = 1f;

    /// <summary>
    /// The zoom the wheel asked for. <see cref="Zoom"/> glides to it.
    /// </summary>
    public float ZoomAim { get; private set; } = 1f;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(EyeLerpingSystem));
        CommandBinds.Builder
            .Bind(EngineKeyFunctions.CameraReset, InputCmdHandler.FromDelegate(null, _ => ResetLook(), handle: false))
            .Bind(ContentKeyFunctions.ResetZoom, InputCmdHandler.FromDelegate(_ => ZoomAim = 1f, handle: false))
            .Register<View3DFreeLookSystem>();
    }

    /// <inheritdoc/>
    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<View3DFreeLookSystem>();
    }

    /// <summary>
    /// Takes a mouse drag in pixels: sideways turns the camera round the player, up and down tilts it.
    /// </summary>
    public void Drag(Vector2 pixels, View3DSettingsPrototype view)
    {
        var look = view.FreeLook;
        if (!_mover.CameraRotationLocked && pixels.X != 0f)
        {
            _dragged = true;
            Turn(pixels.X * look.TurnPerPixel);
        }

        if (view.Camera.Pitch is not { } pitch)
            return;

        Tilt = Math.Clamp(Tilt + pixels.Y * look.TiltPerPixel, look.PitchMin - pitch, look.PitchMax - pitch);
    }

    /// <summary>
    /// Takes mouse wheel notches: up zooms in, down zooms out, within the view's limits.
    /// </summary>
    public void Wheel(float notches, View3DSettingsPrototype view)
    {
        var look = view.FreeLook;
        ZoomAim = Math.Clamp(ZoomAim * MathF.Pow(look.ZoomStep, notches), look.ZoomOut, look.ZoomIn);
    }

    /// <inheritdoc/>
    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (!_timing.IsFirstTimePredicted
            || _players.LocalEntity is not { } body
            || !TryComp<InputMoverComponent>(body, out var mover))
            return;

        if (View3DSwitch.IsOn(_config)
            && _prototypes.TryIndex<View3DSettingsPrototype>(_config.GetCVar(View3DCVars.Settings), out var view))
        {
            Follow(body, mover, view.Camera.Yaw);
        }
        else if (_holds.Remove(body))
        {
            Straighten(mover);
        }

        if (_turn == 0f)
            return;

        RaisePredictiveEvent(new View3DTurnEvent { Turn = Angle.FromDegrees(_turn) });
        _turn = 0f;
    }

    /// <inheritdoc/>
    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (!View3DSwitch.IsOn(_config)
            || !_prototypes.TryIndex<View3DSettingsPrototype>(_config.GetCVar(View3DCVars.Settings), out var view))
        {
            _shownBody = null;
            return;
        }

        Glide(view.FreeLook.ZoomEasing, frameTime);
        if (_players.LocalEntity is not { } body
            || !TryComp<InputMoverComponent>(body, out var mover)
            || !TryComp<LerpingEyeComponent>(body, out var eye))
        {
            _shownBody = null;
            return;
        }

        var turned = mover.RelativeRotation.Theta;
        var floor = -eye.TargetRotation.Theta - turned;
        if (_shownBody != body)
        {
            _shownBody = body;
            _shownOn = mover.RelativeEntity;
            _shown = turned;
            _goal = turned + Angle.ShortestDistance(mover.RelativeRotation, mover.TargetRelativeRotation).Theta;
        }
        else if (_shownOn != mover.RelativeEntity)
        {
            _shownOn = mover.RelativeEntity;
            _shown += _floor - floor;
            _goal += _floor - floor;
        }

        _floor = floor;
        if (_timing.RealTime - _turned >= TimeSpan.FromSeconds(view.FreeLook.SettleSeconds))
            _goal = _shown + Angle.ShortestDistance(new Angle(_shown), mover.TargetRelativeRotation).Theta;

        _shown += (_goal - _shown) * (1d - Math.Exp(-view.FreeLook.TurnEasing * frameTime));
        _eyes.SetRotation(body, new Angle(-floor - _shown));
    }

    /// <summary>
    /// Keeps the view's own yaw on a body's camera. The game squares the camera up to every grid the body steps
    /// onto. From there it is turned back to where the player dragged it, or else to the nearest angle this view
    /// rests at.
    /// </summary>
    private void Follow(EntityUid body, InputMoverComponent mover, float yaw)
    {
        if (_mover.CameraRotationLocked)
            return;

        var target = mover.TargetRelativeRotation.Degrees;
        var under = Exists(mover.RelativeEntity) ? _transform.GetWorldRotation(mover.RelativeEntity.Value).Degrees : 0d;
        if (!_holds.TryGetValue(body, out var last))
        {
            _dragged = false;
            if (!IsQuarterTurn(target - yaw))
                Turn(yaw);
        }
        else if (last.Yaw != yaw)
        {
            Turn(yaw - last.Yaw);
        }
        else if (IsQuarterTurn(target) && !IsQuarterTurn(yaw) && Apart(target, last.Target) > AngleSlack)
        {
            var from = _north.WantsNorth(body) ? yaw : last.Aim - under;
            var rest = _dragged && !_north.WantsNorth(body)
                ? from
                : Math.Round((from - yaw) / QuarterTurn) * QuarterTurn + yaw;
            Turn((float) Angle.ShortestDistance(Angle.FromDegrees(target), Angle.FromDegrees(rest)).Degrees);
        }

        _holds[body] = new Hold(yaw, target + _turn, under + target + _turn);
    }

    private static bool IsQuarterTurn(double degrees)
    {
        return Math.Abs(Math.IEEERemainder(degrees, QuarterTurn)) < AngleSlack;
    }

    private static double Apart(double a, double b)
    {
        return Math.Abs(Math.IEEERemainder(a - b, 360d));
    }

    private void Glide(float easing, float frameTime)
    {
        var left = ZoomAim / Zoom;
        Zoom = easing <= 0f || MathF.Abs(left - 1f) < ZoomArrived
            ? ZoomAim
            : Zoom * MathF.Pow(left, 1f - MathF.Exp(-easing * frameTime));
    }

    /// <summary>
    /// Puts the tilt back. The game turns the camera north on the same key release, so the view's own yaw has to be
    /// added again after it.
    /// </summary>
    private void ResetLook()
    {
        Tilt = 0f;
        if (_players.LocalEntity is { } body && !_mover.CameraRotationLocked)
            _holds.Remove(body);
    }

    /// <summary>
    /// Turns the camera to the nearest quarter turn, where the flat view belongs.
    /// </summary>
    private void Straighten(InputMoverComponent mover)
    {
        var now = (float) mover.TargetRelativeRotation.Degrees + _turn;
        Turn(MathF.Round(now / QuarterTurn) * QuarterTurn - now);
    }

    private void Turn(float degrees)
    {
        _turn += degrees;
        _goal += Angle.FromDegrees(degrees).Theta;
        _turned = _timing.RealTime;
    }
}
