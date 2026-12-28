using Content.Shared._WG.CCVar;
using Robust.Shared.Configuration;

namespace Content.Client._WG.View3D;

/// <summary>
/// Says whether the 3D view is on.
/// </summary>
public static class View3DSwitch
{
    /// <summary>
    /// True when the server allows the 3D view and the player has it switched on.
    /// </summary>
    public static bool IsOn(IConfigurationManager config)
    {
        return config.GetCVar(View3DCVars.Allowed) && config.GetCVar(View3DCVars.Enabled);
    }
}
