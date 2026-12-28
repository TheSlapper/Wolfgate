namespace Content.Shared._WG.View3D;

/// <summary>
/// Says how the 3D view treats this entity as a wall. Without it, the rules under walls: countsAsWall in view.yml
/// decide.
/// </summary>
[RegisterComponent]
public sealed partial class View3DWallComponent : Component
{
    /// <summary>
    /// The entity's own sprite is drawn dead on and is used as the picture of each of its faces.
    /// </summary>
    [DataField]
    public bool SpriteIsFront;

    /// <summary>
    /// False keeps the entity from standing up as a wall, even where the rules in view.yml would make it one.
    /// </summary>
    [DataField]
    public bool Enabled = true;
}
