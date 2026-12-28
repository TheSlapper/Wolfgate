using Content.Shared.Tag;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager.Attributes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom.Prototype.Array;
using DrawDepthTag = Robust.Shared.GameObjects.DrawDepth;

namespace Content.Shared._WG.View3D;

/// <summary>
/// Every setting of the 3D view, written in Resources/Prototypes/_WG/View3D/view.yml.
/// </summary>
[Prototype]
public sealed partial class View3DSettingsPrototype : IPrototype, IInheritingPrototype
{
    /// <summary>
    /// Name of this view, picked with the cvar wg.view3d.settings.
    /// </summary>
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// Views this one copies its settings from.
    /// </summary>
    [ParentDataField(typeof(AbstractPrototypeIdArraySerializer<View3DSettingsPrototype>))]
    public string[]? Parents { get; private set; }

    /// <summary>
    /// True for a view that only exists to be copied from.
    /// </summary>
    [AbstractDataField]
    [NeverPushInheritance]
    public bool Abstract { get; private set; }

    /// <summary>
    /// Where the camera is and how it looks at the ground.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DCameraSettings Camera = default!;

    /// <summary>
    /// How much floor is drawn around the player.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DGroundSettings Ground = default!;

    /// <summary>
    /// How tall walls stand and what their tops look like.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DWallSettings Walls = default!;

    /// <summary>
    /// When and how walls that hide the player are cut down.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DCutawaySettings Cutaway = default!;

    /// <summary>
    /// How faces are darkened by the way they point and where they read their light.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DShadingSettings Shading = default!;

    /// <summary>
    /// How flat sprites are stood up.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DSpriteSettings Sprites = default!;

    /// <summary>
    /// Which objects are drawn as low blocks. The first rule that fits an object is used.
    /// </summary>
    [DataField]
    public List<View3DBlockRule> Blocks = new();

    /// <summary>
    /// How solid cloaked people and things are drawn.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DStealthSettings Stealth = default!;

    /// <summary>
    /// How many floors above the player are drawn and how a building is found.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DUpperFloorSettings UpperFloors = default!;

    /// <summary>
    /// How many floors below the player are drawn.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DLowerFloorSettings LowerFloors = default!;

    /// <summary>
    /// How flying shots are placed.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DFlyingSettings Flying = default!;

    /// <summary>
    /// How the player may turn, tilt and zoom the camera with the mouse.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DFreeLookSettings FreeLook = default!;

    /// <summary>
    /// The patch around the player where things in front of them are thinned out.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DSeeThroughSettings SeeThrough = default!;

    /// <summary>
    /// How the thing under the mouse is shown.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DPickingSettings Picking = default!;

    /// <summary>
    /// How flat overlays, such as mapping previews, and the placement ghost are shown.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DPreviewSettings Previews = default!;

    /// <summary>
    /// How often slow work is redone. Larger numbers are faster and less exact.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DSpeedSettings Speed = default!;

    /// <summary>
    /// How a front picture is made for a wall that only has a top-down sprite.
    /// </summary>
    [DataField(required: true), AlwaysPushInheritance]
    public View3DGeneratedFaceSettings GeneratedFaces = default!;
}

/// <summary>
/// The camera section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DCameraSettings
{
    /// <summary>
    /// Perspective makes far things smaller. Oblique keeps every tile the same size.
    /// </summary>
    [DataField(required: true)]
    public View3DProjection Projection;

    /// <summary>
    /// Perspective only: degrees the camera looks down from level, 10 to 80.
    /// </summary>
    [DataField]
    public float? Pitch;

    /// <summary>
    /// Perspective only: degrees of the world seen from the top to the bottom of the screen, 1 to 120.
    /// </summary>
    [DataField]
    public float? FieldOfView;

    /// <summary>
    /// Degrees the camera is turned from north when this view is chosen. 45 shows tiles as diamonds.
    /// </summary>
    [DataField]
    public float Yaw;

    /// <summary>
    /// How tall one tile of height is drawn, measured against one tile of floor depth. 1 keeps the drawn proportions.
    /// It is set at the view's own pitch, and tilting the camera then shows things from above without stretching them.
    /// </summary>
    [DataField(required: true)]
    public float HeightScale;

    /// <summary>
    /// Perspective only: share of the camera's distance to the player in front of which nothing is drawn.
    /// </summary>
    [DataField(required: true)]
    public float NearCut;

    /// <summary>
    /// Oblique only: tiles of depth the view can sort.
    /// </summary>
    [DataField(required: true)]
    public float DepthRange;

    /// <summary>
    /// Oblique only: move the camera in whole screen pixels so art does not shimmer.
    /// </summary>
    [DataField]
    public bool SnapToPixels;
}

/// <summary>
/// The ground section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DGroundSettings
{
    /// <summary>
    /// Farthest tile from the player that is drawn or checked for sight.
    /// </summary>
    [DataField(required: true)]
    public int Radius;

    /// <summary>
    /// Tiles of floor drawn past each screen edge, so tall things just off screen still stand on something.
    /// </summary>
    [DataField(required: true)]
    public float Margin;

    /// <summary>
    /// Gives the floor picture one size that fits at every camera angle, so turning never remakes it. Best for a
    /// view that rests at 45 degrees, where it costs nothing. A view that rests facing north gets a larger picture.
    /// </summary>
    [DataField]
    public bool SameAtEveryAngle;
}

/// <summary>
/// The walls section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DWallSettings
{
    /// <summary>
    /// Tiles between one floor and the floor above it. A wall is as tall as its own picture, so this should
    /// match the height of the wall art: 1 for 32 pixel walls.
    /// </summary>
    [DataField(required: true)]
    public float StoreyHeight;

    /// <summary>
    /// Colour of the top of a wall that has no top picture.
    /// </summary>
    [DataField(required: true)]
    public Color TopColor;

    /// <summary>
    /// Tiles a thing mounted on a wall sits in front of the wall face, so the two do not flicker.
    /// </summary>
    [DataField(required: true)]
    public float MountGap;

    /// <summary>
    /// Which entities stand up as walls when they have no View3DWall component.
    /// </summary>
    [DataField(required: true)]
    public View3DCountsAsWall CountsAsWall = default!;
}

/// <summary>
/// The rules for which entities are walls, under walls in a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DCountsAsWall
{
    /// <summary>
    /// Anything that blocks sight is a wall.
    /// </summary>
    [DataField(required: true)]
    public bool Occluders;

    /// <summary>
    /// Anything whose IconSmooth key is in this list is a wall.
    /// </summary>
    [DataField(required: true)]
    public HashSet<string> SmoothKeys = new();

    /// <summary>
    /// Anything with one of these tags is a wall.
    /// </summary>
    [DataField(required: true)]
    public List<ProtoId<TagPrototype>> Tags = new();
}

/// <summary>
/// The cutaway section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DCutawaySettings
{
    /// <summary>
    /// Tiles of height left standing when a wall is cut down.
    /// </summary>
    [DataField(required: true)]
    public float Height;

    /// <summary>
    /// Seconds a wall takes to drop or rise. 0 switches at once.
    /// </summary>
    [DataField(required: true)]
    public float FadeSeconds;

    /// <summary>
    /// Walls farther than this many tiles from the player are never cut.
    /// </summary>
    [DataField(required: true)]
    public float Range;

    /// <summary>
    /// A wall is cut only when it is at least this many tiles nearer the camera than the player.
    /// </summary>
    [DataField(required: true)]
    public float NearerBy;
}

/// <summary>
/// The shading section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DShadingSettings
{
    /// <summary>
    /// Brightness of a face that points sideways. 1 is unchanged.
    /// </summary>
    [DataField(required: true)]
    public float Side;

    /// <summary>
    /// Brightness of a face that points away from the camera.
    /// </summary>
    [DataField(required: true)]
    public float Away;

    /// <summary>
    /// How far a face must turn before it counts as towards or away, 0 for any turn at all, 1 for dead on.
    /// </summary>
    [DataField(required: true)]
    public float FacingTurn;

    /// <summary>
    /// Tiles in front of a face where its light is read from the floor.
    /// </summary>
    [DataField(required: true)]
    public float LightReach;

    /// <summary>
    /// Give outside walls their own light, without the player's sight cut out of it, also when the player is indoors.
    /// </summary>
    [DataField(required: true)]
    public bool OpenWallLightIndoors;
}

/// <summary>
/// The sprites section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DSpriteSettings
{
    /// <summary>
    /// Sprites at this draw depth or lower stay flat on the floor. Higher ones stand up.
    /// </summary>
    [DataField(required: true, customTypeSerializer: typeof(ConstantSerializer<DrawDepthTag>))]
    public int FlatUpTo;

    /// <summary>
    /// Small things on the same tile as fixed furniture are drawn standing on it.
    /// </summary>
    [DataField(required: true)]
    public bool StandOnFurniture;

    /// <summary>
    /// For flat sprites. 1 lets them get shorter on screen as the camera tilts down, as walls do. 0 keeps them full
    /// height.
    /// </summary>
    [DataField(required: true)]
    public float CameraSquash;

    /// <summary>
    /// Least a sprite's height is multiplied by when the squash is undone.
    /// </summary>
    [DataField(required: true)]
    public float StretchMin;

    /// <summary>
    /// Most a sprite's height is multiplied by when the squash is undone.
    /// </summary>
    [DataField(required: true)]
    public float StretchMax;

    /// <summary>
    /// Width and height in pixels of the sheet all standing sprites are drawn into each frame, 256 to 4096.
    /// </summary>
    [DataField(required: true)]
    public int SheetSize;

    /// <summary>
    /// Sprites wider or taller than this many pixels are not stood up.
    /// </summary>
    [DataField(required: true)]
    public int LargestSprite;

    /// <summary>
    /// Empty pixels between sprites in the sheet.
    /// </summary>
    [DataField(required: true)]
    public int SheetGap;

    /// <summary>
    /// Pixels kept around each sprite so outlines and glows are not cut off.
    /// </summary>
    [DataField(required: true)]
    public int Border;

    /// <summary>
    /// Screen pixels past the left, right and top edge within which a sprite's feet must be for it to be drawn.
    /// </summary>
    [DataField(required: true)]
    public float OffscreenMargin;

    /// <summary>
    /// The same below the bottom edge, where tall sprites reach up into view.
    /// </summary>
    [DataField(required: true)]
    public float OffscreenMarginBelow;

    /// <summary>
    /// Depth added per draw depth step, so of two sprites on one spot the higher draw depth is in front.
    /// </summary>
    [DataField(required: true)]
    public float DrawDepthStep;

    /// <summary>
    /// Tiles above a sprite's top within which a speech bubble or marker still attaches to it.
    /// </summary>
    [DataField(required: true)]
    public float AttachReach;

    /// <summary>
    /// A pixel fainter than this counts as empty when the drawn part of a picture is measured.
    /// </summary>
    [DataField(required: true)]
    public float EmptyBelowAlpha;

    /// <summary>
    /// Draw the half-clear pixels of glowing (unshaded) layers, such as a halo or a force field, instead of cutting
    /// them off.
    /// </summary>
    [DataField(required: true)]
    public bool SoftGlow;
}

/// <summary>
/// Says which objects a 3D view draws as low blocks with their picture lying on top, and how. Only anchored objects
/// count.
/// </summary>
[DataDefinition]
public sealed partial class View3DBlockRule
{
    /// <summary>
    /// Components the object's prototype must all have.
    /// </summary>
    [DataField(required: true)]
    public List<string> With = new();

    /// <summary>
    /// Components it must not have.
    /// </summary>
    [DataField]
    public List<string> Without = new();

    /// <summary>
    /// Take only objects whose picture reaches the left or right edge of its tile, as the pieces of a row do.
    /// </summary>
    [DataField]
    public bool TouchesEdge;

    /// <summary>
    /// How tall the block stands, in art pixels, 32 to a tile.
    /// </summary>
    [DataField(required: true)]
    public float Height;

    /// <summary>
    /// The share of the picture, measured from its top edge, that lies on top. The rest goes round the sides.
    /// </summary>
    [DataField(required: true)]
    public float TopShare;
}

/// <summary>
/// The stealth section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DStealthSettings
{
    /// <summary>
    /// How solid your own body stays at least while you are cloaked, 0 for gone, 1 for solid.
    /// </summary>
    [DataField(required: true)]
    public float OwnBody;

    /// <summary>
    /// How solid someone else is at stealth visibility 0. It fades to nothing at their lowest visibility.
    /// </summary>
    [DataField(required: true)]
    public float Shimmer;
}

/// <summary>
/// The free look section of a 3D view: turning and tilting with the middle mouse button, zooming with the wheel.
/// </summary>
[DataDefinition]
public sealed partial class View3DFreeLookSettings
{
    /// <summary>
    /// Degrees the camera turns round the player for each pixel the mouse is dragged sideways.
    /// </summary>
    [DataField(required: true)]
    public float TurnPerPixel;

    /// <summary>
    /// Degrees the camera tilts for each pixel the mouse is dragged up or down.
    /// </summary>
    [DataField(required: true)]
    public float TiltPerPixel;

    /// <summary>
    /// How fast the picture catches up with a turn: higher is quicker and stiffer, lower is slower and smoother.
    /// </summary>
    [DataField(required: true)]
    public float TurnEasing;

    /// <summary>
    /// Seconds after the last drag before the picture goes back to the angle the server has. Longer than a turn
    /// takes to reach the server and come back.
    /// </summary>
    [DataField(required: true)]
    public float SettleSeconds;

    /// <summary>
    /// The flattest the player may tilt the camera, in degrees down from level.
    /// </summary>
    [DataField(required: true)]
    public float PitchMin;

    /// <summary>
    /// The steepest the player may tilt the camera, in degrees down from level.
    /// </summary>
    [DataField(required: true)]
    public float PitchMax;

    /// <summary>
    /// The closest zoom, as a multiple of the view's own size.
    /// </summary>
    [DataField(required: true)]
    public float ZoomIn;

    /// <summary>
    /// The farthest zoom, as a multiple of the view's own size. Keep what it shows inside what the server sends.
    /// </summary>
    [DataField(required: true)]
    public float ZoomOut;

    /// <summary>
    /// How much one notch of the mouse wheel zooms: 1.1 is a tenth closer.
    /// </summary>
    [DataField(required: true)]
    public float ZoomStep;

    /// <summary>
    /// How fast the picture glides to the zoom the wheel asked for: higher is quicker. 0 zooms at once.
    /// </summary>
    [DataField]
    public float ZoomEasing;
}

/// <summary>
/// The flying section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DFlyingSettings
{
    /// <summary>
    /// How high above the floor a shot flies, in tiles. A standing body is one tile tall.
    /// </summary>
    [DataField(required: true)]
    public float Height;
}

/// <summary>
/// The upper floors section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DUpperFloorSettings
{
    /// <summary>
    /// Most floors above the player that are drawn.
    /// </summary>
    [DataField(required: true)]
    public int Shown;

    /// <summary>
    /// Most tiles searched when finding the building the player is in, whose upper floors are hidden.
    /// </summary>
    [DataField(required: true)]
    public int BuildingMaxTiles;
}

/// <summary>
/// The lower floors section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DLowerFloorSettings
{
    /// <summary>
    /// Most floors below the player that are drawn, when open air or a hole lets them be seen. 0 draws none.
    /// </summary>
    [DataField(required: true)]
    public int Shown;
}

/// <summary>
/// The see-through section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DSeeThroughSettings
{
    /// <summary>
    /// Width of the patch in tiles, measured from its middle to its edge.
    /// </summary>
    [DataField(required: true)]
    public float Width;

    /// <summary>
    /// Height of the patch in tiles, from the player's feet up.
    /// </summary>
    [DataField(required: true)]
    public float Height;

    /// <summary>
    /// How much of a thing in front of the player stays, 0 for none, 1 for all (no see-through).
    /// </summary>
    [DataField(required: true)]
    public float Opacity;

    /// <summary>
    /// Share of the patch, from its middle outwards, that is thinned in full. The rest fades out to the edge.
    /// </summary>
    [DataField(required: true)]
    public float FullShare;

    /// <summary>
    /// Tiles a thing must be nearer the camera than the player before it is thinned.
    /// </summary>
    [DataField(required: true)]
    public float Gap;

    /// <summary>
    /// Size in screen pixels of the dots the thinning is made of.
    /// </summary>
    [DataField(required: true)]
    public float DotSize;
}

/// <summary>
/// The picking section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DPickingSettings
{
    /// <summary>
    /// Colour of the outline drawn around the thing under the mouse.
    /// </summary>
    [DataField(required: true)]
    public Color Highlight;
}

/// <summary>
/// The previews section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DPreviewSettings
{
    /// <summary>
    /// How solid flat overlays are when laid on the floor, from 0 (unseen) to 1 (as drawn).
    /// </summary>
    [DataField(required: true)]
    public float Opacity;

    /// <summary>
    /// How solid the standing ghost of an object being placed is, from 0 (unseen) to 1 (solid).
    /// </summary>
    [DataField(required: true)]
    public float GhostOpacity;
}

/// <summary>
/// The speed section of a 3D view.
/// </summary>
[DataDefinition]
public sealed partial class View3DSpeedSettings
{
    /// <summary>
    /// Seconds between checks of what the player can see, for cut walls and hidden sprites.
    /// </summary>
    [DataField(required: true)]
    public float SightCheckSeconds;

    /// <summary>
    /// Seconds between looks for walls that were added, removed or changed without being anchored or unanchored.
    /// </summary>
    [DataField(required: true)]
    public float WallRescanSeconds;

    /// <summary>
    /// Seconds between searches for the building the player is in.
    /// </summary>
    [DataField(required: true)]
    public float BuildingCheckSeconds;

    /// <summary>
    /// Each upper floor's picture is redrawn once in this many frames.
    /// </summary>
    [DataField(required: true)]
    public int UpperFloorRefreshFrames;

    /// <summary>
    /// The picture of the floor the player is on is retaken once in this many frames. 1 retakes it every frame.
    /// Walls, standing sprites and the camera are drawn every frame either way.
    /// </summary>
    [DataField]
    public int GroundRefreshFrames = 1;

    /// <summary>
    /// The light for outside walls is redrawn once in this many frames. 0 turns it off.
    /// </summary>
    [DataField(required: true)]
    public int WallLightRefreshFrames;

    /// <summary>
    /// Seconds an upper floor's walls are reused before being built again. 0 builds them every frame.
    /// </summary>
    [DataField(required: true)]
    public float UpperWallReuseSeconds;

    /// <summary>
    /// Tiles past the screen edge built into the reused walls, so a short walk does not force a rebuild.
    /// </summary>
    [DataField(required: true)]
    public float UpperWallReuseMargin;

    /// <summary>
    /// The drawn floor's size grows in steps of this many tiles, so its picture is not remade on every small move.
    /// </summary>
    [DataField(required: true)]
    public int GroundSizeStep;

    /// <summary>
    /// Seconds the view must need a smaller floor picture before it gets one. A larger one is made at once.
    /// </summary>
    [DataField(required: true)]
    public float GroundShrinkSeconds;

    /// <summary>
    /// The floor is drawn in squares this many tiles wide.
    /// </summary>
    [DataField(required: true)]
    public int FloorSquareTiles;
}

/// <summary>
/// The generated faces section of a 3D view. A face is made by repeating some rows of the wall's top-down sprite.
/// </summary>
[DataDefinition]
public sealed partial class View3DGeneratedFaceSettings
{
    /// <summary>
    /// Which rows are repeated: Middle, Bottom, or Auto to pick Bottom for a sprite with a dark centre.
    /// </summary>
    [DataField(required: true)]
    public View3DFaceRows RowsFrom;

    /// <summary>
    /// Middle rows start this share of the way down the sprite.
    /// </summary>
    [DataField(required: true)]
    public float MiddleFrom;

    /// <summary>
    /// Middle rows end this share of the way down the sprite.
    /// </summary>
    [DataField(required: true)]
    public float MiddleTo;

    /// <summary>
    /// How many rows are taken when the bottom rows are used.
    /// </summary>
    [DataField(required: true)]
    public int BottomRows;

    /// <summary>
    /// Auto picks Bottom when the centre is darker than the rim times this.
    /// </summary>
    [DataField(required: true)]
    public float DarkCentreRatio;

    /// <summary>
    /// Share of the sprite's width that counts as its rim, on each side.
    /// </summary>
    [DataField(required: true)]
    public float RimShare;

    /// <summary>
    /// Share of the sprite's width left out on each side when its centre is measured.
    /// </summary>
    [DataField(required: true)]
    public float CentreInset;

    /// <summary>
    /// A rim pixel counts only when its alpha is above this.
    /// </summary>
    [DataField(required: true)]
    public float RimAboveAlpha;

    /// <summary>
    /// Brightness of the whole face against the sprite. 1 is unchanged.
    /// </summary>
    [DataField(required: true)]
    public float Brightness;

    /// <summary>
    /// Brightness of the bottom row. Rows between fade from the top to this.
    /// </summary>
    [DataField(required: true)]
    public float BottomBrightness;

    /// <summary>
    /// Colour blended over the top rows. Its alpha is how strongly.
    /// </summary>
    [DataField(required: true)]
    public Color TopLineColor;

    /// <summary>
    /// How many rows at the top get the top line colour.
    /// </summary>
    [DataField(required: true)]
    public int TopLineRows;

    /// <summary>
    /// Brightness of the columns at an end of a run of walls.
    /// </summary>
    [DataField(required: true)]
    public float EndBrightness;

    /// <summary>
    /// How many columns at an end are darkened.
    /// </summary>
    [DataField(required: true)]
    public int EndColumns;

    /// <summary>
    /// A sprite whose centre has less alpha than this is drawn as glass in a frame.
    /// </summary>
    [DataField(required: true)]
    public float GlassBelowAlpha;

    /// <summary>
    /// Rows of frame above and below the glass.
    /// </summary>
    [DataField(required: true)]
    public int GlassFrameRows;

    /// <summary>
    /// How much lighter the glass is at its top, and how much lighter again on its shine lines.
    /// </summary>
    [DataField(required: true)]
    public float GlassShine;

    /// <summary>
    /// Pixels from one slanted shine line to the next.
    /// </summary>
    [DataField(required: true)]
    public int GlassShineEvery;

    /// <summary>
    /// Width of a shine line in pixels.
    /// </summary>
    [DataField(required: true)]
    public int GlassShineWidth;

    /// <summary>
    /// Least alpha the glass is drawn with.
    /// </summary>
    [DataField(required: true)]
    public float GlassMinAlpha;
}

/// <summary>
/// Which rows of a top-down wall sprite a generated face repeats.
/// </summary>
public enum View3DFaceRows : byte
{
    Auto,
    Middle,
    Bottom,
}

/// <summary>
/// How a 3D view turns the world into a picture.
/// </summary>
public enum View3DProjection : byte
{
    Oblique,
    Perspective,
}
