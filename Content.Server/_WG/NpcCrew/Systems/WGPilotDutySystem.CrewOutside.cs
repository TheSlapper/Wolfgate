using System.Linq;
using Content.Server._WG.NpcCrew.Components;
using Content.Server._WG.Numob;
using Content.Server._WG.Numob.Boarding;
using Content.Shared._WG.NpcCrew;
using Content.Shared.Movement.Components;
using Robust.Shared.Player;

namespace Content.Server._WG.NpcCrew.Systems;

public sealed partial class WGPilotDutySystem
{
    [Dependency] private MobBoardingSystem _boarding = default!;
    [Dependency] private NumobSystem _outsideNumob = default!;

    /// <summary>
    /// Share of the slowest outside hand's own top speed in space that its ship holds to, so it catches up.
    /// </summary>
    private const float CatchUpShare = 0.75f;

    /// <summary>
    /// Metres from the ship within which it stops for a hand on the way back in, and how long it waits at most.
    /// </summary>
    private const float WaitRange = 150f;
    private static readonly TimeSpan WaitTime = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan CrewOutsideCheck = TimeSpan.FromSeconds(1);

    /// <summary>Each home grid with crew out in space, and the most it flies at meanwhile.</summary>
    private readonly Dictionary<EntityUid, float> _crewOutside = new();

    /// <summary>Ships out of a fight with a hand outside who can fly back in, and since when.</summary>
    private readonly Dictionary<EntityUid, TimeSpan> _waiting = new();
    private readonly HashSet<EntityUid> _handOut = new();

    private TimeSpan _crewOutsideUntil;

    /// <summary>The ship's speed cap while any of its crew are out in space. Null with nobody out.</summary>
    private float? CrewOutsideCap(EntityUid grid)
    {
        var now = _timing.CurTime;
        if (now >= _crewOutsideUntil)
        {
            _crewOutsideUntil = now + CrewOutsideCheck;
            ReadCrewOutside();
        }

        return _crewOutside.TryGetValue(grid, out var cap) ? cap : null;
    }

    /// <summary>Whether the ship stands still to let its crew in.</summary>
    private bool WaitsForCrew(EntityUid grid)
    {
        CrewOutsideCap(grid);
        return _waiting.TryGetValue(grid, out var since) && _timing.CurTime - since < WaitTime;
    }

    /// <summary>Whether the ship is on its way somewhere, so nobody should start work outside it.</summary>
    public bool Travels(EntityUid grid)
    {
        if (_boarding.FliesToPrize(grid))
            return true;

        var pilots = EntityQueryEnumerator<WGPilotDutyComponent, TransformComponent>();
        while (pilots.MoveNext(out _, out var duty, out var xform))
        {
            if (xform.GridUid == grid && duty is { AtHelm: true, Orders: WGPilotOrder.GoTo, OrdersCompleted: false })
                return true;
        }

        return false;
    }

    private void ReadCrewOutside()
    {
        _crewOutside.Clear();
        _handOut.Clear();
        var query = EntityQueryEnumerator<WGCrewComponent, TransformComponent, MovementSpeedModifierComponent>();
        while (query.MoveNext(out var uid, out var crew, out var xform, out var move))
        {
            if (xform.GridUid != null || HasComp<ActorComponent>(uid) || !_mobState.IsAlive(uid)
                || _helmCrew.HomeGrid(uid, crew) is not { } home || !_outsideNumob.CanMoveInSpace(uid))
                continue;

            var speed = move.WeightlessSprintSpeed * CatchUpShare;
            if (!UnderFire(home, crew.Group)
                && _transform.InRange(xform.Coordinates, Transform(home).Coordinates, WaitRange))
                _handOut.Add(home);

            _crewOutside[home] = _crewOutside.TryGetValue(home, out var slowest) ? MathF.Min(slowest, speed) : speed;
        }

        foreach (var ship in _waiting.Keys.ToArray())
        {
            if (_handOut.Contains(ship))
                continue;

            _waiting.Remove(ship);
            if (!TerminatingOrDeleted(ship))
                _outsideNumob.TraceEntity(ship, "helm", "nobody left outside to wait for");
        }

        foreach (var ship in _handOut)
        {
            if (_waiting.TryAdd(ship, _timing.CurTime) && Travels(ship))
                _outsideNumob.TraceEntity(ship, "helm", "stops for crew outside");
        }
    }

    /// <summary>Whether a ship the crew counts as hostile has fired its guns on the grid.</summary>
    private bool UnderFire(EntityUid grid, string group)
    {
        foreach (var ship in _threats.GetHostileShips(grid, group))
        {
            if (_threats.FiredShipGuns(grid, group, ship))
                return true;
        }

        return false;
    }
}
