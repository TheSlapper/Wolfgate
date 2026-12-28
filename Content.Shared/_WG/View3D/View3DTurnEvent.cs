using Robust.Shared.Serialization;

namespace Content.Shared._WG.View3D;

/// <summary>
/// Sent by a client to turn its own camera by an angle, so that walking keys keep following the screen.
/// </summary>
[Serializable, NetSerializable]
public sealed class View3DTurnEvent : EntityEventArgs
{
    /// <summary>
    /// How far to turn the camera, added to where it points now.
    /// </summary>
    public Angle Turn;
}
