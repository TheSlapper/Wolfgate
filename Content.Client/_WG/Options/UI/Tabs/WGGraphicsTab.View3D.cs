using Content.Shared._WG.CCVar;
using Robust.Shared.Configuration;

namespace Content.Client._WG.Options.UI.Tabs;

/// <summary>The 3D view option, shown only while the server allows the 3D view.</summary>
public sealed partial class WGGraphicsTab
{
    [Dependency] private IConfigurationManager _config = default!;

    private void WgAddView3D()
    {
        IoCManager.InjectDependencies(this);
        Control.AddOptionCheckBox(View3DCVars.Enabled, View3DCheckBox);
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _config.OnValueChanged(View3DCVars.Allowed, WgShowView3D, true);
    }

    protected override void ExitedTree()
    {
        base.ExitedTree();
        _config.UnsubValueChanged(View3DCVars.Allowed, WgShowView3D);
    }

    private void WgShowView3D(bool allowed)
    {
        View3DCheckBox.Visible = allowed;
    }
}
