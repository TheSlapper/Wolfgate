using Content.Server.NPC.HTN;
using Content.Shared.Buckle.Components;
using Content.Shared.DoAfter;
using Content.Shared.Doors.Components;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._WG.Numob.Boarding;

/// <summary>The <c>Boarding</c> job: the walk and the work of each stage.</summary>
public sealed partial class MobBoardingSystem : IMobJob
{
    private EntityQuery<MobStateComponent> _mobQuery;

    private static readonly IReadOnlyCollection<string> JobStages = MobJobSystem.StagesOf<MobBoardingStage>();

    /// <summary>How near the mob goes to take something or help someone.</summary>
    private const float Reach = 1.2f;

    /// <summary>How near the end of a leg counts as there.</summary>
    private const float LegReach = 0.5f;

    /// <summary>How near its way in a group gathers.</summary>
    private const float AtEntry = 2.5f;

    /// <summary>Tiles straight in past the airlock one towed is brought, so it trails in aboard.</summary>
    private const int TowDepth = 3;

    /// <summary>Walks that may fail before the mob gives up on where it was going.</summary>
    private const int MaxFailed = 4;

    /// <summary>How long after its charge went off a group waits at most for the fire to die down.</summary>
    private static readonly TimeSpan BurnTime = TimeSpan.FromSeconds(20);

    string IMobJob.JobName => "Boarding";
    int IMobJob.Priority => 90;
    MobJobCategory IMobJob.Category => MobJobCategory.Duty;

    /// <summary>Repairs and the like at home wait until the mob is back.</summary>
    float IMobJob.Urgency(EntityUid mob) => 20f;
    IReadOnlyCollection<string> IMobJob.Stages => JobStages;
    string IMobJob.Stage(EntityUid mob) =>
        (CompOrNull<MobBoardingComponent>(mob)?.Stage ?? MobBoardingStage.None).ToString();
    int IMobJob.Revision(EntityUid mob) => CompOrNull<MobBoardingComponent>(mob)?.Revision ?? 0;

    bool IMobJob.Goal(EntityUid mob, out EntityCoordinates goal, out float? range)
    {
        goal = default;
        range = LegReach;
        if (!TryComp<MobBoardingComponent>(mob, out var comp))
            return false;

        var party = comp.Party;
        var reach = LegReach;
        // A step would break off what it does.
        if (IsPryingOut(comp) || comp.Stage == MobBoardingStage.Finish && HasComp<ActiveDoAfterComponent>(mob))
        {
            goal = Transform(mob).Coordinates;
            return true;
        }

        switch (comp.Stage)
        {
            case MobBoardingStage.Cross when comp.Group is { } group:
                goal = group.Entry.Docked
                    ? group.Entry.Outside
                    : _navigation.LegOut(mob, party.Home, group.Entry.Outside, LegReach, out reach,
                        comp.NearWayOut || comp.CutOff);
                range = group.Entry.Docked ? AtEntry : reach;
                return goal.IsValid(EntityManager);
            case MobBoardingStage.Wait when comp.Group is { } group:
                goal = WaitSpot(group);
                range = group.Opener == mob ? LegReach : AtEntry;
                return goal.IsValid(EntityManager);
            case MobBoardingStage.Enter when comp.Group is { } group:
                goal = group.Entry.Docked
                    ? _navigation.Waypoint(mob, group.Entry.Inside, LegReach)
                    : InLine(mob, group.Entry)
                        ? _navigation.InOpenSpace(group.Entry.Inside)
                        : _navigation.OpenSpaceStep(mob, party.Target, group.Entry.Outside);
                return goal.IsValid(EntityManager);
            case MobBoardingStage.Search when comp.Room is { } room && !TerminatingOrDeleted(party.Target):
                goal = BackInside(mob, party, new EntityCoordinates(party.Target,
                    room + new System.Numerics.Vector2(0.5f, 0.5f)),
                    Reach, out reach);
                range = reach;
                return true;
            case MobBoardingStage.Helm when Helm(party.Target) is { } helm:
                goal = Transform(helm).Coordinates;
                range = Reach;
                return true;
            case MobBoardingStage.Take or MobBoardingStage.Finish or MobBoardingStage.Rescue
                when comp.Target is { } target && !TerminatingOrDeleted(target):
                goal = _mobQuery.HasComp(target) ? Transform(target).Coordinates : _items.TakeSpot(target);
                // It may have stopped on the wrong side of a wall, so it tries again from nearer.
                goal = BackInside(mob, party, goal, comp.Failed > 0 ? LegReach : Reach, out reach);
                range = reach;
                return true;
            case MobBoardingStage.Tow when comp.Failed == 0 && TryTowIn(mob, comp, out goal):
                return true;
            case MobBoardingStage.Tow or MobBoardingStage.Home when !TerminatingOrDeleted(party.Home):
                goal = WayHome((mob, comp), party, comp.Bed is { } bed && !TerminatingOrDeleted(bed)
                    ? Transform(bed).Coordinates
                    : comp.Origin, out reach);
                range = reach;
                return goal.IsValid(EntityManager);
            default:
                return false;
        }
    }

    /// <summary>The spot in past the airlock for a mob back aboard while the one it tows still hangs outside.</summary>
    private bool TryTowIn(EntityUid mob, MobBoardingComponent comp, out EntityCoordinates goal)
    {
        goal = default;
        if (comp.Target is not { } body || Transform(mob).GridUid != comp.Party.Home || _ai.IsAdrift(mob)
            || Transform(body).GridUid == comp.Party.Home
            || !_navigation.TryHullEntry(comp.Party.Home, _transform.GetWorldPosition(body), out var door,
                out var outside))
            return false;

        goal = door.Offset((door.Position - outside.Position) * TowDepth);
        return !Near(mob, goal, LegReach + 0.2f);
    }

    /// <summary>The next leg home: through the ports while the ships are docked, else across open space.</summary>
    private EntityCoordinates WayHome(Entity<MobBoardingComponent> mob, MobBoardingParty party, EntityCoordinates spot,
        out float range)
    {
        if (mob.Comp.OwnWayBack && (mob.Comp.WayOut ?? mob.Comp.Group?.Entry) is { Docked: false } entry
            && Transform(mob).GridUid == party.Target && !_ai.IsAdrift(mob))
        {
            range = LegReach;
            return Near(mob, entry.Inside, LegReach + 0.2f) ? _navigation.InOpenSpace(entry.Outside) : entry.Inside;
        }

        if (_ai.IsAdrift(mob) || Transform(mob).GridUid is not { } grid
            || grid != party.Home && !_navigation.TryNextGrid(grid, party.Home, out _))
            return _navigation.LegHome(mob, spot, out range);

        range = Reach;
        return _navigation.Waypoint(mob, spot, LegReach);
    }

    /// <summary>
    /// A spot aboard the target, or for a mob that drifted out of the hull the next leg back in to it.
    /// </summary>
    private EntityCoordinates BackInside(EntityUid mob, MobBoardingParty party, EntityCoordinates spot, float reach,
        out float range)
    {
        range = reach;
        return DriftedOut(mob, party, spot) ? _navigation.LegOut(mob, party.Home, spot, reach, out range) : spot;
    }

    private bool DriftedOut(EntityUid mob, MobBoardingParty party, EntityCoordinates spot)
        => _ai.IsAdrift(mob) && _transform.GetGrid(spot) == party.Target;

    HTNOperatorStatus IMobJob.Act(EntityUid mob, string stage)
    {
        if (!TryComp<MobBoardingComponent>(mob, out var comp))
            return HTNOperatorStatus.Finished;

        Entity<MobBoardingComponent> ent = (mob, comp);
        var party = comp.Party;
        if (IsPryingOut(comp))
            return HTNOperatorStatus.Continuing;

        // A leg of the way done is progress, so failures before it no longer count.
        if (comp.Stage is MobBoardingStage.Cross or MobBoardingStage.Tow or MobBoardingStage.Home)
        {
            comp.Failed = 0;
            comp.FailedAt = float.MaxValue;
        }
        else if (comp.Stage == MobBoardingStage.Search && _ai.IsAdrift(mob)
                 || comp.Stage is MobBoardingStage.Take or MobBoardingStage.Finish or MobBoardingStage.Rescue
                 && comp.Target is { } wanted
                 && !TerminatingOrDeleted(wanted) && DriftedOut(mob, party, Transform(wanted).Coordinates))
        {
            // Only a leg of the way back in is done.
            return HTNOperatorStatus.Finished;
        }

        switch (comp.Stage)
        {
            case MobBoardingStage.Cross when comp.Group is { } group:
                _eva.Prepare(mob);
                if (!Near(mob, group.Entry.Outside, AtEntry))
                    break;

                group.Ready = true;
                SetStage(ent, MobBoardingStage.Wait);
                break;
            case MobBoardingStage.Wait when comp.Group is { } group:
                if (!MayGoIn(party))
                    return HTNOperatorStatus.Continuing;

                if (IsOpen(group.Entry))
                {
                    if (StillBurns(mob, party, group))
                        return HTNOperatorStatus.Continuing;

                    SetStage(ent, MobBoardingStage.Enter);
                    break;
                }

                if (Opens(mob, group))
                {
                    // It gathered with the others, so it has yet to step up to the door.
                    if (_timing.CurTime >= group.ClearUntil && !Near(mob, WaitSpot(group), LegReach + 0.3f))
                        return HTNOperatorStatus.Finished;

                    Force(ent, group);
                }

                // A group told to stand clear walks off, so the wait is planned again.
                return _timing.CurTime < group.ClearUntil && !Near(mob, WaitSpot(group), AtEntry)
                    ? HTNOperatorStatus.Finished
                    : HTNOperatorStatus.Continuing;
            case MobBoardingStage.Enter when comp.Group is { } group:
                if (Transform(mob).GridUid == party.Target && !_ai.IsAdrift(mob))
                {
                    group.Tries = 0;
                    group.Entered = true;
                    comp.WentIn = group.Entry.Inside;
                    Next(ent);
                }
                else if (!HasFloor(party.Target, group.Entry.Inside))
                    Swap(party, group, "it broke off");
                else if (!IsOpen(group.Entry))
                    SetStage(ent, MobBoardingStage.Wait);
                break;
            case MobBoardingStage.Search:
                if (comp.Room is { } room)
                    MarkSearched(party, room);
                Next(ent);
                break;
            case MobBoardingStage.Helm:
                if (StopShip(ent))
                    return HTNOperatorStatus.Continuing;

                Next(ent);
                break;
            case MobBoardingStage.Take when comp.Target is { } target && !TerminatingOrDeleted(target):
                if (!_interaction.InRangeUnobstructed(mob, _items.ReachPoint(target)))
                {
                    Fail(ent, "out of reach");
                    break;
                }

                if (Take(ent, target))
                    return HTNOperatorStatus.Continuing;

                _errands.Reject(mob, target, LeaveTime);
                Next(ent);
                break;
            case MobBoardingStage.Finish when comp.Target is { } foe && !TerminatingOrDeleted(foe):
                if (!_interaction.InRangeUnobstructed(mob, foe))
                {
                    Fail(ent, "out of reach");
                    break;
                }

                if (Finish(ent, foe))
                    return HTNOperatorStatus.Continuing;

                Next(ent);
                break;
            case MobBoardingStage.Rescue when comp.Target is { } body && !TerminatingOrDeleted(body):
                if (!_interaction.InRangeUnobstructed(mob, body))
                {
                    Fail(ent, "out of reach");
                    break;
                }

                Help(ent, body);
                return comp.Stage == MobBoardingStage.Rescue ? HTNOperatorStatus.Continuing
                    : HTNOperatorStatus.Finished;
            case MobBoardingStage.Take or MobBoardingStage.Finish or MobBoardingStage.Rescue:
                Next(ent);
                break;
            case MobBoardingStage.Tow:
                if (comp.Target is not { } towed || !Tows(mob, towed))
                {
                    GiveUp(ent, "lost hold");
                    break;
                }

                if (Arrived(ent))
                    LayDown(ent, towed);
                break;
            case MobBoardingStage.Home:
                if (Arrived(ent))
                    Back(ent);
                break;
        }

        return HTNOperatorStatus.Finished;
    }

    /// <summary>
    /// Whether the fire of the group's own charge is still in the way. After <see cref="BurnTime"/> it goes in anyway.
    /// </summary>
    private bool StillBurns(EntityUid mob, MobBoardingParty party, MobBoardingGroup group)
    {
        if (_timing.CurTime >= group.ClearUntil + BurnTime || !TryComp<MapGridComponent>(party.Target, out var map))
            return false;

        foreach (var tile in MobHazardSystem.TilesOutward(_map.TileIndicesFor(party.Target, map, group.Entry.Inside),
            1))
        {
            if (_hazard.IsHazard(mob, party.Target, tile))
                return true;
        }

        return false;
    }

    /// <summary>Whether the mob is in line with the way in, so it can go straight in.</summary>
    private bool InLine(EntityUid mob, MobBoardingEntry entry)
    {
        var outside = _transform.ToMapCoordinates(entry.Outside).Position;
        var way = _transform.ToMapCoordinates(entry.Inside).Position - outside;
        if (way.LengthSquared() < 0.01f)
            return true;

        way = way.Normalized();
        var from = _transform.GetWorldPosition(mob) - outside;
        // No tighter than how near the outside spot a walk ends.
        var slack = LegReach + 0.1f;
        return System.Numerics.Vector2.Dot(from, way) >= -slack && MathF.Abs(from.X * way.Y - from.Y * way.X) <= slack;
    }

    private bool Near(EntityUid mob, EntityCoordinates spot, float range)
    {
        return _transform.InRange(Transform(mob).Coordinates, spot, range);
    }

    private bool Arrived(Entity<MobBoardingComponent> ent)
    {
        var spot = ent.Comp.Bed is { } bed && !TerminatingOrDeleted(bed) ? Transform(bed).Coordinates : ent.Comp.Origin;
        return Transform(ent).GridUid == ent.Comp.Party.Home && Near(ent, spot, Reach + 0.3f);
    }

    private void LayDown(Entity<MobBoardingComponent> ent, EntityUid body)
    {
        var bed = ent.Comp.Bed;
        ent.Comp.Bed = null;
        // The dead are left where they lie. The living may still want treating.
        if (_mobState.IsDead(body))
            _errands.Reject(body, ent.Comp.Party.Purpose.MaxTime);
        DropTarget(ent);
        if (bed is { } on && CompOrNull<StrapComponent>(on)?.BuckledEntities.Count == 0)
        {
            _transform.SetCoordinates(body, Transform(on).Coordinates);
            _buckle.TryBuckle(body, ent, on, popup: false);
        }

        Note(ent, $"brought {ToPrettyString(body)} home, {CompOrNull<MobStateComponent>(body)?.CurrentState}");
        ent.Comp.Party.Dead.Remove(body);
        if (TryComp<MobBoardingComponent>(body, out var own))
            Leave((body, own));

        ent.Comp.Trips--;
        Back(ent);
    }

    /// <summary>Home: puts down what it took, then goes again if there is more to do.</summary>
    private void Back(Entity<MobBoardingComponent> ent)
    {
        Unload(ent);
        var party = ent.Comp.Party;
        if (party.Recalled != null || ent.Comp.Trips >= party.Purpose.MaxTrips || ent.Comp.Group is not { } group
            || !group.Entry.Docked && !CanCross(ent, party))
        {
            Leave(ent);
            return;
        }

        // The next trip goes in elsewhere, unless the group has already moved on.
        if (ent.Comp.CutOff && !TryNewEntry(ent, group))
        {
            Leave(ent);
            return;
        }

        ent.Comp.CutOff = false;
        ent.Comp.OwnWayBack = false;
        ent.Comp.WayOut = null;
        ent.Comp.TriedOut.Clear();
        ent.Comp.Trips++;
        SetStage(ent, MobBoardingStage.Cross);
    }

    private bool HasFloor(EntityUid grid, EntityCoordinates at)
    {
        return at.IsValid(EntityManager) && TryComp<MapGridComponent>(grid, out var map)
               && _map.TryGetTileRef(grid, map, at, out var tile) && !tile.Tile.IsEmpty;
    }

    private void MarkSearched(MobBoardingParty party, Vector2i room)
    {
        if (!IsSearched(party, room))
            party.Searched.Add(room);
    }

    void IMobJob.GoalUnreachable(EntityUid mob, MobJobFailure failure)
    {
        if (TryComp<MobBoardingComponent>(mob, out var comp))
            Fail((mob, comp), failure.ToString());
    }

    void IMobJob.GoalEnded(EntityUid mob, MobJobEnd end)
    {
        if (end == MobJobEnd.Failed && TryComp<MobBoardingComponent>(mob, out var comp))
            Fail((mob, comp), "walk failed");
    }

    private bool IsPryingOut(MobBoardingComponent comp)
    {
        return comp.Prying is { } door && comp.BusyUntil is { } busy && _timing.CurTime < busy
               && TryComp<DoorComponent>(door, out var state) && state.State == DoorState.Closed;
    }

    /// <summary>
    /// Has a mob at the airlock out of the hull it is in, or outside the one of its home, pry it, as on a ship without
    /// power.
    /// </summary>
    private void TryPryOut(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        var to = ent.Comp.Stage switch
        {
            MobBoardingStage.Cross when ent.Comp.Group is { } group => group.Entry.Outside,
            MobBoardingStage.Home or MobBoardingStage.Tow => ent.Comp.Origin,
            _ => EntityCoordinates.Invalid,
        };
        var hull = Transform(ent).GridUid;
        if (_ai.IsAdrift(ent))
        {
            if (ent.Comp.Stage == MobBoardingStage.Cross)
                return;

            hull = party.Home;
            to = Transform(ent).Coordinates;
        }

        if (!to.IsValid(EntityManager) || hull is not { } grid || TerminatingOrDeleted(grid)
            || !TryComp<MapGridComponent>(grid, out var map)
            || !_navigation.TryHullEntry(grid, _transform.ToMapCoordinates(to).Position, out var at, out _)
            || !Near(ent, at, SharedInteractionSystem.InteractionRange) || DoorAt(grid, map, at) is not { } door
            || Comp<DoorComponent>(door).State != DoorState.Closed || _doors.OpenDoorAt(ent, at)
            || !_needs.TryMeet(ent, PryNeed, door, out var met, false))
            return;

        var pries = met.Item is { } tool
            ? _items.TryTake(ent, tool) && _prying.TryPry(door, ent, out _, tool)
            : _prying.TryPry(door, ent, out _);
        Note(ent, $"pries its way through {ToPrettyString(door)}: {pries}");
        if (!pries)
            return;

        ent.Comp.Prying = door;
        ent.Comp.BusyUntil = _timing.CurTime + PryTime;
    }

    /// <summary>
    /// Puts a mob that can't get out of its own hull with a group that goes in through a docked port.
    /// </summary>
    private bool TryJoinPort(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        if (party.Recalled != null || ent.Comp.Group is not { Entry.Docked: false } old
            || party.Groups.Find(group => group.Entry.Docked) is not { } port)
            return false;

        old.Members.Remove(ent);
        port.Members.Add(ent);
        ent.Comp.Group = port;
        Note(ent, "takes the docked port instead");
        SetStage(ent, MobBoardingStage.Cross);
        return true;
    }

    /// <summary>Whether the mob is nearer the hull it boards than its own.</summary>
    private bool NearerTarget(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        if (TerminatingOrDeleted(party.Target) || TerminatingOrDeleted(party.Home))
            return false;

        var at = _transform.GetWorldPosition(ent);
        return (Centre(party.Target) - at).Length() - Radius(party.Target)
            < (Centre(party.Home) - at).Length() - Radius(party.Home);
    }

    /// <summary>Counts a failed walk. After too many the mob tries something else.</summary>
    private void Fail(Entity<MobBoardingComponent> ent, string why)
    {
        // Fire or wreckage aboard its own ship is not the way in's fault and may clear, so the goal is only held off a
        // while.
        if (ent.Comp.Stage == MobBoardingStage.Cross && !_ai.IsAdrift(ent)
            && Transform(ent).GridUid == ent.Comp.Party.Home
            && _timing.CurTime < ent.Comp.Party.LeaveBy)
        {
            ent.Comp.NearWayOut = true;
            TryPryOut(ent);
            if (!IsPryingOut(ent.Comp))
                return;
        }

        ent.Comp.Revision++;
        _jobs.Invalidate(ent);
        // One held up by others on the way has still come closer.
        if (((IMobJob) this).Goal(ent, out var goal, out _)
            && Transform(ent).Coordinates.TryDistance(EntityManager, _transform, goal, out var left))
        {
            if (left < ent.Comp.FailedAt - 1f)
                ent.Comp.Failed = 0;
            ent.Comp.FailedAt = left;
        }

        if (++ent.Comp.Failed < MaxFailed)
        {
            TryPryOut(ent);
            return;
        }

        Note(ent, $"{ent.Comp.Stage} failed: {why}");
        ent.Comp.Failed = 0;
        switch (ent.Comp.Stage)
        {
            case MobBoardingStage.Enter when ent.Comp.Group is { Entered: false } group:
                Swap(ent.Comp.Party, group, why);
                break;
            case MobBoardingStage.Cross when TryJoinPort(ent):
                break;
            case MobBoardingStage.Cross when _ai.IsAdrift(ent) && NearerTarget(ent)
                                             && ent.Comp.Group is { Entered: false, Ready: false } stuck:
                // Out there, but something blocks the way in.
                Swap(ent.Comp.Party, stuck, why);
                break;
            case MobBoardingStage.Cross or MobBoardingStage.Wait or MobBoardingStage.Enter:
                TurnBack(ent);
                break;
            case MobBoardingStage.Search when ent.Comp.Room is { } room:
                // No way in, so nobody tries it again.
                MarkSearched(ent.Comp.Party, room);
                Next(ent);
                break;
            case MobBoardingStage.Helm:
                ent.Comp.Party.HelmShut = true;
                Next(ent);
                break;
            case MobBoardingStage.Tow when ent.Comp.Target is { } towed && Tows(ent, towed)
                                           && Transform(towed).GridUid == ent.Comp.Party.Home:
                // Aboard is good enough: the ship's own medics take over there.
                ent.Comp.Bed = null;
                LayDown(ent, towed);
                break;
            case MobBoardingStage.Take or MobBoardingStage.Finish or MobBoardingStage.Rescue
                or MobBoardingStage.Tow:
                GiveUp(ent, why);
                break;
            case MobBoardingStage.Home when Transform(ent).GridUid == ent.Comp.Party.Home && !_ai.IsAdrift(ent):
                // Aboard, but cut off from where it set out.
                Back(ent);
                break;
            case MobBoardingStage.Home when Transform(ent).GridUid == ent.Comp.Party.Target:
                if (ent.Comp.OwnWayBack)
                    ent.Comp.WayOut = OtherWayOut(ent);
                ent.Comp.OwnWayBack = !ent.Comp.OwnWayBack || ent.Comp.WayOut != null;
                break;
        }
    }
}
