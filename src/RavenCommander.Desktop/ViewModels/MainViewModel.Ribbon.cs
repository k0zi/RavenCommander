using RavenCommander.Core;
using RavenCommander.Core.Localization;
using RavenCommander.Core.Panels;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>
/// U04: the ribbon as data: tabs of groups of command buttons. The built-in layout is <see cref="DefaultRibbon"/>;
/// an edited one is kept in settings.json (Ribbon) and wins over it.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The ribbon shown: the edited one, or the built-in.</summary>
    public IReadOnlyList<RibbonTabSpec> RibbonLayout => Settings.App.Ribbon is { Count: > 0 } edited ? edited : DefaultRibbon.Create();

    /// <summary>Raised after the ribbon was edited (the window rebuilds it).</summary>
    public event Action? RibbonChanged;

    /// <summary>Raised after a command ran, from any entry point (the ribbon refreshes its toggles).</summary>
    public event Action? CommandExecuted;

    /// <summary>The ribbon shows only its tabs (remembered).</summary>
    public bool RibbonMinimized
    {
        get => Settings.App.RibbonMinimized;
        set
        {
            if (value != Settings.App.RibbonMinimized)
                Settings.SaveApp(Settings.App with { RibbonMinimized = value });
        }
    }

    /// <summary>Every command on the ribbon or in its application menu.</summary>
    public HashSet<string> RibbonCommands() =>
    [
        .. RibbonLayout.SelectMany(t => t.Groups).SelectMany(g => g.Items).Select(i => i.Command),
        .. DefaultRibbon.ApplicationMenu.Where(id => id != Separator),
    ];

    /// <summary>The label of a ribbon button: its own (translated) or the command title.</summary>
    public string RibbonLabel(RibbonItemSpec item) => item.Label is { Length: > 0 } label ? Loc.T(label) : CommandTitle(item.Command);

    /// <summary>The state of a command that switches something on or off; null when it is not such a command.</summary>
    public bool? IsChecked(string commandId) => commandId switch
    {
        CommandIds.ToggleHidden => Active.Model.ShowHidden,
        CommandIds.ToggleFileIcons => ShowFileIcons,
        CommandIds.ViewBrief => Active.IsBrief,
        CommandIds.ViewFull => Active.IsDetailed,
        CommandIds.ViewThumbnails => Active.IsThumbnails,
        CommandIds.LayoutSingle => IsSinglePanel,
        CommandIds.LayoutStacked => IsStacked,
        CommandIds.LinkedNavigation => LinkedNavigation,
        CommandIds.TerminalToggle => IsTerminalVisible,
        CommandIds.TabLock => Active.Model.Lock != TabLock.None,
        CommandIds.QuickView => PassiveSide.Preview?.Mode == PreviewMode.QuickView,
        CommandIds.InfoPanel => PassiveSide.Preview?.Mode == PreviewMode.Info,
        CommandIds.TreePanel => PassiveSide.Tree is not null,
        _ => null,
    };

    private void RaiseCommandExecuted() => CommandExecuted?.Invoke();

    /// <summary>Asks the window to show the key tips of the ribbon (its own Alt/F10 would take F10 = Quit).</summary>
    public event Action? RibbonKeyTipsRequested;

    internal void ShowRibbonKeyTips() => RibbonKeyTipsRequested?.Invoke();

    /// <summary>Separates commands in the application menu.</summary>
    public const string Separator = "-";

    public string CommandTitle(string id) => Commands.TryGet(id, out var c) ? Loc.T(c.Title) : id;

    private void SaveRibbon(List<RibbonTabSpec>? ribbon)
    {
        Settings.SaveApp(Settings.App with { Ribbon = ribbon ?? [] });
        RibbonChanged?.Invoke();
    }

    private static List<RibbonTabSpec> Copy(IEnumerable<RibbonTabSpec> ribbon) =>
        [.. ribbon.Select(t => t with { Groups = [.. t.Groups.Select(g => g with { Items = [.. g.Items] })] })];

    /// <summary>U04: adds, removes and orders ribbon tabs, groups and buttons; the factory ribbon can be restored.</summary>
    [Requirement("U04")]
    public async Task EditRibbonAsync()
    {
        var dialogs = RequireDialogs();
        while (true)
        {
            var ribbon = Copy(RibbonLayout);
            var choices = ribbon.Select(t => Loc.F("Tab: {0}", Loc.T(t.Title))).Concat([Loc.T("New tab…"), Loc.T("Restore default ribbon")]).ToList();
            if (await dialogs.ChooseAsync(Loc.T("Edit ribbon"), Loc.T("Choose a tab:"), choices) is not { } i)
                return;
            if (i == ribbon.Count)
            {
                if (await dialogs.PromptAsync(Loc.T("New tab"), Loc.T("Tab name:"), string.Empty) is { Length: > 0 } name)
                {
                    ribbon.Add(new RibbonTabSpec(name.Trim(), []));
                    SaveRibbon(ribbon);
                }
            }
            else if (i == ribbon.Count + 1)
            {
                if (await dialogs.ConfirmAsync(Loc.T("Ribbon"), Loc.T("Restore the default ribbon? Your changes will be lost.")))
                    SaveRibbon(null);
            }
            else
            {
                await EditRibbonTabAsync(ribbon, i);
            }
        }
    }

    private async Task EditRibbonTabAsync(List<RibbonTabSpec> ribbon, int index)
    {
        var dialogs = RequireDialogs();
        while (index < ribbon.Count)
        {
            var tab = ribbon[index];
            string[] actions = [Loc.T("New group…"), Loc.T("Rename tab…"), Loc.T("Move tab left"), Loc.T("Move tab right"), Loc.T("Delete tab")];
            var choices = actions.Concat(tab.Groups.Select(g => Loc.F("Group: {0}", Loc.T(g.Title)))).ToList();
            if (await dialogs.ChooseAsync(Loc.F("Tab: {0}", Loc.T(tab.Title)), Loc.T("Action or group:"), choices) is not { } c)
                return;
            switch (c)
            {
                case 0:
                    if (await dialogs.PromptAsync(Loc.T("New group"), Loc.T("Group name:"), string.Empty) is not { Length: > 0 } groupName)
                        continue;
                    tab.Groups.Add(new RibbonGroupSpec(groupName.Trim(), []));
                    break;
                case 1:
                    if (await dialogs.PromptAsync(Loc.T("Rename tab"), Loc.T("New name:"), Loc.T(tab.Title)) is not { Length: > 0 } name)
                        continue;
                    ribbon[index] = tab with { Title = name.Trim() };
                    break;
                case 2 or 3:
                    var to = c == 2 ? index - 1 : index + 1;
                    if (to < 0 || to >= ribbon.Count)
                        continue;
                    (ribbon[index], ribbon[to]) = (ribbon[to], ribbon[index]);
                    index = to;
                    break;
                case 4:
                    if (!await dialogs.ConfirmAsync(Loc.T("Delete tab"), Loc.F("Delete the “{0}” tab?", Loc.T(tab.Title))))
                        continue;
                    ribbon.RemoveAt(index);
                    SaveRibbon(ribbon);
                    return;
                default:
                    await EditRibbonGroupAsync(ribbon, index, c - actions.Length);
                    continue;
            }
            SaveRibbon(ribbon);
        }
    }

    private async Task EditRibbonGroupAsync(List<RibbonTabSpec> ribbon, int tabIndex, int index)
    {
        var dialogs = RequireDialogs();
        var groups = ribbon[tabIndex].Groups;
        while (index < groups.Count)
        {
            var group = groups[index];
            string[] actions = [Loc.T("Add command…"), Loc.T("Rename group…"), Loc.T("Move group left"), Loc.T("Move group right"), Loc.T("Delete group")];
            var choices = actions.Concat(group.Items.Select(item => "   " + RibbonLabel(item))).ToList();
            if (await dialogs.ChooseAsync(Loc.F("Group: {0}", Loc.T(group.Title)), Loc.T("Action or button:"), choices) is not { } c)
                return;
            switch (c)
            {
                case 0:
                    var commands = Commands.All.Select(x => (x.Id, Title: Loc.T(x.Title)))
                        .OrderBy(x => x.Title, StringComparer.CurrentCulture).ToList();
                    if (await dialogs.ChooseAsync(Loc.T("Add command"), Loc.T("Command:"), [.. commands.Select(x => $"{x.Title}  ({x.Id})")]) is not { } k)
                        continue;
                    group.Items.Add(new RibbonItemSpec(commands[k].Id));
                    break;
                case 1:
                    if (await dialogs.PromptAsync(Loc.T("Rename group"), Loc.T("New name:"), Loc.T(group.Title)) is not { Length: > 0 } name)
                        continue;
                    groups[index] = group with { Title = name.Trim() };
                    break;
                case 2 or 3:
                    var to = c == 2 ? index - 1 : index + 1;
                    if (to < 0 || to >= groups.Count)
                        continue;
                    (groups[index], groups[to]) = (groups[to], groups[index]);
                    index = to;
                    break;
                case 4:
                    if (!await dialogs.ConfirmAsync(Loc.T("Delete group"), Loc.F("Delete the “{0}” group?", Loc.T(group.Title))))
                        continue;
                    groups.RemoveAt(index);
                    SaveRibbon(ribbon);
                    return;
                default:
                    var item = c - actions.Length;
                    string[] sizes = [Loc.T("Large button"), Loc.T("Medium button"), Loc.T("Small button (icon only)")];
                    var what = await dialogs.ChooseAsync(RibbonLabel(group.Items[item]), Loc.T("Action:"),
                        [Loc.T("Move up"), Loc.T("Move down"), Loc.T("Delete"), .. sizes]);
                    if (what is 0 && item > 0)
                        (group.Items[item - 1], group.Items[item]) = (group.Items[item], group.Items[item - 1]);
                    else if (what is 1 && item < group.Items.Count - 1)
                        (group.Items[item + 1], group.Items[item]) = (group.Items[item], group.Items[item + 1]);
                    else if (what is 2)
                        group.Items.RemoveAt(item);
                    else if (what is >= 3 and <= 5)
                        group.Items[item] = group.Items[item] with { Size = (RibbonItemSize)(what.Value - 3) };
                    else
                        continue;
                    break;
            }
            SaveRibbon(ribbon);
        }
    }
}
