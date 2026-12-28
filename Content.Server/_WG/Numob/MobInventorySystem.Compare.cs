using Content.Shared.Damage;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Numob;

public sealed partial class MobInventorySystem
{
    /// <summary>Whether the gun can be reloaded with the item.</summary>
    public bool TakesAmmo(EntityUid gun, EntityUid item)
    {
        return TryGetAmmoWhitelist(gun, out var whitelist, out _) && _whitelist.IsWhitelistPass(whitelist, item);
    }

    /// <summary>The magazine or round a gun comes with, which spares for it are made of.</summary>
    public bool TryGetFill(EntityUid gun, out EntProtoId ammo)
    {
        string? fill = null;
        if (TryGetSlot(gun, MagazineSlot, out var magazine))
            fill = magazine.StartingItem ?? (magazine.Item is { } loaded ? MetaData(loaded).EntityPrototype?.ID : null);
        else if (TryGetContainerSlot(gun, out var container))
            fill = container.StartingItem;
        else if (TryComp<RevolverAmmoProviderComponent>(gun, out var revolver))
            fill = revolver.FillPrototype;
        else if (TryComp<BallisticAmmoProviderComponent>(gun, out var ballistic))
            fill = ballistic.Proto;

        ammo = fill ?? string.Empty;
        return fill != null;
    }

    /// <summary>Puts a magazine or bolt in a gun whose slot for one is empty.</summary>
    public void LoadEmpty(EntityUid gun, EntProtoId ammo)
    {
        if (!TryGetSlot(gun, MagazineSlot, out var slot) && !TryGetContainerSlot(gun, out slot) || slot.HasItem)
            return;

        var item = SpawnAttachedTo(ammo, Transform(gun).Coordinates);
        if (!_slots.TryInsert(gun, slot, item, null))
            Del(item);
    }

    /// <summary>
    /// Damage a second the gun does with what it is loaded with, every shot hitting. Semi-automatic fire is counted no
    /// faster than <paramref name="semiAutoRate"/> shots a second.
    /// </summary>
    public float DamageRate(EntityUid gun, float semiAutoRate)
    {
        if (!TryComp<GunComponent>(gun, out var comp))
            return 0f;

        var rate = comp.SelectedMode switch
        {
            SelectiveFire.SemiAuto => MathF.Min(comp.FireRateModified, semiAutoRate),
            SelectiveFire.Burst when comp.BurstFireRate > 0f => comp.ShotsPerBurstModified
                / (comp.ShotsPerBurstModified / comp.BurstFireRate + comp.BurstCooldown),
            _ => comp.FireRateModified,
        };

        return rate * comp.DamageModifier * ShotDamage(gun, 2);
    }

    /// <summary>Damage of the next shot from a gun, magazine or round.</summary>
    private float ShotDamage(EntityUid source, int depth)
    {
        if (TryComp<HitscanBatteryAmmoProviderComponent>(source, out var beam))
            return ShotDamage(beam.HitscanEntityProto);
        if (TryComp<ProjectileBatteryAmmoProviderComponent>(source, out var charge))
            return ShotDamage(charge.Prototype);
        if (TryComp<BasicEntityAmmoProviderComponent>(source, out var basic))
            return ShotDamage(basic.Proto);
        if (TryComp<BallisticAmmoProviderComponent>(source, out var ballistic))
            return ballistic.Entities.Count > 0 ? ShotDamage(ballistic.Entities[^1], 0) : ShotDamage(ballistic.Proto);

        if (TryComp<RevolverAmmoProviderComponent>(source, out var revolver))
        {
            foreach (var round in revolver.AmmoSlots)
            {
                if (round is { } loaded && !(TryComp<CartridgeAmmoComponent>(loaded, out var spent) && spent.Spent))
                    return ShotDamage(loaded, 0);
            }

            return ShotDamage(revolver.FillPrototype);
        }

        if (TryComp<CartridgeAmmoComponent>(source, out var cartridge))
            return ShotDamage(cartridge.Prototype);

        if (depth > 0 && (TryGetSlot(source, MagazineSlot, out var slot) || TryGetContainerSlot(source, out slot)))
            return slot.Item is { } held ? ShotDamage(held, depth - 1) : 0f;

        return ShotDamage(MetaData(source).EntityPrototype?.ID);
    }

    /// <summary>Damage of a round, projectile or beam prototype, with every pellet it splits into.</summary>
    private float ShotDamage(string? id)
    {
        if (id == null || !_proto.TryIndex<EntityPrototype>(id, out var proto))
            return 0f;

        if (proto.TryComp<CartridgeAmmoComponent>(out var cartridge, _factory))
            return cartridge.Prototype.Id == id ? 0f : ShotDamage(cartridge.Prototype);

        if (proto.TryComp<HitscanBasicDamageComponent>(out var beam, _factory))
            return BodyDamage(beam.Damage);

        var damage = proto.TryComp<ProjectileComponent>(out var projectile, _factory)
            ? BodyDamage(projectile.Damage)
            : 0f;
        if (!proto.TryComp<ProjectileSpreadComponent>(out var spread, _factory) || spread.Count <= 1)
            return damage;

        var pellet = spread.Proto.Id != id && _proto.TryIndex(spread.Proto, out var pelletProto)
                     && pelletProto.TryComp<ProjectileComponent>(out var other, _factory)
            ? BodyDamage(other.Damage)
            : damage;
        return damage + pellet * (spread.Count - 1);
    }

    /// <summary>What a hit does to a body: structural damage only hurts walls and machines.</summary>
    private static float BodyDamage(DamageSpecifier damage)
    {
        return (damage.GetTotal() - damage.DamageDict.GetValueOrDefault("Structural")).Float();
    }
}
