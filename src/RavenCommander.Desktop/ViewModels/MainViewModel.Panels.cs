using RavenCommander.Core.Localization;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.Services;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>Tabs (P03), layout (P01), lists of places (P02, P08), properties (F05) and links (F06).</summary>
public sealed partial class MainViewModel
{
    private UserDirectory? _users;

    // ---- layout (P01) ----

    /// <summary>Panels above each other instead of side by side.</summary>
    [ObservableProperty]
    public partial bool IsStacked { get; set; }

    /// <summary>Only the active panel is shown.</summary>
    [ObservableProperty]
    public partial bool IsSinglePanel { get; set; }

    /// <summary>Raised when the view should give both panels the same size.</summary>
    public event Action? EqualizeRequested;

    internal void RequestEqualize() => EqualizeRequested?.Invoke();

    // ---- tabs (P03) ----

    internal Task NewTabAsync()
    {
        var item = Active.Model.CurrentItem;
        // Ctrl+T duplicates the current directory, as in TC
        return ActiveSide.OpenTabAsync(Active.Location, item is { IsParentLink: false } ? item.Name : null);
    }

    /// <summary>Opens the directory under the cursor in a new tab (TC: Ctrl+Up).</summary>
    internal Task OpenCursorInNewTabAsync()
    {
        var item = Active.Model.CurrentItem;
        var target = item is { IsParentLink: false, IsDirectoryLike: true } ? item.RefIn(Active.Location).AsLocation() : Active.Location;
        return ActiveSide.OpenTabAsync(target);
    }

    internal void CloseTab() => ActiveSide.Close(Active);

    internal void CycleTabLock()
    {
        var next = Active.Model.Lock switch
        {
            TabLock.None => TabLock.Locked,
            TabLock.Locked => TabLock.AllowSubdirectories,
            _ => TabLock.None,
        };
        Active.Model.SetLock(next);
        RaiseInfo(next switch
        {
            TabLock.Locked => Loc.T("Tab locked: other directories open in a new tab."),
            TabLock.AllowSubdirectories => Loc.T("Tab locked; subdirectories can still be entered."),
            _ => Loc.T("Tab unlocked."),
        });
    }

    internal async Task RenameTabAsync()
    {
        var text = await RequireDialogs().PromptAsync(Loc.T("Rename tab"), Loc.T("Tab name (empty: directory name):"), Active.CustomTitle ?? Active.TabTitle.TrimStart('*'));
        if (text is null)
            return;
        Active.CustomTitle = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    internal async Task SaveTabSetAsync()
    {
        var name = await RequireDialogs().PromptAsync(Loc.T("Save tab group"), Loc.T("Tab group name:"), "munka");
        if (string.IsNullOrWhiteSpace(name))
            return;
        static List<TabState> Of(PanelSideViewModel side) =>
            [.. side.Tabs.Select(t => new TabState(Convert.ToBase64String(t.Location.ToPathBytes()), t.CustomTitle, t.Model.Lock.ToString()))];
        Settings.SaveTabSet(name.Trim(), new TabSet(Of(LeftSide), Of(RightSide),
            LeftSide.Tabs.IndexOf(Left), RightSide.Tabs.IndexOf(Right)));
        RaiseInfo(Loc.F("Tab group saved: {0}", name.Trim()));
    }

    internal async Task LoadTabSetAsync()
    {
        var names = Settings.TabSetNames();
        if (names.Count == 0)
        {
            RaiseNotice(Loc.T("No saved tab groups."));
            return;
        }
        var index = await RequireDialogs().ChooseAsync(Loc.T("Load tab group"), Loc.T("Choose a tab group:"), names);
        if (index is not { } i || Settings.LoadTabSet(names[i]) is not { } set)
            return;
        static List<(Location, string?, TabLock)> Of(List<TabState> tabs) =>
            [.. tabs.Select(t => (Location.LocalFromPathBytes(Convert.FromBase64String(t.Path64)), t.Title,
                Enum.TryParse<TabLock>(t.Lock, out var l) ? l : TabLock.None))];
        await Task.WhenAll(LeftSide.ReplaceTabsAsync(Of(set.Left), set.LeftIndex), RightSide.ReplaceTabsAsync(Of(set.Right), set.RightIndex));
    }

    // ---- places (P02, P08) ----

    /// <summary>Ctrl+D: the hotlist, grouped (P08); also adds ("group/name") or removes the current directory.</summary>
    internal async Task ShowHotlistAsync()
    {
        var entries = Settings.LoadHotlist();
        var here = Active.Location;
        var hereIndex = entries.FindIndex(e => e.ToLocation() == here);
        // grouped entries after the ungrouped ones, groups in name order, entries in saved order
        var ordered = entries.Select((e, i) => (Entry: e, Index: i))
            .OrderBy(x => x.Entry.Group is null ? 0 : 1)
            .ThenBy(x => x.Entry.Group, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Index).ToList();
        var items = ordered.Select(x => (x.Entry.Group is { } g ? g + " ▸ " : string.Empty)
            + $"{x.Entry.Name}  —  {x.Entry.ToLocation().DisplayPath}").ToList();
        items.Add(hereIndex < 0 ? Loc.F("+ Add: {0}", here.DisplayPath) : Loc.F("− Remove: {0}", here.DisplayPath));
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Directory hotlist"), Loc.T("Directory hotlist (Enter: go to):"), items);
        if (choice is not { } c)
            return;
        if (c < ordered.Count)
        {
            await Active.NavigateAsync(ordered[c].Entry.ToLocation());
            return;
        }
        if (hereIndex >= 0)
        {
            entries.RemoveAt(hereIndex);
        }
        else
        {
            var text = await RequireDialogs().PromptAsync(Loc.T("Add to hotlist"), Loc.T("Name (group/name puts it into a group):"),
                here.Name?.Display ?? here.DisplayPath);
            if (string.IsNullOrWhiteSpace(text))
                return;
            text = text.Trim();
            var slash = text.LastIndexOf('/');
            var group = slash > 0 ? text[..slash].Trim() : null;
            var name = slash >= 0 ? text[(slash + 1)..].Trim() : text;
            entries.Add(HotlistEntry.From(here) with { Name = name.Length > 0 ? name : here.DisplayPath, Group = group });
        }
        Settings.SaveHotlist(entries);
    }

    /// <summary>Alt+F1 / Alt+F2: mounted volumes for the left or right panel.</summary>
    internal async Task ChooseVolumeAsync(bool left)
    {
        // the network places of GVfs are directories inside its FUSE mount: listed one by one
        var mounts = MountTable.Read().Concat(Gvfs.List().Select(g => new MountInfo(g.Path, g.Uri, "gvfs"))).ToList();
        if (mounts.Count == 0)
            return;
        var items = mounts.Select(m => $"{m.MountPoint}   ({m.FileSystemType}, {m.Source})").ToList();
        var panel = left ? Left : Right;
        var current = mounts.Select((m, i) => (m, i))
            .Where(x => panel.Location.IsSameOrDescendantOf(Location.LocalFromPath(x.m.MountPoint)))
            .Select(x => x.i).DefaultIfEmpty(0).Max();
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Volumes"), left ? Loc.T("Volume for the left panel:") : Loc.T("Volume for the right panel:"), items, current);
        if (choice is { } c)
        {
            Activate(panel);
            await panel.NavigateAsync(Location.LocalFromPath(mounts[c].MountPoint));
        }
    }

    /// <summary>Alt+Down: the directory history of the active panel.</summary>
    internal async Task ShowHistoryAsync()
    {
        var model = Active.Model;
        var back = model.BackHistory.Reverse().ToList();
        if (back.Count == 0 && model.ForwardHistory.Count == 0)
            return;
        var forward = model.ForwardHistory.Reverse().ToList();
        var items = back.Select(h => "← " + h.Location.DisplayPath).Concat(forward.Select(h => "→ " + h.Location.DisplayPath)).ToList();
        var choice = await RequireDialogs().ChooseAsync(Loc.T("History"), Loc.T("Previous directories:"), items);
        if (choice is not { } c)
            return;
        var entry = c < back.Count ? back[c] : forward[c - back.Count];
        await Active.NavigateAsync(entry.Location, entry.Focus);
    }

    // ---- properties (F05) ----

    internal async Task ShowPropertiesAsync()
    {
        var panel = Active;
        var sources = panel.Model.GetOperationSources();
        if (sources.Count == 0)
            return;
        var provider = Providers.Get(panel.Location);
        var items = new List<(FileRef, FileEntry)>();
        foreach (var s in sources)
            items.Add((s, await provider.StatAsync(s.Parent, s.Name, CancellationToken.None)));
        _users ??= UserDirectory.Load();
        var flags = items.Select(i => i.Item1.Parent.Provider == ProviderId.Local && i.Item2.Kind is FileKind.File or FileKind.Directory
            ? InodeFlags.TryGet(i.Item1.Parent, i.Item1.Name) : null).ToList();
        var properties = new PropertiesViewModel(items, _users, flags);
        if (!await RequireDialogs().EditPropertiesAsync(properties))
            return;
        var change = properties.BuildChange(out var error);
        if (error != null)
            throw new ArgumentException(error);
        if (change is null)
            return;
        Start(OperationPlan.ChangeAttributes(sources, change), Loc.T("Attributes: ") + Describe(sources), panel);
    }

    // ---- links (F06) ----

    /// <summary>Creates a symbolic (or hard) link to the cursor item; the default place is the other panel.</summary>
    internal async Task MakeLinkAsync(bool hard)
    {
        var panel = Active;
        if (panel.Model.CurrentItem is not { IsParentLink: false } item)
            return;
        var target = item.RefIn(panel.Location).AsLocation();
        var initial = Passive.Location.DisplayPath.TrimEnd('/') + "/" + item.Name.Display;
        string text;
        var relative = false;
        if (hard)
        {
            var t = await RequireDialogs().PromptAsync(Loc.T("Hard link"), Loc.F("Hard link here, pointing to: {0}", target.DisplayPath), initial);
            if (string.IsNullOrWhiteSpace(t))
                return;
            text = t;
        }
        else
        {
            var r = await RequireDialogs().PromptWithOptionAsync(Loc.T("Symbolic link"), Loc.F("Link location, pointing to: {0}", target.DisplayPath), initial,
                Loc.T("Relative target (the link can be moved together with the target directory)"), true);
            if (r is not { } answer || string.IsNullOrWhiteSpace(answer.Text))
                return;
            text = answer.Text;
            relative = answer.Option;
        }
        var full = text.Trim();
        full = full.StartsWith('/') ? full : panel.Location.DisplayPath.TrimEnd('/') + "/" + full;
        var link = Location.LocalFromPath(full);
        if (link.Parent is not { } dir || link.Name is not { } name)
            throw new ArgumentException(Loc.T("The link location cannot be the root."));
        var bytes = hard ? target.ToPathBytes() : LinkPaths.Target(dir, target, relative);
        await Providers.Get(dir).MakeLinkAsync(dir, name, hard ? LinkKind.Hard : LinkKind.Symbolic, bytes, CancellationToken.None);
        await ReloadShowingAsync(dir, name);
    }

    /// <summary>Changes the target of the symbolic link under the cursor (atomically: new link, then rename over).</summary>
    internal async Task EditLinkAsync()
    {
        var panel = Active;
        if (panel.Model.CurrentItem is not { IsParentLink: false, Entry: { IsSymbolicLink: true, LinkTarget: { } old } } item)
        {
            RaiseNotice(Loc.T("No symbolic link under the cursor."));
            return;
        }
        var text = await RequireDialogs().PromptAsync(Loc.T("Link target"), Loc.F("New target of “{0}”:", item.Name.Display), LinkPaths.Display(old));
        if (string.IsNullOrEmpty(text) || text == LinkPaths.Display(old))
            return;
        var dir = item.RefIn(panel.Location).Parent;
        var provider = Providers.Get(dir);
        var temp = FileName.FromString(string.Create(CultureInfo.InvariantCulture, $".{item.Name.Display}.rc-link-{Environment.TickCount64:x}"));
        await provider.MakeLinkAsync(dir, temp, LinkKind.Symbolic, System.Text.Encoding.UTF8.GetBytes(text), CancellationToken.None);
        try
        {
            await provider.RenameAsync(dir, temp, dir, item.Name, overwrite: true, CancellationToken.None);
        }
        catch
        {
            await provider.DeleteAsync(dir, temp, CancellationToken.None);
            throw;
        }
        await panel.Model.ReloadAsync(item.Name);
    }

    private async Task ReloadShowingAsync(Location dir, FileName name)
    {
        foreach (var p in new[] { Left, Right })
            if (p.Location == dir)
                await p.Model.ReloadAsync(name);
    }

    // ---- quick search (P06) ----

    /// <summary>P06/U02: typed characters jump, filter, or go to the command line (in this order).</summary>
    internal void ToggleQuickFilterMode()
    {
        Typing = Typing switch { TypingMode.Jump => TypingMode.Filter, TypingMode.Filter => TypingMode.CommandLine, _ => TypingMode.Jump };
        foreach (var p in LeftSide.Tabs.Concat(RightSide.Tabs))
        {
            p.EndQuickSearch(clearFilter: true);
            p.QuickFilterMode = Typing == TypingMode.Filter;
        }
        RaiseInfo(Typing switch
        {
            TypingMode.Filter => Loc.T("Typing: filter (only matching items are shown)."),
            TypingMode.CommandLine => Loc.T("Typing: command line."),
            _ => Loc.T("Typing: jump to the first matching item."),
        });
    }

    /// <summary>Informational messages (shown like notices).</summary>
    public event Action<string>? Info;

    private void RaiseInfo(string message) => Info?.Invoke(message);
}
