using Robust.Shared.Prototypes;

namespace Content.Shared._WG.Numob;

/// <summary>Components whose loose items floor searches read from a list per grid, not an area lookup.</summary>
[Prototype]
public sealed partial class MobItemIndexPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>Component names, as in YAML, such as <c>BallisticAmmoProvider</c>.</summary>
    [DataField(required: true)]
    public List<string> Components = new();
}
