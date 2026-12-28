using Content.Shared._WG.Numob;

namespace Content.Server._WG.Numob;

/// <summary>The motives a numob's family gave it. A mob without it acts as if it wanted everything.</summary>
[RegisterComponent]
public sealed partial class MobMotiveComponent : Component
{
    [ViewVariables]
    public MobMotiveProfile Profile = MobMotiveProfile.Empty;

    /// <summary>Who the mob is stepping away from, while it refuses being cuffed or stripped by them.</summary>
    [ViewVariables]
    public EntityUid? RefuseFrom;

    /// <summary>When the step away ends and the mob plans as usual again.</summary>
    [ViewVariables]
    public TimeSpan RefuseUntil;

    /// <summary>Until when a refusal of <see cref="RefuseFrom"/> counts as answered and isn't answered again.</summary>
    [ViewVariables]
    public TimeSpan AnsweredUntil;

    /// <summary>When the mob is next checked for a drag, cuffs to slip and being stranded. Spread over mobs.</summary>
    [ViewVariables]
    public TimeSpan NextScan;

    /// <summary>Whether the mob's paths may cross open space, as of its last scan.</summary>
    [ViewVariables]
    public bool Outside;

    /// <summary>When a mob whose home is gone next looks for a grid to shelter in, after finding none.</summary>
    [ViewVariables]
    public TimeSpan NextShelterTry;

    /// <summary>When a cuffed mob that breaks free next tries its cuffs.</summary>
    [ViewVariables]
    public TimeSpan NextBreakout;

    /// <summary>Until when a cuffed mob stands still for its try at the cuffs to start.</summary>
    [ViewVariables]
    public TimeSpan BreakoutUntil;

    /// <summary>The grid the mob last had as its leash home, to tell when that home is destroyed.</summary>
    [ViewVariables]
    public EntityUid? Home;

    /// <summary>Whether the mob is stranded and follows its chain (<see cref="MobPurposeEntry.Stranded"/>).</summary>
    [ViewVariables]
    public bool Stranded;

    /// <summary>Since when the mob has been cut off from home, before it counts as stranded.</summary>
    [ViewVariables]
    public TimeSpan? CutSince;

    /// <summary>When a stranded mob next radios for help.</summary>
    [ViewVariables]
    public TimeSpan NextSignal;
}

/// <summary>A family's motives merged into arrays indexed by enum, so a check is one lookup.</summary>
public sealed class MobMotiveProfile
{
    public static readonly MobMotiveProfile Empty = new(string.Empty);

    /// <summary>The motives it was built from, for the debug command.</summary>
    public readonly string Name;

    public MobPurposeKind? Purpose;

    public MobStrandedStep[] Stranded = Array.Empty<MobStrandedStep>();

    public readonly MobValueEntry?[] Values = new MobValueEntry?[Enum.GetValues<MobValue>().Length];

    public readonly MobRefusalResponse?[] Refuses = new MobRefusalResponse?[Enum.GetValues<MobRefusal>().Length];

    public MobMotiveProfile(string name)
    {
        Name = name;
    }
}

/// <summary>What <see cref="MobMotiveSystem.Worth"/> makes of an act: its band, and a score, zero for a veto.</summary>
public readonly record struct MobWorth(MobBand Band, float Score)
{
    public bool Allowed => Score > 0f;
}
