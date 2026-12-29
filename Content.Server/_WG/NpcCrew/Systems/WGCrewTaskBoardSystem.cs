using Content.Server._WG.NpcCrew.Components;
using Content.Server._WG.Numob;
using Content.Server.Bed.Components;
using Content.Shared._WG.Wolfmed.Consciousness;
using Content.Shared.Buckle.Components;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._WG.NpcCrew.Systems;

/// <summary>Kinds of ship work the task board shares out.</summary>
public enum WGCrewTask : byte
{
    None,
    Repair,
    Fire,
    Care,
}

/// <summary>
/// Shares a ship's urgent work among its crew, once a second, the ships taking turns over a few ticks. Mending and fire
/// fighting come before moving the fallen: a crewman able to take a breach or a fire that still wants hands leaves
/// bodies alone, and one walking to a body drops it for that work. A kind of work nobody is on gets one free crewman
/// kept for it, the one able to do the fewest kinds, so the other kind doesn't take every hand first. While the ship
/// wants mending and crewmates are down, up to half the hands see to the fallen and the rest mend; with only one of the
/// two to do, everyone may. The work systems still pick their own targets and only ask here whether the crewman may
/// take that kind.
/// </summary>
public sealed partial class WGCrewTaskBoardSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MobRescueSystem _rescue = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private MobSensesSystem _senses = default!;
    [Dependency] private NumobSystem _numob = default!;
    [Dependency] private WGCrewFireSystem _fire = default!;
    [Dependency] private WGCrewWorkSystem _work = default!;

    private const string TraceKind = "board";

    /// <summary>Ticks the ships of one pass are spread over. A ship keeps its tick, so its passes stay a second apart.</summary>
    private const int Slots = 8;

    /// <summary>The kinds in the order they get a kept hand.</summary>
    private static readonly WGCrewTask[] Order = [WGCrewTask.Repair, WGCrewTask.Fire];

    private readonly Dictionary<EntityUid, Entry> _entries = new();
    private readonly Dictionary<EntityUid, List<EntityUid>> _ships = new();
    private readonly Dictionary<EntityUid, int> _fallen = new();
    private readonly Dictionary<EntityUid, TimeSpan> _careSkippedUntil = new();
    private readonly List<EntityUid> _stale = new();
    private float _timer;

    /// <summary>The tick of the spread that is next; <see cref="Slots"/> when the pass is over.</summary>
    private int _slot = Slots;

    /// <summary>
    /// Whether the crewman may take this kind of work: it is up, kept for no other, and not already mending when the
    /// work is a fire.
    /// </summary>
    public bool MayTake(EntityUid mob, WGCrewTask task)
    {
        if (!Fit(mob) || task == WGCrewTask.Fire && _work.OnRepair(mob))
            return false;

        return !_entries.TryGetValue(mob, out var entry) || entry.Kept == WGCrewTask.None || entry.Kept == task;
    }

    /// <summary>
    /// Whether the crewman is fit for a job: alive, conscious, not knocked down and not lying in a bed that heals it.
    /// </summary>
    public bool Fit(EntityUid mob)
    {
        return _senses.IsFighting(mob, false)
               && !HasComp<WolfmedDownedComponent>(mob)
               && !(TryComp<BuckleComponent>(mob, out var buckle) && HasComp<HealOnBuckleComponent>(buckle.BuckledTo));
    }

    /// <summary>
    /// Whether the crewman may take on a patient: enough others aren't already, or nothing else needs it.
    /// </summary>
    public bool MayCare(EntityUid mob)
    {
        return !_entries.TryGetValue(mob, out var entry) || entry.Kept == WGCrewTask.Care || !entry.CareFull;
    }

    /// <summary>
    /// Whether the crewman may move a fallen crewmate: it is on no repair or fire, and no breach or fire on its ship
    /// wants it. One already dragging a body finishes.
    /// </summary>
    public bool MayRescue(EntityUid mob)
    {
        if (_rescue.Stage(mob) == MobRescueStage.Towing)
            return true;

        if (_entries.TryGetValue(mob, out var kept) && kept.Kept == WGCrewTask.Care)
            return !_work.OnRepair(mob) && !_fire.HasJob(mob);

        return !_work.OnRepair(mob) && !_fire.HasJob(mob)
               && (!_entries.TryGetValue(mob, out var entry) || !entry.Blocked);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _timer += frameTime;
        if (_timer >= 1f)
        {
            // Below 8 ticks a second a pass isn't over by now, so the ships left get their turn first.
            while (_slot < Slots)
            {
                ShareSlot();
            }

            _timer = 0f;
            _slot = 0;
            Muster();
        }

        if (_slot < Slots)
            ShareSlot();
    }

    /// <summary>Shares out the work on the ships whose turn it is.</summary>
    private void ShareSlot()
    {
        var now = _timing.CurTime;
        foreach (var (grid, crew) in _ships)
        {
            if ((uint) grid.Id % Slots != _slot)
                continue;

            // Some may have died or left since the muster.
            for (var i = crew.Count - 1; i >= 0; i--)
            {
                var mob = crew[i];
                if (!TryComp<WGCrewComponent>(mob, out var comp) || !TryComp(mob, out TransformComponent? xform)
                    || !Musters(mob, comp, xform, out var at) || at != grid)
                    crew.RemoveAt(i);
            }

            if (crew.Count > 0)
                Share(grid, crew, now);
        }

        _slot++;
    }

    /// <summary>Lists the crew who are up under the ship they stand on, and forgets the dead and the empty ships.</summary>
    private void Muster()
    {
        foreach (var list in _ships.Values)
        {
            list.Clear();
        }

        _fallen.Clear();
        var query = EntityQueryEnumerator<WGCrewComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var crew, out var xform))
        {
            if (xform.GridUid is not { } grid || (crew.Post?.EntityId ?? grid) != grid || HasComp<ActorComponent>(uid))
                continue;

            // Only crew who are up: one down but alive (unconscious) can take no work.
            if (!_senses.IsFighting(uid, false))
            {
                // One in a morgue or a pod needs no hands.
                if (_container.IsEntityInContainer(uid))
                    continue;

                _fallen[grid] = _fallen.GetValueOrDefault(grid) + 1;
                continue;
            }

            if (!_ships.TryGetValue(grid, out var list))
                _ships[grid] = list = new List<EntityUid>();
            list.Add(uid);
        }

        _stale.Clear();
        foreach (var mob in _entries.Keys)
        {
            if (TerminatingOrDeleted(mob) || !_mobs.IsAlive(mob))
                _stale.Add(mob);
        }

        foreach (var mob in _stale)
        {
            _entries.Remove(mob);
        }

        _stale.Clear();
        foreach (var (grid, crew) in _ships)
        {
            if (crew.Count == 0)
                _stale.Add(grid);
        }

        foreach (var grid in _stale)
        {
            _ships.Remove(grid);
            _careSkippedUntil.Remove(grid);
        }
    }

    /// <summary>Whether the crewman is up and on its own ship: one down but alive (unconscious) can take no work.</summary>
    private bool Musters(EntityUid mob, WGCrewComponent crew, TransformComponent xform, out EntityUid grid)
    {
        grid = xform.GridUid ?? EntityUid.Invalid;
        return grid.IsValid() && (crew.Post?.EntityId ?? grid) == grid && _senses.IsFighting(mob, false)
               && !HasComp<ActorComponent>(mob);
    }

    /// <summary>Works out who on this ship may take what until the next pass.</summary>
    private void Share(EntityUid grid, List<EntityUid> crew, TimeSpan now)
    {
        var repair = _work.RepairOpen(grid);
        var fire = _fire.Burns(grid);
        var care = ShareCare(grid, crew, repair, now);
        foreach (var mob in crew)
        {
            var entry = GetEntry(mob);
            var comp = Comp<WGCrewComponent>(mob);
            Lapse(mob, entry, comp, repair, fire, now);
            entry.CanFire = fire && now >= entry.FireSkippedUntil && _fire.MayFight(mob, grid);

            // Held back from bodies by work it could do at all, not only work it is free for this second: a fire
            // fighter between two sprays, or one a shot distracted, goes back to the fire, not to a body.
            var wantsRepair = repair && now >= entry.RepairSkippedUntil && _work.CouldRepair(mob, grid);
            entry.CanRepair = wantsRepair && _work.FreeToRepair(mob);
            var wantsFire = fire && now >= entry.FireSkippedUntil && _fire.CouldFight(mob, grid);
            entry.CareFull = wantsRepair && care is { } room && room <= 0;
            // With hands still wanted for the fallen, mending holds nobody back from them.
            if (care > 0)
                wantsRepair = false;
            var wanted = wantsRepair || wantsFire || entry.Kept != WGCrewTask.None;
            // Work reaching it keeps it held: the release below is for work that never does.
            if (_work.OnRepair(mob) || _fire.HasJob(mob))
                entry.BlockedSince = now;
            if (!wanted || now < entry.RescueFreeUntil)
            {
                entry.CareFull &= now >= entry.RescueFreeUntil;
                entry.Blocked = false;
                entry.BlockedSince = null;
                continue;
            }

            // Held back from bodies a while with no work handed to it: the work is not reaching it, so bodies may.
            entry.BlockedSince ??= now;
            if (now - entry.BlockedSince.Value >= comp.TaskKeepTime)
            {
                entry.CareFull = false;
                entry.RescueFreeUntil = now + comp.TaskSkipTime;
                entry.Blocked = false;
                entry.BlockedSince = null;
                continue;
            }

            if (!entry.Blocked && _rescue.Stage(mob) == MobRescueStage.Seek)
                _numob.TraceNote(mob, TraceKind, $"rescue left for {(wantsRepair ? "repair" : "fire")}");
            entry.Blocked = true;
        }

        foreach (var task in Order)
        {
            var open = task == WGCrewTask.Repair ? repair : fire;
            if (!open || Hands(grid, task) > 0 || Kept(crew, task))
                continue;

            EntityUid? best = null;
            var fewest = int.MaxValue;
            foreach (var mob in crew)
            {
                var entry = _entries[mob];
                // One already on a job keeps it: a keep is for a free hand.
                if (entry.Kept != WGCrewTask.None || !(task == WGCrewTask.Repair ? entry.CanRepair : entry.CanFire)
                    || _work.OnRepair(mob) || _fire.HasJob(mob))
                    continue;

                var kinds = (entry.CanRepair ? 1 : 0) + (entry.CanFire ? 1 : 0);
                if (kinds >= fewest)
                    continue;

                best = mob;
                fewest = kinds;
            }

            if (best is not { } chosen)
                continue;

            var kept = _entries[chosen];
            kept.Kept = task;
            kept.KeptAt = now;
            _numob.TraceNote(chosen, TraceKind, $"kept for {task}");
        }
    }

    /// <summary>
    /// Keeps hands for the fallen while the ship also wants mending: as many as are down, up to half the crew that
    /// mends. Returns how many more could go to them, or null when there is nothing to divide.
    /// </summary>
    private int? ShareCare(EntityUid grid, List<EntityUid> crew, bool repair, TimeSpan now)
    {
        var fallen = _fallen.GetValueOrDefault(grid);
        var hands = 0;
        var caring = 0;
        foreach (var mob in crew)
        {
            var entry = GetEntry(mob);
            var could = _work.CouldRepair(mob, grid);
            if (could)
                hands++;
            var cares = Caring(mob);
            if (cares && could)
                caring++;
            if (entry.Kept != WGCrewTask.Care)
                continue;

            // A repair in hand is finished first, so the wait for a patient starts after it.
            if (_work.OnRepair(mob) || _fire.HasJob(mob) || cares)
                entry.KeptAt = now;
            else if (now - entry.KeptAt >= Comp<WGCrewComponent>(mob).TaskKeepTime)
            {
                // Nobody it can help, or nothing to help them with: it mends with the rest.
                entry.Kept = WGCrewTask.None;
                _careSkippedUntil[grid] = now + Comp<WGCrewComponent>(mob).TaskSkipTime;
                _numob.TraceNote(mob, TraceKind, "gives up Care, nobody it can help");
            }
        }

        // Mending counts as wanted while anyone is on it, as every place on it may be taken.
        var divide = hands > 1 && fallen > 0 && (repair || _work.RepairHands(grid) > 0)
                     && now >= _careSkippedUntil.GetValueOrDefault(grid);
        var share = divide ? Math.Min(fallen, hands / 2) : 0;
        var kept = 0;
        foreach (var mob in crew)
        {
            var entry = _entries[mob];
            if (entry.Kept != WGCrewTask.Care)
                continue;

            if (kept >= share)
                entry.Kept = WGCrewTask.None;
            else
                kept++;
        }

        if (!divide)
            return null;

        while (kept < share)
        {
            EntityUid? best = null;
            var bestScore = int.MinValue;
            foreach (var mob in crew)
            {
                if (_entries[mob].Kept != WGCrewTask.None || !_work.CouldRepair(mob, grid) || _fire.HasJob(mob))
                    continue;

                // One already with a patient, then a medic, then one with free hands, and an engineer last.
                var score = (Caring(mob) ? 8 : 0) + (HasComp<WGCrewMedicComponent>(mob) ? 4 : 0)
                            + (_work.OnRepair(mob) ? 0 : 2) - (_work.PrefersRepair(mob) ? 1 : 0);
                if (score <= bestScore)
                    continue;

                best = mob;
                bestScore = score;
            }

            if (best is not { } chosen)
                break;

            _entries[chosen].Kept = WGCrewTask.Care;
            _entries[chosen].KeptAt = now;
            kept++;
            _numob.TraceNote(chosen, TraceKind, $"kept for Care, {fallen} down and {hands} hands");
        }

        return share - Math.Max(caring, kept);
    }

    /// <summary>Whether the crewman is seeing to a crewmate or moving one.</summary>
    private bool Caring(EntityUid mob)
    {
        return CompOrNull<WGCrewMedicComponent>(mob)?.Patient != null
            || CompOrNull<MobAidComponent>(mob)?.Patient != null
               || _rescue.Stage(mob) != MobRescueStage.None;
    }

    /// <summary>Ends a keep once it took the work, the work is gone, or it never reached it.</summary>
    private void Lapse(EntityUid mob, Entry entry, WGCrewComponent comp, bool repair, bool fire, TimeSpan now)
    {
        // Care has its own end (ShareCare).
        if (entry.Kept is WGCrewTask.None or WGCrewTask.Care)
            return;

        var task = entry.Kept;
        var taken = task == WGCrewTask.Repair ? _work.OnRepair(mob) : _fire.HasJob(mob);
        var open = task == WGCrewTask.Repair ? repair : fire;
        if (taken || !open)
        {
            entry.Kept = WGCrewTask.None;
            return;
        }

        if (now - entry.KeptAt < comp.TaskKeepTime)
            return;

        entry.Kept = WGCrewTask.None;
        if (task == WGCrewTask.Repair)
            entry.RepairSkippedUntil = now + comp.TaskSkipTime;
        else
            entry.FireSkippedUntil = now + comp.TaskSkipTime;
        _numob.TraceNote(mob, TraceKind, $"gives up {task}, none reached him");
    }

    private int Hands(EntityUid grid, WGCrewTask task)
    {
        return task == WGCrewTask.Repair ? _work.RepairHands(grid) : _fire.Hands(grid);
    }

    private bool Kept(List<EntityUid> crew, WGCrewTask task)
    {
        foreach (var mob in crew)
        {
            if (_entries[mob].Kept == task)
                return true;
        }

        return false;
    }

    private Entry GetEntry(EntityUid mob)
    {
        if (!_entries.TryGetValue(mob, out var entry))
            _entries[mob] = entry = new Entry();
        return entry;
    }

    private sealed class Entry
    {
        public WGCrewTask Kept;
        public TimeSpan KeptAt;
        public bool CanRepair;
        public bool CanFire;
        public bool Blocked;
        public bool CareFull;
        public TimeSpan? BlockedSince;
        public TimeSpan RescueFreeUntil;
        public TimeSpan RepairSkippedUntil;
        public TimeSpan FireSkippedUntil;
    }
}
