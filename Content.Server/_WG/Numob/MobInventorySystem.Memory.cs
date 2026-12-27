using Content.Shared.Hands;
using Content.Shared.Inventory.Events;

namespace Content.Server._WG.Numob;

/// <summary>Remembers the ammo search's last answer per mob, gun and kind.</summary>
public sealed partial class MobInventorySystem
{
    private readonly Dictionary<(EntityUid Mob, EntityUid Gun, bool Fuller), (EntityUid? Item, TimeSpan At)>
        _ammoMemory = new();
    private readonly List<(EntityUid, EntityUid, bool)> _ammoForget = new();
    private TimeSpan _nextAmmoSweep;

    private static readonly TimeSpan AmmoSweepGap = TimeSpan.FromSeconds(10);

    private void InitializeAmmoMemory()
    {
        SubscribeLocalEvent<MobInventoryComponent, DidEquipHandEvent>((uid, _, _) => ForgetAmmo(uid));
        SubscribeLocalEvent<MobInventoryComponent, DidUnequipHandEvent>((uid, _, _) => ForgetAmmo(uid));
        SubscribeLocalEvent<MobInventoryComponent, DidEquipEvent>((uid, _, _) => ForgetAmmo(uid));
        SubscribeLocalEvent<MobInventoryComponent, DidUnequipEvent>((uid, _, _) => ForgetAmmo(uid));
    }

    /// <summary>Drops the mob's remembered ammo answers, as its hands or slots changed.</summary>
    private void ForgetAmmo(EntityUid uid)
    {
        if (_ammoMemory.Count == 0)
            return;

        foreach (var key in _ammoMemory.Keys)
        {
            if (key.Mob == uid)
                _ammoForget.Add(key);
        }

        foreach (var key in _ammoForget)
        {
            _ammoMemory.Remove(key);
        }

        _ammoForget.Clear();
    }

    /// <summary>The remembered answer, if it is fresh and the item is still there and free to the mob.</summary>
    private bool TryRecallAmmo(EntityUid uid, EntityUid gun, bool fuller, MobInventoryComponent? comp, out bool found,
        out EntityUid item)
    {
        found = false;
        item = default;
        if (comp == null
            || comp.AmmoMemory <= TimeSpan.Zero
            || !_ammoMemory.TryGetValue((uid, gun, fuller), out var memory)
            || _timing.CurTime - memory.At >= comp.AmmoMemory)
            return false;

        if (memory.Item is not { } stored)
            return true;

        if (TerminatingOrDeleted(stored) || !_errands.Free(uid, stored))
            return false;

        if (!_items.IsCarried(uid, stored))
        {
            if (_container.IsEntityInContainer(stored)
                || !TryComp<MobItemUseComponent>(uid, out var use)
                || Transform(stored).GridUid is not { } grid
                || grid != Transform(uid).GridUid
                || !_transform.InRange(stored, uid, use.SearchRange))
                return false;
        }

        found = true;
        item = stored;
        return true;
    }

    private void RememberAmmo(EntityUid uid, EntityUid gun, bool fuller, MobInventoryComponent? comp, EntityUid? item)
    {
        if (comp != null && comp.AmmoMemory > TimeSpan.Zero)
            _ammoMemory[(uid, gun, fuller)] = (item, _timing.CurTime);
    }

    /// <summary>Drops answers older than any mob keeps them, now and then.</summary>
    private void SweepAmmoMemory()
    {
        var now = _timing.CurTime;
        if (now < _nextAmmoSweep || _ammoMemory.Count == 0)
            return;

        _nextAmmoSweep = now + AmmoSweepGap;
        foreach (var (key, memory) in _ammoMemory)
        {
            if (now - memory.At >= AmmoSweepGap)
                _ammoForget.Add(key);
        }

        foreach (var key in _ammoForget)
        {
            _ammoMemory.Remove(key);
        }

        _ammoForget.Clear();
    }
}
