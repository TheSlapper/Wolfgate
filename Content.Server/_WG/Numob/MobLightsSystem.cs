using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.NPC;
using Content.Shared.Toggleable;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>
/// Switches a mob's lights through the player's own toggle action: off while it lurks, on where its spot is dark
/// without them, off again once it has stood in good light a while.
/// </summary>
public sealed partial class MobLightsSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private NumobSystem _ai = default!;
    [Dependency] private MobSensesSystem _senses = default!;
    [Dependency] private MobLurkSystem _lurk = default!;
    [Dependency] private UnpoweredFlashlightSystem _flashlights = default!;

    /// <summary>Where a worn light shines from, best first. A PDA's own light is the last resort.</summary>
    private static readonly string[] LightSlots = { "head", "belt", "outerClothing", "pocket1", "pocket2" };

    private const string PdaSlot = "id";

    private readonly List<Entity<HandheldLightComponent>> _lights = new();
    private Entity<UnpoweredFlashlightComponent>? _pda;

    public override void Update(float frameTime)
    {
        if (!_ai.Running)
            return;

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<ActiveNPCComponent, MobLightsComponent, MobSensesComponent>();
        while (query.MoveNext(out var uid, out _, out var comp, out var senses))
        {
            if (now < comp.NextCheck)
                continue;

            comp.NextCheck = now + _ai.Pace(uid, TimeSpan.FromSeconds(comp.CheckInterval));
            if (!FindLights(uid))
                continue;

            if (_lurk.ShouldLurk(uid))
            {
                comp.LitSince = null;
                SwitchAll(uid, false);
                continue;
            }

            var on = AnyOn();
            if (_senses.LightAt(uid, senses.LightRange, true, now, senses.WellLit) < senses.WellLit)
            {
                comp.LitSince = null;
                if (!on)
                    SwitchBest(uid);
            }
            else if (!on)
                comp.LitSince = null;
            else if (now - (comp.LitSince ??= now) >= TimeSpan.FromSeconds(comp.LitOff))
                SwitchAll(uid, false);
        }
    }

    /// <summary>Gathers the lights the mob wears or holds. False when it has none.</summary>
    private bool FindLights(EntityUid uid)
    {
        _lights.Clear();
        _pda = _inventory.TryGetSlotEntity(uid, PdaSlot, out var pda)
            && TryComp<UnpoweredFlashlightComponent>(pda, out var glow)
            ? (pda.Value, glow)
            : null;
        foreach (var slot in LightSlots)
        {
            if (_inventory.TryGetSlotEntity(uid, slot, out var item))
                AddLight(item.Value);
        }

        foreach (var held in _hands.EnumerateHeld(uid))
        {
            AddLight(held);
        }

        return _lights.Count > 0 || _pda != null;
    }

    private void AddLight(EntityUid item)
    {
        if (TryComp<HandheldLightComponent>(item, out var light))
            _lights.Add((item, light));
    }

    private bool AnyOn()
    {
        foreach (var light in _lights)
        {
            if (light.Comp.Activated)
                return true;
        }

        return _pda?.Comp.LightOn == true;
    }

    /// <summary>Switches on the first light that has charge, as one is enough; the PDA's when none has.</summary>
    private void SwitchBest(EntityUid uid)
    {
        foreach (var light in _lights)
        {
            RaiseLocalEvent(light, new ToggleActionEvent { Performer = uid });
            if (light.Comp.Activated)
                return;
        }

        if (_pda is { } pda)
            _flashlights.SetLight(pda.AsNullable(), true, uid);
    }

    /// <summary>Presses the toggle of every light not already in the wanted state, as a player's hotbar does.</summary>
    private void SwitchAll(EntityUid uid, bool on)
    {
        foreach (var light in _lights)
        {
            if (light.Comp.Activated == on)
                continue;

            RaiseLocalEvent(light, new ToggleActionEvent { Performer = uid });
        }

        if (!on && _pda is { } pda)
            _flashlights.SetLight(pda.AsNullable(), false, uid);
    }
}
