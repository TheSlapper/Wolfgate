using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Server.Console;
using Robust.Shared.Console;

namespace Content.Server._WG.NpcUnits;

/// <summary>Opens the NPC Units window for the calling admin. Also gates the Wolfgate tab button.</summary>
[AdminCommand(AdminFlags.Spawn)]
public sealed partial class WGNpcUnitsCommand : LocalizedEntityCommands
{
    [Dependency] private IServerConsoleHost _console = default!;

    public override string Command => "wg_npcunits";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is not { } player)
        {
            shell.WriteError(Loc.GetString("cmd-wg_npcunits-no-player"));
            return;
        }

        _console.RemoteExecuteCommand(player, "wg_npcunitsui");
    }
}
