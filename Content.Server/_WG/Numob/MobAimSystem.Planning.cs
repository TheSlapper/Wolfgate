using Content.Server._WG.Numob.HTN.PrimitiveTasks.Operators;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.CombatMode;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC;
using Robust.Shared.Utility;

namespace Content.Server._WG.Numob;

/// <summary>Keeps a gun mob firing at the hostile it sees while its next plan is worked out.</summary>
public sealed partial class MobAimSystem
{
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;

    /// <summary>The longest a mob fires on without a plan.</summary>
    private static readonly TimeSpan KeepFiringTime = TimeSpan.FromSeconds(0.5);

    /// <summary>How long a new plan has to get to its firing step before the mob stops.</summary>
    private static readonly TimeSpan PlanStartTime = TimeSpan.FromSeconds(0.1);

    /// <summary>The mobs that fire on without a firing task, and until when.</summary>
    private readonly List<(EntityUid Mob, TimeSpan Until)> _firingOn = new();

    /// <summary>
    /// Lets the mob fire at its hostile until its next plan takes over. Called as a firing or drawing task ends. False
    /// when it has no loaded gun out or sees no hostile, and the caller then stops the firing.
    /// </summary>
    public bool KeepFiring(EntityUid uid)
    {
        if (!_ai.Running
            || !TryComp<MobAimComponent>(uid, out var aim)
            || _senses.Sense(uid) is not { Hostile: { } hostile, HostileVisible: true }
            || !_mobState.IsAlive(hostile)
            || _morale.GetActingState(uid) >= MobMoraleState.Regroup
            || !_combat.HasGun(uid)
            || _combat.HasEmptyGun(uid))
            return false;

        if (TryComp<NPCRangedCombatComponent>(uid, out var ranged))
        {
            if (ranged.Status is not (CombatStatus.Normal or CombatStatus.NotInSight))
                return false;
        }
        else
        {
            ranged = AddComp<NPCRangedCombatComponent>(uid);
            if (TryComp<HTNComponent>(uid, out var htn)
                && htn.Blackboard.TryGetValue<float>(NPCBlackboard.RotateSpeed, out var speed, EntityManager))
                ranged.RotationSpeed = new Angle(speed);
            aim.NextUpdate = TimeSpan.Zero;
        }

        ranged.Target = hostile;
        var until = _timing.CurTime + KeepFiringTime;
        for (var i = 0; i < _firingOn.Count; i++)
        {
            if (_firingOn[i].Mob != uid)
                continue;

            _firingOn[i] = (uid, until);
            return true;
        }

        _firingOn.Add((uid, until));
        return true;
    }

    /// <summary>
    /// Stops the mobs whose new plan doesn't fire, that lost their hostile or that got no plan in time.
    /// </summary>
    private void UpdateFiringOn(TimeSpan now)
    {
        for (var i = _firingOn.Count - 1; i >= 0; i--)
        {
            var (uid, until) = _firingOn[i];
            if (HasComp<NPCRangedCombatComponent>(uid) && TryComp<HTNComponent>(uid, out var htn))
            {
                if (htn.Plan?.CurrentOperator is MobFireMoveOperator or MobStandFireOperator)
                {
                    _firingOn.RemoveSwap(i);
                    continue;
                }

                if (htn.Plan != null && until > now + PlanStartTime)
                    _firingOn[i] = (uid, until = now + PlanStartTime);

                if (now < until
                    && HasComp<ActiveNPCComponent>(uid)
                    && _senses.Sense(uid) is { Hostile: { } hostile, HostileVisible: true }
                    && _mobState.IsAlive(hostile))
                    continue;

                RemComp<NPCRangedCombatComponent>(uid);
                _combatMode.SetInCombatMode(uid, false);
            }

            _firingOn.RemoveSwap(i);
        }
    }
}
