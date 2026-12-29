using Robust.Shared.Prototypes;

namespace Content.Server._WG.Numob.Boarding;

/// <summary>Has the crew's ship board a ship it beat (<see cref="MobBoardingSystem"/>).</summary>
[RegisterComponent, Access(typeof(MobBoardingSystem))]
public sealed partial class MobTakesPrizesComponent : Component
{
    [DataField(required: true)]
    public MobBoardingPurpose Purpose = new();

    /// <summary>The farthest a beaten ship may be, in tiles, for the crew to go after it.</summary>
    [DataField]
    public float Range = 2500f;
}

/// <summary>What a boarding party looks for, how many go and for how long.</summary>
[DataDefinition]
public sealed partial class MobBoardingPurpose
{
    /// <summary>What the party looks for in each room, first to last.</summary>
    [DataField(required: true)]
    public List<MobBoardingGoal> Goals = new();

    /// <summary>What the party takes, most wanted first. Empty: what each mob wants anyway.</summary>
    [DataField]
    public List<MobWant> Wants = new();

    /// <summary>Whether what was taken is put down at home. Otherwise the mob keeps it.</summary>
    [DataField]
    public bool Unloads = true;

    /// <summary>The most mobs that go.</summary>
    [DataField]
    public int MaxParty = 8;

    /// <summary>The fewest mobs in a group. A party too small for two such groups uses one way in.</summary>
    [DataField]
    public int GroupSize = 2;

    /// <summary>The most times one mob goes over.</summary>
    [DataField]
    public int MaxTrips = 3;

    /// <summary>The most things one mob takes on a trip.</summary>
    [DataField]
    public int MaxItems = 6;

    /// <summary>What each of the party brings, such as a tool for shut doors.</summary>
    [DataField]
    public List<EntProtoId> Kit = new();

    /// <summary>
    /// What one mob of each group brings. With a charge that sticks on, the group may blow its way through the hull.
    /// </summary>
    [DataField]
    public List<EntProtoId> GroupKit = new();

    /// <summary>How long the party has to get into its suits.</summary>
    [DataField]
    public TimeSpan MusterTime = TimeSpan.FromSeconds(60);

    /// <summary>How long a group at its way in waits for the others.</summary>
    [DataField]
    public TimeSpan WaitTime = TimeSpan.FromSeconds(20);

    /// <summary>How long after setting out the party turns back.</summary>
    [DataField]
    public TimeSpan MaxTime = TimeSpan.FromMinutes(10);

    /// <summary>The share of the party that may go down before the rest turn back.</summary>
    [DataField]
    public float MaxLosses = 0.5f;

    /// <summary>
    /// Enemies on their feet per boarder on theirs at which, once anyone is down, the party turns back.
    /// </summary>
    [DataField]
    public float MostOdds = 1.5f;

    /// <summary>The tank pressure in kPa below which a mob that has to cross open space turns back.</summary>
    [DataField]
    public float LeastAir = 350f;
}

/// <summary>Something a boarding party looks for.</summary>
public enum MobBoardingGoal : byte
{
    /// <summary>Enemies who are down but alive: killed.</summary>
    Finish,

    /// <summary>Items on the floor and in storage.</summary>
    Items,

    /// <summary>What the dead and downed carry.</summary>
    Bodies,
}
