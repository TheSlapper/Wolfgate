using Robust.Shared.Prototypes;

namespace Content.Shared._WG.NpcUnits;

/// <summary>A unit saved to a file on an admin's own PC.</summary>
[DataDefinition]
public sealed partial class WGNpcUnitSave
{
    [DataField(required: true)]
    public string Name = string.Empty;

    /// <summary>The preset it was made from.</summary>
    [DataField]
    public ProtoId<WGNpcUnitPrototype>? Preset;

    [DataField(required: true)]
    public WGNpcUnitConfig Config = new();
}
