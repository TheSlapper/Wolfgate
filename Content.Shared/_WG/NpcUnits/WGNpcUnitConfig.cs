using System.Linq;
using Content.Shared._WG.NpcCrew;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.NPC.Prototypes;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._WG.NpcUnits;

/// <summary>Everything an admin sets on an NPC unit. Presets, spawn requests and saved units all hold one.</summary>
[DataDefinition, Serializable, NetSerializable]
public sealed partial class WGNpcUnitConfig
{
    /// <summary>The unit's own name. Empty rolls one for each copy.</summary>
    [DataField]
    public string Name = string.Empty;

    /// <summary>Units with the same squad name share what they see. Empty groups them by faction.</summary>
    [DataField]
    public string Squad = string.Empty;

    [DataField]
    public ProtoId<NpcFactionPrototype> Faction = "SimpleHostile";

    /// <summary>Factions it fights whatever its own faction says.</summary>
    [DataField]
    public List<ProtoId<NpcFactionPrototype>> Hostile = new();

    /// <summary>Factions it leaves alone whatever its own faction says.</summary>
    [DataField]
    public List<ProtoId<NpcFactionPrototype>> Friendly = new();

    /// <summary>Bodies, one picked for each copy. List one more often to make it more common.</summary>
    [DataField]
    public List<ProtoId<SpeciesPrototype>> Species = new();

    /// <summary>Crew profile its name is drawn from. Null keeps the name its species gives it.</summary>
    [DataField]
    public ProtoId<WGCrewProfilePrototype>? Names;

    /// <summary>Outfits, one picked for each copy.</summary>
    [DataField]
    public List<ProtoId<StartingGearPrototype>> Outfits = new();

    /// <summary>Takes the place of the outfit's guns and their ammo.</summary>
    [DataField]
    public EntProtoId? Weapon;

    /// <summary>Second gun, carried in a pocket or bag. Also takes the place of the outfit's guns.</summary>
    [DataField]
    public EntProtoId? Sidearm;

    /// <summary>Takes the place of the outfit's armour or hardsuit.</summary>
    [DataField]
    public EntProtoId? Suit;

    /// <summary>Spare magazines for the weapon; a gun fed by loose rounds gets enough for as many reloads.</summary>
    [DataField]
    public int Spares = 4;

    [DataField]
    public WGCrewSkill Skill = WGCrewSkill.Regular;

    /// <summary>When it may start a fight.</summary>
    [DataField]
    public WGCrewEngagement Engagement = WGCrewEngagement.OnSight;

    /// <summary>Whether it swaps its gun and armour for better ones it finds.</summary>
    [DataField]
    public bool TradesUp = true;

    /// <summary>Numbers set apart from the skill level's.</summary>
    [DataField]
    public WGNpcUnitTuning Tuning = new();

    public WGNpcUnitConfig Copy()
    {
        return new WGNpcUnitConfig
        {
            Name = Name,
            Squad = Squad,
            Faction = Faction,
            Hostile = Hostile.ToList(),
            Friendly = Friendly.ToList(),
            Species = Species.ToList(),
            Names = Names,
            Outfits = Outfits.ToList(),
            Weapon = Weapon,
            Sidearm = Sidearm,
            Suit = Suit,
            Spares = Spares,
            Skill = Skill,
            Engagement = Engagement,
            TradesUp = TradesUp,
            Tuning = Tuning.Copy(),
        };
    }
}

/// <summary>Size and count bounds the server puts on a unit's config.</summary>
public static class WGNpcUnitLimits
{
    public const int MaxName = 64;
    public const int MaxSquad = 32;
    public const int MaxSpares = 12;
    public const int MaxPool = 32;
    public const int MaxFactions = 128;
}
