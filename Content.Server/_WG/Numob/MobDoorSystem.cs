using Content.Server._WG.NpcCrew.Components;
using Content.Server._WG.NpcCrew.Systems;
using Content.Server.NPC.Events;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.NPC;
using Content.Shared.Prying.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>Opens closed doors on a mob's path as it nears them.</summary>
public sealed partial class MobDoorSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private NumobSystem _ai = default!;
    [Dependency] private SharedDoorSystem _door = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private PryingSystem _prying = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WGCrewSystem _crew = default!;

    private EntityQuery<DoorComponent> _doorQuery;

    public override void Initialize()
    {
        base.Initialize();
        _doorQuery = GetEntityQuery<DoorComponent>();

        SubscribeLocalEvent<MobDoorUseComponent, NPCSteeringEvent>(OnSteering);
    }

    private void OnSteering(Entity<MobDoorUseComponent> ent, ref NPCSteeringEvent args)
    {
        if (!_ai.Running
            || !args.Steering.CurrentPath.TryPeek(out var node)
            || (node.Data.Flags & PathfindingBreadcrumbFlag.Door) == 0x0)
            return;

        var now = _timing.CurTime;
        if (now < ent.Comp.NextTry || _ai.IsRestrained(ent) || !TryComp<MapGridComponent>(node.GraphUid, out var grid))
            return;

        var position = _transform.ToMapCoordinates(node.Coordinates).Position;
        if ((position - args.WorldPosition).Length() > ent.Comp.Range)
            return;

        ent.Comp.NextTry = now + ent.Comp.Cooldown;
        foreach (var uid in _map.GetLocalAnchoredEntities(node.GraphUid, grid, node.Box))
        {
            if (_doorQuery.TryComp(uid, out var door) && door.State == DoorState.Closed)
                _door.TryOpen(uid, door, IsHomeDoor(ent, uid) ? null : ent);
        }
    }

    /// <summary>The grid a mob belongs to: a crewman's ship, else the grid of its leash home.</summary>
    public EntityUid? MemberGrid(EntityUid mob)
    {
        if (TryComp<WGCrewComponent>(mob, out var crew))
            return _crew.HomeGrid(mob, crew);

        return CompOrNull<MobLeashComponent>(mob)?.HomeGrid;
    }

    /// <summary>Opens the door at the spot, on its own grid always and elsewhere by its access.</summary>
    public bool OpenDoorAt(EntityUid mob, EntityCoordinates at)
    {
        if (_ai.IsRestrained(mob))
            return false;

        foreach (var uid in _lookup.GetEntitiesInRange(at, 0.4f, LookupFlags.Static))
        {
            if (!TryComp<DoorComponent>(uid, out var door) || HasComp<FirelockComponent>(uid))
                continue;

            // Quiet: a mob without access tries on every plan, and a denial would flash and sound each time.
            if (door.State == DoorState.Open
                || _door.TryOpen(uid, door, IsHomeDoor(mob, uid) ? null : mob, quiet: true))
                return true;

            PryDead(mob, (uid, door));
            return false;
        }

        return false;
    }

    /// <summary>When each mob may next start prying a door by hand.</summary>
    private readonly Dictionary<EntityUid, TimeSpan> _nextPry = new();

    private static readonly TimeSpan PryGap = TimeSpan.FromSeconds(6);

    /// <summary>Starts prying a shut airlock that has no power, as a player would by hand.</summary>
    private void PryDead(EntityUid mob, Entity<DoorComponent> door)
    {
        var now = _timing.CurTime;
        if (door.Comp.State != DoorState.Closed || CompOrNull<AirlockComponent>(door)?.Powered != false
            || _nextPry.TryGetValue(mob, out var next) && now < next)
            return;

        if (_nextPry.Count > 256)
            _nextPry.Clear();
        _nextPry[mob] = now + PryGap;
        _prying.TryPry(door, mob, out _);
    }

    /// <summary>Whether the mob is ship crew, who live inside their ship rather than out in its vacuum.</summary>
    public bool IsShipCrew(EntityUid mob)
    {
        return HasComp<WGCrewComponent>(mob);
    }

    /// <summary>
    /// Whether a door is on the mob's own grid, which it opens as a member of that place without an access check.
    /// Firelocks are left to their own rules.
    /// </summary>
    public bool IsHomeDoor(EntityUid mob, EntityUid door)
    {
        return MemberGrid(mob) is { } grid
            && Transform(door).GridUid == grid
            && !HasComp<FirelockComponent>(door);
    }
}
