namespace Content.Server._WG.Numob;

/// <summary>Finds what a mob wants on wrecks (<see cref="MobWreckSystem"/>).</summary>
public sealed partial class MobLootSystem
{
    /// <summary>
    /// The item the mob wants most on the floor in its sight that passes the check. Unlike <see cref="FindOn"/> it
    /// covers wants the item index doesn't, such as treasure.
    /// </summary>
    public EntityUid? FindInSight(Entity<MobLootComponent> ent, Func<EntityUid, bool> check)
    {
        return FindOnFloor(ent, _transform.GetMapCoordinates(ent), check);
    }

    /// <summary>
    /// The item the mob wants most on the grids, loose or in storage, that passes the check. A grid can be the map
    /// itself, for things adrift.
    /// </summary>
    public EntityUid? FindOn(Entity<MobLootComponent> ent, List<EntityUid> grids, Func<EntityUid, bool> check)
    {
        _counting = ent;
        _counts.Clear();
        var best = NoRank;
        EntityUid? found = null;
        foreach (var grid in grids)
        {
            foreach (var want in ent.Comp.Wants)
            {
                if (want.Whitelist == null || _ai.IndexSources(want.Whitelist) is not { } sources)
                    continue;

                foreach (var (item, _) in _ai.ItemsOnGrid(grid, sources))
                {
                    if (TerminatingOrDeleted(item))
                        continue;

                    var rank = Rank(ent, item);
                    if (rank >= best || !CanTake(ent, item, rank) || !check(item))
                        continue;

                    best = rank;
                    found = item;
                }
            }

            foreach (var point in _supply.GetPoints(grid))
            {
                if (TerminatingOrDeleted(point) || !_supply.IsPoint(point) || !_supply.MayUse(ent, point))
                    continue;

                var stored = best;
                EntityUid? item = null;
                FindBest(ent, point, Depth, false, ref stored, ref item);
                if (item is not { } inside || !check(inside))
                    continue;

                best = stored;
                found = inside;
            }
        }

        _counting = null;
        return found;
    }
}
