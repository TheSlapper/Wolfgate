using Robust.Shared.Utility;

namespace Content.Shared._WG.View3D;

/// <summary>
/// Makes an entity a 3D object in the 3D view, built from flat pictures. Read from the entity's prototype.
/// </summary>
[RegisterComponent]
public sealed partial class View3DShapeComponent : Component
{
    /// <summary>
    /// The RSI that holds the face pictures, relative to Resources/Textures.
    /// </summary>
    [DataField(required: true)]
    public ResPath Sprite;

    /// <summary>
    /// Short form for a closed box: its width and height come from the front picture, its depth from the top picture.
    /// </summary>
    [DataField]
    public View3DShapeBox? Box;

    /// <summary>
    /// Extra pictures placed one by one, each under a name of your choosing. A child entity can replace one by name.
    /// </summary>
    [DataField]
    [AlwaysPushInheritance]
    public Dictionary<string, View3DShapePanel> Panels = new();

    /// <summary>
    /// What the object is pushed up against: nothing, the back edge of its tile, or the wall it faces.
    /// </summary>
    [DataField]
    public View3DShapeAgainst Against = View3DShapeAgainst.None;

    /// <summary>
    /// Height in art pixels at which loose things on the same tile rest. A box uses its own height when this is left
    /// out.
    /// </summary>
    [DataField]
    public float? Surface;

    /// <summary>
    /// Stretches the object to be exactly this many storeys tall, for things like stairs. Leave out for furniture.
    /// </summary>
    [DataField]
    public float? Storeys;
}

/// <summary>
/// The four pictures of a box-shaped object, given as state names in the shape's RSI.
/// </summary>
[DataDefinition]
public sealed partial class View3DShapeBox
{
    /// <summary>
    /// The side that faces south when the entity is not rotated.
    /// </summary>
    [DataField(required: true)]
    public string Front = default!;

    /// <summary>
    /// The opposite side. The front picture is used when this is left out.
    /// </summary>
    [DataField]
    public string? Back;

    /// <summary>
    /// The left side as seen standing at it, back edge on the left of the picture. The right side shows it mirrored.
    /// </summary>
    [DataField]
    public string? Side;

    /// <summary>
    /// The lid, drawn as seen from straight above with the front edge at the bottom of the picture.
    /// </summary>
    [DataField(required: true)]
    public string Top = default!;
}

/// <summary>
/// One flat picture of a shape and where it sits. The picture is as big as what is drawn in it.
/// </summary>
[DataDefinition]
public sealed partial class View3DShapePanel
{
    /// <summary>
    /// State name in the shape's RSI.
    /// </summary>
    [DataField(required: true)]
    public string State = default!;

    /// <summary>
    /// Which way the picture faces, or Flat for one that lies level like a table top.
    /// </summary>
    [DataField]
    public View3DShapeLie Lies = View3DShapeLie.Front;

    /// <summary>
    /// Where the middle of the picture's bottom edge sits, in art pixels from the centre of the tile at floor height.
    /// </summary>
    [DataField]
    public View3DShapeAt At = new();

    /// <summary>
    /// How many art pixels the top edge tips back from the bottom edge, for ramps and sloped lids.
    /// </summary>
    [DataField]
    public float Lean;

    /// <summary>
    /// Shows the picture mirrored left to right.
    /// </summary>
    [DataField]
    public bool Flip;

    /// <summary>
    /// How many copies to place, each moved on by Step. Used for stair treads and fence bars.
    /// </summary>
    [DataField]
    public int Repeat = 1;

    /// <summary>
    /// The move from one copy to the next, in art pixels.
    /// </summary>
    [DataField]
    public View3DShapeAt Step = new();
}

/// <summary>
/// A position in art pixels, 32 to a tile, measured in the object's own directions.
/// </summary>
[DataDefinition]
public sealed partial class View3DShapeAt
{
    /// <summary>
    /// Towards the object's right as seen from its front.
    /// </summary>
    [DataField]
    public float Right;

    /// <summary>
    /// Towards the front of the object, or away from the wall for a shape against a wall.
    /// </summary>
    [DataField]
    public float Out;

    /// <summary>
    /// Above the floor.
    /// </summary>
    [DataField]
    public float Up;
}

/// <summary>
/// Which way a panel faces.
/// </summary>
public enum View3DShapeLie : byte
{
    Front,
    Back,
    Left,
    Right,
    Flat,
}

/// <summary>
/// What a shape is placed against.
/// </summary>
public enum View3DShapeAgainst : byte
{
    None,
    Back,
    Wall,
}
