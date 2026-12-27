namespace Content.Server._WG.Numob;

/// <summary>
/// Lets a mob switch the lights it wears or holds as a player would: off while it lurks, on where it is dark, off
/// again where it is light.
/// </summary>
[RegisterComponent]
public sealed partial class MobLightsComponent : Component
{
    /// <summary>Seconds between looks at its lights.</summary>
    [DataField]
    public float CheckInterval = 2f;

    /// <summary>Seconds a mob must have stood in good light before it switches its own off.</summary>
    [DataField]
    public float LitOff = 10f;

    /// <summary>Since when the mob has stood in good light with its own on.</summary>
    [ViewVariables]
    public TimeSpan? LitSince;

    [ViewVariables]
    public TimeSpan NextCheck;
}
