using System.Linq;
using System.Numerics;
using Content.Client._WG.Branding;
using Content.Client._WG.Stylesheets;
using Content.Client._WG.UserInterface.Controls;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.NpcUnits;
using JetBrains.Annotations;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._WG.NpcUnits;

/// <summary>Picks or designs an NPC unit and places copies of it with the mouse.</summary>
[UsedImplicitly]
public sealed partial class WGNpcUnitWindow : DefaultWindow
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    private readonly WGNpcUnitClientSystem _system;
    private readonly WolfgateSkin _skin;
    private readonly LineEdit _search = new() { HorizontalExpand = true };
    private readonly BoxContainer _list = Column(4);
    private readonly Label _heading = new() { StyleClasses = { "LabelHeading" } };
    private readonly SpriteView _preview = new()
    {
        OverrideDirection = Direction.South,
        Scale = new Vector2(5, 5),
        MinSize = new Vector2(180, 220),
        Stretch = SpriteView.StretchMode.None,
    };
    private readonly RichTextLabel _status = new() { HorizontalExpand = true };
    private readonly Button _place = new() { MinHeight = 34, MinWidth = 160 };
    private readonly LineEdit _saveName = new() { HorizontalExpand = true };
    private readonly List<(ContainerButton Button, string Text, Label? Group)> _entries = new();

    private WGNpcUnitConfig _config = new();

    /// <summary>What the "as preset" choices put back.</summary>
    private WGNpcUnitConfig _base = new();

    private ProtoId<WGNpcUnitPrototype>? _preset;
    private EntityUid? _doll;

    public WGNpcUnitWindow()
    {
        IoCManager.InjectDependencies(this);
        _system = _entities.System<WGNpcUnitClientSystem>();
        _skin = WolfgateSkins.Get(_cfg.GetCVar(WolfgateCVars.UiStyle));
        Title = Text("title");
        WGWindowBranding.Apply(this);
        MinSize = new Vector2(960, 560);
        SetSize = new Vector2(1120, 680);

        var body = Column(10);
        Contents.AddChild(body);
        var split = new BoxContainer { SeparationOverride = 14, VerticalExpand = true };
        body.AddChild(split);

        var side = Column();
        side.SetWidth = 240;
        split.AddChild(side);
        _search.PlaceHolder = Text("search");
        _search.OnTextChanged += _ => FilterList();
        side.AddChild(_search);
        side.AddChild(new ScrollContainer
        {
            VerticalExpand = true,
            HScrollEnabled = false,
            ReserveScrollbarSpace = true,
            Children = { _list },
        });
        _saveName.PlaceHolder = Text("save-name");
        var save = new Button { Text = Text("save") };
        save.OnPressed += _ => SaveUnit();
        side.AddChild(new BoxContainer { SeparationOverride = 6, Children = { _saveName, save } });

        var main = Column();
        main.HorizontalExpand = true;
        split.AddChild(main);
        main.AddChild(_heading);
        var tabs = new TabContainer { VerticalExpand = true };
        main.AddChild(tabs);
        BuildUnit(Page(tabs, "tab-unit"));
        BuildGear(Page(tabs, "tab-gear"));
        BuildDifficulty(Page(tabs, "tab-difficulty"));
        BuildHostilities(Page(tabs, "tab-hostilities"));

        var shown = Column();
        shown.VerticalAlignment = VAlignment.Top;
        shown.AddChild(new PanelContainer { PanelOverride = new StyleBoxFlat(_skin.Glass), Children = { _preview } });
        split.AddChild(shown);

        _place.OnPressed += _ => TogglePlacing();
        body.AddChild(new BoxContainer { SeparationOverride = 12, Children = { _status, _place } });

        RebuildList();
        if (_proto.EnumeratePrototypes<WGNpcUnitPrototype>().OrderBy(unit => unit.ID).FirstOrDefault() is { } first)
            LoadPreset(first);
        Say(Text("hint"));
        ShowPlacing();

        // Subscribe last: a throw above must not leave a half-built window listening.
        _system.ResultReceived += Say;
        _system.PlacingChanged += ShowPlacing;
        OnClose += Release;
    }

    /// <summary>Placing goes on with the window closed, until the right mouse button ends it.</summary>
    private void Release()
    {
        _system.ResultReceived -= Say;
        _system.PlacingChanged -= ShowPlacing;
        DeleteDoll();
    }

    private void TogglePlacing()
    {
        if (_system.Placing)
        {
            _system.StopPlacing();
            return;
        }

        if (!ReadNumbers())
            return;

        Say(Text("placing"));
        _system.StartPlacing(() => ReadNumbers() ? (_config.Copy(), _preset) : null);
    }

    private void ShowPlacing()
    {
        _place.Text = Text(_system.Placing ? "stop" : "place");
    }

    private void RebuildList()
    {
        _list.RemoveAllChildren();
        _entries.Clear();

        var saves = _system.LoadSaves();
        if (saves.Count > 0)
        {
            var heading = Heading(Text("saved"));
            _list.AddChild(heading);
            foreach (var save in saves)
            {
                var button = Entry(save.Name, heading, () => LoadSave(save));
                button.HorizontalExpand = true;
                var delete = new WGWarnButton { Text = Text("delete"), Warning = Text("delete-warning") };
                delete.OnConfirmed += _ =>
                {
                    _system.DeleteSave(save.Name);
                    RebuildList();
                };
                _list.AddChild(new BoxContainer { SeparationOverride = 4, Children = { button, delete } });
            }
        }

        var groups = _proto.EnumeratePrototypes<WGNpcUnitPrototype>()
            .GroupBy(unit => Loc.GetString(unit.Group))
            .OrderBy(group => group.Key);
        foreach (var group in groups)
        {
            var heading = Heading(group.Key);
            _list.AddChild(heading);
            foreach (var unit in group.OrderBy(unit => Loc.GetString(unit.Name)))
            {
                _list.AddChild(Entry(Loc.GetString(unit.Name), heading, () => LoadPreset(unit)));
            }
        }

        FilterList();
    }

    private Button Entry(string text, Label group, Action pressed)
    {
        var button = new Button { Text = text, ClipText = true };
        button.OnPressed += _ => pressed();
        _entries.Add((button, $"{group.Text} {text}", group));
        return button;
    }

    private void FilterList()
    {
        foreach (var (_, _, group) in _entries)
        {
            if (group != null)
                group.Visible = false;
        }

        foreach (var (button, text, group) in _entries)
        {
            var visible = text.Contains(_search.Text, StringComparison.CurrentCultureIgnoreCase);
            // A saved unit's row holds its delete button too.
            if (button.Parent is { } row && row != _list)
                row.Visible = visible;
            else
                button.Visible = visible;

            if (group != null)
                group.Visible |= visible;
        }
    }

    private void LoadPreset(WGNpcUnitPrototype unit)
    {
        Load(unit.Config, unit.ID, Loc.GetString(unit.Name));
        Say(Text("hint"));
    }

    private void LoadSave(WGNpcUnitSave save)
    {
        var gone = _system.Repair(save);
        Load(save.Config, save.Preset, save.Name);
        _saveName.Text = save.Name;
        if (gone.Count > 0)
            Say(Text("save-missing", ("items", string.Join(", ", gone))), true);
        else
            Say(Text("hint"));
    }

    private void Load(WGNpcUnitConfig config, ProtoId<WGNpcUnitPrototype>? preset, string name)
    {
        _config = config.Copy();
        _base = config.Copy();
        _preset = preset;
        _heading.Text = name;
        ShowUnit();
        ShowGear();
        ShowDifficulty();
        ShowHostilities();
        ShowDoll();
    }

    private void SaveUnit()
    {
        var name = _saveName.Text.Trim();
        if (name.Length == 0)
        {
            Say(Text("save-needs-name"), true);
            return;
        }

        if (!ReadNumbers())
            return;

        if (name.Length > WGNpcUnitLimits.MaxName)
            name = name.Substring(0, WGNpcUnitLimits.MaxName);

        var saved = _system.Save(new WGNpcUnitSave { Name = name, Preset = _preset, Config = _config.Copy() });
        Say(Text(saved ? "save-done" : "save-failed", ("name", name)), !saved);
        RebuildList();
    }

    private void ShowDoll()
    {
        DeleteDoll();
        _doll = _system.SpawnDoll(_config);
        _preview.SetEntity(_doll);
    }

    private void DeleteDoll()
    {
        _preview.SetEntity(null);
        if (_doll is { } doll)
            _entities.DeleteEntity(doll);
        _doll = null;
    }

    private void Say(string text) => Say(text, false);

    private void Say(string text, bool isError)
    {
        _status.SetMessage(FormattedMessage.FromUnformatted(text), isError ? _skin.Danger : null);
    }

    private static string Text(string key, params (string, object)[] args) =>
        Loc.GetString($"wg-npc-units-{key}", args);

    private static BoxContainer Column(int gap = 8)
    {
        return new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = gap };
    }

    private static Label Heading(string text) => new() { Text = text, StyleClasses = { "LabelHeading" } };

    private static BoxContainer Page(TabContainer tabs, string key)
    {
        var page = Column();
        page.Margin = new Thickness(10);
        tabs.AddChild(new ScrollContainer { HScrollEnabled = false, ReserveScrollbarSpace = true,
            Children = { page } });
        tabs.SetTabTitle(tabs.ChildCount - 1, Text(key));
        return page;
    }

    /// <summary>A labelled row whose label explains the setting when hovered.</summary>
    private static BoxContainer Line(string key, Control control)
    {
        control.HorizontalExpand = true;
        return new BoxContainer
        {
            SeparationOverride = 8,
            Children =
            {
                new Label
                {
                    Text = Text(key),
                    ToolTip = Text($"{key}-help"),
                    MouseFilter = MouseFilterMode.Stop,
                    MinWidth = 190,
                },
                control,
            },
        };
    }
}
