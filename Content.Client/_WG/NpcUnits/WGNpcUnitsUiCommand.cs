using Content.Shared.Administration;
using Robust.Shared.Console;

namespace Content.Client._WG.NpcUnits;

/// <summary>
/// Opens the NPC Units window. Sent by the server's wg_npcunits command, which does the permission check.
/// </summary>
[AnyCommand]
public sealed class WGNpcUnitsUiCommand : LocalizedCommands
{
    public override string Command => "wg_npcunitsui";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        new WGNpcUnitWindow().OpenCentered();
    }
}
