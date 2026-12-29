using System.Linq;
using Content.Server._WG.NpcCrew;
using Content.Server._WG.NpcCrew.Components;
using Content.Server._WG.NpcCrew.Systems;
using Content.Server._WG.NpcIntents;
using Content.Shared._WG.NpcCrew;
using Content.Shared.DoAfter;
using Content.Shared.GameTicking;
using Content.Shared.Humanoid;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob.Boarding;

/// <summary>
/// Sends a party of mobs from their ship aboard another and brings them home. What they do there is the
/// <see cref="MobBoardingPurpose"/>'s. A ship that beat another starts one (<see cref="MobTakesPrizesComponent"/>).
/// </summary>
public sealed partial class MobBoardingSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private MobErrandSystem _errands = default!;
    [Dependency] private MobEvaGearSystem _gear = default!;
    [Dependency] private MobEvaSystem _eva = default!;
    [Dependency] private MobHazardSystem _hazard = default!;
    [Dependency] private MobInventorySystem _inventory = default!;
    [Dependency] private MobJobSystem _jobs = default!;
    [Dependency] private MobMotiveSystem _motives = default!;
    [Dependency] private MobSensesSystem _senses = default!;
    [Dependency] private MobNavigationSystem _navigation = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private MobWreckSystem _wrecks = default!;
    [Dependency] private NumobSystem _ai = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WGCrewEvaSystem _crewEva = default!;
    [Dependency] private WGCrewShipStatusSystem _shipStatus = default!;
    [Dependency] private WGCrewSystem _crew = default!;

    private const string TraceKind = "boarding";

    /// <summary>Seconds of jetpack gas at which a boarder turns back. It sets out with twice that at least.</summary>
    private const float LeastThrust = 120f;

    /// <summary>How long either ship moves off before the party is called back.</summary>
    private static readonly TimeSpan UnderWayTime = TimeSpan.FromSeconds(8);

    /// <summary>How hurt a mob may be, from 0 to 1, and still go.</summary>
    private const float MostHurt = 0.3f;

    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);

    /// <summary>How long boarders kept in their own ship by fire or wreckage keep trying to get out.</summary>
    private static readonly TimeSpan ShutInTime = TimeSpan.FromSeconds(90);

    private readonly List<MobBoardingParty> _parties = new();
    private TimeSpan _nextWatch;

    public override void Initialize()
    {
        base.Initialize();
        _mobQuery = GetEntityQuery<MobStateComponent>();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _parties.Clear();
            _prizes.Clear();
            _foes.Clear();
            _waits.Clear();
            _boarded.Clear();
        });
        SubscribeLocalEvent<MobBoardingComponent, MobOutsideReasonEvent>(
            (Entity<MobBoardingComponent> ent, ref MobOutsideReasonEvent args) =>
                args.Needed |= ent.Comp.Stage != MobBoardingStage.None);
        SubscribeLocalEvent<MobBoardingComponent, MobSenseHostilesEvent>(OnSenseHostiles);
        SubscribeLocalEvent<MobBoardingComponent, PlayerAttachedEvent>(
            (Entity<MobBoardingComponent> ent, ref PlayerAttachedEvent _) => Leave(ent));
        SubscribeLocalEvent<MobBoardingComponent, MobTraitsRemovedEvent>(
            (Entity<MobBoardingComponent> ent, ref MobTraitsRemovedEvent _) => Leave(ent));
        SubscribeLocalEvent<MobBoardingComponent, MobStandDownEvent>(
            (Entity<MobBoardingComponent> ent, ref MobStandDownEvent _) => Leave(ent));
    }

    /// <summary>Whether the mob is in a boarding party.</summary>
    public bool IsBoarding(EntityUid mob) => HasComp<MobBoardingComponent>(mob);

    /// <summary>Whether a party of the ship is boarding the target or getting ready to.</summary>
    public bool IsBoarding(EntityUid home, EntityUid target)
    {
        foreach (var party in _parties)
        {
            if (party.Home == home && party.Target == target)
                return true;
        }

        return false;
    }

    /// <summary>Whether the mob is executing someone aboard.</summary>
    public bool IsExecuting(EntityUid mob)
    {
        return TryComp<MobBoardingComponent>(mob, out var comp) && comp.Stage == MobBoardingStage.Finish
               && HasComp<ActiveDoAfterComponent>(mob);
    }

    /// <summary>Whether the mob boards the grid to fight whoever is there.</summary>
    public bool MayStartFight(EntityUid mob, EntityUid grid)
    {
        return TryComp<MobBoardingComponent>(mob, out var comp) && comp.Party.Target == grid;
    }

    /// <summary>
    /// Sends those of the mobs who can go from their home ship aboard the target. False with nobody fit.
    /// </summary>
    public bool TryStart(EntityUid home, EntityUid target, MobBoardingPurpose purpose, List<EntityUid> mobs)
    {
        if (home == target || !HasComp<MapGridComponent>(home) || !HasComp<MapGridComponent>(target)
            || Transform(home).MapID != Transform(target).MapID)
            return false;

        var party = new MobBoardingParty
        {
            Home = home,
            Target = target,
            Purpose = purpose,
            MusterUntil = _timing.CurTime + purpose.MusterTime,
        };
        foreach (var mob in mobs)
        {
            if (party.Members.Count >= purpose.MaxParty)
                break;

            if (!CanGo(mob, home))
                continue;

            var comp = AddComp<MobBoardingComponent>(mob);
            comp.Party = party;
            comp.Origin = Transform(mob).Coordinates;
            if (purpose.Wants.Count > 0 && TryComp<MobLootComponent>(mob, out var loot))
            {
                comp.OldWants = loot.Wants;
                loot.Wants = purpose.Wants;
            }

            // A raider otherwise holds its fire aboard until hit, and lets go of whoever it has cut up or robbed.
            if (TryComp<WGNpcIntentComponent>(mob, out var intent))
            {
                comp.OldIntent = _serialization.CreateCopy(intent, notNullableOverride: true);
                RemComp<WGNpcIntentComponent>(mob);
            }

            party.Members.Add(mob);
        }

        if (party.Members.Count == 0)
            return false;

        if (!_navigation.TryNextGrid(home, target, out _))
        {
            foreach (var mob in party.Members)
            {
                SuitUp(mob);
            }
        }

        _parties.Add(party);
        return true;
    }

    /// <summary>Hands a crewman about to cross open space its crew's suit, as for work outside.</summary>
    private void SuitUp(EntityUid mob)
    {
        if (!_wrecks.SuitedUp(mob)
            && (HasComp<WGCrewSuitUpComponent>(mob) || CompOrNull<WGCrewComponent>(mob)?.VoidKit != null))
            _crewEva.GiveVoidKit(mob);
    }

    /// <summary>Whether the mob is fit and free to leave its ship. Those who fly and command it stay.</summary>
    private bool CanGo(EntityUid mob, EntityUid home)
    {
        if (HasComp<MobBoardingComponent>(mob) || HasComp<ActorComponent>(mob) || !HasComp<NumobComponent>(mob)
            || !_mobState.IsAlive(mob) || Transform(mob).GridUid != home || _ai.IsRestrained(mob)
                || _ai.Hurt(mob) > MostHurt)
            return false;

        return !TryComp<WGCrewComponent>(mob, out var crew)
               || crew.Duty is not (WGCrewDuties.Pilot or WGCrewDuties.Gunnery)
               && crew.Role != WGCrewRoles.Captain && crew.Role != WGCrewRoles.RadioOperator;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        if (now < _nextWatch)
            return;

        _nextWatch = now + WatchInterval;
        for (var i = _parties.Count - 1; i >= 0; i--)
        {
            if (!Watch(_parties[i], now))
                _parties.RemoveAt(i);
        }

        WatchFights(now);
        WatchPrizes(now);
    }

    /// <summary>Looks after one party. False once it is over.</summary>
    private bool Watch(MobBoardingParty party, TimeSpan now)
    {
        var down = 0;
        for (var i = party.Members.Count - 1; i >= 0; i--)
        {
            var mob = party.Members[i];
            if (TerminatingOrDeleted(mob) || !_mobState.IsAlive(mob))
                party.Lost++;

            if (!TryComp<MobBoardingComponent>(mob, out var comp))
            {
                party.Members.RemoveAt(i);
                foreach (var group in party.Groups)
                {
                    group.Members.Remove(mob);
                }
            }
            else if (!_mobState.IsAlive(mob))
            {
                party.Dead.Add(mob);
                Leave((mob, comp));
            }
            else if (_ai.IsDowned(mob))
                down++;
        }

        if (down == party.Members.Count)
        {
            // Nobody is left on their feet to bring the others home.
            foreach (var mob in party.Members.ToArray())
            {
                Leave((mob, Comp<MobBoardingComponent>(mob)));
            }

            return false;
        }

        if (TerminatingOrDeleted(party.Target))
        {
            Recall(party, "target gone");
        }
        else if (TerminatingOrDeleted(party.Home))
        {
            Recall(party, "own ship gone");
        }
        else
        {
            LookAboard(party);
            if (party.Recalled == null && WhyBack(party, down, now) is { } why)
                Recall(party, why);
        }

        if (!party.Out)
        {
            if (party.Recalled == null && !Muster(party, now))
                return true;

            if (!party.Out)
            {
                foreach (var mob in party.Members.ToArray())
                {
                    Leave((mob, Comp<MobBoardingComponent>(mob)));
                }

                return false;
            }
        }

        foreach (var mob in party.Members.ToArray())
        {
            Entity<MobBoardingComponent> member = (mob, Comp<MobBoardingComponent>(mob));
            if (WatchStuck(member, now))
                WatchMember(member, now);
        }

        return party.Members.Count > 0;
    }

    /// <summary>How many of the parties after a ship to fight are up, those still on their way over included.</summary>
    private int OnTheirFeet(EntityUid target)
    {
        var up = 0;
        foreach (var party in _parties)
        {
            if (party.Target != target || party.Recalled != null)
                continue;

            foreach (var mob in party.Members)
            {
                if (_mobState.IsAlive(mob) && !_ai.IsDowned(mob))
                    up++;
            }
        }

        return up;
    }

    private string? WhyBack(MobBoardingParty party, int down, TimeSpan now)
    {
        if (Transform(party.Home).MapID != Transform(party.Target).MapID)
            return "ships apart";
        if (!party.Out)
            return null;
        if (now >= party.Until)
            return "out of time";
        if (party.Lost + down >= party.Strength * party.Purpose.MaxLosses)
            return "too many down";
        if (party.Lost + down > 0 && party.Hostiles.Count > 0
            && party.Hostiles.Count >= OnTheirFeet(party.Target) * party.Purpose.MostOdds)
            return "outnumbered";

        // A nudge from an engine being mended or a rock is not a ship flying off.
        var flies = _motives.UnderWay(party.Target);
        if (!flies && (Chases(party.Home) || !_motives.UnderWay(party.Home)))
        {
            party.UnderWaySince = null;
            return null;
        }

        party.UnderWaySince ??= now;
        if (now - party.UnderWaySince < UnderWayTime)
            return null;

        // Those aboard would be left in space, so they stop it instead.
        return flies && TakeHelm(party) ? null : "ship under way";
    }

    /// <summary>Waits for suits, then groups those who are ready and sends them. True once that is decided.</summary>
    private bool Muster(MobBoardingParty party, TimeSpan now)
    {
        _samples.Clear();
        _rooms.TryGetRooms(party.Target, _samples);
        var docked = _navigation.TryNextGrid(party.Home, party.Target, out _);
        var unready = new List<EntityUid>();
        foreach (var mob in party.Members)
        {
            if (!CanCross(mob, party))
                unready.Add(mob);
        }

        if ((unready.Count > 0 || _samples.Count == 0) && now < party.MusterUntil)
            return false;

        if (!docked)
        {
            foreach (var mob in unready)
            {
                Note(mob, $"stays behind: {_eva.ReadyDetail(mob)}, jetpack {_gear.HasJetpack(mob)}");
                Leave((mob, Comp<MobBoardingComponent>(mob)));
            }

            unready.Clear();
        }

        if (party.Members.Count == 0)
            return true;

        Split(party, unready);
        if (party.Groups.Count == 0)
        {
            // A ship still coming apart may show one in a moment.
            if (now < party.MusterUntil)
                return false;

            Recall(party, "no way in");
            return true;
        }

        party.Out = true;
        party.Strength = party.Members.Count;
        party.Until = now + party.Purpose.MaxTime;
        party.LeaveBy = now + ShutInTime;
        foreach (var mob in party.Members)
        {
            var comp = Comp<MobBoardingComponent>(mob);
            comp.Trips = 1;
            Give(mob, party.Purpose.Kit);
            if (comp.Group?.Members[0] == mob)
                Give(mob, party.Purpose.GroupKit);
            SetStage((mob, comp), MobBoardingStage.Cross);
        }

        return true;
    }

    /// <summary>Hands the mob what it doesn't carry of the kit already.</summary>
    private void Give(EntityUid mob, List<EntProtoId> kit)
    {
        foreach (var id in kit)
        {
            if (_items.FindStored(mob, carried => Prototype(carried)?.ID == id.Id) != null)
                continue;

            var item = SpawnAtPosition(id, Transform(mob).Coordinates);
            if (_inventory.TakeInto(mob, item))
                continue;

            Note(mob, $"has no room for {id}");
            Del(item);
        }
    }

    /// <summary>Whether the mob can go through open space: sealed, with a jetpack and air.</summary>
    private bool CanCross(EntityUid mob, MobBoardingParty party)
    {
        return _ai.CanMoveInSpace(mob) && _gear.ThrustLeft(mob) >= LeastThrust * 2f && HasAir(mob, party)
            && _wrecks.SuitedUp(mob);
    }

    private bool HasAir(EntityUid mob, MobBoardingParty party)
    {
        return _eva.IsImmune(mob) || _eva.TryGetWornTank(mob, EnsureComp<MobEvaComponent>(mob), out _, out var gas)
            && gas.Air.Pressure >= party.Purpose.LeastAir;
    }

    /// <summary>Notes the living the party fights and the fallen aboard the target.</summary>
    private void LookAboard(MobBoardingParty party)
    {
        party.Hostiles.Clear();
        party.Fallen.Clear();
        var leader = party.Members[0];
        var query = EntityQueryEnumerator<HumanoidAppearanceComponent, MobStateComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var state, out var xform))
        {
            if (xform.GridUid != party.Target || HasComp<MobBoardingComponent>(uid))
                continue;

            if (!_mobState.IsAlive(uid, state) || _ai.IsDowned(uid))
                party.Fallen.Add(uid);
            else if (!_ai.IsAlly(leader, uid))
                party.Hostiles.Add(uid);
        }
    }

    private void OnSenseHostiles(Entity<MobBoardingComponent> ent, ref MobSenseHostilesEvent args)
    {
        if (Transform(ent).GridUid != ent.Comp.Party.Target)
            return;

        foreach (var hostile in ent.Comp.Party.Hostiles)
        {
            if (!TerminatingOrDeleted(hostile) && !args.Hostiles.Contains(hostile))
                args.Hostiles.Add(hostile);
        }
    }

    private void Recall(MobBoardingParty party, string why)
    {
        if (party.Recalled != null)
            return;

        party.Recalled = why;
        foreach (var mob in party.Members)
        {
            Note(mob, $"called back: {why}");
        }
    }

    private void WatchMember(Entity<MobBoardingComponent> ent, TimeSpan now)
    {
        var comp = ent.Comp;
        var party = comp.Party;
        if (comp.Stage == MobBoardingStage.None)
        {
            Leave(ent);
            return;
        }

        if (comp.Stage is MobBoardingStage.Home or MobBoardingStage.Tow)
        {
            if (TerminatingOrDeleted(party.Home))
                Leave(ent);
            return;
        }

        if (comp.Group is { Entry.Docked: false } && (!HasAir(ent, party) || _gear.ThrustLeft(ent.Owner) < LeastThrust)
            || party.Recalled != null && (!FetchesOwn(ent) || Contested(party, comp.Target!.Value))
                && !TryFetchOwn(ent))
        {
            TurnBack(ent);
        }
        else if (party.Recalled != null)
        {
            // Brings one of its own along first.
        }
        else if (comp.Stage == MobBoardingStage.Cross && comp.CutOff)
        {
            // Out of the part of the ship it had seen, on its way round to the rest.
            comp.CutOff = !_ai.IsAdrift(ent);
        }
        else if (comp.Stage == MobBoardingStage.Cross && comp.Group is { Entry.Docked: false } group
                 && Transform(ent).GridUid == party.Target && !_ai.IsAdrift(ent))
        {
            // Its walk took it in through a docked port, so it needs no other way in.
            group.Ready = true;
            Next(ent);
        }
    }

    /// <summary>Sends the mob home, or to the helm while the ship it is on moves.</summary>
    private void TurnBack(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        if (RidesAlong(ent))
        {
            GoToHelm(ent);
            return;
        }

        // One that never left has nothing to bring back.
        if (Transform(ent).GridUid == party.Home && !_ai.IsAdrift(ent) && ent.Comp.Taken.Count == 0)
        {
            Leave(ent);
            return;
        }

        DropTarget(ent);
        SetStage(ent, MobBoardingStage.Home);
    }

    /// <summary>Takes the mob out of its party.</summary>
    private void Leave(Entity<MobBoardingComponent> ent)
    {
        DropTarget(ent);
        ent.Comp.Party.Members.Remove(ent);
        ent.Comp.Group?.Members.Remove(ent);
        if (ent.Comp.OldWants is { } wants && TryComp<MobLootComponent>(ent, out var loot))
            loot.Wants = wants;
        if (ent.Comp.OldIntent is { } intent && !HasComp<WGNpcIntentComponent>(ent))
            AddComp(ent, intent);

        Note(ent, "leaves the party");
        RemComp<MobBoardingComponent>(ent);
        _jobs.Invalidate(ent);
    }

    private void SetStage(Entity<MobBoardingComponent> ent, MobBoardingStage stage)
    {
        ent.Comp.Stage = stage;
        ent.Comp.Failed = 0;
        ent.Comp.FailedAt = float.MaxValue;
        ent.Comp.BusyUntil = null;
        ent.Comp.Revision++;
        _jobs.Invalidate(ent);
        Note(ent, stage.ToString());
    }

    private void Note(EntityUid mob, string what)
    {
        if (_ai.Tracing)
            _ai.TraceNote(mob, TraceKind, what);
    }
}
