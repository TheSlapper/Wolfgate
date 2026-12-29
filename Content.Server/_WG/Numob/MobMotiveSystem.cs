using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared._WG.Numob;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Numob;

/// <summary>Gives a numob its family's motives and judges whether an act is worth it to the mob.</summary>
public sealed partial class MobMotiveSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private NumobSystem _ai = default!;
    [Dependency] private MobMealMaskSystem _mealMask = default!;
    [Dependency] private HungerSystem _hunger = default!;

    // Which need each act serves and how urgent it is, by act.
    private static readonly MobValue?[] ActValues = BuildActValues();
    private static readonly MobBand[] ActBands = BuildActBands();
    private static readonly string[] VetoNames = Array.ConvertAll(Enum.GetNames<MobAct>(), name => $"MotiveVeto{name}");

    private readonly Dictionary<string, MobMotiveProfile> _profiles = new();
    private EntityQuery<MobMotiveComponent> _query;

    public override void Initialize()
    {
        base.Initialize();
        _query = GetEntityQuery<MobMotiveComponent>();
        InitializeRefusals();
        InitializePurpose();
        SubscribeLocalEvent<NumobComponent, MobTraitsAppliedEvent>(OnTraitsApplied);
        SubscribeLocalEvent<MobMotiveComponent, MobTraitsRemovedEvent>(OnTraitsRemoved);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
        Report();
    }

    private void OnTraitsApplied(Entity<NumobComponent> ent, ref MobTraitsAppliedEvent args)
    {
        Apply(ent);
    }

    private void OnTraitsRemoved(Entity<MobMotiveComponent> ent, ref MobTraitsRemovedEvent args)
    {
        RemCompDeferred<MobMotiveComponent>(ent);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (!args.WasModified<MobMotivePrototype>() && !args.WasModified<MobFamilyPrototype>())
            return;

        _profiles.Clear();
        var query = EntityQueryEnumerator<NumobComponent>();
        while (query.MoveNext(out var uid, out var numob))
        {
            if (numob.TraitsApplied)
                Apply((uid, numob));
        }

        Report();
    }

    /// <summary>Gives the mob its family's motives, or takes them away when the family lists none.</summary>
    private void Apply(Entity<NumobComponent> ent)
    {
        if (ent.Comp.ActiveFamily is not { } id
            || !_proto.TryIndex(id, out var family)
            || family.Motives.Count == 0)
        {
            RemComp<MobMotiveComponent>(ent);
            return;
        }

        EnsureComp<MobMotiveComponent>(ent).Profile = Resolve(family);
    }

    /// <summary>The family's motives merged in order, each after its includes, cached until a reload.</summary>
    public MobMotiveProfile Resolve(MobFamilyPrototype family)
    {
        if (_profiles.TryGetValue(family.ID, out var profile))
            return profile;

        profile = new MobMotiveProfile(string.Join(", ", family.Motives));
        var seen = new HashSet<string>();
        foreach (var id in family.Motives)
        {
            Merge(profile, id, seen);
        }

        // A stranded mob that has tried everything holds where it is, never does nothing.
        if (profile.Purpose != null && (profile.Stranded.Length == 0 || profile.Stranded[^1] != MobStrandedStep.Hold))
            profile.Stranded = [..profile.Stranded, MobStrandedStep.Hold];

        _profiles[family.ID] = profile;
        return profile;
    }

    private void Merge(MobMotiveProfile profile, ProtoId<MobMotivePrototype> id, HashSet<string> seen)
    {
        if (!seen.Add(id) || !_proto.TryIndex(id, out var motive))
            return;

        foreach (var included in motive.Includes)
        {
            Merge(profile, included, seen);
        }

        if (motive.Purpose is { } purpose)
        {
            profile.Purpose = purpose.Kind;
            profile.Stranded = purpose.Stranded.ToArray();
        }

        foreach (var (value, entry) in motive.Values)
        {
            profile.Values[(int) value] = entry;
        }

        foreach (var (refusal, response) in motive.Refuses)
        {
            profile.Refuses[(int) refusal] = response;
        }
    }

    /// <summary>
    /// Whether the act is worth it to the mob. Starting needs the need below want, going on below enough.
    /// </summary>
    public MobWorth Worth(EntityUid mob, MobAct act, bool starting = true)
    {
        var band = ActBands[(int) act];
        if (act is MobAct.Eat or MobAct.Drink && _mealMask.MouthCovered(mob))
            return new MobWorth(band, 0f);

        return ActValues[(int) act] is { } value ? Worth(mob, value, band, starting) : new MobWorth(band, 1f);
    }

    /// <summary>
    /// The need each job serves, by job name, for <see cref="JobWeight"/>. A job not listed serves none.
    /// </summary>
    private static readonly Dictionary<string, MobValue> JobValues = new()
    {
        { "Rescue", MobValue.Allies },
        { "Medic", MobValue.Allies },
        { "Work", MobValue.Ship },
        { "CrewFire", MobValue.Ship },
        { "Grab", MobValue.Loot },
    };

    /// <summary>
    /// The weight of the need the job serves, or 1 for a job that serves none or a mob without motives.
    /// </summary>
    public float JobWeight(EntityUid mob, string job)
    {
        return JobValues.TryGetValue(job, out var value) && _query.TryComp(mob, out var motive)
            && motive.Profile.Values[(int) value] is { } entry
            ? entry.Weight
            : 1f;
    }

    /// <summary>As <see cref="Worth(EntityUid, MobAct, bool)"/>, for an act whose need is what it uses.</summary>
    public MobWorth Worth(EntityUid mob, MobValue value, MobBand band, bool starting = true)
    {
        if (!_query.TryComp(mob, out var motive) || motive.Profile.Values[(int) value] is not { } entry)
            return new MobWorth(band, 1f);

        if (Level(mob, value) is not { } level)
            return new MobWorth(band, entry.Weight);

        if (level >= entry.Enough || starting && level >= entry.Want)
            return new MobWorth(band, 0f);

        return new MobWorth(band, entry.Weight * MathF.Max(0.01f, 1f - level));
    }

    /// <summary>What the mob does about the thing done to it, or null when it lets it happen.</summary>
    public MobRefusalResponse? Refuses(EntityUid mob, MobRefusal refusal)
    {
        return _query.TryComp(mob, out var motive) ? motive.Profile.Refuses[(int) refusal] : null;
    }

    /// <summary>The mob's purpose, or null without motives.</summary>
    public MobMotiveProfile? Profile(EntityUid mob)
    {
        return _query.TryComp(mob, out var motive) ? motive.Profile : null;
    }

    /// <summary>Records in the mob's decision log that its motives turned an act down. Main thread only.</summary>
    public void LogVeto(EntityUid mob, MobAct act)
    {
        _ai.Log(mob, VetoNames[(int) act]);
        if (_ai.Tracing)
            _ai.TraceNote(mob, "motive", $"vetoes {act}");
    }

    /// <summary>How met a need is, from 0 to 1, or null for a need with no level or a mob without it.</summary>
    public float? Level(EntityUid mob, MobValue value)
    {
        switch (value)
        {
            case MobValue.Health:
                return 1f - _ai.Hurt(mob);
            case MobValue.Hunger:
                if (!TryComp<HungerComponent>(mob, out var hunger)
                    || hunger.Thresholds[HungerThreshold.Okay] is var fed && fed <= 0f)
                    return null;
                return Math.Clamp(_hunger.GetHunger(hunger) / fed, 0f, 1f);
            case MobValue.Thirst:
                if (!TryComp<ThirstComponent>(mob, out var thirst)
                    || thirst.ThirstThresholds[ThirstThreshold.Okay] is var quenched && quenched <= 0f)
                    return null;
                return Math.Clamp(thirst.CurrentThirst / quenched, 0f, 1f);
            default:
                return null;
        }
    }

    /// <summary>One line per part of the mob's motives and its current needs, for the debug command.</summary>
    public string Describe(EntityUid mob)
    {
        if (!_query.TryComp(mob, out var motive))
            return Loc.GetString("cmd-numob-motives-none");

        var profile = motive.Profile;
        var lines = new List<string>
        {
            Loc.GetString("cmd-numob-motives-head", ("motives", profile.Name),
                ("purpose", profile.Purpose?.ToString() ?? "-"),
                ("stranded", string.Join(" > ", profile.Stranded))),
            Loc.GetString("cmd-numob-motives-state", ("stranded", motive.Stranded), ("adrift", _ai.IsAdrift(mob)),
                ("space", _ai.CanMoveInSpace(mob)), ("fetch", NeedsFetching(mob)), ("outside", MayGoOutside(mob)),
                ("underway", HomeUnderWay(mob))),
        };

        foreach (var value in Enum.GetValues<MobValue>())
        {
            if (profile.Values[(int) value] is not { } entry)
                continue;

            var level = Level(mob, value);
            lines.Add(Loc.GetString("cmd-numob-motives-value", ("value", value.ToString()),
                ("weight", $"{entry.Weight:0.##}"), ("want", $"{entry.Want:0.##}"), ("enough", $"{entry.Enough:0.##}"),
                ("level", level is { } l ? $"{l:0.00}" : "-")));
        }

        foreach (var refusal in Enum.GetValues<MobRefusal>())
        {
            if (profile.Refuses[(int) refusal] is { } response)
                lines.Add(Loc.GetString("cmd-numob-motives-refuses", ("refusal", refusal.ToString()),
                    ("response", response.ToString())));
        }

        return string.Join('\n', lines);
    }

    /// <summary>Logs a family whose motives give no purpose, and a value that starts above where it stops.</summary>
    private void Report()
    {
        foreach (var family in _proto.EnumeratePrototypes<MobFamilyPrototype>())
        {
            if (family.Motives.Count == 0)
                continue;

            var profile = Resolve(family);
            if (profile.Purpose == null)
                Log.Error($"Mob family {family.ID} lists motives but none of them gives a purpose.");

            foreach (var value in Enum.GetValues<MobValue>())
            {
                if (profile.Values[(int) value] is { } entry && entry.Want > entry.Enough)
                    Log.Error(
                        $"Mob family {family.ID}: {value} wants at {entry.Want}, above its enough of {entry.Enough}.");
            }
        }
    }

    private static MobValue?[] BuildActValues()
    {
        var values = new MobValue?[Enum.GetValues<MobAct>().Length];
        values[(int) MobAct.Eat] = MobValue.Hunger;
        values[(int) MobAct.Drink] = MobValue.Thirst;
        values[(int) MobAct.Medicate] = MobValue.Health;
        values[(int) MobAct.Loot] = MobValue.Loot;
        values[(int) MobAct.Aid] = MobValue.Allies;
        values[(int) MobAct.Rescue] = MobValue.Allies;
        return values;
    }

    private static MobBand[] BuildActBands()
    {
        var bands = new MobBand[Enum.GetValues<MobAct>().Length];
        bands[(int) MobAct.Eat] = MobBand.Values;
        bands[(int) MobAct.Drink] = MobBand.Values;
        bands[(int) MobAct.Medicate] = MobBand.Survival;
        bands[(int) MobAct.Vend] = MobBand.Values;
        bands[(int) MobAct.Improvise] = MobBand.Improvised;
        bands[(int) MobAct.Loot] = MobBand.Values;
        bands[(int) MobAct.Patrol] = MobBand.Idle;
        bands[(int) MobAct.GoOutside] = MobBand.Purpose;
        bands[(int) MobAct.Aid] = MobBand.Purpose;
        bands[(int) MobAct.Rescue] = MobBand.Purpose;
        bands[(int) MobAct.Rest] = MobBand.Idle;
        return bands;
    }
}
