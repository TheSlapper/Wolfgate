using Content.Shared.Movement.Systems;

namespace Content.Shared._WG.View3D;

/// <summary>
/// Turns a player's camera by any angle when their client asks, through the game's own camera turning.
/// </summary>
public sealed partial class View3DTurnSystem : EntitySystem
{
    [Dependency] private SharedMoverController _mover = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();
        SubscribeAllEvent<View3DTurnEvent>(OnTurn);
    }

    private void OnTurn(View3DTurnEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } body || !double.IsFinite(msg.Turn.Theta))
            return;

        _mover.RotateCamera(body, msg.Turn.Reduced());
    }
}
