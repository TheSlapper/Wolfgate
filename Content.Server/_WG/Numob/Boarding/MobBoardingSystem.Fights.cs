using Content.Server._WG.Encounters.Components;
using Content.Server._WG.Encounters.Systems;
using Content.Server._WG.NpcCrew.Components;
using Robust.Shared.Player;

namespace Content.Server._WG.Numob.Boarding;

// Which ships a crew that takes prizes has fought, and which of them it has beaten.
public sealed partial class MobBoardingSystem
{
    [Dependency] private WGEncounterSystem _encounters = default!;

    private static readonly TimeSpan FightInterval = TimeSpan.FromSeconds(2);

    /// <summary>How long after its last shot or order a ship still counts as fought.</summary>
    private static readonly TimeSpan FoeMemory = TimeSpan.FromMinutes(5);

    /// <summary>The ships with people aboard that each raider has fought, and until when that counts.</summary>
    private readonly Dictionary<EntityUid, Dictionary<EntityUid, TimeSpan>> _foes = new();

    /// <summary>The ships each raider has already boarded or tried to, and until when it leaves them.</summary>
    private readonly Dictionary<(EntityUid Home, EntityUid Prize), TimeSpan> _boarded = new();

    /// <summary>What the trace last said keeps each raider from a ship it fought.</summary>
    private readonly Dictionary<EntityUid, string> _waits = new();
    private readonly Dictionary<EntityUid, (string Group, MobTakesPrizesComponent Takes)> _raiders = new();
    private TimeSpan _nextFights;

    /// <summary>
    /// Notes whom each raider fights, and sends it after a ship it beat once nobody is left to fight.
    /// </summary>
    private void WatchFights(TimeSpan now)
    {
        if (now < _nextFights)
            return;

        _nextFights = now + FightInterval;
        _raiders.Clear();
        var query = EntityQueryEnumerator<MobTakesPrizesComponent, WGCrewComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var takes, out var crew, out var xform))
        {
            if (xform.GridUid is { } grid && crew.HomeShip == grid && !HasComp<ActorComponent>(uid)
                && _mobState.IsAlive(uid))
                _raiders.TryAdd(grid, (crew.Group, takes));
        }

        foreach (var (ship, foes) in new Dictionary<EntityUid, Dictionary<EntityUid, TimeSpan>>(_foes))
        {
            foreach (var (foe, until) in new Dictionary<EntityUid, TimeSpan>(foes))
            {
                if (now >= until || TerminatingOrDeleted(foe))
                    foes.Remove(foe);
            }

            if (foes.Count != 0 && !TerminatingOrDeleted(ship))
                continue;

            _foes.Remove(ship);
            _waits.Remove(ship);
        }

        foreach (var (home, (group, takes)) in _raiders)
        {
            if (_prizes.ContainsKey(home))
            {
                HoldEncounter(home);
                continue;
            }

            NoteFoes(home, group, now);
            if (!_foes.TryGetValue(home, out var foes))
                continue;

            if (_shipStatus.IsDisabled(home))
            {
                NoteWait(home, "knocked out itself");
                continue;
            }

            if (StillFights(home, group, takes.Range) is { } fighter)
            {
                NoteWait(home, $"still fights {ToPrettyString(fighter)}");
                continue;
            }

            var waits = new List<string>();
            foreach (var foe in foes.Keys)
            {
                if (WhyLeave(home, group, foe, takes) is { } why)
                {
                    waits.Add($"{ToPrettyString(foe)} {why}");
                    continue;
                }

                if (!TryTakePrize(home, foe, takes, group))
                    continue;

                Log.Info($"{ToPrettyString(home)} beat {ToPrettyString(foe)} and means to board it.");
                foes.Remove(foe);
                waits.Clear();
                break;
            }

            if (waits.Count > 0)
                NoteWait(home, string.Join(", ", waits));
        }
    }

    private void NoteFoes(EntityUid home, string group, TimeSpan now)
    {
        if (_objectives.AttackTarget(home, group) is { } target && !Helpless(home, group, target))
            Note(target);

        foreach (var ship in _alerts.GetHostileShips(home, group))
        {
            if (_alerts.FiredShipGuns(home, group, ship))
                Note(ship);
        }

        void Note(EntityUid foe)
        {
            if (!_foes.TryGetValue(home, out var foes))
                _foes[home] = foes = new Dictionary<EntityUid, TimeSpan>();
            // A drone never had anyone to board it for.
            if (foes.ContainsKey(foe) || HasPeople(foe))
                foes[foe] = now + FoeMemory;
        }
    }

    /// <summary>
    /// A ship in range other than the prize that has fired on this one or its battlegroup and can still fight, or null.
    /// </summary>
    private EntityUid? StillFights(EntityUid home, string group, float range, EntityUid? prize = null)
    {
        foreach (var ship in _alerts.GetHostileShips(home, group))
        {
            if (ship != prize && _alerts.FiredShipGuns(home, group, ship) && !Helpless(home, group, ship)
                && Transform(ship).MapID == Transform(home).MapID && (Centre(home) - Centre(ship)).Length() <= range)
                return ship;
        }

        return null;
    }

    /// <summary>
    /// Whether a ship is out of the fight and no longer flies, or is adrift and has stopped shooting.
    /// </summary>
    private bool Helpless(EntityUid home, string group, EntityUid foe)
    {
        return _shipStatus.IsDisabled(foe) && !Flies(foe)
               || _shipStatus.IsAdrift(foe) && !_alerts.FiredShipGuns(home, group, foe);
    }

    /// <summary>Whether a ship is moving and has engines that work.</summary>
    private bool Flies(EntityUid ship) => _motives.UnderWay(ship) && !_shipStatus.IsAdrift(ship);

    /// <summary>
    /// Why the crew doesn't board a ship it fought, or null if it does. A ship its orders say to destroy is shot at
    /// until they are done, and one they already have it rob is left to them.
    /// </summary>
    private string? WhyLeave(EntityUid home, string group, EntityUid foe, MobTakesPrizesComponent takes)
    {
        if (TerminatingOrDeleted(foe) || Transform(foe).MapID != Transform(home).MapID)
            return "is gone";
        if (!Helpless(home, group, foe))
            return "isn't beaten";
        if (_shipStatus.Destroys(home) && !_shipStatus.ShouldDisengage(home, foe, range: false))
            return "is to be destroyed";
        if (_objectives.IsRaiding(home, group, foe))
            return "is being robbed";
        if (_boarded.TryGetValue((home, foe), out var until) && _timing.CurTime < until)
            return "was boarded already";
        foreach (var prize in _prizes.Values)
        {
            if (prize.Target == foe)
                return "is another ship's prize";
        }

        return (Centre(home) - Centre(foe)).Length() > takes.Range ? "is too far off" : null;
    }

    private void NoteWait(EntityUid home, string why)
    {
        if (_waits.TryGetValue(home, out var last) && last == why)
            return;

        _waits[home] = why;
        _ai.TraceEntity(home, TraceKind, $"no raid: {why}");
    }

    /// <summary>Keeps an encounter's clock from taking the ship away while its party is out.</summary>
    private void HoldEncounter(EntityUid home)
    {
        if (TryComp<WGEncounterGridComponent>(home, out var grid)
            && TryComp<WGEncounterComponent>(grid.Encounter, out var encounter))
            _encounters.Hold((grid.Encounter, encounter), FightInterval);
    }
}
