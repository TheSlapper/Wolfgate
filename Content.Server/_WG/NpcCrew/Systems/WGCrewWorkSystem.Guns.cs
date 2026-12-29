using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Power.NodeGroups;
using Content.Shared.Power.Generator;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.FireControl;
using Content.Shared.Power.Components;
using Robust.Shared.Map.Components;

namespace Content.Server._WG.NpcCrew.Systems;

/// <summary>
/// Power to the guns: switches the APC breaker of a gunnery console with no power back on, or logs why not.
/// </summary>
public sealed partial class WGCrewWorkSystem
{
    [Dependency] private ApcSystem _apcs = default!;
    [Dependency] private WGCrewAlertSystem _alerts = default!;

    /// <summary>How often the cause of one unpowered gunnery console is written to the log.</summary>
    private static readonly TimeSpan GunsDarkNote = TimeSpan.FromSeconds(30);

    private readonly Dictionary<EntityUid, TimeSpan> _gunsDarkNoted = new();

    /// <summary>A gunnery console of the grid that wants power and has none.</summary>
    private EntityUid? DarkGuns(EntityUid grid)
    {
        var consoles = EntityQueryEnumerator<FireControlConsoleComponent, ApcPowerReceiverComponent,
            TransformComponent>();
        while (consoles.MoveNext(out var uid, out _, out var receiver, out var xform))
        {
            if (xform.GridUid == grid && xform.Anchored && receiver.NeedsPower && !receiver.PowerDisabled
                && !receiver.Powered)
                return uid;
        }

        return null;
    }

    /// <summary>
    /// An APC on the unpowered machine's cable with its breaker off, that nobody is already on the way to.
    /// </summary>
    private bool FindGunsWork(EntityUid grid, EntityUid engineer, EntityUid console, out EntityUid apc)
    {
        apc = default;
        if (CompOrNull<ApcPowerReceiverComponent>(console)?.Provider?.Net is not { } net)
            return false;

        var apcs = EntityQueryEnumerator<ApcComponent, TransformComponent>();
        while (apcs.MoveNext(out var uid, out var comp, out var xform))
        {
            if (xform.GridUid != grid || comp.Net != net || comp.MainBreakerEnabled || Tended(uid)
                || _mobJobs.Avoids(engineer, uid))
                continue;

            apc = uid;
            return true;
        }

        return false;
    }

    /// <summary>Logs why a gunnery console has no power, once a while per console.</summary>
    private void NoteDarkGuns(EntityUid grid, EntityUid console)
    {
        if (_gunsDarkNoted.TryGetValue(console, out var next) && _timing.CurTime < next)
            return;

        if (_gunsDarkNoted.Count > 256)
            _gunsDarkNoted.Clear();
        _gunsDarkNoted[console] = _timing.CurTime + GunsDarkNote;
        Log.Info($"guns dark on {ToPrettyString(grid)}: console {ToPrettyString(console)}, "
            + DarkReason(grid, console));
    }

    /// <summary>What stands between the console and power: its cable, its APCs' breakers and charge.</summary>
    private string DarkReason(EntityUid grid, EntityUid console)
    {
        if (CompOrNull<ApcPowerReceiverComponent>(console)?.Provider is not { } provider)
            return "no LV cable within reach of it";
        if (provider.Net is not { } net)
            return "its LV cable is on no power net";

        var reasons = new List<string>();
        var apcs = EntityQueryEnumerator<ApcComponent, TransformComponent>();
        while (apcs.MoveNext(out var uid, out var comp, out var xform))
        {
            if (xform.GridUid != grid || comp.Net != net)
                continue;

            var battery = CompOrNull<BatteryComponent>(uid);
            var network = CompOrNull<PowerNetworkBatteryComponent>(uid);
            reasons.Add($"APC {GetNetEntity(uid).Id} breaker {(comp.MainBreakerEnabled ? "on" : "off")}, "
                        + $"charge {battery?.CurrentCharge ?? 0:0}/{battery?.MaxCharge ?? 0:0}, "
                        + $"fed {network?.CurrentReceiving ?? 0:0} W, gives {network?.CurrentSupply ?? 0:0} W");
        }

        if (reasons.Count == 0)
            reasons.Add("no APC on its LV cable");

        var generators = EntityQueryEnumerator<FuelGeneratorComponent, PowerSupplierComponent, TransformComponent>();
        while (generators.MoveNext(out var uid, out var generator, out var supplier, out var xform))
        {
            if (xform.GridUid != grid)
                continue;

            var reach = supplier.Net is PowerNet plant
                ? plant.Chargers.Count == 0 ? "its cable reaches no battery, cut"
                    : $"its cable feeds {plant.Chargers.Count} batteries"
                : "no cable under it";
            reasons.Add($"generator {GetNetEntity(uid).Id} {(generator.On ? "on" : "off")}, "
                        + $"fuel {_generators.GetFuel(uid):0.0}, {reach}");
        }

        return string.Join("; ", reasons);
    }

    /// <summary>Each crewed grid with part of it out of power, read once per <see cref="TendPower"/>.</summary>
    private readonly Dictionary<EntityUid, EntityUid> _powerOut = new();

    /// <summary>Each grid's APCs with the main breaker off, read with <see cref="_powerOut"/>.</summary>
    private readonly Dictionary<EntityUid, List<EntityUid>> _breakersOff = new();

    /// <summary>
    /// When each grid in <see cref="_powerOut"/> was first seen out, without a look in between that found it up.
    /// </summary>
    private readonly Dictionary<EntityUid, TimeSpan> _powerOutSince = new();

    /// <summary>Each grid that has lost the power it fights on, read with <see cref="_powerOut"/>.</summary>
    private readonly HashSet<EntityUid> _powerLost = new();

    /// <summary>When each grid in <see cref="_powerLost"/> was first seen so.</summary>
    private readonly Dictionary<EntityUid, TimeSpan> _powerLostSince = new();

    /// <summary>Each grid's thrusters that want power, and how many of them have none.</summary>
    private readonly Dictionary<EntityUid, (int All, int Dark)> _thrusterPower = new();

    private readonly List<EntityUid> _powerBack = new();

    /// <summary>
    /// How long part of the ship has been out of power, as of the crew's last look. Zero when it is up.
    /// </summary>
    public TimeSpan PowerOutFor(EntityUid grid)
    {
        return _powerOutSince.TryGetValue(grid, out var since) ? _timing.CurTime - since : TimeSpan.Zero;
    }

    /// <summary>
    /// How long the ship has had an APC, its helm, its gunnery console or half its thrusters out of power. Zero when
    /// none is, whatever else is dark.
    /// </summary>
    public TimeSpan PowerLostFor(EntityUid grid)
    {
        return _powerLostSince.TryGetValue(grid, out var since) ? _timing.CurTime - since : TimeSpan.Zero;
    }

    /// <summary>Starts the clock on each new outage and stops it on each grid whose power is back.</summary>
    private void NoteOutages(TimeSpan now)
    {
        RunClock(_powerOutSince, _powerOut.Keys, now);
        RunClock(_powerLostSince, _powerLost, now);
    }

    private void RunClock(Dictionary<EntityUid, TimeSpan> since, ICollection<EntityUid> dark, TimeSpan now)
    {
        _powerBack.Clear();
        foreach (var grid in since.Keys)
        {
            if (!dark.Contains(grid))
                _powerBack.Add(grid);
        }

        foreach (var grid in _powerBack)
        {
            since.Remove(grid);
        }

        foreach (var grid in dark)
        {
            since.TryAdd(grid, now);
        }
    }

    /// <summary>Finds every grid's first out APC, or else a thruster or console with no power, in one pass.</summary>
    private void ReadOutages()
    {
        _powerOut.Clear();
        _powerLost.Clear();
        foreach (var off in _breakersOff.Values)
        {
            off.Clear();
        }

        _thrusterPower.Clear();
        var apcs = EntityQueryEnumerator<ApcComponent, BatteryComponent, TransformComponent>();
        while (apcs.MoveNext(out var uid, out var comp, out var battery, out var xform))
        {
            if (xform.GridUid is not { } grid || !xform.Anchored)
                continue;

            if (!comp.MainBreakerEnabled)
            {
                if (!_breakersOff.TryGetValue(grid, out var off))
                    _breakersOff[grid] = off = new List<EntityUid>();
                off.Add(uid);
            }
            else if (_powerOut.ContainsKey(grid)
                     || battery.CurrentCharge > 0f
                     || (CompOrNull<PowerNetworkBatteryComponent>(uid)?.CurrentReceiving ?? 0f) > 0f)
            {
                continue;
            }

            _powerOut.TryAdd(grid, uid);
            _powerLost.Add(grid);
        }

        var thrusters = EntityQueryEnumerator<ThrusterComponent, ApcPowerReceiverComponent, TransformComponent>();
        while (thrusters.MoveNext(out var uid, out _, out var receiver, out var xform))
        {
            var dark = NoteDark(uid, receiver, xform);
            if (xform.GridUid is not { } grid || !xform.Anchored || !receiver.NeedsPower || receiver.PowerDisabled)
                continue;

            var (all, off) = _thrusterPower.GetValueOrDefault(grid);
            _thrusterPower[grid] = (all + 1, dark ? off + 1 : off);
        }

        foreach (var (grid, (all, off)) in _thrusterPower)
        {
            if (off * 2 >= all)
                _powerLost.Add(grid);
        }

        var helms = EntityQueryEnumerator<ShuttleConsoleComponent, ApcPowerReceiverComponent, TransformComponent>();
        while (helms.MoveNext(out var uid, out _, out var receiver, out var xform))
        {
            if (NoteDark(uid, receiver, xform) && xform.GridUid is { } grid)
                _powerLost.Add(grid);
        }
    }

    /// <summary>
    /// Marks the machine's grid out of power, and returns true, when the machine wants power and has none.
    /// </summary>
    private bool NoteDark(EntityUid uid, ApcPowerReceiverComponent receiver, TransformComponent xform)
    {
        if (xform.GridUid is not { } grid || !xform.Anchored || !receiver.NeedsPower || receiver.PowerDisabled
            || receiver.Powered)
            return false;

        _powerOut.TryAdd(grid, uid);
        return true;
    }

    /// <summary>
    /// The breaker to switch back on for the outage: the out APC's own, or one on the machine's cable.
    /// </summary>
    private bool FindBreakerWork(EntityUid grid, EntityUid mob, EntityUid outage, out EntityUid machine)
    {
        machine = default;
        if (!HasComp<ApcComponent>(outage))
            return FindGunsWork(grid, mob, outage, out machine);

        if (!_breakersOff.TryGetValue(grid, out var off))
            return false;

        var from = _transform.GetWorldPosition(mob);
        var nearest = float.MaxValue;
        foreach (var apc in off)
        {
            if (Tended(apc) || _mobJobs.Avoids(mob, apc) || Burning(grid, Transform(apc))
                || _noPathTo.TryGetValue(apc, out var until) && _timing.CurTime < until)
                continue;

            var distance = (_transform.GetWorldPosition(apc) - from).LengthSquared();
            if (distance >= nearest)
                continue;

            nearest = distance;
            machine = apc;
        }

        return nearest < float.MaxValue;
    }

    /// <summary>
    /// Whether the tile the machine stands on is on fire: it is put out before the machine is worked.
    /// </summary>
    private bool Burning(EntityUid grid, TransformComponent xform)
    {
        return TryComp<MapGridComponent>(grid, out var hull)
               && _atmos.IsHotspotActive(grid, _maps.TileIndicesFor(grid, hull, xform.Coordinates));
    }

    /// <summary>Whether the crew of the grid knows of a hostile ship and is fighting it.</summary>
    private bool Fighting(EntityUid grid, string group)
    {
        return _alerts.IsAlerted(grid, group);
    }
}
