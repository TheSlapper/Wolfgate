using System.Numerics;
using Content.Client.Clickable;
using Content.Client.Gameplay;
using Robust.Client.Graphics;
using Robust.Client.State;
using Robust.Shared.Console;

namespace Content.Client._WG.View3D;

/// <summary>
/// Console command that checks the game can click everything the 3D view draws, or lists what is under one pixel.
/// It goes through the game's own click path, so it also tests the hook in GameplayStateBase.
/// </summary>
public sealed partial class View3DPickTestCommand : LocalizedEntityCommands
{
    private const int Samples = 5;

    [Dependency] private IEyeManager _eyes = default!;
    [Dependency] private IStateManager _states = default!;

    private readonly List<View3DHit> _hits = new();
    private readonly Dictionary<EntityUid, Result> _results = new();

    /// <summary>
    /// What the sweep found for one entity.
    /// </summary>
    private struct Result
    {
        public bool Tried;
        public bool Picked;
        public EntityUid? Blocker;
    }

    public override string Command => "wg_view3d_picktest";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (_eyes.MainViewport is not View3DViewport view || _states.CurrentState is not GameplayStateBase game)
        {
            shell.WriteError(Loc.GetString("cmd-wg_view3d_picktest-off"));
            return;
        }

        if (args.Length == 0)
        {
            Sweep(shell, view, game);
            return;
        }

        if (args.Length != 2 || !float.TryParse(args[0], out var x) || !float.TryParse(args[1], out var y))
        {
            shell.WriteError(Loc.GetString("cmd-wg_view3d_picktest-help"));
            return;
        }

        var clicked = Clicked(view, game, new Vector2(x, y));
        shell.WriteLine(clicked is { } target
            ? Loc.GetString(
                "cmd-wg_view3d_picktest-game", ("name", Name(target)),
                ("entity", EntityManager.GetNetEntity(target).ToString()))
            : Loc.GetString("cmd-wg_view3d_picktest-game-none"));

        view.Picker.Pick(new Vector2(x, y), _hits);
        if (_hits.Count == 0)
        {
            shell.WriteLine(Loc.GetString("cmd-wg_view3d_picktest-nothing"));
            return;
        }

        for (var index = 0; index < _hits.Count; index++)
        {
            var hit = _hits[index];
            shell.WriteLine(Loc.GetString(
                "cmd-wg_view3d_picktest-at",
                ("place", index + 1),
                ("name", Name(hit.Uid)),
                ("entity", EntityManager.GetNetEntity(hit.Uid).ToString()),
                ("kind", hit.Kind.ToString())));
        }
    }

    private static EntityUid? Clicked(View3DViewport view, GameplayStateBase game, Vector2 pixel)
    {
        return game.GetClickedEntity(view.PixelToMap(pixel + view.GlobalPixelPosition));
    }

    private void Sweep(IConsoleShell shell, View3DViewport view, GameplayStateBase game)
    {
        var picker = view.Picker;
        var size = view.PixelSize;
        _results.Clear();

        foreach (var piece in picker.Pieces)
        {
            var result = _results.GetValueOrDefault(piece.Uid);
            for (var across = 0; across < Samples && !result.Picked; across++)
            {
                for (var up = 0; up < Samples && !result.Picked; up++)
                {
                    var share = new Vector2((across + 0.5f) / Samples, (up + 0.5f) / Samples);
                    var bottom = Vector2.Lerp(piece.A.Pixel, piece.B.Pixel, share.X);
                    var top = Vector2.Lerp(piece.D.Pixel, piece.C.Pixel, share.X);
                    var pixel = Vector2.Lerp(bottom, top, share.Y);
                    if (pixel.X < 0f || pixel.Y < 0f || pixel.X >= size.X || pixel.Y >= size.Y)
                        continue;

                    result.Tried = true;
                    if (Clicked(view, game, pixel) is not { } clicked)
                        continue;

                    if (clicked == piece.Uid)
                        result.Picked = true;
                    else
                        result.Blocker ??= clicked;
                }
            }

            _results[piece.Uid] = result;
        }

        var drawn = 0;
        var missed = 0;
        foreach (var (uid, result) in _results)
        {
            if (!result.Tried)
                continue;

            drawn++;
            if (result.Picked)
                continue;

            missed++;
            var entity = EntityManager.GetNetEntity(uid).ToString();
            if (!EntityManager.HasComponent<ClickableComponent>(uid))
            {
                shell.WriteLine(
                    Loc.GetString("cmd-wg_view3d_picktest-unclickable", ("name", Name(uid)), ("entity", entity)));
                continue;
            }

            shell.WriteLine(result.Blocker is { } blocker
                ? Loc.GetString(
                    "cmd-wg_view3d_picktest-covered", ("name", Name(uid)), ("entity", entity),
                    ("blocker", Name(blocker)))
                : Loc.GetString("cmd-wg_view3d_picktest-hollow", ("name", Name(uid)), ("entity", entity)));
        }

        shell.WriteLine(Loc.GetString("cmd-wg_view3d_picktest-summary", ("drawn", drawn), ("missed", missed)));
    }

    private string Name(EntityUid uid)
    {
        return EntityManager.TryGetComponent(uid, out MetaDataComponent? meta) ? meta.EntityName : uid.ToString();
    }
}
