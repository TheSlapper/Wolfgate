using Content.Shared.Whitelist;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;

namespace Content.Server._WG.Numob;

/// <summary>Item lookups for trips to wrecks (<see cref="MobWreckSystem"/>).</summary>
public sealed partial class MobItemUseSystem
{
    private static readonly EntityWhitelist Healing = new() { Components = new[] { "Healing" } };

    /// <summary>Whether the mob carries something that would treat the patient.</summary>
    public bool CarriesTreatment(Entity<MobItemUseComponent> ent, EntityUid patient)
    {
        return TryFindItem(ent.Owner, new MobItemQuery(Healing, MobItemSources.Carried, Patient: patient), out _);
    }

    /// <summary>The first item in a storage, or in a box in it, that passes the check.</summary>
    public EntityUid? FindStored(EntityUid storage, Func<EntityUid, bool> check, int depth = SearchDepth)
    {
        if (depth <= 0 || HasComp<GunComponent>(storage)
            || !TryComp<ContainerManagerComponent>(storage, out var manager))
            return null;

        foreach (var container in _container.GetAllContainers(storage, manager))
        {
            foreach (var child in container.ContainedEntities)
            {
                if (check(child))
                    return child;

                if (FindStored(child, check, depth - 1) is { } inside)
                    return inside;
            }
        }

        return null;
    }
}
