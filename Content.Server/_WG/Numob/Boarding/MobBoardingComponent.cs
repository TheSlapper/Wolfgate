using Content.Server._WG.NpcIntents;
using Robust.Shared.Map;

namespace Content.Server._WG.Numob.Boarding;

/// <summary>Where a boarder stands. The names are the stages of the <c>Boarding</c> job.</summary>
public enum MobBoardingStage : byte
{
    /// <summary>Getting ready, or done.</summary>
    None,

    /// <summary>On its way to the group's way in.</summary>
    Cross,

    /// <summary>At the way in: waits for the other groups, then for it to open.</summary>
    Wait,

    /// <summary>Going in.</summary>
    Enter,

    /// <summary>On its way to a room nobody has searched.</summary>
    Search,

    /// <summary>
    /// On its way to the helm of a ship that got moving, to stop it, and there until its own ship is back alongside.
    /// </summary>
    Helm,

    /// <summary>On its way to an item or a body, and taking it.</summary>
    Take,

    /// <summary>On its way to an enemy who is down, and killing them.</summary>
    Finish,

    /// <summary>On its way to one of its own who is down, treating them and taking hold of them.</summary>
    Rescue,

    /// <summary>Taking someone home.</summary>
    Tow,

    /// <summary>On its way home.</summary>
    Home,
}

/// <summary>A mob in a boarding party. <see cref="MobBoardingSystem"/> adds and removes it.</summary>
[RegisterComponent, Access(typeof(MobBoardingSystem))]
public sealed partial class MobBoardingComponent : Component
{
    [ViewVariables]
    public MobBoardingParty Party = default!;

    [ViewVariables]
    public MobBoardingGroup? Group;

    [ViewVariables]
    public MobBoardingStage Stage;

    /// <summary>Where at home the mob set out from.</summary>
    [ViewVariables]
    public EntityCoordinates Origin;

    /// <summary>The item, body or person the mob is after.</summary>
    [ViewVariables]
    public EntityUid? Target;

    /// <summary>The free bed someone is taken to.</summary>
    [ViewVariables]
    public EntityUid? Bed;

    /// <summary>The room the mob goes to, by a floor tile in it.</summary>
    [ViewVariables]
    public Vector2i? Room;

    /// <summary>What the mob took on this trip.</summary>
    [ViewVariables]
    public List<EntityUid> Taken = new();

    [ViewVariables]
    public int Trips;

    /// <summary>Where it last got in, and whether rooms are left that it can't reach from there.</summary>
    [ViewVariables]
    public EntityCoordinates? WentIn;

    [ViewVariables]
    public bool CutOff;

    [ViewVariables]
    public int Failed;

    /// <summary>How far from its goal the mob's last failed walk ended.</summary>
    [ViewVariables]
    public float FailedAt = float.MaxValue;

    /// <summary>Whether it leaves the boarded ship the way it came in, not by the exit nearest home.</summary>
    [ViewVariables]
    public bool OwnWayBack;

    /// <summary>Another opening it leaves the boarded ship by, once the way it came in has failed it.</summary>
    [ViewVariables]
    public MobBoardingEntry? WayOut;

    /// <summary>The openings it has failed to leave by.</summary>
    [ViewVariables]
    public readonly List<EntityCoordinates> TriedOut = new();

    /// <summary>
    /// Whether it leaves its own ship by the opening nearest on foot, not by the airlock nearest the other ship.
    /// </summary>
    [ViewVariables]
    public bool NearWayOut;

    /// <summary>When the take, treatment or prying under way is over.</summary>
    [ViewVariables]
    public TimeSpan? BusyUntil;

    /// <summary>The airlock it pries open to get out of a hull or back into its own.</summary>
    [ViewVariables]
    public EntityUid? Prying;

    [ViewVariables]
    public int Treatments;

    /// <summary>Counts stages and targets, so a plan made for an earlier one is dropped.</summary>
    [ViewVariables]
    public int Revision;

    /// <summary>
    /// Where it last got anywhere, since when it hasn't, and when it last cleared debris out of its way.
    /// </summary>
    [ViewVariables]
    public EntityCoordinates? StuckAt;

    [ViewVariables]
    public TimeSpan StuckSince;

    [ViewVariables]
    public TimeSpan HeavedAt;

    /// <summary>What the mob wanted before it joined.</summary>
    [ViewVariables]
    public List<MobWant>? OldWants;

    /// <summary>How the mob ends a fight otherwise, put aside while it is out.</summary>
    [ViewVariables]
    public WGNpcIntentComponent? OldIntent;
}

/// <summary>A boarding under way.</summary>
public sealed class MobBoardingParty
{
    public EntityUid Home;
    public EntityUid Target;
    public MobBoardingPurpose Purpose = default!;
    public readonly List<EntityUid> Members = new();
    public readonly List<MobBoardingGroup> Groups = new();

    /// <summary>Ways in that nobody got through.</summary>
    public readonly List<EntityCoordinates> Shut = new();

    /// <summary>A floor tile of each room searched or found shut.</summary>
    public readonly List<Vector2i> Searched = new();

    /// <summary>The living aboard whom the party fights, as of the last look.</summary>
    public readonly HashSet<EntityUid> Hostiles = new();

    /// <summary>The downed and dead aboard, as of the last look.</summary>
    public readonly List<EntityUid> Fallen = new();

    /// <summary>How many set out, and how many of them died or were lost.</summary>
    public int Strength;
    public int Lost;

    /// <summary>The party's own dead, to be brought home.</summary>
    public readonly List<EntityUid> Dead = new();

    /// <summary>When a group stops waiting for the others. Null until the first is at its way in.</summary>
    public TimeSpan? GoAt;

    public TimeSpan MusterUntil;

    /// <summary>Until when members who can't get out of their own ship keep trying.</summary>
    public TimeSpan LeaveBy;

    public TimeSpan Until;
    public bool Out;
    public TimeSpan? UnderWaySince;

    /// <summary>Whether nobody could get to the helm of the target, so the party leaves it once it moves off.</summary>
    public bool HelmShut;

    /// <summary>Why everyone is on the way home. Null while they aren't.</summary>
    public string? Recalled;
}

/// <summary>The boarders who use one way in.</summary>
public sealed class MobBoardingGroup
{
    public readonly List<EntityUid> Members = new();
    public MobBoardingEntry Entry;
    public bool Ready;

    /// <summary>Whether anyone got in this way.</summary>
    public bool Entered;

    /// <summary>The one who works on the door while the rest hang back.</summary>
    public EntityUid? Opener;

    /// <summary>Tries at the shut door of the way in.</summary>
    public int Tries;

    /// <summary>How long the group keeps clear of a charge it set.</summary>
    public TimeSpan ClearUntil;
}

/// <summary>A way into a ship.</summary>
/// <param name="Door">The door or the piece of hull in it, if any.</param>
/// <param name="Outside">Where a group waits: beside the hull, or at its own port when the ships are docked.</param>
/// <param name="Inside">Where the group goes in to.</param>
/// <param name="Docked">Whether it leads through a docked port.</param>
/// <param name="Hull">Whether it has to be blown through the hull first.</param>
public readonly record struct MobBoardingEntry(EntityUid? Door, EntityCoordinates Outside, EntityCoordinates Inside,
    bool Docked, bool Hull = false);
