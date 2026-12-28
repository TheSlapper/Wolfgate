using System.Numerics;
using Content.Client.UserInterface.Systems.Gameplay;
using Content.Client.UserInterface.Controls;
using Content.Shared._WG.CCVar;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controllers;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace Content.Client._WG.View3D;

/// <summary>
/// Swaps the game's normal viewport for the 3D one while the 3D view is on.
/// </summary>
public sealed partial class View3DUIController : UIController
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IEyeManager _eyes = default!;

    private View3DViewport? _view;
    private MainViewport? _host;

    public override void Initialize()
    {
        base.Initialize();

        var load = UIManager.GetUIController<GameplayStateLoadController>();
        load.OnScreenLoad += OnScreenLoad;
        load.OnScreenUnload += OnScreenUnload;
        _config.OnValueChanged(View3DCVars.Enabled, _ => Apply());
        _config.OnValueChanged(View3DCVars.Allowed, _ => Apply());
    }

    private void OnScreenLoad()
    {
        _host = UIManager.ActiveScreen?.GetWidget<MainViewport>();
        if (_host == null)
            return;

        _view = new View3DViewport(_host.Viewport)
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            Visible = false,
        };
        _host.AddChild(_view);
        Apply();
    }

    private void OnScreenUnload()
    {
        if (_view == null)
            return;

        if (_eyes.MainViewport == _view)
            _eyes.MainViewport = UIManager.MainViewport;

        _view.Release();
        _view.Orphan();
        _view = null;
        _host = null;
    }

    private void Apply()
    {
        if (_view == null || _host == null)
            return;

        var on = View3DSwitch.IsOn(_config);
        _view.Visible = on;
        _host.Viewport.Visible = !on;
        _eyes.MainViewport = on ? _view : _host.Viewport;

        // A hidden control has no size, and overlays may draw on this one before the next layout.
        Control shown = on ? _view : _host.Viewport;
        shown.Measure(_host.Size);
        shown.Arrange(UIBox2.FromDimensions(Vector2.Zero, _host.Size));
        if (!on)
            _view.Release();
    }

    public override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);

        if (_view is not { Visible: true })
            return;

        if (_eyes.MainViewport != _view)
            _eyes.MainViewport = _view;
    }
}
