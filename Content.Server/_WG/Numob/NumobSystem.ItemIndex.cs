using Content.Shared._WG.Numob;
using System.Linq;
using Content.Shared.Item;
using Content.Shared.Tag;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>Loose items per grid, listed by the components in <see cref="MobItemIndexPrototype"/>.</summary>
public sealed partial class NumobSystem
{
    [Dependency] private TagSystem _tags = default!;

    private static readonly ProtoId<MobItemIndexPrototype> ItemIndexId = "WGMobItemIndex";

    /// <summary>How long the lists stand before a search rebuilds them. An item dropped since waits for that.</summary>
    private static readonly TimeSpan IndexAge = TimeSpan.FromSeconds(2);

    /// <summary>Whitelists remembered past this many are forgotten, in case a caller makes one per search.</summary>
    private const int IndexSourceLimit = 512;

    private readonly Dictionary<(EntityUid Grid, string Component), List<Entity<ItemComponent>>> _gridItems = new();
    private readonly Dictionary<(EntityUid Grid, string[] Sources), List<Entity<ItemComponent>>> _gridUnions = new();
    private readonly HashSet<string> _indexBuilt = new();
    private readonly Dictionary<object, string[]?> _indexSources = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string[]?> _sourcesByContent = new();
    private readonly HashSet<string> _sourceScratch = new();
    private readonly HashSet<EntityUid> _unionScratch = new();
    private static readonly List<Entity<ItemComponent>> NoItems = new();
    private HashSet<string>? _indexed;
    private GameTick _indexTick;
    private TimeSpan _indexAt;

    /// <summary>
    /// The indexed components that cover everything the whitelist can match, or null when they don't.
    /// </summary>
    public string[]? IndexSources(EntityWhitelist whitelist)
    {
        if (_indexSources.TryGetValue(whitelist, out var known))
            return known;

        string[]? sources = null;
        if (whitelist.Sizes == null
            && whitelist.MindRoles == null
            && (whitelist.Components is { Length: > 0 } || whitelist.Tags is { Count: > 0 }))
        {
            // Every gun has its own copy of its ammo whitelist, so the prototype scan is shared by what it lists.
            var key = WhitelistKey(whitelist);
            if (!_sourcesByContent.TryGetValue(key, out sources))
            {
                sources = FindSources(whitelist);
                _sourcesByContent[key] = sources;
            }
        }

        if (_indexSources.Count >= IndexSourceLimit)
            _indexSources.Clear();

        _indexSources[whitelist] = sources;
        return sources;
    }

    private static string WhitelistKey(EntityWhitelist whitelist)
    {
        var components = whitelist.Components == null ? "" : string.Join(',', whitelist.Components);
        var tags = whitelist.Tags == null ? "" : string.Join(',', whitelist.Tags);
        return $"{whitelist.RequireAll}|{components}|{tags}";
    }

    private string[]? FindSources(EntityWhitelist whitelist)
    {
        _indexed ??= _proto.TryIndex(ItemIndexId, out var index) ? index.Components.ToHashSet() : new HashSet<string>();
        _sourceScratch.Clear();
        foreach (var proto in _proto.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.Abstract || !Matches(proto, whitelist))
                continue;

            var any = false;
            foreach (var name in _indexed)
            {
                if (!proto.Components.ContainsKey(name))
                    continue;

                _sourceScratch.Add(name);
                any = true;
            }

            if (!any)
                return null;
        }

        return _sourceScratch.Count == 0 ? null : _sourceScratch.ToArray();
    }

    /// <summary>Whether an entity of the prototype could pass the whitelist by its components or tags.</summary>
    private bool Matches(EntityPrototype proto, EntityWhitelist whitelist)
    {
        var all = whitelist.RequireAll;
        if (whitelist.Components != null)
        {
            foreach (var name in whitelist.Components)
            {
                var has = proto.Components.ContainsKey(name);
                if (has != all)
                    return has;
            }
        }

        if (whitelist.Tags is not { Count: > 0 } tags)
            return all;

        if (!proto.TryComp<TagComponent>(out var tag, _factory))
            return false;

        foreach (var wanted in tags)
        {
            var has = _tags.HasTag(tag, wanted);
            if (has != all)
                return has;
        }

        return all;
    }

    /// <summary>
    /// The grid's loose items with any of the components, or those adrift for a map. Don't change the list, and skip
    /// stale entries.
    /// </summary>
    public List<Entity<ItemComponent>> ItemsOnGrid(EntityUid grid, string[] sources)
    {
        ResetItemIndex();
        if (sources.Length == 1)
            return GridItems(grid, sources[0]);

        if (_gridUnions.TryGetValue((grid, sources), out var union))
            return union;

        union = _spareItemLists.TryPop(out var list) ? list : new List<Entity<ItemComponent>>();
        _unionScratch.Clear();
        foreach (var source in sources)
        {
            foreach (var item in GridItems(grid, source))
            {
                if (_unionScratch.Add(item.Owner))
                    union.Add(item);
            }
        }

        _unionScratch.Clear();
        _gridUnions[(grid, sources)] = union;
        return union;
    }

    private List<Entity<ItemComponent>> GridItems(EntityUid grid, string component)
    {
        if (_indexBuilt.Add(component))
            BuildIndex(component);

        return _gridItems.TryGetValue((grid, component), out var list) ? list : NoItems;
    }

    /// <summary>Lists every loose item with the component by its grid. Spent cartridges are left out.</summary>
    private void BuildIndex(string component)
    {
        if (!_factory.TryGetRegistration(component, out var registration))
            return;

        var query = EntityManager.AllEntityQueryEnumerator(registration.Type);
        while (query.MoveNext(out var uid, out _))
        {
            if (!TryComp<ItemComponent>(uid, out var item)
                || (MetaData(uid).Flags & MetaDataFlags.InContainer) != 0
                || (Transform(uid).GridUid ?? Transform(uid).MapUid) is not { } grid
                || TryComp<CartridgeAmmoComponent>(uid, out var cartridge) && cartridge.Spent)
                continue;

            if (!_gridItems.TryGetValue((grid, component), out var list))
            {
                list = _spareItemLists.TryPop(out var spare) ? spare : new List<Entity<ItemComponent>>();
                _gridItems[(grid, component)] = list;
            }

            list.Add((uid, item));
        }
    }

    /// <summary>Empties the lists at <see cref="IndexAge"/> old, never in the tick that filled them.</summary>
    private void ResetItemIndex()
    {
        var tick = _timing.CurTick;
        if (tick == _indexTick || _timing.CurTime - _indexAt < IndexAge)
            return;

        _indexTick = tick;
        _indexAt = _timing.CurTime;
        foreach (var list in _gridItems.Values)
        {
            list.Clear();
            _spareItemLists.Push(list);
        }

        foreach (var list in _gridUnions.Values)
        {
            list.Clear();
            _spareItemLists.Push(list);
        }

        _gridItems.Clear();
        _gridUnions.Clear();
        _indexBuilt.Clear();
    }

    /// <summary>Forgets what the whitelists map to, after prototypes changed.</summary>
    private void ResetIndexSources()
    {
        _indexSources.Clear();
        _sourcesByContent.Clear();
        _indexed = null;
    }
}
