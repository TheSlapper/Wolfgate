using Content.Shared._WG.NpcUnits;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.NpcUnits;

/// <summary>An NPC placed from the NPC Units window.</summary>
[RegisterComponent, Access(typeof(WGNpcUnitSystem))]
public sealed partial class WGNpcUnitComponent : Component
{
    [ViewVariables]
    public WGNpcUnitConfig Config = new();

    /// <summary>The preset it was made from, whose numob traits it has.</summary>
    [ViewVariables]
    public ProtoId<WGNpcUnitPrototype>? Preset;

    /// <summary>Numob trait of its skill level.</summary>
    [ViewVariables]
    public string LevelTrait = string.Empty;

    /// <summary>Its skill level's numbers with the config's own over them; none is null.</summary>
    [ViewVariables]
    public WGNpcUnitTuning Tuning = new();
}
