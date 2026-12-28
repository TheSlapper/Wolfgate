using Robust.Shared.Serialization;

namespace Content.Shared._WG.NpcUnits;

/// <summary>A unit's difficulty numbers. One left null takes its skill level's value.</summary>
[DataDefinition, Serializable, NetSerializable]
public sealed partial class WGNpcUnitTuning
{
    /// <summary>Multiplier on the body's own walking and running speed.</summary>
    [DataField] public float? Speed;

    /// <summary>Chance, from 0 to 1, that a shot is aimed true when it starts firing at a target.</summary>
    [DataField] public float? AccuracyStart;

    /// <summary>Chance, from 0 to 1, that a shot is aimed true once its aim has settled.</summary>
    [DataField] public float? AccuracySettled;

    /// <summary>Seconds a new target is in sight before the first shot.</summary>
    [DataField] public float? Reaction;

    /// <summary>Seconds of firing at one target until the aim has settled.</summary>
    [DataField] public float? SettleTime;

    /// <summary>How far it sees, in tiles.</summary>
    [DataField] public float? SightRange;

    /// <summary>Seconds to notice someone at the edge of its sight. Up close it takes a quarter of this.</summary>
    [DataField] public float? NoticeTime;

    /// <summary>Multiplier on the damage it takes.</summary>
    [DataField] public float? DamageTaken;

    /// <summary>Multiplier on the damage it deals.</summary>
    [DataField] public float? DamageDealt;

    /// <summary>Every number with its bounds, for the window and the server's checks.</summary>
    public static readonly IReadOnlyList<WGNpcUnitTuningField> Fields = new WGNpcUnitTuningField[]
    {
        new("speed", t => t.Speed, (t, v) => t.Speed = v, 0.25f, 3f),
        new("accuracy-start", t => t.AccuracyStart, (t, v) => t.AccuracyStart = v, 0f, 1f),
        new("accuracy-settled", t => t.AccuracySettled, (t, v) => t.AccuracySettled = v, 0f, 1f),
        new("reaction", t => t.Reaction, (t, v) => t.Reaction = v, 0f, 10f),
        new("settle-time", t => t.SettleTime, (t, v) => t.SettleTime = v, 0f, 20f),
        new("sight-range", t => t.SightRange, (t, v) => t.SightRange = v, 3f, 30f),
        new("notice-time", t => t.NoticeTime, (t, v) => t.NoticeTime = v, 0f, 10f),
        new("damage-taken", t => t.DamageTaken, (t, v) => t.DamageTaken = v, 0.1f, 10f),
        new("damage-dealt", t => t.DamageDealt, (t, v) => t.DamageDealt = v, 0f, 10f),
    };

    public WGNpcUnitTuning Copy()
    {
        var copy = new WGNpcUnitTuning();
        foreach (var field in Fields)
        {
            field.Set(copy, field.Get(this));
        }

        return copy;
    }
}

/// <summary>One difficulty number: its Fluent key, how to read and write it, and its bounds.</summary>
public sealed record WGNpcUnitTuningField(
    string Key,
    Func<WGNpcUnitTuning, float?> Get,
    Action<WGNpcUnitTuning, float?> Set,
    float Min,
    float Max);
