using Robust.Shared.Map;

namespace Content.Server._WG.Numob;

/// <summary>Makes a mob with a jetpack fetch what it wants from wrecks and open space near its home ship.</summary>
[RegisterComponent]
public sealed partial class MobWrecksComponent : Component
{
    /// <summary>How far from the hull of its home the mob goes, in tiles.</summary>
    [DataField]
    public float Range = 40f;

    /// <summary>Time between two looks for something to fetch.</summary>
    [DataField]
    public TimeSpan SearchInterval = TimeSpan.FromSeconds(20);

    /// <summary>The tank pressure in kPa below which the mob does not set out, or turns back.</summary>
    [DataField]
    public float LeastAir = 450f;

    /// <summary>The most items the mob takes on one trip.</summary>
    [DataField]
    public int MaxItems = 6;

    /// <summary>How long a trip lasts before the mob turns back.</summary>
    [DataField]
    public TimeSpan MaxTime = TimeSpan.FromMinutes(4);

    /// <summary>How long something the mob could not get to or take is left alone.</summary>
    [DataField]
    public TimeSpan LeaveTime = TimeSpan.FromMinutes(3);

    /// <summary>Walks to the airlock that may fail before the mob gives up on what it is out for.</summary>
    [DataField]
    public int WalkTries = 3;

    /// <summary>The item or body the mob is out for.</summary>
    [ViewVariables]
    public EntityUid? Target;

    /// <summary>What the target is wanted as.</summary>
    [ViewVariables]
    public MobWreckGoal Goal;

    /// <summary>Whether the mob is on its way home.</summary>
    [ViewVariables]
    public bool Returning;

    /// <summary>Where in its home the mob set out from.</summary>
    [ViewVariables]
    public EntityCoordinates Origin;

    /// <summary>When the mob turns back.</summary>
    [ViewVariables]
    public TimeSpan Until;

    /// <summary>When the item being taken off a body comes loose. Null with no take under way.</summary>
    [ViewVariables]
    public TimeSpan? TakeAt;

    [ViewVariables]
    public int Taken;

    [ViewVariables]
    public int FailedWalks;

    /// <summary>Counts the targets taken on, so a plan made for an earlier one is dropped.</summary>
    [ViewVariables]
    public int Revision;

    [ViewVariables]
    public TimeSpan NextSearch;
}

/// <summary>What a mob is out for at a wreck.</summary>
public enum MobWreckGoal : byte
{
    /// <summary>Medicine for someone hurt aboard its home.</summary>
    Medicine,

    /// <summary>An item from its wants (<see cref="MobLootComponent"/>).</summary>
    Item,

    /// <summary>A body that carries something it wants.</summary>
    Body,
}
