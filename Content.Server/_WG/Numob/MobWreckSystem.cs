using System.Numerics;
using Content.Server._WG.NpcCrew.Components;
using Content.Server._WG.NpcCrew.Systems;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._WG.Wolfmed.Consciousness;
using Content.Shared.GameTicking;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Station.Components;
using Content.Shared.Tiles;
using Robust.Server.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>
/// Knows the wrecks: pieces broken off ships, and ships knocked out for good. Sends mobs with a jetpack to fetch what
/// they want from those near their home (<see cref="MobWrecksComponent"/>).
/// </summary>
public sealed partial class MobWreckSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NumobSystem _ai = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WGCrewShipStatusSystem _shipStatus = default!;

    /// <summary>How long the lists of wrecks near a ship and of who is aboard what stand.</summary>
    private static readonly TimeSpan ListAge = TimeSpan.FromSeconds(5);

    /// <summary>Each piece broken off a ship, and the ship.</summary>
    private readonly Dictionary<EntityUid, EntityUid> _pieces = new();

    private readonly Dictionary<EntityUid, (TimeSpan Until, List<EntityUid> Wrecks)> _near = new();
    private readonly Dictionary<EntityUid, List<EntityUid>> _aboard = new();
    private readonly List<EntityUid> _gone = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private TimeSpan _aboardUntil;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GridSplitEvent>(OnGridSplit);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        InitializeJob();
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        _pieces.Clear();
        _near.Clear();
        _aboard.Clear();
        _suiting.Clear();
        _aboardUntil = TimeSpan.Zero;
    }

    private void OnGridSplit(ref GridSplitEvent args)
    {
        _gone.Clear();
        foreach (var piece in _pieces.Keys)
        {
            if (TerminatingOrDeleted(piece))
                _gone.Add(piece);
        }

        foreach (var piece in _gone)
        {
            _pieces.Remove(piece);
        }

        var ship = PieceOf(args.Grid) ?? args.Grid;
        foreach (var piece in args.NewGrids)
        {
            _pieces[piece] = ship;
        }
    }

    /// <summary>The ship the grid broke off, or null for one that is no broken-off piece.</summary>
    public EntityUid? PieceOf(EntityUid grid)
    {
        return _pieces.TryGetValue(grid, out var ship) ? ship : null;
    }

    /// <summary>Whether someone aboard belongs to the ship: a player, or a mob whose home or post it is.</summary>
    private bool Mans(EntityUid mob, EntityUid grid)
    {
        return HasComp<ActorComponent>(mob) || CompOrNull<MobLeashComponent>(mob)?.HomeGrid == grid
               || CompOrNull<WGCrewComponent>(mob)?.Post?.EntityId == grid;
    }

    /// <summary>
    /// Whether the grid is a wreck to the mob: a piece broken off a ship, or a ship knocked out for good, with nobody
    /// alive aboard but its allies, and none of those the grid's own crew on their feet. A station or a protected grid
    /// never is.
    /// </summary>
    public bool IsWreck(EntityUid mob, EntityUid grid)
    {
        if (TerminatingOrDeleted(grid) || HasComp<ProtectedGridComponent>(grid)
            || HasComp<StationMemberComponent>(grid) && !HasComp<ShuttleDeedComponent>(grid))
            return false;

        if (PieceOf(grid) == null)
        {
            if (_shipStatus.IsDisabled(grid))
                _knockedOut.Add(grid);
            else if (!_knockedOut.Contains(grid))
                return false;
        }

        if (!Aboard().TryGetValue(grid, out var aboard))
            return true;

        foreach (var other in aboard)
        {
            if (other == mob || TerminatingOrDeleted(other))
                continue;

            if (!_ai.IsAlly(mob, other) || !_ai.IsDowned(other) && Mans(other, grid))
            {
                _knockedOut.Remove(grid);
                return false;
            }
        }

        return true;
    }

    /// <summary>Ships seen knocked out, which stay wrecks while the only ones aboard are out looting them.</summary>
    private readonly HashSet<EntityUid> _knockedOut = new();

    /// <summary>Whether a living player or numob is on the grid, as of the last few seconds.</summary>
    public bool Manned(EntityUid grid)
    {
        return Aboard().ContainsKey(grid);
    }

    /// <summary>The living players and numobs on each grid.</summary>
    private Dictionary<EntityUid, List<EntityUid>> Aboard()
    {
        var now = _timing.CurTime;
        if (now < _aboardUntil)
            return _aboard;

        _aboardUntil = now + ListAge;
        _aboard.Clear();
        _knockedOut.RemoveWhere(grid => TerminatingOrDeleted(grid));
        var mobs = EntityQueryEnumerator<NumobComponent, MobStateComponent, TransformComponent>();
        while (mobs.MoveNext(out var uid, out _, out var state, out var xform))
        {
            NoteAboard(uid, state, xform);
        }

        var players = EntityQueryEnumerator<ActorComponent, MobStateComponent, TransformComponent>();
        while (players.MoveNext(out var uid, out _, out var state, out var xform))
        {
            NoteAboard(uid, state, xform);
        }

        return _aboard;
    }

    private void NoteAboard(EntityUid uid, MobStateComponent state, TransformComponent xform)
    {
        if (xform.GridUid is not { } grid || _mobState.IsDead(uid, state))
            return;

        if (!_aboard.TryGetValue(grid, out var list))
            _aboard[grid] = list = new List<EntityUid>();

        list.Add(uid);
    }

    /// <summary>
    /// Broken-off pieces and knocked-out ships within the range of the home's hull. Who is aboard is not checked.
    /// </summary>
    private List<EntityUid> Near(Entity<MapGridComponent> home, float range)
    {
        var now = _timing.CurTime;
        if (_near.TryGetValue(home, out var known) && now < known.Until)
            return known.Wrecks;

        if (_near.Count > 64)
            _near.Clear();

        var wrecks = new List<EntityUid>();
        var area = _transform.GetWorldMatrix(home).TransformBox(home.Comp.LocalAABB).Enlarged(range);
        _grids.Clear();
        _map.FindGridsIntersecting(Transform(home).MapID, area, ref _grids, approx: true, includeMap: false);
        foreach (var grid in _grids)
        {
            if (grid.Owner != home.Owner && (PieceOf(grid) != null || _shipStatus.IsDisabled(grid)))
                wrecks.Add(grid);
        }

        _near[home] = (now + ListAge, wrecks);
        return wrecks;
    }

    /// <summary>Whether a point on the home's map lies within the range of its hull.</summary>
    private bool InReach(Entity<MapGridComponent> home, Vector2 world, float range)
    {
        var local = Vector2.Transform(world, _transform.GetInvWorldMatrix(home));
        var bounds = home.Comp.LocalAABB;
        return (local - Vector2.Clamp(local, bounds.BottomLeft, bounds.TopRight)).LengthSquared() <= range * range;
    }

    /// <summary>
    /// Whether the mob, hurt or not, is awake and fit to cross open space by itself, so nobody has to carry it.
    /// </summary>
    public bool CrossesAlone(EntityUid mob)
    {
        return !TerminatingOrDeleted(mob) && _mobState.IsAlive(mob) && !_ai.IsRestrained(mob) && _ai.CanMoveInSpace(mob)
               && CompOrNull<WolfmedConsciousnessComponent>(mob) is null or { State: WolfmedConsciousness.Up }
               && (_eva.CanPrepare(mob) || _gear.RaiseHelmet(mob) && _eva.CanPrepare(mob));
    }

    /// <summary>
    /// Whether the body is an ally of the mob that fell off its ship: on a wreck or in open space within the range of
    /// the mob's home.
    /// </summary>
    public bool LeftOutside(EntityUid mob, EntityUid body)
    {
        if (!TryComp<MobWrecksComponent>(mob, out var comp) || !TryHome(mob, out var home) || !_ai.IsDowned(body)
            || CrossesAlone(body))
            return false;

        var xform = Transform(body);
        return xform.MapID == Transform(home).MapID
               && (xform.GridUid is not { } grid || grid != home.Owner && IsWreck(mob, grid))
               && InReach(home, _transform.GetWorldPosition(xform), comp.Range);
    }

    /// <summary>The ship the mob belongs to. False on a planet, or with no ship of its own.</summary>
    private bool TryHome(EntityUid mob, out Entity<MapGridComponent> home)
    {
        home = default;
        if (CompOrNull<MobLeashComponent>(mob)?.HomeGrid is not { } grid || TerminatingOrDeleted(grid)
            || HasComp<MapComponent>(grid) || HasComp<MapGridComponent>(Transform(grid).MapUid)
            || !TryComp<MapGridComponent>(grid, out var map))
            return false;

        home = (grid, map);
        return true;
    }
}
