using Content.Server._WG.NpcCrew.Systems;
using Content.Server._WG.Numob;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Medical.SuitSensors;
using Content.Server.Radiation.Components;
using Content.Shared._WG.NpcCrew;
using Content.Shared._WG.NpcUnits;
using Content.Shared._WG.Numob;
using Content.Shared._WG.PlanetNatives;
using Content.Shared.Clothing.Components;
using Content.Shared.Dataset;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.Medical.SuitSensor;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Roles;
using Content.Shared.SSDIndicator;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._WG.NpcUnits;

/// <summary>Builds NPC units from a config: body, gear, factions and difficulty.</summary>
public sealed partial class WGNpcUnitSystem : EntitySystem
{
    [Dependency] private IAdminLogManager _adminLog = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private MobInventorySystem _mobInventory = default!;
    [Dependency] private MovementSpeedModifierSystem _speed = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private NumobSystem _numob = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private SuitSensorSystem _sensors = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WGCrewAccessSystem _crewAccess = default!;
    [Dependency] private WGCrewEvaSystem _crewEva = default!;
    [Dependency] private WGCrewPlannerSystem _planner = default!;

    private static readonly EntProtoId Kit = "WGNpcUnitKit";
    private static readonly ProtoId<SpeciesPrototype> DefaultSpecies = "Human";
    private const string TradesUpTrait = "TradesUp";

    /// <summary>Keeps a squad's group name apart from the faction names other mobs group by.</summary>
    private const string GroupPrefix = "unit:";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeNetworkEvent<WGNpcUnitSpawnRequestEvent>(OnSpawnRequest);
        SubscribeLocalEvent<WGNpcUnitComponent, MobCollectTraitsEvent>(OnCollectTraits);
        SubscribeLocalEvent<WGNpcUnitComponent, MobTraitsAppliedEvent>(OnTraitsApplied);
        SubscribeLocalEvent<WGNpcUnitComponent, MobGroupKeyEvent>(OnGroupKey);
        SubscribeLocalEvent<WGNpcUnitComponent, NpcFactionsChangedEvent>(OnFactionsChanged);
    }

    /// <summary>
    /// Spawns one unit. The config must have passed <see cref="Check"/>. <paramref name="unfit"/> gets the names of
    /// gear its body couldn't wear or carry.
    /// </summary>
    public EntityUid? Spawn(WGNpcUnitConfig config, ProtoId<WGNpcUnitPrototype>? preset, EntityCoordinates coordinates,
        Angle rotation, List<string>? unfit = null)
    {
        var speciesId = config.Species.Count > 0 ? _random.Pick(config.Species) : DefaultSpecies;
        if (!_proto.TryIndex(speciesId, out var species) || !_proto.TryIndex(Kit, out var kit))
            return null;

        var uid = EntityManager.CreateEntityUninitialized(species.Prototype, coordinates);
        EntityManager.AddComponents(uid, kit.Components);

        // On before the body starts, as numob asks for its traits while it does.
        var unit = EnsureComp<WGNpcUnitComponent>(uid);
        unit.Config = config.Copy();
        unit.Preset = preset;
        FillLevel(unit);
        if (config.Engagement != WGCrewEngagement.OnSight)
            EnsureComp<MobRulesComponent>(uid).Engagement = (MobEngagement) config.Engagement;

        if (config.Outfits.Count > 0)
            EnsureComp<LoadoutComponent>(uid).StartingGear =
                new List<ProtoId<StartingGearPrototype>> { _random.Pick(config.Outfits) };

        EntityManager.InitializeAndStartEntity(uid);
        _transform.SetLocalRotation(uid, rotation);

        // Nobody plays an NPC, and a crew monitor is for players.
        RemComp<SSDIndicatorComponent>(uid);
        RemComp<RadiationReceiverComponent>(uid);
        if (preset is { } presetId && _proto.TryIndex(presetId, out var presetProto))
            EntityManager.AddComponents(uid, presetProto.Components);

        SetName(uid, config);
        GiveGear(uid, config, unfit);
        foreach (var worn in _inventory.GetHandOrInventoryEntities(uid))
        {
            if (TryComp<SuitSensorComponent>(worn, out var sensor) && sensor.Mode != SuitSensorMode.SensorOff)
                _sensors.SetSensor((worn, sensor), SuitSensorMode.SensorOff);
        }

        EnsureComp<NpcFactionMemberComponent>(uid);
        _factions.ClearFactions(uid, false);
        _factions.AddFaction(uid, config.Faction);
        // A planet's NPCs keep a truce among themselves, which would overrule the hostilities set here.
        RemComp<WGPlanetNativeComponent>(uid);

        if (unit.Tuning.Speed is { } speed && TryComp<MovementSpeedModifierComponent>(uid, out var move))
        {
            _speed.ChangeBaseSpeed(uid, move.BaseWalkSpeed * speed, move.BaseSprintSpeed * speed,
                move.Acceleration, move);
            _speed.RefreshMovementSpeedModifiers(uid, move);
        }

        return uid;
    }

    /// <summary>What a unit's own numbers make of a hit it takes or deals.</summary>
    public float DamageScale(EntityUid victim, EntityUid? origin)
    {
        var scale = 1f;
        if (TryComp<WGNpcUnitComponent>(victim, out var unit) && !HasComp<ActorComponent>(victim))
            scale = unit.Tuning.DamageTaken ?? 1f;

        if (origin is not { } source || TerminatingOrDeleted(source))
            return scale;

        var attacker = _numob.Attacker(source);
        if (TryComp<WGNpcUnitComponent>(attacker, out var dealer) && !HasComp<ActorComponent>(attacker))
            scale *= dealer.Tuning.DamageDealt ?? 1f;

        return scale;
    }

    private void FillLevel(WGNpcUnitComponent unit)
    {
        unit.Tuning = unit.Config.Tuning.Copy();
        foreach (var level in _proto.EnumeratePrototypes<WGNpcUnitLevelPrototype>())
        {
            if (level.Skill != unit.Config.Skill)
                continue;

            unit.LevelTrait = level.Trait;
            foreach (var field in WGNpcUnitTuning.Fields)
            {
                if (field.Get(unit.Tuning) == null)
                    field.Set(unit.Tuning, field.Get(level.Tuning));
            }

            return;
        }
    }

    private void SetName(EntityUid uid, WGNpcUnitConfig config)
    {
        if (config.Name.Length > 0)
            _meta.SetEntityName(uid, config.Name);
        else if (config.Names is { } namesId && _proto.TryIndex(namesId, out var names)
                 && _proto.TryIndex(names.FirstNames, out var first) && _proto.TryIndex(names.LastNames, out var last)
                 && first.Values.Count > 0 && last.Values.Count > 0)
            _meta.SetEntityName(uid, $"{_random.Pick(first.Values)} {_random.Pick(last.Values)}");

        _crewAccess.Label(uid, Name(uid), null);
    }

    private void OnCollectTraits(Entity<WGNpcUnitComponent> ent, ref MobCollectTraitsEvent args)
    {
        AddTrait(args.Traits, ent.Comp.LevelTrait);
        if (ent.Comp.Config.TradesUp)
            AddTrait(args.Traits, TradesUpTrait);

        if (ent.Comp.Preset is not { } presetId || !_proto.TryIndex(presetId, out var preset))
            return;

        foreach (var trait in preset.Traits)
        {
            AddTrait(args.Traits, trait);
        }
    }

    private void AddTrait(List<ProtoId<MobTraitPrototype>> traits, string trait)
    {
        if (_proto.HasIndex<MobTraitPrototype>(trait) && !traits.Contains(trait))
            traits.Add(trait);
    }

    /// <summary>Puts the unit's numbers over the ones its traits just set.</summary>
    private void OnTraitsApplied(Entity<WGNpcUnitComponent> ent, ref MobTraitsAppliedEvent args)
    {
        var tuning = ent.Comp.Tuning;
        if (TryComp<MobAimComponent>(ent, out var aim))
        {
            // Its accuracy alone says how often the first shot hits.
            aim.FirstMiss = false;
            aim.MissStart = 1f - tuning.AccuracyStart ?? aim.MissStart;
            aim.MissEnd = 1f - tuning.AccuracySettled ?? aim.MissEnd;
            aim.RampTime = tuning.SettleTime ?? aim.RampTime;
            if (tuning.Reaction is { } reaction)
            {
                aim.ReactionMin = reaction * 0.8f;
                aim.ReactionMax = reaction * 1.2f;
                aim.ReactionSpread = 0f;
            }
        }

        if (!TryComp<MobSensesComponent>(ent, out var senses))
            return;

        if (tuning.SightRange is { } sight)
        {
            // A known hostile is followed a little past where a new one is seen, as numob's humanoids do.
            senses.ThreatSightRange = sight + MathF.Max(0f, senses.ThreatSightRange - senses.VisionRange);
            senses.VisionRange = sight;
        }

        if (tuning.NoticeTime is { } notice)
        {
            senses.NoticeNear = notice * 0.25f;
            senses.NoticeFar = notice;
        }
    }

    private void OnGroupKey(Entity<WGNpcUnitComponent> ent, ref MobGroupKeyEvent args)
    {
        if (ent.Comp.Config.Squad.Length > 0)
            args.Name = GroupPrefix + ent.Comp.Config.Squad;
    }

    private void OnFactionsChanged(Entity<WGNpcUnitComponent> ent, ref NpcFactionsChangedEvent args)
    {
        _factions.WgSetStandings(ent.Owner, ent.Comp.Config.Hostile, ent.Comp.Config.Friendly);
    }
}
