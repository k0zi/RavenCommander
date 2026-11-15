using RavenCommander.Core.Localization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using RavenCommander.Core;

namespace RavenCommander.Desktop.Views;

/// <summary>
/// U06: names for screen readers (AT-SPI) where a control would otherwise be announced by its type name:
/// icon-only buttons (the window title bar), splitters and the column resize handles. Registered once for
/// every window, including dialogs.
/// </summary>
[Requirement("U06")]
public static class AccessibleNames
{
    private static readonly Dictionary<string, string> ByName = new(StringComparer.Ordinal)
    {
        ["ThemeToggleButton"] = Loc.T("Light or dark theme"),
        ["ThemeSettingsButton"] = Loc.T("Theme settings"),
        ["AboutButton"] = Loc.T("About"),
        ["MinimizeButton"] = Loc.T("Minimize"),
        ["MaximizeButton"] = Loc.T("Maximize"),
        ["CloseButton"] = Loc.T("Close"),
    };

    private static readonly Dictionary<string, string> Columns = new(StringComparer.Ordinal)
    {
        ["Extension"] = Loc.T("Extension"),
        ["Size"] = Loc.T("Size"),
        ["Date"] = Loc.T("Date"),
        ["Mode"] = Loc.T("Permissions"),
        ["Owner"] = Loc.T("Owner"),
    };

    public static void Register()
    {
        Control.LoadedEvent.AddClassHandler<Button>((b, _) => Fix(b), RoutingStrategies.Direct);
        // a ribbon group is read by its header ("Clipboard"), not by its type name
        Control.LoadedEvent.AddClassHandler<KD.Avalonia.Rice.Controls.RiceRibbonGroup>((g, _) =>
        {
            if (g.Header is string { Length: > 0 } header)
                Name(g, header);
        }, RoutingStrategies.Direct);
        Control.LoadedEvent.AddClassHandler<GridSplitter>((s, _) => Name(s, Loc.T("Splitter between panels")), RoutingStrategies.Direct);
        Control.LoadedEvent.AddClassHandler<Thumb>((t, _) =>
        {
            if (t is not GridSplitter && t.Tag is string column)
                Name(t, Loc.T("Column width: ") + Columns.GetValueOrDefault(column, column));
        }, RoutingStrategies.Direct);
    }

    private static void Fix(Button button)
    {
        if (!string.IsNullOrEmpty(AutomationProperties.GetName(button)) || button.Content is string { Length: > 0 })
            return;
        if (button.Name is { } n && ByName.TryGetValue(n, out var known))
            Name(button, known);
        else if (ToolTip.GetTip(button) is string { Length: > 0 } tip)
            Name(button, tip);
    }

    private static void Name(Control control, string name)
    {
        if (string.IsNullOrEmpty(AutomationProperties.GetName(control)))
            AutomationProperties.SetName(control, name);
    }
}
