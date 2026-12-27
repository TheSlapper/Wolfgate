using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom.Prototype.Array;

namespace Content.Shared._WG.Numob;

/// <summary>What a mob wants: its purpose, how much it values each need and what it refuses.</summary>
[Prototype]
public sealed partial class MobMotivePrototype : IPrototype, IInheritingPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [ParentDataField(typeof(AbstractPrototypeIdArraySerializer<MobMotivePrototype>))]
    public string[]? Parents { get; private set; }

    [NeverPushInheritance]
    [AbstractDataField]
    public bool Abstract { get; private set; }

    /// <summary>Motives this one brings along. Each merges first, so this motive's own entries win.</summary>
    [DataField]
    public List<ProtoId<MobMotivePrototype>> Includes = new();

    /// <summary>What the mob is there to do, and what it does when that can't be done.</summary>
    [DataField]
    public MobPurposeEntry? Purpose;

    /// <summary>How much the mob cares about each need, and the levels where it starts and stops.</summary>
    [DataField, AlwaysPushInheritance]
    public Dictionary<MobValue, MobValueEntry> Values = new();

    /// <summary>What the mob won't let happen to it, and what it does instead.</summary>
    [DataField, AlwaysPushInheritance]
    public Dictionary<MobRefusal, MobRefusalResponse> Refuses = new();
}

/// <summary>A mob's purpose and its fallback when the purpose can't be met.</summary>
[DataDefinition]
public sealed partial class MobPurposeEntry
{
    [DataField(required: true)]
    public MobPurposeKind Kind;

    /// <summary>What the mob tries, in order, when it is cut off from its home. It always ends by holding.</summary>
    [DataField]
    public List<MobStrandedStep> Stranded = new();
}

/// <summary>How much a mob cares about one need.</summary>
[DataDefinition]
public sealed partial class MobValueEntry
{
    /// <summary>How much the need counts against others in the same band.</summary>
    [DataField]
    public float Weight = 1f;

    /// <summary>The need's level, from 0 (none) to 1 (full), below which the mob starts acting on it.</summary>
    [DataField]
    public float Want = 1f;

    /// <summary>The need's level at which the mob stops, even partway through.</summary>
    [DataField]
    public float Enough = 1f;
}

/// <summary>What a mob is there to do.</summary>
public enum MobPurposeKind : byte
{
    Survive,
    Guard,
    Raid,
    Crew,
    Civilian,
}

/// <summary>One step a mob tries when cut off from its home.</summary>
public enum MobStrandedStep : byte
{
    ReturnHome,
    SeekShelter,
    Signal,
    Hold,
}

/// <summary>A need a mob can value. Health, Hunger and Thirst have levels. The rest only weigh.</summary>
public enum MobValue : byte
{
    Health,
    Hunger,
    Thirst,
    Allies,
    Loot,
    Ship,
}

/// <summary>Something done to a mob that it may refuse.</summary>
public enum MobRefusal : byte
{
    Cuffed,
    Dragged,
    Stripped,
}

/// <summary>What a mob does about something it refuses.</summary>
public enum MobRefusalResponse : byte
{
    Fight,
    Flee,
    BreakFree,
}

/// <summary>An action a mob may take, as <c>MobMotiveSystem.Worth</c> judges it.</summary>
public enum MobAct : byte
{
    Eat,
    Drink,
    Medicate,
    Vend,
    Improvise,
    Loot,
    Patrol,
    GoOutside,
    Aid,
    Rescue,
    Rest,
}

/// <summary>How urgent an act is. A higher band always beats a lower one, the score orders acts in one.</summary>
public enum MobBand : byte
{
    Idle,
    Improvised,
    Values,
    Purpose,
    Survival,
    Refusal,
}
