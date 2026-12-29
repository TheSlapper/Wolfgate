using Content.Shared._WG.Numob;
using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Server._WG.Numob;

/// <summary>
/// Raised on a numob to ask whether it has a reason to be in open space. Set <see cref="Needed"/> if so.
/// </summary>
[ByRefEvent]
public record struct MobOutsideReasonEvent(bool Needed = false);

/// <summary>
/// Raised on a numob about to go into open space unsuited, so whoever keeps a suit for it can dress it.
/// </summary>
[ByRefEvent]
public record struct MobSuitUpEvent;

/// <summary>Purpose: when a mob may go into open space, and what it does when stranded.</summary>
public sealed partial class MobMotiveSystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MobBarkSystem _bark = default!;
    [Dependency] private MobNavigationSystem _navigation = default!;
    [Dependency] private MobRescueSystem _rescue = default!;

    /// <summary>How long a mob is cut off from home before it counts as stranded.</summary>
    private static readonly TimeSpan StrandedAfter = TimeSpan.FromSeconds(10);

    /// <summary>Wait between a stranded mob's radio calls.</summary>
    private static readonly TimeSpan SignalEvery = TimeSpan.FromSeconds(45);

    /// <summary>How far round a mob whose home is gone looks for a grid to shelter in.</summary>
    private const float ShelterRange = 100f;

    /// <summary>Speed in m/s above which a home ship counts as under way: well under a jetpack's.</summary>
    private const float UnderWaySpeed = 2f;

    /// <summary>Wait before a mob that found no grid to shelter in looks again.</summary>
    private static readonly TimeSpan ShelterRetry = TimeSpan.FromSeconds(8);

    private List<Entity<MapGridComponent>> _shelters = new();
    private EntityQuery<PhysicsComponent> _physicsQuery;

    private void InitializePurpose()
    {
        _physicsQuery = GetEntityQuery<PhysicsComponent>();
    }

    /// <summary>
    /// Whether the mob's paths may cross open space. Worked out in the mob scan, so up to a second late.
    /// </summary>
    public bool MayGoOutside(EntityUid mob)
    {
        return !_query.TryComp(mob, out var motive) || motive.Profile.Purpose == null || motive.Outside;
    }

    // A reason to go out doesn't hold while the ship is under way: it would leave the mob behind.
    private void UpdateOutside(Entity<MobMotiveComponent> mob)
    {
        if (mob.Comp.Profile.Purpose != null)
        {
            mob.Comp.Outside = mob.Comp.Stranded || _ai.IsAdrift(mob)
                || HasOutsideReason(mob) && !HomeUnderWay(mob);
        }
    }

    /// <summary>Whether the mob's home grid moves too fast for one outside it to keep up.</summary>
    public bool HomeUnderWay(EntityUid mob)
    {
        return CompOrNull<MobLeashComponent>(mob)?.HomeGrid is { } home && UnderWay(home);
    }

    /// <summary>Whether the grid moves too fast for one outside it to keep up.</summary>
    public bool UnderWay(EntityUid grid)
    {
        return _physicsQuery.TryComp(grid, out var body)
            && body.LinearVelocity.LengthSquared() > UnderWaySpeed * UnderWaySpeed;
    }

    /// <summary>Whether the mob is stranded adrift with no way to move in space, so an ally has to fetch it.</summary>
    public bool NeedsFetching(EntityUid mob)
    {
        return _query.TryComp(mob, out var motive) && motive.Stranded && _mobState.IsAlive(mob) && _ai.IsAdrift(mob)
            && !_ai.CanMoveInSpace(mob);
    }

    /// <summary>Whether the mob is stranded with no hostile to deal with first.</summary>
    public bool Stranded(EntityUid mob)
    {
        return _query.TryComp(mob, out var motive) && motive.Stranded
            && _senses.Sense(mob) is not { Hostile: not null };
    }

    /// <summary>Whether the mob's stranded chain has the step.</summary>
    public bool HasStrandedStep(EntityUid mob, MobStrandedStep step)
    {
        return _query.TryComp(mob, out var motive) && Array.IndexOf(motive.Profile.Stranded, step) >= 0;
    }

    /// <summary>A reason to be in open space other than being there already.</summary>
    private bool HasOutsideReason(EntityUid mob)
    {
        if (_senses.Sense(mob) is { Hostile: { } hostile } && !TerminatingOrDeleted(hostile) && _ai.IsAdrift(hostile)
            || _rescue.Stage(mob) != MobRescueStage.None)
            return true;

        var ev = new MobOutsideReasonEvent();
        RaiseLocalEvent(mob, ref ev);
        return ev.Needed;
    }

    /// <summary>Works out whether a live, unrestrained mob with a purpose is stranded, and radios while so.</summary>
    private void UpdateStranded(Entity<MobMotiveComponent> mob, TimeSpan now)
    {
        var comp = mob.Comp;
        if (comp.Profile.Purpose == null)
            return;

        var leash = CompOrNull<MobLeashComponent>(mob);
        if (leash?.HomeGrid is { } home && !TerminatingOrDeleted(home))
            comp.Home = home;

        var lost = comp.Home is { } had && TerminatingOrDeleted(had)
            && !(leash != null && HasStrandedStep(mob, MobStrandedStep.SeekShelter) && TryShelter(mob, leash, now));
        var cut = !lost && Cut(mob, comp);
        if (!cut)
            comp.CutSince = null;
        else
            comp.CutSince ??= now;

        var stranded = lost || cut && now - comp.CutSince >= StrandedAfter;
        if (stranded != comp.Stranded)
        {
            comp.Stranded = stranded;
            if (_ai.Tracing)
            {
                var note = stranded ? lost ? "stranded, home lost" : "stranded, cut off" : "home again";
                _ai.TraceNote(mob, "motive", note);
            }

            _jobs.DropPlan(mob, "numob-motive-stranded");
        }

        if (stranded && now >= comp.NextSignal && HasStrandedStep(mob, MobStrandedStep.Signal))
        {
            comp.NextSignal = now + SignalEvery;
            _bark.TryBark(mob, MobBarkKind.Radio);
            _ai.Log(mob, "MotiveSignal");
        }
    }

    /// <summary>Off its home with no reason to be out, adrift or aboard a grid that has no way back to it.</summary>
    private bool Cut(EntityUid mob, MobMotiveComponent comp)
    {
        if (comp.Home is not { } home || _senses.Sense(mob) is { Hostile: not null })
            return false;

        if (_ai.IsAdrift(mob))
            return !HasOutsideReason(mob);

        return Transform(mob).GridUid is { } grid && grid != home && !_navigation.TryNextGrid(grid, home, out _)
            && !HasOutsideReason(mob);
    }

    /// <summary>
    /// Makes the nearest grid with a free airlock the mob's new home. A mob aboard a grid shelters there.
    /// </summary>
    private bool TryShelter(Entity<MobMotiveComponent> mob, MobLeashComponent leash, TimeSpan now)
    {
        var xform = Transform(mob);
        if (!_ai.IsAdrift(mob) && xform.GridUid is { } here)
        {
            Rehome(mob, leash, here, xform.Coordinates);
            return true;
        }

        if (now < mob.Comp.NextShelterTry)
            return false;

        mob.Comp.NextShelterTry = now + ShelterRetry;
        var position = _transform.GetWorldPosition(xform);
        _shelters.Clear();
        _map.FindGridsIntersecting(xform.MapID, Box2.CenteredAround(position, new Vector2(ShelterRange * 2f)),
            ref _shelters, approx: true, includeMap: false);
        EntityCoordinates? best = null;
        EntityUid bestGrid = default;
        var bestDistance = float.MaxValue;
        foreach (var grid in _shelters)
        {
            if (!_navigation.TryHullEntry(grid, position, out var door, out _))
                continue;

            var distance = (_transform.ToMapCoordinates(door).Position - position).LengthSquared();
            if (distance >= bestDistance)
                continue;

            best = door;
            bestGrid = grid;
            bestDistance = distance;
        }

        if (best is not { } entry)
            return false;

        Rehome(mob, leash, bestGrid, entry);
        return true;
    }

    private void Rehome(Entity<MobMotiveComponent> mob, MobLeashComponent leash, EntityUid grid, EntityCoordinates at)
    {
        leash.HomeGrid = grid;
        leash.Home = at;
        mob.Comp.Home = grid;
        if (_ai.Tracing)
            _ai.TraceNote(mob, "motive", $"shelters on {ToPrettyString(grid)}");
    }
}
