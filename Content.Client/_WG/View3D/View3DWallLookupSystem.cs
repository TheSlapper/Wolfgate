using System.Numerics;
using Content.Client.IconSmoothing;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.View3D;
using Content.Shared.Doors.Components;
using Content.Shared.Tag;
using Content.Shared.Wall;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using DrawDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._WG.View3D;

/// <summary>
/// Knows which tile holds a wall or a wall-mounted thing, and which picture each wall face uses.
/// </summary>
public sealed partial class View3DWallLookupSystem : EntitySystem
{
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IResourceCache _cache = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TagSystem _tag = default!;

    private const int ChunkSize = 8;
    private const double FullCircle = Math.PI * 2 - 0.01;

    /// <summary>
    /// Windows carry WallMount so they can be reached through a wall, but they stand by themselves.
    /// </summary>
    private static readonly ProtoId<TagPrototype> WindowTag = "Window";

    /// <summary>
    /// Set in a face's edges when no wall continues to its left.
    /// </summary>
    public const int OpenLeft = 1;

    /// <summary>
    /// Set in a face's edges when no wall continues to its right.
    /// </summary>
    public const int OpenRight = 2;

    private readonly Dictionary<EntityUid, Dictionary<Vector2i, Chunk>> _grids = new();
    private View3DSettingsPrototype? _view;
    private TimeSpan _rescan;
    private EntityQuery<SpriteComponent> _spriteQuery;

    /// <summary>
    /// Goes up whenever a wall or a wall picture may have changed, so drawn walls kept from earlier frames are rebuilt.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// What was found on one block of tiles the last time it was looked at.
    /// </summary>
    private sealed class Chunk
    {
        public TimeSpan Scanned;
        public readonly Dictionary<Vector2i, EntityUid> Walls = new();
        public readonly Dictionary<Vector2i, List<EntityUid>> Mounted = new();
    }

    public override void Initialize()
    {
        base.Initialize();
        _spriteQuery = GetEntityQuery<SpriteComponent>();
        _prototypes.PrototypesReloaded += OnPrototypesReloaded;
        Subs.CVar(_config, View3DCVars.Settings, _ => LoadView(), true);
        SubscribeLocalEvent<AnchorStateChangedEvent>(OnAnchorChanged);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _prototypes.PrototypesReloaded -= OnPrototypesReloaded;
        ClearPictures();
        _grids.Clear();
    }

    private void OnAnchorChanged(ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is not { } grid
            || !_grids.TryGetValue(grid, out var chunks)
            || !TryComp<MapGridComponent>(grid, out var gridComp))
        {
            return;
        }

        var tile = _map.TileIndicesFor(grid, gridComp, args.Transform.Coordinates);
        chunks.Remove(ChunkOf(tile));
        Version++;
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<View3DSettingsPrototype>())
            LoadView();
    }

    private void LoadView()
    {
        _view = _prototypes.TryIndex<View3DSettingsPrototype>(_config.GetCVar(View3DCVars.Settings), out var view)
            ? view : null;
        _rescan = TimeSpan.FromSeconds(_view?.Speed.WallRescanSeconds ?? 0f);
        ClearPictures();
        _grids.Clear();
    }

    /// <summary>
    /// Finds the wall on a tile.
    /// </summary>
    public bool TryGetWall(Entity<MapGridComponent> grid, Vector2i tile, out EntityUid wall)
    {
        return GetChunk(grid, ChunkOf(tile)).Walls.TryGetValue(tile, out wall) && IsShown(wall);
    }

    /// <summary>
    /// True unless the thing's sprite is switched off. A thing with its sprite switched off is left out of the
    /// 3D view, as it is left out of the flat one.
    /// </summary>
    public bool IsShown(EntityUid uid)
    {
        return !_spriteQuery.TryComp(uid, out var sprite) || sprite.Visible;
    }

    /// <summary>
    /// Lists every wall from one tile to another, both included, west to east and then south to north. It reads
    /// the walls already found on each block of tiles, so empty ground costs nothing.
    /// </summary>
    public void GetWalls(
        Entity<MapGridComponent> grid, Vector2i from, Vector2i to, List<(Vector2i Tile, EntityUid Wall)> into)
    {
        into.Clear();
        var first = ChunkOf(from);
        var last = ChunkOf(to);
        for (var x = first.X; x <= last.X; x++)
        {
            for (var y = first.Y; y <= last.Y; y++)
            {
                foreach (var (tile, wall) in GetChunk(grid, new Vector2i(x, y)).Walls)
                {
                    if (Inside(tile, from, to) && IsShown(wall))
                        into.Add((tile, wall));
                }
            }
        }

        into.Sort(static (a, b) => a.Tile.X != b.Tile.X ? a.Tile.X.CompareTo(b.Tile.X) : a.Tile.Y.CompareTo(b.Tile.Y));
    }

    private static bool Inside(Vector2i tile, Vector2i from, Vector2i to)
    {
        return tile.X >= from.X && tile.X <= to.X && tile.Y >= from.Y && tile.Y <= to.Y;
    }

    /// <summary>
    /// True for a flat sprite or a shape that hangs on the wall it faces away from.
    /// </summary>
    public bool IsWallMounted(EntityUid uid)
    {
        if (TryComp<View3DCardComponent>(uid, out var card))
            return card.Mount == View3DMount.Wall;

        if (TryComp<View3DShapeComponent>(uid, out var shape))
            return shape.Against == View3DShapeAgainst.Wall;

        // Light fixtures have no WallMount, but are drawn with the wall-mounted things.
        var drawnOnWalls = _spriteQuery.TryComp(uid, out var sprite)
            && sprite.DrawDepth == (int) DrawDepth.WallMountedItems;
        return (drawnOnWalls || HasComp<WallMountComponent>(uid)) && !_tag.HasTag(uid, WindowTag) && !CountsAsWall(uid);
    }

    /// <summary>
    /// The way a wall-mounted thing faces, as a grid step.
    /// </summary>
    public Vector2i HangDirection(EntityUid uid)
    {
        var turn = CompOrNull<WallMountComponent>(uid)?.Direction ?? Angle.Zero;
        return (Transform(uid).LocalRotation + turn).GetCardinalDir().ToIntVec();
    }

    /// <summary>
    /// True for a wall-mounted thing that can be reached from every side, such as a sign.
    /// </summary>
    public bool HangsAllRound(EntityUid uid)
    {
        return TryComp<WallMountComponent>(uid, out var mount) && mount.Arc.Theta >= FullCircle;
    }

    /// <summary>
    /// True for a wall-mounted thing with a wall on its own tile or right behind it to hang on.
    /// </summary>
    public bool IsHung(Entity<MapGridComponent> grid, Vector2i tile, EntityUid uid)
    {
        return IsWallMounted(uid)
            && (TryGetWall(grid, tile, out _) || TryGetWall(grid, tile - HangDirection(uid), out _));
    }

    /// <summary>
    /// True for a window or a door, through which the side of the wall next to it can be seen.
    /// </summary>
    public bool IsSeeThrough(EntityUid uid)
    {
        return HasComp<DoorComponent>(uid) || IsGlass(uid);
    }

    /// <summary>
    /// The wall-mounted things anchored on a tile, or null when there are none.
    /// </summary>
    public List<EntityUid>? GetMounted(Entity<MapGridComponent> grid, Vector2i tile)
    {
        return GetChunk(grid, ChunkOf(tile)).Mounted.GetValueOrDefault(tile);
    }

    private static Vector2i ChunkOf(Vector2i tile)
    {
        return new Vector2i(
            (int) MathF.Floor(tile.X / (float) ChunkSize), (int) MathF.Floor(tile.Y / (float) ChunkSize));
    }

    private Chunk GetChunk(Entity<MapGridComponent> grid, Vector2i index)
    {
        if (!_grids.TryGetValue(grid.Owner, out var chunks))
        {
            chunks = new Dictionary<Vector2i, Chunk>();
            _grids[grid.Owner] = chunks;
        }

        var now = _timing.CurTime;
        if (chunks.TryGetValue(index, out var chunk) && now - chunk.Scanned < _rescan)
            return chunk;

        chunk ??= new Chunk();
        chunk.Walls.Clear();
        chunk.Mounted.Clear();
        chunk.Scanned = now;
        chunks[index] = chunk;

        for (var x = 0; x < ChunkSize; x++)
        {
            for (var y = 0; y < ChunkSize; y++)
            {
                var tile = new Vector2i(index.X * ChunkSize + x, index.Y * ChunkSize + y);
                var anchored = _map.GetAnchoredEntities(grid.Owner, grid.Comp, tile);
                while (anchored.MoveNext(out var uid))
                {
                    if (IsWallMounted(uid.Value))
                        chunk.Mounted.GetOrNew(tile).Add(uid.Value);
                    else if (CountsAsWall(uid.Value) && Covers(uid.Value, chunk.Walls.GetValueOrDefault(tile)))
                        chunk.Walls[tile] = uid.Value;
                }
            }
        }

        return chunk;
    }

    /// <summary>
    /// True when a wall takes the tile from the one found there so far. A window covers the grille it stands on.
    /// </summary>
    private bool Covers(EntityUid uid, EntityUid found)
    {
        return found == EntityUid.Invalid || _tag.HasTag(uid, WindowTag) && !_tag.HasTag(found, WindowTag);
    }

    /// <summary>
    /// True for a thing that stands as a wall once it is anchored on a tile.
    /// </summary>
    public bool CountsAsWall(EntityUid uid)
    {
        if (_view == null || !HasComp<SpriteComponent>(uid))
            return false;

        if (TryComp<View3DWallComponent>(uid, out var marked))
        {
            if (!marked.Enabled)
                return false;

            if (marked.SpriteIsFront)
                return true;
        }

        var rules = _view.Walls.CountsAsWall;
        if (rules.Occluders && HasComp<OccluderComponent>(uid))
            return true;

        if (_tag.HasAnyTag(uid, rules.Tags))
            return true;

        return TryComp<IconSmoothComponent>(uid, out var smooth) && smooth.SmoothKey is { } key
            && rules.SmoothKeys.Contains(
            key);
    }
}
