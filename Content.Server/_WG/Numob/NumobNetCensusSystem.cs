using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Content.Shared.Projectiles;
using Robust.Shared.Physics.Components;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>Where a changed entity stands to numob.</summary>
public enum NumobNetScope : byte
{
    /// <summary>A numob mob itself.</summary>
    Mob,

    /// <summary>Held, worn or stowed on a numob mob, up to three parents deep.</summary>
    Carried,

    /// <summary>A projectile a numob mob shot.</summary>
    Shot,
}

/// <summary>
/// Dev census of the network changes numob causes, with sampled delta sizes. Run with <c>numob net</c>.
/// </summary>
public sealed partial class NumobNetCensusSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustSerializer _serializer = default!;
    [Dependency] private IComponentFactory _factory = default!;

    /// <summary>One component state in this many is serialized to estimate its size.</summary>
    private const int SampleEvery = 10;

    /// <summary>Parents walked up from an entity to find the numob mob carrying it.</summary>
    private const int CarryDepth = 3;

    private List<(EntityUid Uid, GameTick Tick)> _pending = new();
    private List<(EntityUid Uid, GameTick Tick)> _processing = new();
    private readonly Dictionary<(NumobNetScope Scope, string Component), Tally> _tallies = new();
    private readonly MemoryStream _stream = new();
    private readonly Dictionary<EntityUid, (EntityUid Parent, Vector2 Position, Angle Rotation)> _lastTransform = new();
    private readonly Dictionary<EntityUid, (Vector2 Velocity, bool Awake)> _lastBody = new();

    /// <summary>A transform that moved less than this (squared, metres) between changes only turned.</summary>
    private const float MovedSquared = 0.0001f * 0.0001f;

    /// <summary>A velocity change below this (squared, metres per second) counts as small.</summary>
    private const float SmallVelocitySquared = 0.05f * 0.05f;

    /// <summary>A velocity change below this (squared, metres per second) is the size of a rounding error.</summary>
    private const float RoundingVelocitySquared = 0.00001f * 0.00001f;
    private EntityQuery<NumobComponent> _numobQuery;
    private EntityQuery<ProjectileComponent> _projectileQuery;
    private bool _counting;
    private TimeSpan _started;
    private TimeSpan _ends;
    private long _changed;
    private long _numobChanged;

    /// <summary>The last finished report, or null before one.</summary>
    public string? LastReport { get; private set; }

    /// <summary>Whether a census is running.</summary>
    public bool Counting => _counting;

    private sealed class Tally
    {
        public long Count;
        public long Sampled;
        public long SampledBytes;
    }

    public override void Initialize()
    {
        base.Initialize();
        _numobQuery = GetEntityQuery<NumobComponent>();
        _projectileQuery = GetEntityQuery<ProjectileComponent>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        Stop();
    }

    /// <summary>Clears the counts and counts for <paramref name="seconds"/>, then logs and keeps the report.</summary>
    public void Start(float seconds)
    {
        Stop();
        _pending.Clear();
        _processing.Clear();
        _tallies.Clear();
        _lastTransform.Clear();
        _lastBody.Clear();
        _changed = 0;
        _numobChanged = 0;
        _started = _timing.CurTime;
        _ends = _started + TimeSpan.FromSeconds(seconds);
        EntityManager.EntityDirtied += OnEntityDirtied;
        _counting = true;
    }

    private void Stop()
    {
        if (!_counting)
            return;

        EntityManager.EntityDirtied -= OnEntityDirtied;
        _counting = false;
    }

    private void OnEntityDirtied(Entity<MetaDataComponent> ent)
    {
        _pending.Add((ent.Owner, _timing.CurTick));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (!_counting)
            return;

        // Counting can mark more entities changed, so it reads a swapped-out list while new ones queue up.
        (_pending, _processing) = (_processing, _pending);
        var now = _timing.CurTick;
        foreach (var entry in _processing)
        {
            if (entry.Tick >= now)
                _pending.Add(entry);
            else
                Count(entry.Uid, entry.Tick);
        }

        _processing.Clear();

        if (_timing.CurTime < _ends)
            return;

        Stop();
        LastReport = Report();
        Log.Info(LastReport);
    }

    private void Count(EntityUid uid, GameTick tick)
    {
        if (!TryComp(uid, out MetaDataComponent? meta) || meta.EntityLifeStage >= EntityLifeStage.Terminating)
            return;

        _changed++;
        if (Scope(uid) is not { } scope)
            return;

        _numobChanged++;
        foreach (var (_, component) in EntityManager.GetNetComponents(uid, meta))
        {
            if (component.LastModifiedTick != tick)
                continue;

            var key = (scope, Label(uid, component));
            if (!_tallies.TryGetValue(key, out var tally))
                _tallies[key] = tally = new Tally();

            if (tally.Count++ % SampleEvery == 0
                && EntityManager.GetComponentState(EntityManager.EventBus, component, null, tick - 1) is { } state)
            {
                _stream.SetLength(0);
                _serializer.Serialize(_stream, state);
                tally.Sampled++;
                tally.SampledBytes += _stream.Length;
            }
        }
    }

    /// <summary>The component's name, with turn-only transforms and small velocity changes told apart.</summary>
    private string Label(EntityUid uid, IComponent component)
    {
        var name = _factory.GetRegistration(component).Name;
        switch (component)
        {
            case TransformComponent xform:
            {
                var now = (xform.ParentUid, xform.LocalPosition, xform.LocalRotation);
                var had = _lastTransform.TryGetValue(uid, out var last);
                _lastTransform[uid] = now;
                if (!had || last.Parent != now.ParentUid)
                    return name;

                return (now.LocalPosition - last.Position).LengthSquared() < MovedSquared
                    ? Loc.GetString("numob-net-turn-only", ("component", name))
                    : Loc.GetString("numob-net-moved", ("component", name));
            }
            case PhysicsComponent body:
            {
                var now = (body.LinearVelocity, body.Awake);
                var had = _lastBody.TryGetValue(uid, out var last);
                _lastBody[uid] = now;
                if (!had)
                    return name;

                if (last.Awake != now.Awake)
                    return Loc.GetString("numob-net-wake", ("component", name));

                var change = (now.LinearVelocity - last.Velocity).LengthSquared();
                if (change < RoundingVelocitySquared)
                    return Loc.GetString("numob-net-rounding-velocity", ("component", name));

                return change < SmallVelocitySquared
                    ? Loc.GetString("numob-net-small-velocity", ("component", name))
                    : name;
            }
            default:
                return name;
        }
    }

    /// <summary>How the entity stands to numob, or null for none.</summary>
    private NumobNetScope? Scope(EntityUid uid)
    {
        if (_numobQuery.HasComp(uid))
            return NumobNetScope.Mob;

        if (_projectileQuery.TryComp(uid, out var projectile))
            return _numobQuery.HasComp(projectile.Shooter) ? NumobNetScope.Shot : null;

        var parent = Transform(uid).ParentUid;
        for (var depth = 0; depth < CarryDepth && parent.IsValid(); depth++)
        {
            if (_numobQuery.HasComp(parent))
                return NumobNetScope.Carried;

            parent = Transform(parent).ParentUid;
        }

        return null;
    }

    private string Report()
    {
        var seconds = Math.Max(0.001, (_timing.CurTime - _started).TotalSeconds);
        var share = _changed == 0 ? 0 : 100.0 * _numobChanged / _changed;
        var text = new StringBuilder();
        text.AppendLine(Loc.GetString("numob-net-report-head",
            ("seconds", $"{seconds:F1}"),
            ("numob", _numobChanged),
            ("all", _changed),
            ("share", $"{share:F0}")));

        var rows = _tallies
            .Select(kv => (kv.Key, kv.Value,
                Bytes: kv.Value.Sampled == 0 ? 0 : (double) kv.Value.SampledBytes / kv.Value.Sampled * kv.Value.Count))
            .OrderByDescending(row => row.Bytes)
            .Take(30);

        foreach (var (key, tally, bytes) in rows)
        {
            text.AppendLine(Loc.GetString("numob-net-report-line",
                ("bytes", $"{bytes / 1024 / seconds:F2}"),
                ("count", $"{tally.Count / seconds:F1}"),
                ("size", tally.Sampled == 0 ? "?" : $"{(double) tally.SampledBytes / tally.Sampled:F0}"),
                ("scope", key.Scope.ToString()),
                ("component", key.Component)));
        }

        return text.ToString();
    }
}
