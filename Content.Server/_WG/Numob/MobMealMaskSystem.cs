using Content.Server._WG.NpcCrew.Systems;
using Content.Server.Body.Systems;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Nutrition;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._WG.Numob;

/// <summary>
/// Pulls a mob's mask down and opens its suit's own helmet when it eats or drinks off internals, and closes them a
/// while after its last bite.
/// </summary>
public sealed partial class MobMealMaskSystem : EntitySystem
{
    private const string MaskSlot = "mask";
    private const string HeadSlot = "head";

    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private InternalsSystem _internals = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private MaskSystem _masks = default!;
    [Dependency] private MobEvaSystem _eva = default!;
    [Dependency] private WGCrewEvaSystem _crewEva = default!;

    /// <summary>Share of harmful gas in the air above which the mob keeps its helmet closed.</summary>
    private const float FoulAir = 0.1f;

    /// <summary>Masks pulled down for a meal, and when each goes back up.</summary>
    private readonly Dictionary<EntityUid, TimeSpan> _down = new();

    /// <summary>Mobs that opened their helmet for a meal, and when each closes it.</summary>
    private readonly Dictionary<EntityUid, TimeSpan> _open = new();

    private readonly List<EntityUid> _due = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MobItemUseComponent, IngestionAttemptEvent>(OnIngest, before: new[] { typeof(FoodSystem) });
    }

    private void OnIngest(Entity<MobItemUseComponent> ent, ref IngestionAttemptEvent args)
    {
        if (args.Cancelled || HasComp<ActorComponent>(ent) || _internals.AreInternalsWorking(ent.Owner))
            return;

        if (_open.ContainsKey(ent) || HelmetCovers(ent) && MayOpenHelmet(ent) && _crewEva.LowerSuitHelmet(ent))
            _open[ent] = _timing.CurTime + ent.Comp.MealMaskTime;

        if (!_inventory.TryGetSlotEntity(ent, MaskSlot, out var worn) || !TryComp<MaskComponent>(worn, out var mask)
            || mask.IsToggled && !_down.ContainsKey(worn.Value))
            return;

        _masks.SetToggled((worn.Value, mask), true);
        if (mask.IsToggled)
            _down[worn.Value] = _timing.CurTime + ent.Comp.MealMaskTime;
    }

    /// <summary>
    /// Whether headgear the mob keeps on covers its mouth: a helmet it can't open here, or a mask it breathes from or
    /// can't pull down.
    /// </summary>
    public bool MouthCovered(EntityUid mob)
    {
        if (HelmetCovers(mob) && !MayOpenHelmet(mob))
            return true;

        return _inventory.TryGetSlotEntity(mob, MaskSlot, out var worn)
               && CompOrNull<IngestionBlockerComponent>(worn)?.Enabled == true
               && (_internals.AreInternalsWorking(mob) || CompOrNull<MaskComponent>(worn)?.IsToggleable != true);
    }

    private bool HelmetCovers(EntityUid mob)
    {
        return _inventory.TryGetSlotEntity(mob, HeadSlot, out var head)
               && CompOrNull<IngestionBlockerComponent>(head)?.Enabled == true;
    }

    /// <summary>Whether the helmet is the worn suit's own and the air round the mob is safe without it.</summary>
    private bool MayOpenHelmet(EntityUid mob)
    {
        return _inventory.TryGetSlotEntity(mob, HeadSlot, out var head) && HasComp<AttachedClothingComponent>(head)
               && !_internals.AreInternalsWorking(mob) && (_eva.IsImmune(mob) || _eva.InBreathableAir(mob, FoulAir));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_down.Count == 0 && _open.Count == 0)
            return;

        var now = _timing.CurTime;
        _due.Clear();
        foreach (var (mob, until) in _open)
        {
            if (now >= until)
                _due.Add(mob);
        }

        foreach (var mob in _due)
        {
            _open.Remove(mob);
            if (!TerminatingOrDeleted(mob))
                _crewEva.FitSuitHelmet(mob);
        }

        _due.Clear();
        foreach (var (mask, until) in _down)
        {
            if (now >= until)
                _due.Add(mask);
        }

        foreach (var mask in _due)
        {
            _down.Remove(mask);
            if (TryComp<MaskComponent>(mask, out var comp))
                _masks.SetToggled((mask, comp), false);
        }
    }
}
