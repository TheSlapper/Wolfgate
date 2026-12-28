using System.Numerics;
using Content.Shared.Maps;
using Robust.Shared.Map;

namespace Content.Client._WG.View3D;

/// <summary>
/// Says where a level can be seen or fallen through: where it has no floor, or a see-through one.
/// </summary>
public sealed partial class View3DOpeningsSystem : EntitySystem
{
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private SharedMapSystem _map = default!;

    /// <summary>
    /// True when a level has no solid floor at a world position.
    /// </summary>
    public bool IsOpen(EntityUid map, Vector2 world)
    {
        return !_map.TryFindGridAt(map, world, out var gridUid, out var grid)
            || !_map.TryGetTileRef(gridUid, grid, world, out var tile)
            || IsOpeningTile(tile.Tile);
    }

    /// <summary>
    /// True for an empty tile or a see-through one.
    /// </summary>
    public bool IsOpeningTile(Tile tile)
    {
        return tile.IsEmpty || ((ContentTileDefinition) _tiles[tile.TypeId]).Transparent;
    }
}
