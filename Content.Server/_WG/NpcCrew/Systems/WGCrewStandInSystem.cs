using Content.Server._WG.NpcCrew.Components;
using Content.Server._WG.NpcCrew.Components.Fire;
using Content.Server._WG.Numob;
using Content.Shared._Mono.FireControl;
using Content.Shared._WG.NpcCrew;
using Content.Shared.GameTicking;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._WG.NpcCrew.Systems;

/// <summary>Puts the fittest free hand aboard on the guns when nobody of a ship's crew is up at them.</summary>
public sealed partial class WGCrewStandInSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MobJobSystem _mobJobs = default!;
    [Dependency] private MobSensesSystem _senses = default!;
    [Dependency] private NumobSystem _numob = default!;
    [Dependency] private WGCrewSystem _crew = default!;

    /// <summary>How often the crews are looked over.</summary>
    private static readonly TimeSpan Sweep = TimeSpan.FromSeconds(3);

    /// <summary>Hurt past which a crewman is no stand-in and no longer counts as holding a job down.</summary>
    private const float UnfitHurt = 0.99f;

    private readonly Dictionary<(EntityUid Grid, string Group), List<EntityUid>> _crews = new();
    private TimeSpan _next;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _crews.Clear());
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        if (now < _next)
            return;

        _next = now + Sweep;
        foreach (var list in _crews.Values)
        {
            list.Clear();
        }

        var query = EntityQueryEnumerator<WGCrewComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var crew, out var xform))
        {
            if (_crew.HomeGrid(uid, crew) is not { } home)
                continue;

            var key = (home, crew.Group);
            if (!_crews.TryGetValue(key, out var list))
                _crews[key] = list = new List<EntityUid>();

            if (xform.GridUid == home)
                list.Add(uid);
        }

        foreach (var (key, list) in _crews)
        {
            if (TerminatingOrDeleted(key.Grid) || list.Count == 0)
                continue;

            if (HasGunnery(key.Grid))
                CoverGuns(key.Grid, list);
        }
    }

    /// <summary>Whether the ship has a gunnery console to man.</summary>
    private bool HasGunnery(EntityUid grid)
    {
        var consoles = EntityQueryEnumerator<FireControlConsoleComponent, TransformComponent>();
        while (consoles.MoveNext(out _, out _, out var xform))
        {
            if (xform.GridUid == grid && xform.Anchored)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Once nobody of the crew is up at the guns and the shuttle console is manned, the fittest free hand aboard takes the guns, and
    /// any fallen gunners stand down.
    /// </summary>
    private void CoverGuns(EntityUid grid, List<EntityUid> crew)
    {
        var piloted = false;
        EntityUid? best = null;
        var bestScore = float.MaxValue;
        foreach (var uid in crew)
        {
            if (!Fit(uid, out var hurt))
                continue;

            switch (Comp<WGCrewComponent>(uid).Duty)
            {
                case WGCrewDuties.Gunnery:
                    return;
                case WGCrewDuties.Pilot:
                    piloted = true;
                    continue;
                case WGCrewDuties.Guard:
                    break;
                default:
                    continue;
            }

            var score = hurt + (_mobJobs.TryGetActiveJob(uid, out _, out _) ? 1f : 0f);
            if (score >= bestScore)
                continue;

            best = uid;
            bestScore = score;
        }

        if (!piloted || best is not { } heir)
            return;

        foreach (var uid in crew)
        {
            if (Comp<WGCrewComponent>(uid).Duty == WGCrewDuties.Gunnery)
                _crew.SetDuty(uid, WGCrewDuties.Guard);
        }

        EnsureComp<WGGunnerDutyComponent>(heir);
        _crew.SetDuty(heir, WGCrewDuties.Gunnery);
        Log.Debug($"{ToPrettyString(heir)} takes over the guns of {ToPrettyString(grid)}.");
        _numob.TraceNote(heir, "stand-in", $"Guns of {GetNetEntity(grid).Id}");
    }

    /// <summary>Whether the crewman is up, run by the AI and one who works at all.</summary>
    private bool Fit(EntityUid uid, out float hurt)
    {
        hurt = _numob.Hurt(uid);
        return hurt < UnfitHurt && _senses.IsFighting(uid, false) && !HasComp<ActorComponent>(uid)
               && _crew.GetEngagement(uid) != MobEngagement.Never;
    }
}
