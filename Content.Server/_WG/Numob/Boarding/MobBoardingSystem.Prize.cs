using Content.Server._WG.NpcCrew.Components;
using Content.Server._WG.NpcCrew.Systems;
using Content.Shared._WG.NpcCrew;
using Content.Shared.Humanoid;
using Robust.Shared.Map.Components;

namespace Content.Server._WG.Numob.Boarding;

/// <summary>A ship that beat another flies up to it and boards it.</summary>
public sealed partial class MobBoardingSystem
{
    [Dependency] private WGCrewAlertSystem _alerts = default!;
    [Dependency] private WGCaptainSystem _captains = default!;
    [Dependency] private WGCrewObjectiveSystem _objectives = default!;

    /// <summary>
    /// How long a ship tries to get alongside, and how long it waits for its party past the party's own time.
    /// </summary>
    private static readonly TimeSpan PrizeTime = TimeSpan.FromMinutes(4);

    /// <summary>
    /// Tiles between the two hulls the ship is told to keep, and how many more still count as alongside.
    /// </summary>
    private const float PrizeGap = 15f;

    private const float PrizeSlack = 120f;

    /// <summary>From how far off a party crosses when its ship is held up, and how long that has to last.</summary>
    private const float FarthestCrossing = 250f;
    private static readonly TimeSpan HeldTime = TimeSpan.FromSeconds(30);

    /// <summary>How much longer fights and alerts on the way give a ship to get there.</summary>
    private static readonly TimeSpan FightTime = TimeSpan.FromMinutes(3);

    private readonly Dictionary<EntityUid, MobPrize> _prizes = new();

    /// <summary>
    /// Whether the gunner's ship is boarding the target or on its way to, or an ally's party is out there.
    /// </summary>
    public bool IsPrize(EntityUid gunner, EntityUid ship, EntityUid target)
    {
        if (_prizes.TryGetValue(ship, out var prize) && prize.Target == target)
            return true;

        foreach (var party in _parties)
        {
            if (party.Target == target && party.Members.Count > 0 && _ai.IsAlly(gunner, party.Members[0]))
                return true;
        }

        return false;
    }

    /// <summary>Whether the ship is flying to one it means to board.</summary>
    public bool FliesToPrize(EntityUid ship) => _prizes.TryGetValue(ship, out var prize) && !prize.Boarded;

    /// <summary>
    /// Sends a ship alongside another to board it. False if it already has a prize.
    /// </summary>
    private bool TryTakePrize(EntityUid home, EntityUid target, MobTakesPrizesComponent takes, string group)
    {
        if (_prizes.ContainsKey(home) || IsBoarding(home, target))
            return false;

        _prizes[home] = new MobPrize(target, takes, group, _timing.CurTime + PrizeTime);
        return true;
    }

    /// <summary>
    /// What the raid has the ship do now, put before any new orders until the party is back. Null with no raid on.
    /// </summary>
    public WGCrewObjective? RaidOrder(EntityUid home, string group)
        => _prizes.TryGetValue(home, out var prize) && prize.Group == group ? prize.Order : null;

    /// <summary>Whether an alert has taken the ship's pilot off its orders.</summary>
    private bool CourseSuspended(EntityUid home)
    {
        var pilots = EntityQueryEnumerator<WGPilotDutyComponent, TransformComponent>();
        while (pilots.MoveNext(out var uid, out var duty, out var xform))
        {
            if (xform.GridUid == home && duty.AtHelm)
                return _captains.IsCourseSuspended(uid);
        }

        return false;
    }

    /// <summary>Calls every party of the ship home.</summary>
    private void Recall(EntityUid home, string why)
    {
        foreach (var party in _parties)
        {
            if (party.Home == home)
                Recall(party, why);
        }
    }

    private void WatchPrizes(TimeSpan now)
    {
        foreach (var (home, prize) in new Dictionary<EntityUid, MobPrize>(_prizes))
        {
            if (Pursue(home, prize, now) is not { } end)
                continue;

            Log.Info($"{ToPrettyString(home)} is done with its prize {ToPrettyString(prize.Target)}: {end}.");
            _prizes.Remove(home);
            _boarded[(home, prize.Target)] = now + FoeMemory;
            if (TerminatingOrDeleted(home))
                continue;

            if (Alongside(home, prize))
                _objectives.Control(home, prize.Group, WGCrewSetupAction.Skip);
        }
    }

    /// <summary>
    /// Takes the ship a step further: alongside, then the party over. Returns why it is done, or null.
    /// </summary>
    private string? Pursue(EntityUid home, MobPrize prize, TimeSpan now)
    {
        if (TerminatingOrDeleted(home) || TerminatingOrDeleted(prize.Target)
            || Transform(home).MapID != Transform(prize.Target).MapID)
            return "a ship is gone";
        if (prize.Boarded)
        {
            if (!IsBoarding(home, prize.Target))
                return "the raid is over";
            if (now >= prize.Until)
                return "waited long enough";

            if (StillFights(home, prize.Group, prize.Range, prize.Target) is { } attacker)
                Recall(home, $"own ship fights {ToPrettyString(attacker)}");

            Chase(home, prize);
            return null;
        }

        // A fight or an alert keeps the pilot from its order, so up to FightTime of that doesn't count.
        var fighter = StillFights(home, prize.Group, prize.Range, prize.Target);
        var suspended = CourseSuspended(home);
        if ((fighter != null || suspended) && prize.Delayed < FightTime)
        {
            prize.Delayed += WatchInterval;
            prize.Until += WatchInterval;
        }

        if (now >= prize.Until)
            return "never got alongside";
        if (_shipStatus.IsDisabled(home))
            return "knocked out itself";

        if (fighter != null)
        {
            NoteWait(home, prize, $"fights {ToPrettyString(fighter)}");
            return null;
        }

        var gap = Radius(home) + Radius(prize.Target) + PrizeGap;
        var distance = (Centre(home) - Centre(prize.Target)).Length();
        // A fight on the way can carry a ship that had stopped beside its prize off again.
        if (prize.Order is { Kind: WGCrewObjectiveKind.Hold } && Alongside(home, prize)
            && distance > MathF.Max(gap + PrizeSlack * 1.5f, FarthestCrossing))
        {
            if (Flies(prize.Target))
                return "it flew off";

            _objectives.Control(home, prize.Group, WGCrewSetupAction.Skip);
            prize.Order = null;
        }

        if (prize.Order == null)
        {
            Order(home, prize, new WGCrewObjective
            {
                Kind = WGCrewObjectiveKind.Follow,
                Target = GetNetEntity(prize.Target),
                Range = gap,
            });
            Log.Info($"{ToPrettyString(home)} goes alongside its prize {ToPrettyString(prize.Target)}.");
            return null;
        }

        if (!Alongside(home, prize))
            return "given other orders";
        if (distance > gap + PrizeSlack && !HeldUp(home, prize, distance, now))
        {
            NoteWait(home, prize, suspended ? "an alert has its pilot" : "on its way");
            return null;
        }

        // Following keeps a ship moving round its target, so it is told to stop once it is near a ship that lies still.
        if (prize.Order.Kind == WGCrewObjectiveKind.Follow)
        {
            if (_motives.UnderWay(prize.Target))
            {
                NoteWait(home, prize, "the prize still moves");
                return null;
            }

            _objectives.Control(home, prize.Group, WGCrewSetupAction.Skip);
            Order(home, prize, new WGCrewObjective { Kind = WGCrewObjectiveKind.Hold, Range = gap });
            return null;
        }

        if (_motives.UnderWay(home) || _motives.UnderWay(prize.Target))
        {
            NoteWait(home, prize, "a ship still moves");
            return null;
        }

        prize.Boarded = TryStart(home, prize.Target, prize.Purpose, CrewOf(home, prize.Group));
        prize.Until = now + prize.Purpose.MaxTime + PrizeTime;
        return prize.Boarded ? null : "nobody fit to board";
    }

    /// <summary>Logs what keeps the ship from sending its party, each time that changes.</summary>
    private void NoteWait(EntityUid home, MobPrize prize, string why)
    {
        if (prize.Waits == why)
            return;

        prize.Waits = why;
        var distance = (Centre(home) - Centre(prize.Target)).Length();
        Log.Info($"{ToPrettyString(home)}, {distance:0} m from its prize: {why}.");
    }

    /// <summary>
    /// Whether something, such as another ship of its side, keeps the ship from getting nearer than a party can fly.
    /// </summary>
    private bool HeldUp(EntityUid home, MobPrize prize, float distance, TimeSpan now)
    {
        if (distance > FarthestCrossing || _motives.UnderWay(home))
        {
            prize.HeldSince = null;
            return false;
        }

        prize.HeldSince ??= now;
        return now - prize.HeldSince >= HeldTime;
    }

    private void Order(EntityUid home, MobPrize prize, WGCrewObjective order)
    {
        prize.Order = order;
        _objectives.Prepend(home, prize.Group, order);
    }

    /// <summary>Whether the crew still carry out what they were last told for the prize.</summary>
    private bool Alongside(EntityUid home, MobPrize prize)
    {
        return prize.Order != null && _objectives.TryGetQueue(home, prize.Group, out var items) && items.Count > 0
               && items[0] == prize.Order;
    }

    /// <summary>Whether anyone, alive or dead, is aboard. A drone has nobody.</summary>
    private bool HasPeople(EntityUid grid)
    {
        var query = EntityQueryEnumerator<HumanoidAppearanceComponent, TransformComponent>();
        while (query.MoveNext(out _, out _, out var xform))
        {
            if (xform.GridUid == grid)
                return true;
        }

        return false;
    }

    private List<EntityUid> CrewOf(EntityUid home, string group)
    {
        var mobs = new List<EntityUid>();
        var query = EntityQueryEnumerator<WGCrewComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var crew, out var xform))
        {
            if (xform.GridUid == home && crew.Group == group)
                mobs.Add(uid);
        }

        return mobs;
    }

    private float Radius(EntityUid grid) => Comp<MapGridComponent>(grid).LocalAABB.Size.Length() / 2f;

    private System.Numerics.Vector2 Centre(EntityUid grid)
    {
        return System.Numerics.Vector2.Transform(Comp<MapGridComponent>(grid).LocalAABB.Center,
            _transform.GetWorldMatrix(grid));
    }

    /// <summary>A beaten ship and how far the winner is with boarding it.</summary>
    private sealed class MobPrize(EntityUid target, MobTakesPrizesComponent takes, string group, TimeSpan until)
    {
        public readonly EntityUid Target = target;
        public readonly MobBoardingPurpose Purpose = takes.Purpose;
        public readonly float Range = takes.Range;
        public readonly string Group = group;
        public TimeSpan Until = until;
        public WGCrewObjective? Order;
        public bool Boarded;
        public bool Chasing;
        public TimeSpan? HeldSince;

        /// <summary>How much longer it got for fights and alerts on the way.</summary>
        public TimeSpan Delayed;

        /// <summary>What the log last said keeps it from sending its party.</summary>
        public string? Waits;
    }
}
