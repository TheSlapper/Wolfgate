using System.Globalization;
using System.Linq;
using Content.Shared._WG.NpcCrew;
using Content.Shared._WG.NpcUnits;
using Content.Shared.Clothing.Components;
using Content.Shared.Damage;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.NPC.Prototypes;
using Content.Shared.Roles;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;

namespace Content.Client._WG.NpcUnits;

public sealed partial class WGNpcUnitWindow
{
    [Dependency] private IComponentFactory _factory = default!;

    /// <summary>
    /// Melee weapons that do less than this in a hit are left out of the weapon list, as nearly any item can hit.
    /// </summary>
    private const float LeastMelee = 9f;

    private readonly LineEdit _name = new();
    private readonly LineEdit _squad = new();
    private readonly LineEdit _spares = new();
    private readonly CheckBox _tradesUp = new();
    private readonly OptionButton _engagement = new();
    private readonly OptionButton _skill = new();
    private Picker _species = default!;
    private Picker _faction = default!;
    private Picker _outfit = default!;
    private Picker _weapon = default!;
    private Picker _sidearm = default!;
    private Picker _suit = default!;

    private readonly Dictionary<WGNpcUnitTuningField, LineEdit> _numbers = new();
    private readonly LineEdit _factionSearch = new();
    private readonly List<(NpcFactionPrototype Faction, BoxContainer Row, OptionButton Choice)> _standings = new();

    private void BuildUnit(BoxContainer page)
    {
        _name.PlaceHolder = Text("name-random");
        _name.OnTextChanged += args => _config.Name = args.Text;
        page.AddChild(Line("name", _name));

        _squad.PlaceHolder = Text("squad-faction");
        _squad.OnTextChanged += args => _config.Squad = args.Text;
        page.AddChild(Line("squad", _squad));

        var species = _proto.EnumeratePrototypes<SpeciesPrototype>().Where(id => id.RoundStart)
            .Select(id => (id.ID, Loc.GetString(id.Name)));
        _species = new Picker(Text("as-preset"), species, id =>
        {
            _config.Species = id == null ? _base.Species.ToList() : new List<ProtoId<SpeciesPrototype>> { id };
            ShowDoll();
        });
        page.AddChild(Line("species", _species.Button));

        var factions = _proto.EnumeratePrototypes<NpcFactionPrototype>().Select(id => (id.ID, id.ID));
        _faction = new Picker(null, factions, id =>
        {
            if (id != null)
                _config.Faction = id;
            ShowHostilities();
        });
        page.AddChild(Line("faction", _faction.Button));

        _engagement.AddItem(Text("engage-on-sight"), (int) WGCrewEngagement.OnSight);
        _engagement.AddItem(Text("engage-when-attacked"), (int) WGCrewEngagement.WhenAttacked);
        _engagement.OnItemSelected += args =>
        {
            _engagement.SelectId(args.Id);
            _config.Engagement = (WGCrewEngagement) args.Id;
        };
        page.AddChild(Line("engagement", _engagement));
    }

    private void ShowUnit()
    {
        _name.Text = _config.Name;
        _squad.Text = _config.Squad;
        _species.Show(_config.Species.Count == 1 ? _config.Species[0].Id : null);
        _faction.Show(_config.Faction);
        _engagement.TrySelectId((int) _config.Engagement);
    }

    private void BuildGear(BoxContainer page)
    {
        var used = _proto.EnumeratePrototypes<WGNpcUnitPrototype>().SelectMany(unit => unit.Config.Outfits)
            .Concat(_proto.EnumeratePrototypes<WGCrewProfilePrototype>()
                .SelectMany(profile => profile.Loadouts.Values)
                .SelectMany(pool => pool))
            .Select(id => id.Id).ToHashSet();
        // Outfits made for NPCs come first in the long list.
        var outfits = _proto.EnumeratePrototypes<StartingGearPrototype>()
            .OrderBy(gear => used.Contains(gear.ID) ? 0 : 1).ThenBy(gear => gear.ID)
            .Select(gear => (gear.ID, gear.ID));
        _outfit = new Picker(Text("as-preset"), outfits, id =>
        {
            _config.Outfits = id == null ? _base.Outfits.ToList() : new List<ProtoId<StartingGearPrototype>> { id };
            ShowDoll();
        }, false);
        page.AddChild(Line("outfit", _outfit.Button));

        var weapons = new List<(string, string)>();
        var suits = new List<(string, string)>();
        foreach (var proto in _proto.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.Abstract || !proto.TryComp<ItemComponent>(out _, _factory))
                continue;

            if (proto.TryComp<GunComponent>(out _, _factory)
                || proto.TryComp<MeleeWeaponComponent>(out var melee, _factory)
                    && melee.Damage.GetTotal() >= LeastMelee)
                weapons.Add((proto.ID, Named(proto)));

            if (proto.TryComp<ClothingComponent>(out var clothing, _factory)
                && clothing.Slots.HasFlag(SlotFlags.OUTERCLOTHING))
                suits.Add((proto.ID, Named(proto)));
        }

        _weapon = new Picker(Text("from-outfit"), weapons, id =>
        {
            _config.Weapon = id;
            ShowDoll();
        });
        page.AddChild(Line("weapon", _weapon.Button));
        _sidearm = new Picker(Text("none"), weapons, id => _config.Sidearm = id);
        page.AddChild(Line("sidearm", _sidearm.Button));

        _spares.OnTextChanged += args =>
        {
            if (int.TryParse(args.Text, out var spares))
                _config.Spares = Math.Clamp(spares, 0, WGNpcUnitLimits.MaxSpares);
        };
        page.AddChild(Line("spares", _spares));

        _suit = new Picker(Text("from-outfit"), suits, id =>
        {
            _config.Suit = id;
            ShowDoll();
        });
        page.AddChild(Line("suit", _suit.Button));

        _tradesUp.OnToggled += args => _config.TradesUp = args.Pressed;
        page.AddChild(Line("trades-up", _tradesUp));
    }

    private void ShowGear()
    {
        _outfit.Show(_config.Outfits.Count == 1 ? _config.Outfits[0].Id : null);
        _weapon.Show(_config.Weapon);
        _sidearm.Show(_config.Sidearm);
        _suit.Show(_config.Suit);
        _spares.Text = _config.Spares.ToString(CultureInfo.InvariantCulture);
        _tradesUp.Pressed = _config.TradesUp;
    }

    private static string Named(EntityPrototype proto) => $"{proto.Name} ({proto.ID})";

    private void BuildDifficulty(BoxContainer page)
    {
        foreach (var skill in new[] { WGCrewSkill.Green, WGCrewSkill.Regular, WGCrewSkill.Veteran, WGCrewSkill.Elite })
        {
            _skill.AddItem(Text($"skill-{skill.ToString().ToLowerInvariant()}"), (int) skill);
        }

        _skill.OnItemSelected += args =>
        {
            _skill.SelectId(args.Id);
            _config.Skill = (WGCrewSkill) args.Id;
            ShowLevel();
        };
        page.AddChild(Line("skill", _skill));

        foreach (var field in WGNpcUnitTuning.Fields)
        {
            var edit = new LineEdit();
            _numbers[field] = edit;
            page.AddChild(Line(field.Key, edit));
        }

        var clear = new Button { Text = Text("clear-numbers"), HorizontalAlignment = HAlignment.Left };
        clear.OnPressed += _ =>
        {
            foreach (var edit in _numbers.Values)
            {
                edit.Text = string.Empty;
            }
        };
        page.AddChild(clear);
    }

    private void ShowDifficulty()
    {
        _skill.TrySelectId((int) _config.Skill);
        foreach (var (field, edit) in _numbers)
        {
            edit.Text = field.Get(_config.Tuning)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        }

        ShowLevel();
    }

    /// <summary>Shows the level's own numbers in the fields left empty.</summary>
    private void ShowLevel()
    {
        var level = _proto.EnumeratePrototypes<WGNpcUnitLevelPrototype>()
            .FirstOrDefault(level => level.Skill == _config.Skill);
        foreach (var (field, edit) in _numbers)
        {
            edit.PlaceHolder = level == null ? string.Empty
                : field.Get(level.Tuning)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }

    /// <summary>
    /// Reads the number fields into the config. False, with a message, when one is no number or out of bounds.
    /// </summary>
    private bool ReadNumbers()
    {
        foreach (var (field, edit) in _numbers)
        {
            var text = edit.Text.Trim();
            if (text.Length == 0)
            {
                field.Set(_config.Tuning, null);
                continue;
            }

            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !float.IsFinite(value) || value < field.Min || value > field.Max)
            {
                Say(Text("bad-number", ("field", Text(field.Key)), ("min", field.Min), ("max", field.Max)), true);
                return false;
            }

            field.Set(_config.Tuning, value);
        }

        return true;
    }

    private void BuildHostilities(BoxContainer page)
    {
        _factionSearch.PlaceHolder = Text("search-factions");
        _factionSearch.OnTextChanged += _ => FilterFactions();
        page.AddChild(_factionSearch);

        foreach (var faction in _proto.EnumeratePrototypes<NpcFactionPrototype>().OrderBy(faction => faction.ID))
        {
            var choice = new OptionButton { MinWidth = 220 };
            choice.AddItem(string.Empty, (int) Standing.Default);
            choice.AddItem(Text("standing-hostile"), (int) Standing.Hostile);
            choice.AddItem(Text("standing-friendly"), (int) Standing.Friendly);
            choice.OnItemSelected += args =>
            {
                choice.SelectId(args.Id);
                _config.Hostile.Remove(faction.ID);
                _config.Friendly.Remove(faction.ID);
                if (args.Id == (int) Standing.Hostile)
                    _config.Hostile.Add(faction.ID);
                else if (args.Id == (int) Standing.Friendly)
                    _config.Friendly.Add(faction.ID);
            };

            var row = new BoxContainer
            {
                SeparationOverride = 8,
                Children = { new Label { Text = faction.ID, HorizontalExpand = true, ClipText = true }, choice },
            };
            _standings.Add((faction, row, choice));
            page.AddChild(row);
        }
    }

    private void ShowHostilities()
    {
        // A unit is always friendly to its own faction.
        _config.Hostile.Remove(_config.Faction);
        _config.Friendly.Remove(_config.Faction);
        _proto.TryIndex(_config.Faction, out var own);
        foreach (var (faction, _, choice) in _standings)
        {
            choice.SetItemText(choice.GetIdx((int) Standing.Default),
                Text("standing-default", ("standing", Text(DefaultStanding(own, faction)))));
            var standing = _config.Hostile.Contains(faction.ID) ? Standing.Hostile
                : _config.Friendly.Contains(faction.ID) ? Standing.Friendly : Standing.Default;
            choice.TrySelectId((int) standing);
        }

        FilterFactions();
    }

    private void FilterFactions()
    {
        foreach (var (faction, row, _) in _standings)
        {
            row.Visible = faction.ID != _config.Faction.Id
                          && faction.ID.Contains(_factionSearch.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>What a faction's prototype says of another, as <c>NpcFactionSystem</c> reads it.</summary>
    private static string DefaultStanding(NpcFactionPrototype? own, NpcFactionPrototype other)
    {
        if (own == null)
            return "standing-neutral";
        if (own.Friendly.Contains(other.ID))
            return "standing-friendly";
        if (own.Hostile.Contains(other.ID)
            || own.DefaultHostile && other.DefaultHostileIncluded && !own.Neutral.Contains(other.ID))
            return "standing-hostile";
        return "standing-neutral";
    }

    private enum Standing
    {
        Default,
        Hostile,
        Friendly,
    }

    /// <summary>A searchable drop-down of prototype IDs, with an optional first entry that stands for none.</summary>
    private sealed class Picker
    {
        public readonly OptionButton Button = new() { Filterable = true };
        private readonly List<string?> _ids = new();

        public Picker(string? none, IEnumerable<(string Id, string Name)> choices, Action<string?> picked,
            bool sort = true)
        {
            if (none != null)
                Add(null, none);

            foreach (var (id, name) in sort ? choices.OrderBy(choice => choice.Name) : choices)
            {
                Add(id, name);
            }

            Button.OnItemSelected += args =>
            {
                Button.SelectId(args.Id);
                picked(_ids[args.Id]);
            };
        }

        private void Add(string? id, string name)
        {
            Button.AddItem(name, _ids.Count);
            _ids.Add(id);
        }

        public void Show(string? id)
        {
            var index = _ids.IndexOf(id);
            if (index >= 0)
                Button.SelectId(index);
        }
    }
}
