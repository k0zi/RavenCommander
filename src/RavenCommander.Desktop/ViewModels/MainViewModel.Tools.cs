using RavenCommander.Core.Localization;
using System.Globalization;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>Preview panels (P04), directory tree (P02), view filter (P06), speed limit and resume (F03), trash (F04).</summary>
public sealed partial class MainViewModel
{
    // ---- information and quick view on the passive side (P04) ----

    /// <summary>Shows <paramref name="mode"/> on the passive side, or returns that side to its file list.</summary>
    internal void TogglePreview(PreviewMode mode)
    {
        var side = PassiveSide;
        if (side.Tree != null)
            ClosePreview(side);
        if (side.Preview is { } current)
        {
            ClosePreview(side);
            if (current.Mode == mode)
                return;
        }
        side.Preview = new PreviewViewModel(mode, Providers, Operations, _post, () => _users ??= UserDirectory.Load())
        {
            PluginFields = PluginManager.Plugins.Count > 0 ? PluginManager.FieldsAsync : null,
        };
        side.Preview.Show(Active.Location, Active.Model.CurrentItem);
    }

    internal void ClosePreview(PanelSideViewModel side)
    {
        side.Preview?.Dispose();
        side.Preview = null;
        side.Tree = null;
    }

    private void OnPanelCursorMoved(PanelViewModel panel)
    {
        if (panel != Active || panel.Model.IsLoading)
            return;
        if (PassiveSide.Preview is { } preview)
            preview.Show(panel.Location, panel.Model.CurrentItem);
        if (PassiveSide.Tree is { } tree)
            _ = tree.RevealAsync(panel.Location);
    }

    /// <summary>Ctrl+F8: a directory tree on the passive side that drives the active panel (or back to the list).</summary>
    internal void ToggleTree()
    {
        var side = PassiveSide;
        if (side.Tree != null)
        {
            ClosePreview(side);
            return;
        }
        ClosePreview(side);
        var tree = new DirectoryTreeViewModel(Providers, Active.Location, () => Active.Model.ShowHidden);
        tree.NavigateRequested += location =>
        {
            if (Active.Location != location)
                _ = Active.NavigateAsync(location);
        };
        side.Tree = tree;
        _ = tree.RevealAsync(Active.Location);
    }

    /// <summary>Raised when the keyboard should move into the tree panel.</summary>
    public event Action? FocusTreeRequested;

    private void RequestFocusTree() => FocusTreeRequested?.Invoke();

    // ---- saved selection (P07) ----

    private string DefaultSelectionFile => Path.Combine(Settings.Directory, "selection.txt");

    /// <summary>Writes the marked names of the active panel to a text file, one per line.</summary>
    internal async Task SaveSelectionAsync()
    {
        var names = Active.Model.Selection;
        if (names.Count == 0)
        {
            RaiseNotice(Loc.T("Nothing selected."));
            return;
        }
        var path = await RequireDialogs().PromptAsync(Loc.T("Save selection"), Loc.T("File (one name per line):"), DefaultSelectionFile);
        if (string.IsNullOrWhiteSpace(path))
            return;
        var data = SelectionList.Write(names, out var skipped);
        var full = ExpandPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, data);
        RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} names saved."), names.Count - skipped)
            + (skipped > 0 ? string.Format(CultureInfo.CurrentCulture, Loc.T(" {0:N0} names containing line breaks were skipped."), skipped) : string.Empty));
    }

    /// <summary>Marks the names listed in a file (names or paths, one per line) that exist in the active panel.</summary>
    internal async Task LoadSelectionAsync()
    {
        var path = await RequireDialogs().PromptAsync(Loc.T("Load selection"), Loc.T("File (one name or path per line):"), DefaultSelectionFile);
        if (string.IsNullOrWhiteSpace(path))
            return;
        var names = SelectionList.Read(await File.ReadAllBytesAsync(ExpandPath(path)));
        var model = Active.Model;
        model.ClearSelection();
        model.Select(names);
        RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} of {1:N0} names marked."), model.Selection.Count, names.Count));
    }

    /// <summary>P07: selects the names on the clipboard: copied files, or text with one name or path per line.</summary>
    internal async Task SelectFromClipboardAsync()
    {
        if (Clipboard is not { } clipboard)
            return;
        IReadOnlyList<FileName> names = (await clipboard.GetFilesAsync()).Files.Select(f => f.Name).OfType<FileName>().ToList();
        if (names.Count == 0 && await clipboard.GetTextAsync() is { Length: > 0 } text)
            names = SelectionList.Read(System.Text.Encoding.UTF8.GetBytes(text));
        var model = Active.Model;
        model.ClearSelection();
        model.Select(names);
        RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} of {1:N0} names marked."), model.Selection.Count, names.Count));
    }

    private static readonly (PanelSortKey Key, string Title)[] SortKeys =
    [
        (PanelSortKey.Name, Loc.T("Name")), (PanelSortKey.Extension, Loc.T("Extension")), (PanelSortKey.Size, Loc.T("Size")),
        (PanelSortKey.Modified, Loc.T("Modified")), (PanelSortKey.Accessed, Loc.T("Accessed")), (PanelSortKey.Changed, Loc.T("Status changed")),
        (PanelSortKey.Inode, "Inode"),
    ];

    /// <summary>P05: the key that orders items equal in the main key (choosing it again reverses it).</summary>
    internal async Task ChooseSecondarySortAsync()
    {
        var model = Active.Model;
        var items = new List<string> { (model.Sort.ThenBy is null ? "✓ " : "   ") + Loc.T("None (name)") };
        items.AddRange(SortKeys.Select(k => (model.Sort.ThenBy == k.Key ? (model.Sort.ThenDescending ? "↓ " : "↑ ") : "   ") + k.Title));
        if (await RequireDialogs().ChooseAsync(Loc.T("Secondary sort"), Loc.T("Order of equal items:"), items) is { } i)
            model.ThenSortBy(i == 0 ? null : SortKeys[i - 1].Key);
    }

    /// <summary>P05: sorts by a content field of the plugins (WDX), read for every file of the panel.</summary>
    internal async Task SortByPluginFieldAsync()
    {
        var model = Active.Model;
        if (PluginManager.Plugins.Count == 0 || model.Location.Provider != ProviderId.Local)
        {
            RaiseInfo(Loc.T("Sorting by a plugin field works on a local panel with an installed plugin."));
            return;
        }
        var files = model.Items.Where(i => !i.IsParentLink && !i.IsDirectoryLike).ToList();
        var sample = files.FirstOrDefault(i => i == model.CurrentItem) ?? files.FirstOrDefault();
        if (sample is null)
            return;
        var fields = (await PluginManager.FieldsAsync(model.Location.Child(sample.Name).DisplayPath)).Select(f => f.Field).Distinct().ToList();
        if (fields.Count == 0 || await RequireDialogs().ChooseAsync(Loc.T("Sort by field"), Loc.T("Plugin field:"), fields) is not { } i)
            return;
        var location = model.Location;
        var values = new Dictionary<FileName, string>();
        foreach (var item in files)
        {
            var all = await PluginManager.FieldsAsync(location.Child(item.Name).DisplayPath);
            if (all.FirstOrDefault(f => f.Field == fields[i]) is { Value: { } v })
                values[item.Name] = v;
        }
        if (model.Location == location)
            model.SortByField(fields[i], values);
    }

    private string ExpandPath(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        text = StartupOptions.ExpandHome(text.Trim(), home);
        return text.StartsWith('/') ? text : Path.Combine(Active.Location.DisplayPath, text);
    }

    // ---- columns (P04) ----

    /// <summary>Ctrl+Shift+F2: switches one column of the detailed view on or off.</summary>
    internal async Task ChooseColumnsAsync()
    {
        var p = Active;
        (string Title, Func<bool> Get, Action<bool> Set)[] columns =
        [
            (Loc.T("Extension"), () => p.ShowExtension, v => p.ShowExtension = v),
            (Loc.T("Size"), () => p.ShowSize, v => p.ShowSize = v),
            (Loc.T("Date"), () => p.ShowDate, v => p.ShowDate = v),
            (Loc.T("Permissions"), () => p.ShowMode, v => p.ShowMode = v),
            (Loc.T("Owner"), () => p.ShowOwner, v => p.ShowOwner = v),
        ];
        var items = columns.Select(c => (c.Get() ? "✓ " : "   ") + c.Title).ToList();
        if (await RequireDialogs().ChooseAsync(Loc.T("Columns"), Loc.T("Toggle column:"), items) is { } i)
        {
            columns[i].Set(!columns[i].Get());
            p.IsBrief = false;
        }
    }

    // ---- directory tree (P02) ----

    /// <summary>Upper bound of the popup tree, so a huge tree does not block the dialog.</summary>
    public const int TreeLimit = 3000;

    /// <summary>Alt+F10: the path to the current directory and its subdirectories (three levels) as a tree to jump in.</summary>
    internal async Task ShowDirectoryTreeAsync()
    {
        var panel = Active;
        var here = panel.Location;
        var showHidden = panel.Model.ShowHidden;
        var provider = Providers.Get(here);
        var nodes = await Task.Run(async () =>
        {
            var chain = new List<Location>();
            for (Location? l = here; l != null; l = l.Parent)
                chain.Add(l);
            chain.Reverse();
            var list = chain.Select((l, depth) => (Depth: depth, Location: l)).ToList();
            await AddSubtreeAsync(provider, here, chain.Count, 3, showHidden, list).ConfigureAwait(false);
            return list;
        });
        var items = nodes.Select(n => new string(' ', n.Depth * 2) + (n.Location.Name?.Display ?? n.Location.Root)).ToList();
        if (nodes.Count >= TreeLimit)
            items.Add(Loc.T("… (tree truncated)"));
        var selected = nodes.FindIndex(n => n.Location == here);
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Directory tree"), Loc.T("Go to directory:"), items, selected);
        if (choice is { } c && c < nodes.Count && nodes[c].Location != here)
            await panel.NavigateAsync(nodes[c].Location);
    }

    private static async Task AddSubtreeAsync(IFileSystemProvider provider, Location dir, int depth, int levels, bool showHidden,
        List<(int Depth, Location Location)> into)
    {
        if (levels == 0 || into.Count >= TreeLimit)
            return;
        var names = new List<FileName>();
        try
        {
            await foreach (var batch in provider.ListAsync(dir, CancellationToken.None).ConfigureAwait(false))
                names.AddRange(batch.Where(e => e.Kind == FileKind.Directory && (showHidden || !e.IsHidden)).Select(e => e.Name));
        }
        catch (FileSystemException)
        {
            return; // unreadable: shown without children
        }
        names.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.CurrentCultureIgnoreCase));
        foreach (var name in names)
        {
            if (into.Count >= TreeLimit)
                return;
            var child = dir.Child(name);
            into.Add((depth, child));
            await AddSubtreeAsync(provider, child, depth + 1, levels - 1, showHidden, into).ConfigureAwait(false);
        }
    }

    // ---- view filter (P06) ----

    /// <summary>Ctrl+F12: all files, only files, or a mask (with "|" exclusions); applies to the active panel until changed.</summary>
    internal async Task ChooseViewFilterAsync()
    {
        var panel = Active;
        var current = panel.Model.ViewFilter;
        string[] items = [Loc.T("All files"), Loc.T("Files only (no directories)"), Loc.T("By mask…"), Loc.T("Files only, by mask…")];
        var selected = current.IsAll ? 0 : (current.OnlyFiles ? 1 : 0) + (current.Mask != null ? 2 : 0);
        var choice = await RequireDialogs().ChooseAsync(Loc.T("View filter"), Loc.F("Current: {0}", current), items, selected);
        if (choice is not { } c)
            return;
        string? mask = null;
        if (c >= 2)
        {
            mask = await RequireDialogs().PromptAsync(Loc.T("View filter"), Loc.T("Mask (e.g. *.cs;*.axaml, exclusions after |: *.*|*.bak):"), current.Mask ?? "*.*");
            if (string.IsNullOrWhiteSpace(mask))
                return;
        }
        panel.Model.SetViewFilter(new ViewFilter(mask, onlyFiles: c is 1 or 3));
    }

    internal void ClearViewFilter() => Active.Model.SetViewFilter(ViewFilter.All);

    // ---- speed limit (F03) ----

    internal async Task SetSpeedLimitAsync()
    {
        var limiter = Operations.RateLimiter;
        var current = limiter.BytesPerSecond / (1024.0 * 1024.0);
        var text = await RequireDialogs().PromptAsync(Loc.T("Speed limit"),
            Loc.T("Copy speed in MiB/s, for all running and future jobs (0 = unlimited):"),
            current.ToString("0.##", CultureInfo.CurrentCulture));
        if (text is null)
            return;
        if (!double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var mib) || mib < 0)
            throw new ArgumentException(Loc.F("Invalid speed: {0}", text));
        limiter.BytesPerSecond = (long)(mib * 1024 * 1024);
        RaiseInfo(limiter.BytesPerSecond == 0
            ? Loc.T("Copy speed: unlimited.")
            : Loc.F("Copy speed limited to {0}/s.", PanelViewModel.FormatSize(limiter.BytesPerSecond)));
    }

    // ---- interrupted jobs (F03) ----

    /// <summary>Offers to resume the jobs the previous run left unfinished; declined ones are forgotten.</summary>
    public async Task ResumeInterruptedJobsAsync()
    {
        if (Journal is null || Dialogs is null)
            return;
        var jobs = Journal.LoadInterrupted();
        if (jobs.Count == 0)
            return;
        var list = string.Join('\n', jobs.Take(5).Select(j => "• " + j.Title));
        if (jobs.Count > 5)
            list += string.Format(CultureInfo.CurrentCulture, Loc.T("\n… and {0:N0} more"), jobs.Count - 5);
        var resume = await Dialogs.ConfirmAsync(Loc.T("Interrupted jobs"),
            Loc.F("These jobs did not finish during the previous run:\n{0}\n\nResume them? Files already done will be skipped.", list));
        foreach (var job in jobs)
        {
            Journal.Remove(job.Id);
            if (resume)
                Start(job.Plan, job.Title + Loc.T(" (resumed)"), Active);
        }
    }

    // ---- trash (F04) ----

    /// <summary>Lists the trash: restore or delete an item, or empty the whole trash.</summary>
    internal async Task ShowTrashAsync()
    {
        if (_trash is null)
        {
            RaiseNotice(Loc.T("No trash available."));
            return;
        }
        var items = (await _trash.ListAsync(CancellationToken.None)).OrderByDescending(i => i.DeletedAt).ToList();
        if (items.Count == 0)
        {
            RaiseInfo(Loc.T("The trash is empty."));
            return;
        }
        var c = CultureInfo.CurrentCulture;
        var lines = items.Select(i => string.Format(c, "{0}   ←  {1}   ({2:yyyy-MM-dd HH:mm})",
            i.Name.Display, i.OriginalLocation.Parent?.DisplayPath ?? "/", i.DeletedAt)).ToList();
        lines.Add(string.Format(c, Loc.T("✖ Empty trash ({0:N0} items)"), items.Count));
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Trash"), Loc.T("Item in trash:"), lines);
        if (choice is not { } index)
            return;
        if (index == items.Count)
        {
            if (await RequireDialogs().ConfirmAsync(Loc.T("Empty trash"), string.Format(c, Loc.T("Permanently delete all {0:N0} items in the trash? This cannot be undone."), items.Count)))
                await Task.Run(() => _trash.EmptyAsync(CancellationToken.None));
            return;
        }
        var item = items[index];
        var action = await RequireDialogs().ChooseAsync(Loc.T("Trash"), $"„{item.Name.Display}”:",
            [Loc.T("Restore to: ") + item.OriginalLocation.DisplayPath, Loc.T("Delete permanently")]);
        if (action == 0)
        {
            await _trash.RestoreAsync(item, CancellationToken.None);
            if (item.OriginalLocation is { Parent: { } parent, Name: { } name })
                await ReloadShowingAsync(parent, name);
        }
        else if (action == 1 && await RequireDialogs().ConfirmAsync(Loc.T("Delete permanently"), Loc.F("Permanently delete “{0}”?", item.Name.Display)))
        {
            await Task.Run(() => _trash.DeleteAsync(item, CancellationToken.None));
        }
    }
}
