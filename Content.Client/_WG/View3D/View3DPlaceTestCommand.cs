using Robust.Client.Placement;
using Robust.Shared.Console;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client._WG.View3D;

/// <summary>
/// Console command that starts placing an object the way the entity spawner does, so the placement ghost can
/// be checked without opening the spawner window. With no arguments it stops placing.
/// </summary>
public sealed partial class View3DPlaceTestCommand : LocalizedEntityCommands
{
    /// <summary>
    /// How far from the player the engine lets a placement go, in tiles. The entity spawner uses the same.
    /// </summary>
    private const int Reach = 2;

    [Dependency] private PlacementSystem _placement = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override string Command => "wg_view3d_placetest";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length == 0)
        {
            _placement.Clear();
            shell.WriteLine(Loc.GetString("cmd-wg_view3d_placetest-stopped"));
            return;
        }

        if (args.Length != 1 || !_prototypes.TryIndex<EntityPrototype>(args[0], out var prototype))
        {
            shell.WriteError(Loc.GetString("cmd-wg_view3d_placetest-help"));
            return;
        }

        _placement.BeginPlacing(new PlacementInformation
        {
            PlacementOption = prototype.PlacementMode,
            EntityType = prototype.ID,
            Range = Reach,
            IsTile = false,
        });
        shell.WriteLine(Loc.GetString("cmd-wg_view3d_placetest-started", ("id", prototype.ID)));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1
            ? CompletionResult.FromHintOptions(
                CompletionHelper.PrototypeIDs<EntityPrototype>(), Loc.GetString("cmd-wg_view3d_placetest-hint"))
            : CompletionResult.Empty;
    }
}
