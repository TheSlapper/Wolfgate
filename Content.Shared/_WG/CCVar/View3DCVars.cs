using Robust.Shared.Configuration;

namespace Content.Shared._WG.CCVar;

/// <summary>
/// Settings of the 3D view.
/// </summary>
[CVarDefs]
public sealed class View3DCVars
{
    /// <summary>
    /// Whether players may use the 3D view. While off, its option is hidden and <see cref="Enabled"/> does nothing.
    /// </summary>
    public static readonly CVarDef<bool> Allowed =
        CVarDef.Create("wg.view3d.allowed", false, CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Whether this player has the 3D view switched on.
    /// </summary>
    public static readonly CVarDef<bool> Enabled =
        CVarDef.Create("wg.view3d.enabled", false, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// The view3DSettings prototype the 3D view uses.
    /// </summary>
    public static readonly CVarDef<string> Settings =
        CVarDef.Create("wg.view3d.settings", "WGIsometric", CVar.CLIENTONLY);

    /// <summary>
    /// Debug: outline whatever is under the mouse in the 3D view.
    /// </summary>
    public static readonly CVarDef<bool> ShowPick =
        CVarDef.Create("wg.view3d.show_pick", false, CVar.CLIENTONLY);

    /// <summary>
    /// Debug: lay flat world overlays on the floor of the 3D view at all times.
    /// </summary>
    public static readonly CVarDef<bool> FlatOverlays =
        CVarDef.Create("wg.view3d.flat_overlays", false, CVar.CLIENTONLY);
}
