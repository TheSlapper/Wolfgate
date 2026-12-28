using System.Numerics;
using Content.Shared._WG.View3D;

namespace Content.Client._WG.View3D;

/// <summary>
/// Works out which tiles of the floors above are hidden because the player is inside that building.
/// </summary>
public sealed class View3DStoreys
{
    private static readonly Vector2i[] Directions = { new(0, -1), new(1, 0), new(0, 1), new(-1, 0) };

    private readonly View3DOpeningsSystem _openings;
    private readonly Dictionary<Vector2i, int> _hidden = new();
    private readonly HashSet<Vector2i> _visited = new();
    private readonly Queue<Vector2i> _queue = new();

    private Vector2i _tile;
    private EntityUid _map;
    private int _levels;
    private TimeSpan _next;
    private int _mark;

    /// <summary>
    /// Goes up whenever the hidden tiles change.
    /// </summary>
    public int Version { get; private set; }

    public View3DStoreys(IEntityManager entities)
    {
        _openings = entities.System<View3DOpeningsSystem>();
    }

    /// <summary>
    /// The tile a world position is on.
    /// </summary>
    public static Vector2i Tile(Vector2 world)
    {
        return new Vector2i((int) MathF.Floor(world.X), (int) MathF.Floor(world.Y));
    }

    /// <summary>
    /// True when the floor at this level above the player is hidden over a world position.
    /// </summary>
    public bool Hidden(Vector2 world, int level)
    {
        return _hidden.Count > 0 && _hidden.TryGetValue(Tile(world), out var from) && level >= from;
    }

    /// <summary>
    /// True when the floor at this level above the player is hidden over a tile.
    /// </summary>
    public bool Hidden(Vector2i tile, int level)
    {
        return _hidden.Count > 0 && _hidden.TryGetValue(tile, out var from) && level >= from;
    }

    /// <summary>
    /// True when any tile in a block is hidden at this level.
    /// </summary>
    public bool AnyHidden(Vector2i low, Vector2i high, int level)
    {
        if (_hidden.Count == 0)
            return false;

        for (var y = low.Y; y < high.Y; y++)
        {
            for (var x = low.X; x < high.X; x++)
            {
                if (Hidden(new Vector2i(x, y), level))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the building around the player again when they moved or enough time has passed.
    /// </summary>
    public void Update(EntityUid map, List<EntityUid> above, Vector2 viewer, View3DSettingsPrototype view, TimeSpan now)
    {
        var tile = Tile(viewer);
        if (tile == _tile && map == _map && above.Count == _levels && now < _next)
            return;

        _tile = tile;
        _map = map;
        _levels = above.Count;
        _next = now + TimeSpan.FromSeconds(view.Speed.BuildingCheckSeconds);
        _hidden.Clear();

        for (var level = 1; level <= above.Count; level++)
        {
            Flood(above[level - 1], tile, level, view.UpperFloors.BuildingMaxTiles);
        }

        var mark = _hidden.Count;
        foreach (var (spot, from) in _hidden)
        {
            mark += HashCode.Combine(spot.X, spot.Y, from);
        }

        if (mark == _mark)
            return;

        _mark = mark;
        Version++;
    }

    private void Flood(EntityUid map, Vector2i start, int level, int max)
    {
        if (_hidden.TryGetValue(start, out var known) && known <= level)
            return;

        if (Open(map, start))
            return;

        _visited.Clear();
        _queue.Clear();
        _queue.Enqueue(start);
        _visited.Add(start);

        while (_queue.TryDequeue(out var tile))
        {
            if (!_hidden.TryGetValue(tile, out var from) || from > level)
                _hidden[tile] = level;

            if (_visited.Count >= max)
                continue;

            foreach (var direction in Directions)
            {
                var next = tile + direction;
                if (!_visited.Add(next))
                    continue;

                if (Open(map, next))
                    continue;

                _queue.Enqueue(next);
            }
        }
    }

    private bool Open(EntityUid map, Vector2i tile)
    {
        return Open(map, new Vector2(tile.X + 0.5f, tile.Y + 0.5f));
    }

    /// <summary>
    /// True when nothing on this level roofs over a world position.
    /// </summary>
    public bool Open(EntityUid map, Vector2 world)
    {
        return _openings.IsOpen(map, world);
    }
}
