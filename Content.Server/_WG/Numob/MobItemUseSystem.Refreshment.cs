using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Numob;

public sealed partial class MobItemUseSystem
{
    private static readonly HashSet<string> DefaultRefreshment = new() { "Drinks", "Foods" };

    /// <summary>Answers by prototype for the default groups. Cleared on prototype reload.</summary>
    private readonly Dictionary<string, bool> _refreshmentProtos = new();

    /// <summary>Whether everything in the item is food or drink to the mob. An empty item doesn't count.</summary>
    public bool IsRefreshment(EntityUid mob, EntityUid item)
    {
        var groups = CompOrNull<MobItemUseComponent>(mob)?.RefreshmentGroups ?? DefaultRefreshment;
        var any = false;
        foreach (var (_, solution) in _solutions.EnumerateSolutions((item, null), wgMake: false))
        {
            if (!AllIn(solution.Comp.Solution, groups, ref any))
                return false;
        }

        // Solutions not made yet are still data on the container.
        if (TryComp<SolutionContainerManagerComponent>(item, out var manager))
        {
            foreach (var (_, solution) in _solutions.EnumerateSolutions(manager))
            {
                if (!AllIn(solution, groups, ref any))
                    return false;
            }
        }

        return any;
    }

    /// <summary>As <see cref="IsRefreshment(EntityUid, EntityUid)"/>, for what a prototype starts with.</summary>
    public bool IsRefreshment(EntityUid mob, EntityPrototype proto)
    {
        var groups = CompOrNull<MobItemUseComponent>(mob)?.RefreshmentGroups ?? DefaultRefreshment;
        var shared = groups.SetEquals(DefaultRefreshment);
        if (shared && _refreshmentProtos.TryGetValue(proto.ID, out var known))
            return known;

        var result = IsRefreshment(groups, proto);
        if (shared)
            _refreshmentProtos[proto.ID] = result;

        return result;
    }

    private bool IsRefreshment(HashSet<string> groups, EntityPrototype proto)
    {
        if (!proto.TryComp<SolutionContainerManagerComponent>(out var manager, EntityManager.ComponentFactory)
            || manager.Solutions == null)
            return false;

        var any = false;
        foreach (var solution in manager.Solutions.Values)
        {
            if (!AllIn(solution, groups, ref any))
                return false;
        }

        return any;
    }

    private bool AllIn(Solution solution, HashSet<string> groups, ref bool any)
    {
        foreach (var (reagent, _) in solution.Contents)
        {
            if (!_proto.TryIndex<ReagentPrototype>(reagent.Prototype, out var proto) || !groups.Contains(proto.Group))
                return false;

            any = true;
        }

        return true;
    }
}
