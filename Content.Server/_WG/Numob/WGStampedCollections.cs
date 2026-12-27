namespace Content.Server._WG.Numob;

/// <summary>
/// A scratch dictionary that clears by bumping a stamp instead of wiping its storage. A hash map's clear costs its
/// whole capacity, so one cleared every pass after a crowded pass costs that crowd every time. Entries from older
/// stamps read as missing and are reused in place; the storage is only wiped once it holds many stale keys.
/// </summary>
public sealed class WGStampedDictionary<TKey, TValue> where TKey : notnull
{
    private readonly Dictionary<TKey, (TValue Value, int Stamp)> _map = new();
    private readonly int _wipeAt;
    private int _stamp = 1;

    /// <param name="wipeAt">Keys held, current or stale, past which a clear wipes the storage.</param>
    public WGStampedDictionary(int wipeAt = 4096)
    {
        _wipeAt = wipeAt;
    }

    /// <summary>Entries set since the last clear.</summary>
    public int Count { get; private set; }

    public TValue this[TKey key]
    {
        get => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException();
        set
        {
            if (!(_map.TryGetValue(key, out var old) && old.Stamp == _stamp))
                Count++;

            _map[key] = (value, _stamp);
        }
    }

    public bool TryGetValue(TKey key, out TValue value)
    {
        if (_map.TryGetValue(key, out var entry) && entry.Stamp == _stamp)
        {
            value = entry.Value;
            return true;
        }

        value = default!;
        return false;
    }

    public bool ContainsKey(TKey key)
    {
        return _map.TryGetValue(key, out var entry) && entry.Stamp == _stamp;
    }

    public TValue GetValueOrDefault(TKey key, TValue fallback = default!)
    {
        return TryGetValue(key, out var value) ? value : fallback;
    }

    public bool Remove(TKey key)
    {
        if (!ContainsKey(key))
            return false;

        _map.Remove(key);
        Count--;
        return true;
    }

    /// <summary>Forgets every entry in O(1), wiping the storage only when it holds too many keys.</summary>
    public void Clear()
    {
        Count = 0;
        if (_map.Count >= _wipeAt || _stamp == int.MaxValue)
        {
            _map.Clear();
            _stamp = 1;
            return;
        }

        _stamp++;
    }

    /// <summary>Same as <see cref="Clear"/>; the storage is trimmed by its own wipe.</summary>
    public void ClearAndTrim(int trimAbove = 256)
    {
        Clear();
    }
}

/// <summary>A scratch set that clears by bumping a stamp, as <see cref="WGStampedDictionary{TKey,TValue}"/>.</summary>
public sealed class WGStampedSet<T> where T : notnull
{
    private readonly Dictionary<T, int> _map = new();
    private readonly int _wipeAt;
    private int _stamp = 1;

    /// <param name="wipeAt">Items held, current or stale, past which a clear wipes the storage.</param>
    public WGStampedSet(int wipeAt = 4096)
    {
        _wipeAt = wipeAt;
    }

    /// <summary>Items added since the last clear.</summary>
    public int Count { get; private set; }

    /// <summary>Adds the item; false when it is already in.</summary>
    public bool Add(T item)
    {
        if (_map.TryGetValue(item, out var stamp) && stamp == _stamp)
            return false;

        _map[item] = _stamp;
        Count++;
        return true;
    }

    public bool Contains(T item)
    {
        return _map.TryGetValue(item, out var stamp) && stamp == _stamp;
    }

    public bool Remove(T item)
    {
        if (!Contains(item))
            return false;

        _map.Remove(item);
        Count--;
        return true;
    }

    /// <summary>Forgets every item in O(1), wiping the storage only when it holds too many.</summary>
    public void Clear()
    {
        Count = 0;
        if (_map.Count >= _wipeAt || _stamp == int.MaxValue)
        {
            _map.Clear();
            _stamp = 1;
            return;
        }

        _stamp++;
    }
}
