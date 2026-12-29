using Content.Shared._WG.NpcCrew;
using Robust.Shared.Prototypes;

namespace Content.Shared._WG.NpcUnits;

/// <summary>A ready-made unit in the NPC Units window.</summary>
[Prototype("wgNpcUnit")]
public sealed partial class WGNpcUnitPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public LocId Name;

    /// <summary>Heading it is listed under.</summary>
    [DataField(required: true)]
    public LocId Group;

    [DataField(required: true)]
    public WGNpcUnitConfig Config = new();

    /// <summary>
    /// Numob traits (<c>mobTrait</c>) it gets on top of the family's. Server prototypes, so named as text.
    /// </summary>
    [DataField]
    public List<string> Traits = new();

    /// <summary>Components it gets, such as an accent.</summary>
    [DataField(serverOnly: true)]
    public ComponentRegistry Components = new();
}

/// <summary>What a skill level means for a unit: its numob trait and the full set of difficulty numbers.</summary>
[Prototype("wgNpcUnitLevel")]
public sealed partial class WGNpcUnitLevelPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public WGCrewSkill Skill;

    /// <summary>Numob trait (<c>mobTrait</c>) of the level. A server prototype, so named as text.</summary>
    [DataField(required: true)]
    public string Trait = string.Empty;

    [DataField(required: true)]
    public WGNpcUnitTuning Tuning = new();
}
