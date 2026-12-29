using System.Numerics;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>Range lookups shared for a few ticks between searches of the same circle.</summary>
public sealed partial class NumobSystem
{
    private readonly Dictionary<(MapId Map, Vector2 Centre, float Radius),
        List<Entity<ItemComponent>>> _looseItems = new();
    private readonly Dictionary<(MapId Map, Vector2 Centre, float Radius),
        List<Entity<MobStateComponent>>> _bodiesNear = new();
    private readonly Stack<List<Entity<ItemComponent>>> _spareItemLists = new();
    private readonly Stack<List<Entity<MobStateComponent>>> _spareBodyLists = new();
    private readonly HashSet<Entity<ItemComponent>> _itemScratch = new();
    private readonly HashSet<Entity<ItemComponent>> _wideItemScratch = new();

    /// <summary>Squares searched around a mob since the cache was last emptied.</summary>
    private readonly HashSet<(MapId Map, Vector2 Cell, float Radius)> _aroundSeen = new();
    private readonly HashSet<Entity<MobStateComponent>> _bodyScratch = new();
    private readonly HashSet<Entity<MobStateComponent>> _wideBodyScratch = new();
    private GameTick _lookupTick;

    /// <summary>
    /// Radius past which a lookup gets its own set, as clearing a set costs by the size it once grew to.
    /// </summary>
    private const float WideLookup = 16f;

    /// <summary>
    /// Ticks a lookup is shared for. Callers check stale entries, so an old list only misses new items.
    /// </summary>
    private const uint LookupTicks = 8;

    /// <summary>Side of the squares that searches around a mob share, in metres.</summary>
    private const float AroundCell = 4f;

    /// <summary>
    /// Half a square's diagonal, added to the radius so a lookup from the square's centre covers every mob in it.
    /// </summary>
    private const float AroundSlack = AroundCell * 0.7072f;

    /// <summary>Items in the circle that are in no container. Don't change the list, and skip stale entries.</summary>
    public List<Entity<ItemComponent>> LooseItemsIn(MapCoordinates centre, float radius)
    {
        return CachedInRange(_looseItems, _spareItemLists, radius > WideLookup ? _wideItemScratch : _itemScratch,
            centre, radius, LookupFlags.Uncontained);
    }

    /// <summary>Loose items within the radius of the point and maybe some past it. Callers check distance.</summary>
    public List<Entity<ItemComponent>> LooseItemsAround(MapCoordinates at, float radius)
    {
        ResetLookupCache();
        var cell = new Vector2(MathF.Floor(at.X / AroundCell) + 0.5f,
            MathF.Floor(at.Y / AroundCell) + 0.5f) * AroundCell;
        if (_aroundSeen.Add((at.MapId, cell, radius)))
            return LooseItemsIn(at, radius);

        return LooseItemsIn(new MapCoordinates(cell, at.MapId), radius + AroundSlack);
    }

    /// <summary>Mobs in the circle, as looked up lately. Don't change the list, and skip deleted entries.</summary>
    public List<Entity<MobStateComponent>> BodiesIn(MapCoordinates centre, float radius)
    {
        return CachedInRange(_bodiesNear, _spareBodyLists, radius > WideLookup ? _wideBodyScratch : _bodyScratch,
            centre, radius, EntityLookupSystem.DefaultFlags);
    }

    private List<Entity<T>> CachedInRange<T>(Dictionary<(MapId, Vector2, float), List<Entity<T>>> cache,
        Stack<List<Entity<T>>> spare, HashSet<Entity<T>> scratch, MapCoordinates centre, float radius,
        LookupFlags flags) where T : IComponent
    {
        ResetLookupCache();

        // A caller may still be walking a list, so it is never changed once made.
        var key = (centre.MapId, centre.Position, radius);
        if (cache.TryGetValue(key, out var found))
            return found;

        found = spare.TryPop(out var list) ? list : new List<Entity<T>>();
        _lookup.GetEntitiesInRange(centre, radius, scratch, flags);
        foreach (var entity in scratch)
        {
            found.Add(entity);
        }

        scratch.Clear();
        cache[key] = found;
        return found;
    }

    /// <summary>Empties the caches at <see cref="LookupTicks"/> old, never in the tick that filled them.</summary>
    private void ResetLookupCache()
    {
        var tick = _timing.CurTick;
        if (tick >= _lookupTick && tick.Value - _lookupTick.Value < LookupTicks)
            return;

        _lookupTick = tick;
        Release(_looseItems, _spareItemLists);
        Release(_bodiesNear, _spareBodyLists);
        _aroundSeen.Clear();
    }

    private static void Release<T>(Dictionary<(MapId, Vector2, float), List<Entity<T>>> cache,
        Stack<List<Entity<T>>> spare) where T : IComponent
    {
        foreach (var list in cache.Values)
        {
            list.Clear();
            spare.Push(list);
        }

        cache.Clear();
    }
}
