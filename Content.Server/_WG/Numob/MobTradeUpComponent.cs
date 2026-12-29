namespace Content.Server._WG.Numob;

/// <summary>
/// Makes a calm mob swap its gun and its armour for better ones on the floor and on bodies it may loot.
/// </summary>
[RegisterComponent, Access(typeof(MobTradeUpSystem))]
public sealed partial class MobTradeUpComponent : Component
{
    /// <summary>How many times better than its own a find has to be.</summary>
    [DataField]
    public float Margin = 1.25f;

    /// <summary>How much slowness counts against armour: 0 ignores it, 1 counts it as much as protection.</summary>
    [DataField]
    public float SpeedWeight = 0.5f;

    /// <summary>Shots a second a semi-automatic gun is counted as firing at most.</summary>
    [DataField]
    public float SemiAutoRate = 4f;

    /// <summary>Spare magazines it takes along with a gun.</summary>
    [DataField]
    public int Spares = 4;

    /// <summary>Loose rounds it takes along with a gun that has no magazine.</summary>
    [DataField]
    public int LooseSpares = 16;

    /// <summary>The slot whose armour it compares.</summary>
    [DataField]
    public string ArmourSlot = "outerClothing";

    /// <summary>How far it looks.</summary>
    [DataField]
    public float Range = 8f;

    [DataField]
    public TimeSpan ScanInterval = TimeSpan.FromSeconds(5);

    /// <summary>How long a gun swap takes. Taking it off a body takes at least as long as a strip.</summary>
    [DataField]
    public TimeSpan GunTime = TimeSpan.FromSeconds(1.5);

    /// <summary>How long changing armour takes. Taking it off a body takes at least as long as a strip.</summary>
    [DataField]
    public TimeSpan ArmourTime = TimeSpan.FromSeconds(4);

    /// <summary>Starts for one item that never reach it before the mob is done with it.</summary>
    [DataField]
    public int SeekTries = 3;

    /// <summary>What it means to swap to.</summary>
    [ViewVariables]
    public EntityUid? Target;

    /// <summary>Starts for <see cref="Target"/> so far.</summary>
    [ViewVariables]
    public int Seeks;

    [ViewVariables]
    public TimeSpan NextScan;

    /// <summary>When the swap under way is over.</summary>
    [ViewVariables]
    public TimeSpan SwapAt;

    /// <summary>Items it dropped for better ones, couldn't use or couldn't reach.</summary>
    [ViewVariables]
    public HashSet<EntityUid> Done = new();
}
