using System.Linq;
using Content.Shared._WG.NpcUnits;
using Content.Shared.Clothing.Components;
using Content.Shared.Item;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.NpcUnits;

public sealed partial class WGNpcUnitSystem
{
    private const string SuitSlot = "outerClothing";
    private const string HeadSlot = "head";

    /// <summary>
    /// Where a weapon goes, in order, as <see cref="WGNpcUnitSystem.Kit"/>'s traits draw from these slots.
    /// </summary>
    private static readonly string[] WeaponSlots = { "back", "suitstorage", "belt" };

    private static readonly string[] SidearmSlots = { "pocket2", "pocket1", "belt", "suitstorage" };
    private static readonly string[] BagSlots = { "belt", "back" };
    private static readonly string[] PocketSlots = { "pocket1", "pocket2" };

    /// <summary>Loose rounds are carried one by one, so a unit never gets more than this many.</summary>
    private const int MaxLooseRounds = 40;

    private const int SidearmSpares = 2;

    /// <summary>Puts the config's own suit and guns in place of the outfit's.</summary>
    private void GiveGear(EntityUid uid, WGNpcUnitConfig config, List<string>? unfit)
    {
        if (config.Suit is { } suit)
            GiveSuit(uid, suit, unfit);

        if (config.Weapon != null || config.Sidearm != null)
        {
            RemoveGuns(uid);
            if (config.Sidearm is { } sidearm)
                GiveWeapon(uid, sidearm, SidearmSlots, Math.Min(SidearmSpares, config.Spares), unfit);
            if (config.Weapon is { } weapon)
                GiveWeapon(uid, weapon, WeaponSlots, config.Spares, unfit);
        }

        _crewEva.FitSuitHelmet(uid);
    }

    private void GiveSuit(EntityUid uid, EntProtoId proto, List<string>? unfit)
    {
        var suit = SpawnAttachedTo(proto, Transform(uid).Coordinates);
        if (!_inventory.CanEquip(uid, suit, SuitSlot, out _))
        {
            unfit?.Add(Name(suit));
            Del(suit);
            return;
        }

        // Taking a suit off drops what hangs from it.
        _inventory.TryGetSlotEntity(uid, "suitstorage", out var stored);
        if (_inventory.TryGetSlotEntity(uid, SuitSlot, out var old))
        {
            _inventory.TryUnequip(uid, SuitSlot, silent: true, force: true);
            Del(old.Value);
        }

        // The suit's own helmet takes the place of the outfit's.
        if (HasHelmet(suit) && _inventory.TryGetSlotEntity(uid, HeadSlot, out var hat))
        {
            _inventory.TryUnequip(uid, HeadSlot, silent: true, force: true);
            Del(hat.Value);
        }

        _inventory.TryEquip(uid, suit, SuitSlot, silent: true, force: true);
        if (stored is { } item && Exists(item) && !_inventory.TryEquip(uid, item, "suitstorage", silent: true)
            && !Pack(uid, item))
            Del(item);
    }

    private bool HasHelmet(EntityUid suit)
    {
        if (!TryComp<ToggleableClothingComponent>(suit, out var toggleable))
            return false;

        foreach (var (_, slot) in toggleable.ClothingUids)
        {
            if (slot == HeadSlot)
                return true;
        }

        return false;
    }

    /// <summary>Takes the outfit's guns off the unit with the ammo they use.</summary>
    private void RemoveGuns(EntityUid uid)
    {
        var carried = new List<EntityUid>();
        foreach (var worn in _inventory.GetHandOrInventoryEntities(uid))
        {
            carried.Add(worn);
            if (TryComp<StorageComponent>(worn, out var storage))
                carried.AddRange(storage.Container.ContainedEntities);
        }

        var guns = carried.Where(HasComp<GunComponent>).ToList();
        foreach (var item in carried)
        {
            if (!guns.Contains(item) && HasComp<ItemComponent>(item)
                && guns.Any(gun => _mobInventory.TakesAmmo(gun, item)))
                Del(item);
        }

        foreach (var gun in guns)
        {
            Del(gun);
        }
    }

    /// <summary>Gives the unit a loaded weapon and spares for it.</summary>
    private void GiveWeapon(EntityUid uid, EntProtoId proto, string[] slots, int spares, List<string>? unfit)
    {
        var coordinates = Transform(uid).Coordinates;
        var weapon = SpawnAttachedTo(proto, coordinates);
        EntProtoId ammo = default;
        var takesAmmo = HasComp<GunComponent>(weapon) && _mobInventory.TryGetFill(weapon, out ammo);
        if (takesAmmo)
            _mobInventory.LoadEmpty(weapon, ammo);

        if (!Wear(uid, weapon, slots) && !_hands.TryPickupAnyHand(uid, weapon, false, animate: false)
            && !Pack(uid, weapon))
        {
            unfit?.Add(Name(weapon));
            Del(weapon);
            return;
        }

        if (!takesAmmo || spares <= 0)
            return;

        var count = _mobInventory.TakesLooseRounds(weapon)
            ? Math.Min(spares * Math.Max(1, _mobInventory.Capacity(weapon)), MaxLooseRounds)
            : spares;
        for (var i = 0; i < count; i++)
        {
            var spare = SpawnAttachedTo(ammo, coordinates);
            if (Pack(uid, spare) || Wear(uid, spare, PocketSlots))
                continue;

            Del(spare);
            return;
        }
    }

    private bool Wear(EntityUid uid, EntityUid item, string[] slots)
    {
        foreach (var slot in slots)
        {
            if (!_inventory.TryGetSlotEntity(uid, slot, out _) && _inventory.TryEquip(uid, item, slot, silent: true))
                return true;
        }

        return false;
    }

    private bool Pack(EntityUid uid, EntityUid item)
    {
        foreach (var slot in BagSlots)
        {
            if (_inventory.TryGetSlotEntity(uid, slot, out var bag) && HasComp<StorageComponent>(bag)
                && _storage.Insert(bag.Value, item, out _, playSound: false))
                return true;
        }

        return false;
    }
}
