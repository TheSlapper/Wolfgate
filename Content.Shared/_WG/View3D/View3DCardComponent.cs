namespace Content.Shared._WG.View3D;

/// <summary>
/// Says where an ordinary flat sprite is fixed in the 3D view. Without it a sprite stands on the floor.
/// </summary>
[RegisterComponent]
public sealed partial class View3DCardComponent : Component
{
    /// <summary>
    /// Floor stands the sprite up where it is, Wall hangs it on the wall it faces, Ceiling hangs it from the ceiling.
    /// </summary>
    [DataField]
    public View3DMount Mount = View3DMount.Floor;
}

/// <summary>
/// What a flat sprite is fixed to.
/// </summary>
public enum View3DMount : byte
{
    Floor,
    Wall,
    Ceiling,
}
