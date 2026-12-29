using System.Linq;
using Content.Client.Lobby;
using Content.Shared._WG.NpcCrew;
using Content.Shared._WG.NpcUnits;
using Content.Shared.Clothing.Components;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.NPC.Prototypes;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Client.GameObjects;
using Robust.Client.Placement;
using Robust.Client.UserInterface;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._WG.NpcUnits;

/// <summary>Places NPC units with the mouse, dresses their previews and keeps the admin's saved ones.</summary>
public sealed partial class WGNpcUnitClientSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private PlacementSystem _placement = default!;

    /// <summary>Raised with the server's answer to a placement, and whether it is a problem.</summary>
    public event Action<string, bool>? ResultReceived;

    /// <summary>Raised when unit placement starts or stops.</summary>
    public event Action? PlacingChanged;

    /// <summary>Whether the mouse is placing units now.</summary>
    public bool Placing => _placement.IsActive && _placement.Hijack is WGNpcUnitPlacementHijack;

    private bool _wasPlacing;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<WGNpcUnitSpawnResultEvent>(ev => ResultReceived?.Invoke(ev.Message, ev.IsError));
    }

    // PlacementChanged comes before the placement is cleared, so the state is watched instead.
    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (_wasPlacing == Placing)
            return;

        _wasPlacing = Placing;
        PlacingChanged?.Invoke();
    }

    /// <summary>Starts placing units. Each click asks for the unit as it is set at that moment.</summary>
    public void StartPlacing(Func<(WGNpcUnitConfig Config, ProtoId<WGNpcUnitPrototype>? Preset)?> unit)
    {
        if (unit() is not { } first)
            return;

        _placement.BeginPlacing(new PlacementInformation
        {
            PlacementOption = "PlaceFree",
            IsTile = false,
            Range = 2,
        }, new WGNpcUnitPlacementHijack(this, unit, first.Config));
    }

    public void StopPlacing()
    {
        if (Placing)
            _placement.Clear();
    }

    public void RequestSpawn(WGNpcUnitConfig config, ProtoId<WGNpcUnitPrototype>? preset, EntityCoordinates coordinates,
        Direction direction)
    {
        RaiseNetworkEvent(new WGNpcUnitSpawnRequestEvent(config, preset, GetNetCoordinates(coordinates), direction));
    }

    /// <summary>Spawns a dressed doll of the unit for a preview. The caller deletes it.</summary>
    public EntityUid SpawnDoll(WGNpcUnitConfig config)
    {
        var species = config.Species.FirstOrDefault(id => _proto.HasIndex(id));
        var profile = new HumanoidCharacterProfile();
        if (_proto.HasIndex(species))
            profile = profile.WithSpecies(species);

        var doll = _ui.GetUIController<LobbyUIController>().LoadProfileEntity(profile, null, false);
        if (config.Outfits.Count > 0 && _proto.TryIndex(config.Outfits[0], out var outfit)
            && _inventory.TryGetSlots(doll, out var slots))
        {
            foreach (var slot in slots)
            {
                var item = ((IEquipmentLoadout) outfit).GetGear(slot.Name);
                if (item.Length > 0)
                    Wear(doll, item, slot.Name);
            }
        }

        if (config.Suit is { } suit)
            Wear(doll, suit, "outerClothing");
        if (config.Weapon is { } weapon)
            Wear(doll, weapon, "back", true);

        return doll;
    }

    /// <summary>Makes the mouse's placement ghost look like the unit.</summary>
    public void ShowGhost(WGNpcUnitConfig config)
    {
        var doll = SpawnDoll(config);
        if (TryComp<SpriteComponent>(doll, out var sprite))
            _placement.PreparePlacementSprite((doll, sprite));
        Del(doll);
    }

    /// <summary>Puts an item on the doll in place of what it wears there, or only in a free slot.</summary>
    private void Wear(EntityUid doll, string proto, string slot, bool onlyFree = false)
    {
        if (!_proto.HasIndex<EntityPrototype>(proto))
            return;

        if (_inventory.TryGetSlotEntity(doll, slot, out _))
        {
            if (onlyFree || !_inventory.TryUnequip(doll, slot, out var old, silent: true, force: true, reparent: false))
                return;

            Del(old.Value);
        }

        var item = Spawn(proto, MapCoordinates.Nullspace);
        if (!_inventory.TryEquip(doll, item, slot, silent: true, force: !onlyFree))
            Del(item);
    }
}

/// <summary>
/// Sends a spawn request for every click, or every tile of a line or grid drag, until placement is ended.
/// </summary>
public sealed class WGNpcUnitPlacementHijack(
    WGNpcUnitClientSystem system,
    Func<(WGNpcUnitConfig Config, ProtoId<WGNpcUnitPrototype>? Preset)?> unit,
    WGNpcUnitConfig shown) : PlacementHijack
{
    public override bool HijackPlacementRequest(EntityCoordinates coordinates)
    {
        if (unit() is { } next)
            system.RequestSpawn(next.Config, next.Preset, coordinates, Manager.Direction);

        return true;
    }

    public override bool HijackDeletion(EntityUid entity)
    {
        return true;
    }

    public override void StartHijack(PlacementSystem manager)
    {
        base.StartHijack(manager);
        system.ShowGhost(shown);
    }
}
