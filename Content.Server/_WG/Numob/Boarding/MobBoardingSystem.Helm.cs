using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._NF.Shuttles.Events;
using Content.Shared._WG.NpcCrew;
using Robust.Shared.Physics.Components;

namespace Content.Server._WG.Numob.Boarding;

// A boarded ship that gets moving again: some of those aboard go for its helm, and their own ship keeps up with it.
public sealed partial class MobBoardingSystem
{
    [Dependency] private ShuttleSystem _shuttles = default!;

    /// <summary>How many of a party go for the helm while the rest carry on.</summary>
    private const int HelmHands = 2;

    /// <summary>Whether the ship is after one its party is aboard, which has moved off.</summary>
    public bool Chases(EntityUid home)
        => _prizes.TryGetValue(home, out var prize) && prize is { Boarded: true, Chasing: true };

    /// <summary>Has the ship keep up with one its party is aboard, and stop beside it once that has stopped.</summary>
    private void Chase(EntityUid home, MobPrize prize)
    {
        var near = Radius(home) + Radius(prize.Target) + PrizeGap;
        var distance = (Centre(home) - Centre(prize.Target)).Length();
        if (!prize.Chasing && distance > MathF.Max(near + PrizeSlack * 1.5f, FarthestCrossing))
        {
            prize.Chasing = true;
            Redirect(home, prize, new WGCrewObjective
            {
                Kind = WGCrewObjectiveKind.Follow,
                Target = GetNetEntity(prize.Target),
                Range = near,
            });
            Log.Info($"{ToPrettyString(home)} goes after its prize {ToPrettyString(prize.Target)}, "
                + $"{distance:0} m off.");
        }
        else if (prize.Chasing && (distance <= near + PrizeSlack || HeldUp(home, prize, distance, _timing.CurTime))
            && !_motives.UnderWay(prize.Target))
        {
            prize.Chasing = false;
            Redirect(home, prize, new WGCrewObjective { Kind = WGCrewObjectiveKind.Hold, Range = near });
        }
    }

    private void Redirect(EntityUid home, MobPrize prize, WGCrewObjective order)
    {
        if (Alongside(home, prize))
            _objectives.Control(home, prize.Group, WGCrewSetupAction.Skip);
        Order(home, prize, order);
    }

    /// <summary>The console a ship is flown from, or null.</summary>
    private EntityUid? Helm(EntityUid grid)
    {
        var consoles = EntityQueryEnumerator<ShuttleConsoleComponent, TransformComponent>();
        while (consoles.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid == grid && xform.Anchored)
                return uid;
        }

        return null;
    }

    /// <summary>
    /// Sends some of those aboard to the helm of the moving target. False with nobody aboard or no way to it.
    /// </summary>
    private bool TakeHelm(MobBoardingParty party)
    {
        if (party.HelmShut || Helm(party.Target) is not { } helm)
            return false;

        var to = Transform(helm).Coordinates;
        var going = 0;
        var aboard = new List<(Entity<MobBoardingComponent> Mob, float Distance)>();
        foreach (var mob in party.Members.ToArray())
        {
            Entity<MobBoardingComponent> member = (mob, Comp<MobBoardingComponent>(mob));
            if (!Aboard(member))
            {
                // It can't catch up any more.
                if (member.Comp.Stage is MobBoardingStage.Cross or MobBoardingStage.Wait or MobBoardingStage.Enter)
                    TurnBack(member);
            }
            else if (member.Comp.Stage == MobBoardingStage.Helm)
                going++;
            else if (!_ai.IsDowned(mob) && Transform(mob).Coordinates.TryDistance(EntityManager, _transform, to,
                out var distance))
                aboard.Add((member, distance));
        }

        aboard.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        foreach (var (member, _) in aboard)
        {
            if (going >= HelmHands && member.Comp.Stage != MobBoardingStage.Home)
                continue;

            going++;
            GoToHelm(member);
        }

        return going > 0;
    }

    private void GoToHelm(Entity<MobBoardingComponent> ent)
    {
        DropTarget(ent);
        SetStage(ent, MobBoardingStage.Helm);
    }

    /// <summary>Whether the mob stands in the boarded ship.</summary>
    private bool Aboard(Entity<MobBoardingComponent> ent)
        => Transform(ent).GridUid == ent.Comp.Party.Target && !_ai.IsAdrift(ent);

    /// <summary>Whether the mob would step out into space with its own ship out of reach.</summary>
    private bool RidesAlong(Entity<MobBoardingComponent> ent)
    {
        var party = ent.Comp.Party;
        return party is { Recalled: null, HelmShut: false } && Aboard(ent) && Helm(party.Target) != null
               && (_motives.UnderWay(party.Target) || Chases(party.Home));
    }

    /// <summary>
    /// At the helm: sets the ship to brake. True while it still moves or the mob's own ship isn't back alongside.
    /// </summary>
    private bool StopShip(Entity<MobBoardingComponent> ent)
    {
        var ship = ent.Comp.Party.Target;
        if (_motives.UnderWay(ship) && TryComp<PhysicsComponent>(ship, out var body)
            && TryComp<ShuttleComponent>(ship, out var shuttle))
            _shuttles.SetInertiaDampening(ship, body, shuttle, Transform(ship), InertiaDampeningMode.Anchor);

        return RidesAlong(ent);
    }
}
