using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;

namespace Content.Client._WG.View3D;

/// <summary>
/// Takes a see-through picture of what flat world overlays draw over a floor picture, such as mapping previews
/// and debug overlays, so the 3D view can lay it on the floor.
/// </summary>
public sealed class View3DPreviews
{
    private readonly IClyde _clyde;
    private readonly IOverlayManager _overlays;
    private readonly View3DPreviewWipeOverlay _wipe = new();
    private readonly View3DPreviewCopyOverlay _copier;
    private readonly List<Overlay> _held = new();

    private IRenderTexture? _copy;
    private bool _watching;

    /// <summary>
    /// The picture taken this frame, or null when none was.
    /// </summary>
    public Texture? Picture => _watching && _copier.Captured ? _copy?.Texture : null;

    public View3DPreviews(IClyde clyde, IOverlayManager overlays, ShaderInstance exact)
    {
        _clyde = clyde;
        _overlays = overlays;
        _copier = new View3DPreviewCopyOverlay(exact);
    }

    /// <summary>
    /// Takes the picture from a floor picture's viewport the next time that floor picture is taken. Call it
    /// each frame before the floor picture is taken, and <see cref="Done"/> straight after.
    /// </summary>
    public void Watch(IClydeViewport viewport)
    {
        if (_copy == null || _copy.Size != viewport.Size)
        {
            _copy?.Dispose();
            _copy = _clyde.CreateRenderTarget(
                viewport.Size,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                new TextureSampleParameters { Filter = false },
                "view3d-previews");
        }

        _wipe.Target = viewport;
        _copier.Target = viewport;
        _copier.Copy = _copy;
        _copier.Captured = false;
        Hold();
        if (_watching)
            return;

        _overlays.AddOverlay(_wipe);
        _overlays.AddOverlay(_copier);
        _watching = true;
    }

    /// <summary>
    /// Puts back the screen effects that were held out of the picture. Call it once the floor picture is taken.
    /// </summary>
    public void Done()
    {
        foreach (var overlay in _held)
        {
            _overlays.AddOverlay(overlay);
        }

        _held.Clear();
    }

    /// <summary>
    /// Takes every screen effect out of the overlay list, so it is not drawn into the picture as if it were a
    /// preview. A screen effect is a world overlay that asks for a copy of the screen to work on.
    /// </summary>
    private void Hold()
    {
        Done();
        foreach (var overlay in _overlays.AllOverlays)
        {
            if (overlay != _copier && overlay.RequestScreenTexture && (overlay.Space & OverlaySpace.WorldSpace) != 0)
                _held.Add(overlay);
        }

        foreach (var overlay in _held)
        {
            _overlays.RemoveOverlay(overlay);
        }
    }

    /// <summary>
    /// Stops taking the picture.
    /// </summary>
    public void Stop()
    {
        Done();
        if (!_watching)
            return;

        _overlays.RemoveOverlay(_wipe);
        _overlays.RemoveOverlay(_copier);
        _wipe.Target = null;
        _copier.Target = null;
        _copier.Captured = false;
        _watching = false;
    }

    /// <summary>
    /// Frees the picture when the 3D view is switched off.
    /// </summary>
    public void Release()
    {
        Stop();
        _copier.Copy = null;
        _copy?.Dispose();
        _copy = null;
    }
}

/// <summary>
/// Wipes a floor picture's screen to see-through once its floor has been copied, just before flat overlays draw.
/// </summary>
public sealed class View3DPreviewWipeOverlay : Overlay
{
    /// <summary>
    /// The floor picture's viewport to wipe.
    /// </summary>
    public IClydeViewport? Target;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    public override bool OverwriteTargetFrameBuffer => true;

    public View3DPreviewWipeOverlay()
    {
        ZIndex = int.MinValue;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return args.Viewport == Target;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
    }
}

/// <summary>
/// Copies what flat overlays drew on a wiped floor picture's screen, after the last of them.
/// </summary>
public sealed class View3DPreviewCopyOverlay : Overlay
{
    private readonly ShaderInstance _exact;

    /// <summary>
    /// The floor picture's viewport to copy from.
    /// </summary>
    public IClydeViewport? Target;

    /// <summary>
    /// Where the copy goes.
    /// </summary>
    public IRenderTexture? Copy;

    /// <summary>
    /// True once a copy was made since it was last set to false.
    /// </summary>
    public bool Captured;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    public View3DPreviewCopyOverlay(ShaderInstance exact)
    {
        _exact = exact;
        ZIndex = int.MaxValue;
        RequestScreenTexture = true;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return Copy != null && args.Viewport == Target;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture is not { } screen || Copy is not { } copy)
            return;

        var handle = args.RenderHandle.DrawingHandleScreen;
        handle.RenderInRenderTarget(copy, () =>
        {
            handle.SetTransform(Matrix3x2.Identity);
            handle.UseShader(_exact);
            handle.DrawTextureRect(screen, new UIBox2(Vector2.Zero, copy.Size));
            handle.UseShader(null);
        }, Color.Transparent);

        Captured = true;
    }
}
