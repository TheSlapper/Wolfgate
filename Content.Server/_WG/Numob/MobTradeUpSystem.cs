using Content.Server.Atmos.Components;
using Content.Shared.Armor;
using Content.Shared.Clothing;
using Content.Shared.Clothing.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Components;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>Finds better guns and armour for mobs with <see cref="MobTradeUpComponent"/> and swaps them in.</summary>
public sealed partial class MobTradeUpSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private MobEvaGearSystem _evaGear = default!;
    [Dependency] private MobEvaSystem _eva = default!;
    [Dependency] private MobInventorySystem _mobInventory = default!;
    [Dependency] private MobItemUseSystem _items = default!;
    [Dependency] private MobLootSystem _loot = default!;
    [Dependency] private MobSensesSystem _senses = default!;
    [Dependency] private NumobSystem _ai = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    /// <summary>How deep in a body's bags it looks.</summary>
    private const int Depth = 2;

    /// <summary>Protection is capped here, so armour that lets nothing through still has a finite score.</summary>
    private const float MaxProtection = 0.95f;

    /// <summary>How far round a gun on the floor its spare ammo may lie, loose or on a body.</summary>
    private const float SpareRange = 1.5f;

    private static readonly string[] ArmourTypes = { "Blunt", "Slash", "Piercing", "Heat" };

    private readonly HashSet<Entity<ItemComponent>> _floor = new();
    private readonly HashSet<Entity<ItemComponent>> _near = new();
    private readonly HashSet<Entity<MobStateComponent>> _bodies = new();
    private readonly HashSet<Entity<MobStateComponent>> _nearBodies = new();
    private readonly List<EntityUid> _candidates = new();
    private readonly List<EntityUid> _spares = new();
    private readonly List<(EntityUid Item, string Slot)> _worn = new();

    public override void Update(float frameTime)
    {
        if (!_ai.Running)
            return;

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MobTradeUpComponent, ActiveNPCComponent>();
        while (query.MoveNext(out var uid, out var comp, out _))
        {
            if (now < comp.NextScan)
                continue;

            comp.NextScan = now + _ai.Pace(uid, comp.ScanInterval);
            Entity<MobTradeUpComponent> ent = (uid, comp);
            if (!_mobInventory.IsCalm(uid))
            {
                comp.Target = null;
                continue;
            }

            if (comp.Target is { } target && Wants(ent, target))
                continue;

            comp.Done.RemoveWhere(done => !Exists(done));
            comp.Seeks = 0;
            comp.Target = Find(ent);
        }
    }

    /// <summary>The nearest find in sight worth a swap, one it already carries first.</summary>
    private EntityUid? Find(Entity<MobTradeUpComponent> ent)
    {
        _candidates.Clear();
        Collect(ent, Depth);
        foreach (var carried in _candidates)
        {
            if (Wants(ent, carried))
                return carried;
        }

        var own = _transform.GetMapCoordinates(ent);
        var nearest = ent.Comp.Range;
        EntityUid? found = null;

        _floor.Clear();
        _lookup.GetEntitiesInRange(own, ent.Comp.Range, _floor, LookupFlags.Uncontained);
        foreach (var item in _floor)
        {
            if (IsGear(ent, item))
                Consider(ent, item, item, own, ref nearest, ref found);
        }

        if (!TryComp<MobLootComponent>(ent, out var loot) || !loot.Bodies)
            return found;

        _bodies.Clear();
        _lookup.GetEntitiesInRange(own, ent.Comp.Range, _bodies);
        foreach (var body in _bodies)
        {
            if (!_loot.CanLootBody((ent, loot), body))
                continue;

            _candidates.Clear();
            Collect((body, ent.Comp), Depth);
            foreach (var item in _candidates)
            {
                Consider(ent, item, body, own, ref nearest, ref found);
            }
        }

        return found;
    }

    private void Consider(Entity<MobTradeUpComponent> ent, EntityUid item, EntityUid at, MapCoordinates own,
        ref float nearest, ref EntityUid? found)
    {
        var position = _transform.GetMapCoordinates(at);
        var distance = (position.Position - own.Position).Length();
        if (distance > nearest || !Wants(ent, item) || !_senses.CanSee(own, position))
            return;

        nearest = distance;
        found = item;
    }

    /// <summary>Lists the guns and armour an entity holds, in its bags too.</summary>
    private void Collect(Entity<MobTradeUpComponent> holder, int depth)
    {
        Collect(holder.Owner, holder.Comp, depth);
    }

    private void Collect(EntityUid holder, MobTradeUpComponent comp, int depth)
    {
        if (depth <= 0 || !TryComp<ContainerManagerComponent>(holder, out var manager))
            return;

        foreach (var container in _container.GetAllContainers(holder, manager))
        {
            foreach (var item in container.ContainedEntities)
            {
                if (IsGear(comp, item))
                    _candidates.Add(item);
                else if (HasComp<ItemComponent>(item))
                    Collect(item, comp, depth - 1);
            }
        }
    }

    private bool IsGear(MobTradeUpComponent comp, EntityUid item)
    {
        return HasComp<GunComponent>(item) || IsArmour(comp, item);
    }

    private bool IsArmour(MobTradeUpComponent comp, EntityUid item)
    {
        return HasComp<ArmorComponent>(item) && TryComp<ClothingComponent>(item, out var clothing)
               && clothing.Slots.HasFlag(SlotFlags.OUTERCLOTHING) && !HasComp<AttachedClothingComponent>(item);
    }

    /// <summary>Whether the item is free for the mob to take and enough better than what it has.</summary>
    public bool Wants(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        if (TerminatingOrDeleted(item) || ent.Comp.Done.Contains(item) || HasComp<UnremoveableComponent>(item))
            return false;

        if (!_items.IsCarried(ent, item) && !_items.IsFree(ent, item) && !IsOnLootableBody(ent, item))
            return false;

        return HasComp<GunComponent>(item) ? WantsGun(ent, item) : IsArmour(ent.Comp, item) && WantsArmour(ent, item);
    }

    private bool IsOnLootableBody(EntityUid uid, EntityUid item)
    {
        return TryGetBody(item, out var body) && TryComp<MobLootComponent>(uid, out var loot) && loot.Bodies
               && _loot.CanLootBody((uid, loot), body);
    }

    /// <summary>The mob that wears, holds or has the item in a bag.</summary>
    private bool TryGetBody(EntityUid item, out EntityUid body)
    {
        body = default;
        if (!_container.TryGetOuterContainer(item, Transform(item), out var container))
            return false;

        body = container.Owner;
        return HasComp<MobStateComponent>(body);
    }

    private bool WantsGun(Entity<MobTradeUpComponent> ent, EntityUid gun)
    {
        // An unarmed mob arms itself by its own rules.
        if (!TryGetOwnGun(ent, out var own, out var rate) || own == gun || _mobInventory.GetAmmo(gun) == 0)
            return false;

        return _mobInventory.DamageRate(gun, ent.Comp.SemiAutoRate)
               >= MathF.Max(1f, rate) * ent.Comp.Margin
               && (_mobInventory.Recharges(gun) || _mobInventory.CarriesAmmo(ent, gun) || HasSpares(ent, gun));
    }

    /// <summary>
    /// The best gun in the mob's hands and slots that it can still fire or feed. One in a bag is a find.
    /// </summary>
    private bool TryGetOwnGun(Entity<MobTradeUpComponent> ent, out EntityUid gun, out float rate)
    {
        gun = default;
        rate = 0f;
        foreach (var item in _inventory.GetHandOrInventoryEntities(ent.Owner))
        {
            if (!HasComp<GunComponent>(item)
                || _mobInventory.GetAmmo(item) == 0 && !_mobInventory.Recharges(item)
                    && !_mobInventory.CarriesAmmo(ent, item))
                continue;

            var own = _mobInventory.DamageRate(item, ent.Comp.SemiAutoRate);
            if (gun.IsValid() && own <= rate)
                continue;

            gun = item;
            rate = own;
        }

        return gun.IsValid();
    }

    private bool HasSpares(EntityUid uid, EntityUid gun)
    {
        FindSpares(uid, gun);
        return _spares.Count > 0;
    }

    /// <summary>Lists the ammo for the gun on the body that has it, or on the floor and the bodies round it.</summary>
    private void FindSpares(EntityUid uid, EntityUid gun)
    {
        _spares.Clear();
        if (TryGetBody(gun, out var body))
        {
            if (body != uid)
                FindSparesOn(body, gun, Depth);
            return;
        }

        var position = _transform.GetMapCoordinates(gun);
        _near.Clear();
        _lookup.GetEntitiesInRange(position, SpareRange, _near, LookupFlags.Uncontained);
        foreach (var item in _near)
        {
            if (item.Owner != gun && _mobInventory.TakesAmmo(gun, item) && _mobInventory.GetAmmo(item) != 0)
                _spares.Add(item);
        }

        if (!TryComp<MobLootComponent>(uid, out var loot) || !loot.Bodies)
            return;

        _nearBodies.Clear();
        _lookup.GetEntitiesInRange(position, SpareRange, _nearBodies);
        foreach (var near in _nearBodies)
        {
            if (_loot.CanLootBody((uid, loot), near))
                FindSparesOn(near, gun, Depth);
        }
    }

    private void FindSparesOn(EntityUid holder, EntityUid gun, int depth)
    {
        if (depth <= 0 || !TryComp<ContainerManagerComponent>(holder, out var manager))
            return;

        foreach (var container in _container.GetAllContainers(holder, manager))
        {
            foreach (var item in container.ContainedEntities)
            {
                if (item == gun)
                    continue;

                if (_mobInventory.TakesAmmo(gun, item))
                {
                    if (_mobInventory.GetAmmo(item) != 0)
                        _spares.Add(item);
                }
                else if (HasComp<ItemComponent>(item) && !HasComp<GunComponent>(item))
                    FindSparesOn(item, gun, depth - 1);
            }
        }
    }

    private bool WantsArmour(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        if (!_inventory.HasSlot(ent, ent.Comp.ArmourSlot))
            return false;

        _inventory.TryGetSlotEntity(ent, ent.Comp.ArmourSlot, out var worn);
        if (worn == item || worn != null && HasComp<UnremoveableComponent>(worn))
            return false;

        if (worn != null && HasComp<PressureProtectionComponent>(worn) && !HasComp<PressureProtectionComponent>(item))
            return false;

        return ArmourScore(ent.Comp, item) >= ArmourScore(ent.Comp, worn) * ent.Comp.Margin
               && _eva.InBreathableAir(ent, 0.1f);
    }

    /// <summary>
    /// How many times longer the armour keeps its wearer up, less for one that slows them. 1 is no armour.
    /// </summary>
    private float ArmourScore(MobTradeUpComponent comp, EntityUid? item)
    {
        if (item is not { } armour)
            return 1f;

        var let = 1f;
        if (TryComp<ArmorComponent>(armour, out var armor))
        {
            var total = 0f;
            foreach (var type in ArmourTypes)
            {
                total += armor.Modifiers.Coefficients.GetValueOrDefault(type, 1f);
            }

            let = MathF.Max(1f - MaxProtection, total / ArmourTypes.Length);
        }

        var speed = TryComp<ClothingSpeedModifierComponent>(armour, out var modifier) ? modifier.SprintModifier : 1f;
        return MathF.Pow(MathF.Max(0.1f, speed), comp.SpeedWeight) / let;
    }

    /// <summary>Counts a start for the find; after too many that never reach it the mob is done with it.</summary>
    public void NoteSeek(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        if (++ent.Comp.Seeks > ent.Comp.SeekTries)
            GiveUp(ent, item);
    }

    /// <summary>Leaves the find alone from now on.</summary>
    public void GiveUp(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        ent.Comp.Done.Add(item);
        ent.Comp.Target = null;
    }

    /// <summary>Starts a swap and notes when it is over. A find on a body warns its owner as a strip does.</summary>
    public void Begin(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        if (TerminatingOrDeleted(item))
            return;

        var time = HasComp<GunComponent>(item) ? ent.Comp.GunTime : ent.Comp.ArmourTime;
        if (TryGetBody(item, out var body) && body != ent.Owner)
            time = _loot.StripTime(ent, body, item, time);

        ent.Comp.SwapAt = _timing.CurTime + time;
    }

    /// <summary>Makes the swap. The mob is done with the find if it can't.</summary>
    public bool Swap(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        ent.Comp.Target = null;
        if (!_mobInventory.IsCalm(ent) || !Wants(ent, item))
            return false;

        if (!_items.IsCarried(ent, item)
            && !_interaction.InRangeUnobstructed(ent.Owner, TryGetBody(item, out var body) ? body : item))
        {
            ent.Comp.Done.Add(item);
            return false;
        }

        var swapped = HasComp<GunComponent>(item) ? SwapGun(ent, item) : SwapArmour(ent, item);
        if (!swapped)
            ent.Comp.Done.Add(item);

        if (_ai.Tracing)
            _ai.TraceNote(ent, "trade-up", $"{(swapped ? "swapped to" : "couldn't use")} {ToPrettyString(item)}");
        return swapped;
    }

    private bool SwapGun(Entity<MobTradeUpComponent> ent, EntityUid gun)
    {
        if (!TryGetOwnGun(ent, out var old, out _))
            return false;

        // Read before the gun leaves the body its spares are on.
        FindSpares(ent, gun);
        _mobInventory.Unwield(ent, old);
        LeaveBehind(ent, old);

        _mobInventory.Unstow(gun);
        if (!_mobInventory.EquipAnyDrawSlot(ent, gun) && !_hands.TryPickupAnyHand(ent, gun, false, animate: false))
        {
            // It can't carry the find: back to the old gun.
            if (!_mobInventory.EquipAnyDrawSlot(ent, old))
                _hands.TryPickupAnyHand(ent, old, false, animate: false);
            return false;
        }

        var left = _mobInventory.TakesLooseRounds(gun) ? ent.Comp.LooseSpares : ent.Comp.Spares;
        foreach (var spare in _spares)
        {
            if (left <= 0)
                break;

            if (TakeSpare(ent, old, gun, spare))
                left--;
        }

        return true;
    }

    /// <summary>Packs a spare, dropping ammo only the old gun took when there is no room.</summary>
    private bool TakeSpare(Entity<MobTradeUpComponent> ent, EntityUid old, EntityUid gun, EntityUid spare)
    {
        while (!_mobInventory.TakeInto(ent, spare))
        {
            if (!TryFindOldAmmo(ent, ent, old, gun, Depth, out var useless))
                return false;

            LeaveBehind(ent, useless);
        }

        return true;
    }

    private bool TryFindOldAmmo(EntityUid uid, EntityUid holder, EntityUid old, EntityUid gun, int depth,
        out EntityUid found)
    {
        found = default;
        if (depth <= 0 || !TryComp<ContainerManagerComponent>(holder, out var manager))
            return false;

        foreach (var container in _container.GetAllContainers(holder, manager))
        {
            foreach (var item in container.ContainedEntities)
            {
                if (HasComp<GunComponent>(item) || !HasComp<ItemComponent>(item))
                    continue;

                if (_mobInventory.TakesAmmo(old, item) && !_mobInventory.TakesAmmo(gun, item))
                {
                    found = item;
                    return true;
                }

                if (TryFindOldAmmo(uid, item, old, gun, depth - 1, out found))
                    return true;
            }
        }

        return false;
    }

    private bool SwapArmour(Entity<MobTradeUpComponent> ent, EntityUid armour)
    {
        var slot = ent.Comp.ArmourSlot;

        // Taking armour off drops what hangs from it, so everything worn is noted and put back after.
        _worn.Clear();
        if (_inventory.TryGetContainerSlotEnumerator(ent.Owner, out var slots))
        {
            while (slots.MoveNext(out var container))
            {
                if (container.ContainedEntity is { } worn)
                    _worn.Add((worn, container.ID));
            }
        }

        EntityUid? old = null;
        if (_inventory.TryGetSlotEntity(ent, slot, out var current))
        {
            if (!_inventory.TryUnequip(ent, slot, silent: true))
                return false;

            old = current;
        }

        _mobInventory.Unstow(armour);
        var equipped = _inventory.TryEquip(ent, armour, slot, silent: true);
        if (!equipped && old != null)
            _inventory.TryEquip(ent, old.Value, slot, silent: true);

        foreach (var (worn, name) in _worn)
        {
            if (worn != old && Exists(worn) && !HasComp<AttachedClothingComponent>(worn) && !_items.IsCarried(ent, worn)
                && !_inventory.TryEquip(ent, worn, name, silent: true))
                _mobInventory.TakeInto(ent, worn);
        }

        if (equipped && old != null)
            Forget(ent, old.Value);

        _evaGear.RaiseHelmet(ent);
        return equipped;
    }

    /// <summary>Drops an item for good.</summary>
    private void LeaveBehind(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        if (!_hands.IsHolding(ent.Owner, item, out _) || !_hands.TryDrop(ent.Owner, item, checkActionBlocker: false))
            _mobInventory.Unstow(item);

        Forget(ent, item);
    }

    /// <summary>Keeps the mob from picking an item it dropped back up.</summary>
    private void Forget(Entity<MobTradeUpComponent> ent, EntityUid item)
    {
        ent.Comp.Done.Add(item);
        if (TryComp<MobLootComponent>(ent, out var loot))
            loot.Done.Add(item);
    }
}
