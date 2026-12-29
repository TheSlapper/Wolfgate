using Content.Shared._WG.NpcCrew;
using Content.Shared._WG.NpcUnits;
using Content.Shared.Administration;
using Content.Shared.Clothing.Components;
using Content.Shared.Database;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.NpcUnits;

public sealed partial class WGNpcUnitSystem
{
    private void OnSpawnRequest(WGNpcUnitSpawnRequestEvent msg, EntitySessionEventArgs args)
    {
        var session = args.SenderSession;
        if (!_admins.HasAdminFlag(session, AdminFlags.Spawn))
            return;

        if (Check(msg.Config, msg.Preset) is { } problem)
        {
            Reply(session, Loc.GetString(problem), true);
            return;
        }

        var coordinates = GetCoordinates(msg.Coordinates);
        if (!coordinates.IsValid(EntityManager)
            || _transform.GetGrid(coordinates) is not { } grid
            || !TryComp<MapGridComponent>(grid, out var gridComp)
            || !_planner.IsStandable(grid, _maps.TileIndicesFor(grid, gridComp, coordinates), gridComp))
        {
            Reply(session, Loc.GetString("wg-npc-units-bad-spot"), true);
            return;
        }

        if (!_maps.IsInitialized(_transform.GetMap(coordinates)))
        {
            Reply(session, Loc.GetString("wg-npc-units-map-paused"), true);
            return;
        }

        var direction = Enum.IsDefined(msg.Direction) ? msg.Direction : Direction.South;
        var unfit = new List<string>();
        if (Spawn(msg.Config, msg.Preset, coordinates, direction.ToAngle(), unfit) is not { } uid)
        {
            Reply(session, Loc.GetString("wg-npc-units-invalid"), true);
            return;
        }

        _adminLog.Add(LogType.AdminCommands, LogImpact.Medium,
            $"{session:player} placed NPC unit {ToPrettyString(uid):entity} of faction {msg.Config.Faction} "
            + $"at {coordinates:coordinates}");
        Reply(session, unfit.Count > 0
            ? Loc.GetString("wg-npc-units-unfit", ("name", Name(uid)), ("items", string.Join(", ", unfit)))
            : Loc.GetString("wg-npc-units-placed", ("name", Name(uid))), unfit.Count > 0);
    }

    private void Reply(ICommonSession session, string message, bool isError)
    {
        RaiseNetworkEvent(new WGNpcUnitSpawnResultEvent(message, isError), session);
    }

    /// <summary>
    /// Trims and clamps a config from a client. Returns the Fluent ID of what is wrong with it, or null.
    /// </summary>
    public string? Check(WGNpcUnitConfig? config, ProtoId<WGNpcUnitPrototype>? preset)
    {
        const string invalid = "wg-npc-units-invalid";
        if (config?.Name is null || config.Squad is null || config.Hostile is null || config.Friendly is null
            || config.Species is null || config.Outfits is null || config.Tuning is null
            || config.Hostile.Count > WGNpcUnitLimits.MaxFactions || config.Friendly.Count > WGNpcUnitLimits.MaxFactions
            || config.Species.Count > WGNpcUnitLimits.MaxPool || config.Outfits.Count > WGNpcUnitLimits.MaxPool)
            return invalid;

        config.Name = Trim(config.Name, WGNpcUnitLimits.MaxName);
        config.Squad = Trim(config.Squad, WGNpcUnitLimits.MaxSquad);
        config.Spares = Math.Clamp(config.Spares, 0, WGNpcUnitLimits.MaxSpares);
        if (!Enum.IsDefined(config.Skill)
            || config.Engagement is not (WGCrewEngagement.OnSight or WGCrewEngagement.WhenAttacked)
            || !Known(config.Faction) || !config.Hostile.TrueForAll(Known) || !config.Friendly.TrueForAll(Known)
            || !config.Species.TrueForAll(Known) || !config.Outfits.TrueForAll(Known)
            || preset is { } presetId && !Known(presetId)
            || config.Names is { } names && !Known(names)
            || config.Weapon is { } weapon && !IsWeapon(weapon)
            || config.Sidearm is { } sidearm && !IsWeapon(sidearm)
            || config.Suit is { } suit && !IsSuit(suit))
            return invalid;

        foreach (var field in WGNpcUnitTuning.Fields)
        {
            if (field.Get(config.Tuning) is not { } value)
                continue;

            if (!float.IsFinite(value))
                return invalid;

            field.Set(config.Tuning, Math.Clamp(value, field.Min, field.Max));
        }

        return null;
    }

    private static string Trim(string text, int max)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length > max ? text[..max] : text;
    }

    private bool Known<T>(ProtoId<T> id) where T : class, IPrototype
    {
        return id.Id != null && _proto.HasIndex(id);
    }

    private bool IsWeapon(EntProtoId id)
    {
        return TryItem(id, out var proto)
               && (proto.TryComp<GunComponent>(out _, _factory)
                   || proto.TryComp<MeleeWeaponComponent>(out _, _factory));
    }

    private bool IsSuit(EntProtoId id)
    {
        return TryItem(id, out var proto) && proto.TryComp<ClothingComponent>(out var clothing, _factory)
               && clothing.Slots.HasFlag(SlotFlags.OUTERCLOTHING);
    }

    private bool TryItem(EntProtoId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out EntityPrototype? proto)
    {
        proto = null;
        return id.Id != null && _proto.TryIndex(id, out proto) && !proto.Abstract
            && proto.TryComp<ItemComponent>(out _, _factory);
    }
}
