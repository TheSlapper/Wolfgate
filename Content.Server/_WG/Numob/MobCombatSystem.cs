using Content.Shared.Containers.ItemSlots;
using Content.Shared.Explosion.Components;
using Content.Shared.Interaction;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>Gun reads for numob's fighting branches: what the mob holds, what it fires, how far it keeps and clear shots.</summary>
public sealed partial class MobCombatSystem : EntitySystem
{
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private MobInventorySystem _inventory = default!;
    [Dependency] private MobSensesSystem _senses = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const double CloseSpread = 20;
    private const double LongSpread = 8;

    private readonly Dictionary<(EntityUid Owner, EntityUid Target), bool> _clearShots = new();
    private GameTick _clearShotsTick;

    /// <summary>Ticks a clear-shot answer stands for: a tenth of a second, less than a step of movement.</summary>
    private const uint ClearShotTicks = 3;

    private readonly Dictionary<(string Gun, string Round), MobGunClass> _gunClasses = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        _gunClasses.Clear();
    }

    /// <summary>Whether the mob has a gun to fire.</summary>
    public bool HasGun(EntityUid uid)
    {
        return _gun.TryGetGun(uid, out _);
    }

    /// <summary>Whether the mob has a clear line to the target. Kept for <see cref="ClearShotTicks"/>.</summary>
    public bool HasClearShot(EntityUid uid, EntityUid target)
    {
        if (!Exists(target))
            return false;

        var tick = _timing.CurTick;
        if (tick < _clearShotsTick || tick.Value - _clearShotsTick.Value >= ClearShotTicks)
        {
            _clearShots.Clear();
            _clearShotsTick = tick;
        }

        if (_clearShots.TryGetValue((uid, target), out var clear))
            return clear;

        var distance = (_transform.GetWorldPosition(target) - _transform.GetWorldPosition(uid)).Length();
        clear = _interaction.InRangeUnobstructed(uid, target, distance + 0.1f, MobCoverSystem.BulletMask);
        _clearShots[(uid, target)] = clear;
        return clear;
    }

    /// <summary>True while a visible hostile is within the stand distance and the mob's gun has rounds.</summary>
    public bool StandsAndFires(EntityUid uid)
    {
        return TryComp<MobKeepDistanceComponent>(uid, out var keep)
            && keep.StandDistance > 0f
            && _senses.Sense(uid) is { Hostile: not null, HostileVisible: true } senses
            && senses.HostileDistance <= keep.StandDistance
            && HasGun(uid)
            && !HasEmptyGun(uid);
    }

    /// <summary>Sorts a gun by the range it is meant for, from its spread, wielding and the round it fires.</summary>
    public MobGunClass GetGunClass(EntityUid gun)
    {
        if (!TryComp<GunComponent>(gun, out var comp))
            return MobGunClass.None;

        // Cached per gun and round, since the class depends on what is loaded. A gun with no round isn't cached.
        var round = TryGetRound(gun);
        var id = MetaData(gun).EntityPrototype?.ID;
        (string, string)? key = id != null && round is { } loaded ? (id, loaded.Id) : null;
        if (key is { } cachedKey && _gunClasses.TryGetValue(cachedKey, out var cached))
            return cached;

        var result = MobGunClass.Medium;
        if (round != null && _proto.TryIndex(round.Value, out var cartridge))
        {
            if (cartridge.TryComp<ProjectileSpreadComponent>(out var spread, _factory) && spread.Count > 1)
                result = MobGunClass.Close;
            else if (cartridge.TryComp<CartridgeAmmoComponent>(out var ammo, _factory)
                && _proto.TryIndex(ammo.Prototype, out var projectile)
                && projectile.TryComp<ExplosiveComponent>(out _, _factory))
                result = MobGunClass.Explosive;
        }

        if (result == MobGunClass.Medium)
        {
            if (comp.MaxAngle.Degrees >= CloseSpread)
                result = MobGunClass.Close;
            else if (HasComp<WieldableComponent>(gun) && comp.MaxAngle.Degrees <= LongSpread)
                result = MobGunClass.Long;
        }

        if (key is { } newKey)
            _gunClasses[newKey] = result;

        return result;
    }

    private EntProtoId? TryGetRound(EntityUid gun)
    {
        if (TryComp<BallisticAmmoProviderComponent>(gun, out var ballistic) && ballistic.Proto is { } own)
            return own;

        if (_itemSlots.TryGetSlot(gun, "gun_magazine", out var slot)
            && TryComp<BallisticAmmoProviderComponent>(slot.Item, out var magazine))
            return magazine.Proto;

        return TryComp<RevolverAmmoProviderComponent>(gun, out var revolver) ? revolver.FillPrototype : null;
    }

    /// <summary>The distance the mob backs off to from a hostile, for the gun it holds.</summary>
    public float KeepDistance(EntityUid uid, MobKeepDistanceComponent keep)
    {
        if (!TryComp<MobEngageRangeComponent>(uid, out var engage) || !_gun.TryGetGun(uid, out var gun))
            return keep.Distance;

        var scale = keep.Distance / 3f;
        return scale * GetGunClass(gun) switch
        {
            MobGunClass.Close => engage.CloseMin,
            MobGunClass.Long => engage.LongMin,
            MobGunClass.Explosive => engage.ExplosiveMin,
            _ => engage.MediumMin,
        };
    }

    /// <summary>How far out from the hostile the mob looks for cover to fire from, for the gun it holds.</summary>
    public float FireBand(EntityUid uid, float fallback)
    {
        if (!TryComp<MobEngageRangeComponent>(uid, out var engage) || !_gun.TryGetGun(uid, out var gun))
            return fallback;

        return GetGunClass(gun) switch
        {
            MobGunClass.Close => engage.CloseBand,
            MobGunClass.Long => engage.LongBand,
            MobGunClass.Explosive => engage.ExplosiveBand,
            _ => engage.MediumBand,
        };
    }

    /// <summary>Whether the mob's gun has no rounds or needs racking.</summary>
    public bool HasEmptyGun(EntityUid uid)
    {
        if (!_gun.TryGetGun(uid, out var gun))
            return false;

        return _inventory.IsEmpty(gun);
    }

    /// <summary>
    /// Switches the mob's gun to full auto, as a player does with the gun's fire mode verb, when it has it.
    /// </summary>
    public void SelectFullAuto(EntityUid uid)
    {
        if (!_gun.TryGetGun(uid, out var gun) || (gun.Comp.AvailableModes & SelectiveFire.FullAuto) == 0)
            return;

        // Each cycle steps to the next mode the gun has, so this ends within one pass of them.
        for (var i = 0; i < 4 && gun.Comp.SelectedMode != SelectiveFire.FullAuto; i++)
        {
            _gun.CycleFire(gun, gun.Comp, uid);
        }
    }
}
