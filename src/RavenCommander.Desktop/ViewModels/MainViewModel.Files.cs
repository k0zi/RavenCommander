using RavenCommander.Core.Localization;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Search;
using RavenCommander.Core.Tools;
using RavenCommander.Desktop.Services;
using RavenCommander.Linux;
using RavenCommander.Linux.Platform;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>M2: search (S01–S04, P10), viewer and editor (V01–V04), diff (S05), batch rename and file tools (F07–F10).</summary>
public sealed partial class MainViewModel
{
    /// <summary>Set by the window (or a test) before the tool commands run.</summary>
    public IWindowService? Windows { get; set; }
    public IClipboardService? Clipboard { get; set; }

    private EditorViewModel? _editor;
    /// <summary>The one internal editor (its window holds every open document).</summary>
    public EditorViewModel Editor => _editor ??= new EditorViewModel(Providers, Settings);

    private DesktopApps? _apps;
    private DesktopApps Apps => _apps ??= DesktopApps.FromEnvironment();

    private IWindowService RequireWindows() => Windows ?? throw new InvalidOperationException(Loc.T("No window service."));

    private FileRef? CursorRef(PanelViewModel panel) =>
        panel.Model.CurrentItem is { IsParentLink: false } item ? item.RefIn(panel.Location) : null;

    // ---- viewer and editor (V01–V04) ----

    /// <summary>F3: the viewer on the cursor file; N/P in the viewer step through the panel's other files.</summary>
    internal async Task ViewAsync()
    {
        var panel = Active;
        if (panel.Model.CurrentItem is not { IsParentLink: false } item)
            return;
        if (item.IsDirectoryLike)
        {
            await MarkAndMeasureAsync();
            return;
        }
        var siblings = panel.Model.Items.Where(i => !i.IsParentLink && !i.IsDirectoryLike).Select(i => i.RefIn(panel.Location)).ToList();
        var viewer = new ViewerViewModel(Providers, item.RefIn(panel.Location), siblings, Settings.App.ViewerFilters)
        {
            PluginRenderer = PluginManager.Plugins.Any(p => p.Info?.Has("viewer") == true) ? PluginManager.RenderAsync : null,
        };
        await viewer.OpenAsync();
        RequireWindows().ShowViewer(viewer);
    }

    /// <summary>F4: the internal editor, or the configured external one.</summary>
    internal async Task EditAsync()
    {
        if (CursorRef(Active) is not { } file || Active.Model.CurrentItem!.IsDirectoryLike)
            return;
        if (Settings.App.ExternalEditor is { Length: > 0 } command)
        {
            if (file.Parent.Provider == ProviderId.Local)
                RunExternal(command, file);
            else
                await EditRemoteExternallyAsync(command, file); // through a local copy, written back after asking
            return;
        }
        await Editor.OpenAsync(file);
        RequireWindows().ShowEditor(Editor);
    }

    /// <summary>Shift+F4: edits a new (or existing) file by name.</summary>
    internal async Task NewFileAsync()
    {
        var panel = Active;
        var name = await RequireDialogs().PromptAsync(Loc.T("New file"), Loc.T("Name of the file to edit:"), Loc.T("new.txt"));
        if (string.IsNullOrWhiteSpace(name))
            return;
        if (name.Contains('/', StringComparison.Ordinal))
            throw new ArgumentException(Loc.T("Only a file name can be given (in the current directory)."));
        var file = new FileRef(panel.Location, FileName.FromString(name.Trim()));
        try
        {
            await Providers.Get(file.Parent).StatAsync(file.Parent, file.Name, CancellationToken.None);
            await Editor.OpenAsync(file);
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
        {
            Editor.New(file);
        }
        RequireWindows().ShowEditor(Editor);
    }

    /// <summary>Opens a local file in the external editor and completes when it exits (false: none configured).</summary>
    internal async Task<bool> EditAndWaitAsync(string path)
    {
        if (Settings.App.ExternalEditor is not { Length: > 0 } command)
            return false;
        var words = DesktopApps.SplitExec(command).ToList();
        var psi = new ProcessStartInfo(words[0]) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        var used = false;
        foreach (var w in words.Skip(1))
        {
            used |= w.Contains("%f", StringComparison.Ordinal);
            psi.ArgumentList.Add(w.Replace("%f", path, StringComparison.Ordinal));
        }
        if (!used)
            psi.ArgumentList.Add(path);
        using var process = Process.Start(psi) ?? throw new IOException(Loc.F("Cannot start: {0}", command));
        await process.WaitForExitAsync();
        return true;
    }

    private static void RunExternal(string command, FileRef file)
    {
        var words = DesktopApps.SplitExec(command).ToList();
        if (words.Count == 0)
            return;
        var psi = new ProcessStartInfo(words[0]) { UseShellExecute = false, WorkingDirectory = file.Parent.DisplayPath };
        var usedFile = false;
        foreach (var w in words.Skip(1))
        {
            usedFile |= w.Contains("%f", StringComparison.Ordinal);
            psi.ArgumentList.Add(w.Replace("%f", file.DisplayPath, StringComparison.Ordinal));
        }
        if (!usedFile)
            psi.ArgumentList.Add(file.DisplayPath);
        using var _ = Process.Start(psi);
    }

    // ---- search (S01–S03, P10) ----

    /// <summary>The virtual result lists (P10).</summary>
    public ResultListProvider Results { get; private set; } = null!;

    private void RegisterResultLists()
    {
        Results = new ResultListProvider(Providers);
        Providers.Register(Results);
    }

    /// <summary>Alt+F7: the search window; on a result panel it can search within the results.</summary>
    internal void ShowSearch()
    {
        var panel = Active;
        var within = panel.Location.Provider == ResultListProvider.ProviderKey ? Results.Origins(panel.Location) : null;
        var start = within != null ? Passive.Location : panel.Location;
        var search = new SearchViewModel(Providers, Settings, _post, start, within);
        search.FeedToPanelRequested += s => _ = FeedToPanelAsync(s.Results.Select(r => r.Hit).ToList(), s.ResultTitle, s.BuildQuery().Query?.Roots);
        search.GoToRequested += hit => _ = Active.NavigateAsync(hit.File.Parent, hit.File.Name);
        LastSearch = search;
        RequireWindows().ShowSearch(search);
    }

    /// <summary>U05 --search: the search window with a name pattern, started at once.</summary>
    public void StartSearch(string pattern)
    {
        ShowSearch();
        if (Windows is { } windows && LastSearch is { } search)
        {
            search.NamePattern = pattern;
            _ = search.StartAsync();
        }
    }

    /// <summary>The search window opened last (for --search and tests).</summary>
    public SearchViewModel? LastSearch { get; private set; }

    /// <summary>Opens a result list in the active panel (names relative to the common root of the search).</summary>
    public Task FeedToPanelAsync(IReadOnlyList<SearchHit> hits, string title, IReadOnlyList<Location>? roots = null)
    {
        var relativeTo = roots is { Count: 1 } ? roots[0] : null;
        var list = Results.Create(title, hits.Select(h => (h.File, h.Entry)), relativeTo);
        return Active.NavigateAsync(list);
    }

    /// <summary>Upper bound of the branch view, so a huge tree does not fill the memory.</summary>
    public const int BranchViewLimit = 200_000;

    private readonly HashSet<Location> _branchViews = [];

    /// <summary>
    /// P04 (TC Ctrl+B): the files of the current directory and all its subdirectories in one flat list, with
    /// paths relative to it; every file operation works on it. Pressing it again goes back.
    /// </summary>
    internal async Task ToggleBranchViewAsync()
    {
        var panel = Active;
        if (_branchViews.Contains(panel.Location) && panel.Model.CanGoBack)
        {
            _branchViews.Remove(panel.Location);
            await panel.Model.GoBackAsync();
            return;
        }
        if (panel.Location.Provider == ResultListProvider.ProviderKey)
            return;
        var root = panel.Location;
        var query = new SearchQuery { Roots = [root], Kinds = SearchKinds.Files, IncludeHidden = panel.Model.ShowHidden };
        var items = new List<(FileRef, FileEntry)>();
        using var cts = new CancellationTokenSource();
        await foreach (var hit in new FileSearch(Providers).RunAsync(query, cts.Token))
        {
            items.Add((hit.File, hit.Entry));
            if (items.Count >= BranchViewLimit)
            {
                RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("Branch view stopped at the first {0:N0} files."), BranchViewLimit));
                break;
            }
        }
        var title = Loc.T("Branch view: ") + (root.Name?.Display ?? root.DisplayPath);
        var list = Results.Create(title, items, root);
        _branchViews.Add(list);
        await panel.NavigateAsync(list);
    }

    /// <summary>P10: a text file listing paths (one per line, or NUL separated) as a result panel.</summary>
    internal async Task LoadFileListAsync()
    {
        var path = await RequireDialogs().PromptAsync(Loc.T("Load file list"), Loc.T("List file (one path per line):"), Path.Combine(Active.Location.DisplayPath, "lista.txt"));
        if (string.IsNullOrWhiteSpace(path))
            return;
        var full = ExpandPath(path);
        var data = await File.ReadAllBytesAsync(full);
        await PanelizeAsync(data, Location.LocalFromPath(Path.GetDirectoryName(full)!), Path.GetFileName(full));
    }

    /// <summary>P10 (MC external panelize): runs a shell command in the active directory; the paths it prints form a panel.</summary>
    internal async Task PanelizeCommandAsync()
    {
        var command = await RequireDialogs().PromptAsync(Loc.T("Command output to panel"), Loc.T("Command (output: paths separated by newlines or NUL):"),
            "find . -name '*.orig' -print0");
        if (string.IsNullOrWhiteSpace(command))
            return;
        var dir = Active.Location;
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = dir.DisplayPath };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);
        using var process = Process.Start(psi) ?? throw new IOException(Loc.T("The command could not be started."));
        using var memory = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(memory);
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await copy;
        if (memory.Length == 0 && process.ExitCode != 0)
            throw new IOException($"{command}: {(await errors).Trim()}");
        await PanelizeAsync(memory.ToArray(), dir, command);
    }

    /// <summary>Raw path list (NUL separated when it has NULs, otherwise lines) → result panel; relative paths are under <paramref name="baseDir"/>.</summary>
    internal async Task PanelizeAsync(byte[] data, Location baseDir, string title)
    {
        var separator = data.Contains((byte)0) ? (byte)0 : (byte)'\n';
        var items = new List<(FileRef, FileEntry)>();
        var missing = 0;
        var paths = new List<byte[]>();
        foreach (var range in data.AsSpan().Split(separator))
        {
            var bytes = data.AsSpan()[range].TrimEnd((byte)'\r');
            if (!bytes.IsEmpty)
                paths.Add(bytes[0] == (byte)'/' ? bytes.ToArray() : [.. baseDir.ToPathBytes(), (byte)'/', .. bytes]);
        }
        foreach (var full in paths)
        {
            var location = Location.LocalFromPathBytes(full);
            location = Normalize(location);
            if (location.Parent is not { } parent || location.Name is not { } name)
                continue;
            try
            {
                items.Add((new FileRef(parent, name), await Providers.Get(parent).StatAsync(parent, name, CancellationToken.None)));
            }
            catch (FileSystemException)
            {
                missing++;
            }
        }
        if (items.Count == 0)
        {
            RaiseNotice(Loc.T("The list contains no existing files."));
            return;
        }
        await Active.NavigateAsync(Results.Create(title, items, baseDir));
        if (missing > 0)
            RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} nonexistent paths skipped."), missing));
    }

    /// <summary>Drops "." and resolves ".." segments ("./a/../b" → "b").</summary>
    private static Location Normalize(Location location)
    {
        var segments = new List<FileName>();
        foreach (var s in location.Segments)
        {
            if (s.Bytes.SequenceEqual("."u8))
                continue;
            if (s.Bytes.SequenceEqual(".."u8))
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(s);
        }
        return new Location(location.Provider, location.Root, [.. segments]);
    }

    // ---- compare (S04, S05) ----

    /// <summary>Shift+F2: marks what differs between the two panels.</summary>
    internal async Task CompareDirectoriesAsync()
    {
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Compare directories"), Loc.T("What counts as a difference?"),
            [Loc.T("Name and date (newer one is marked)"), Loc.T("Name, date and size"), Loc.T("Content (byte by byte)")]);
        if (choice is not { } c)
            return;
        var result = await Task.Run(() => new DirectoryComparer(Providers).CompareAsync(Left.Location, Right.Location, (CompareMode)c, CancellationToken.None));
        Left.Model.ClearSelection();
        Right.Model.ClearSelection();
        Left.Model.Select(result.MarkLeft);
        Right.Model.Select(result.MarkRight);
        RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("Left: {0:N0}, right: {1:N0} differing or missing items; {2:N0} identical."),
            result.MarkLeft.Count, result.MarkRight.Count, result.Equal));
    }

    /// <summary>
    /// S05: compares two files: the two marked ones of the active panel, or the cursor file with the file of the
    /// same name (or the cursor file) of the other panel.
    /// </summary>
    internal async Task CompareFilesAsync()
    {
        var sources = Active.Model.GetOperationSources();
        FileRef? a, b;
        if (sources.Count == 2)
            (a, b) = (sources[0], sources[1]);
        else
        {
            a = CursorRef(Active);
            var sameName = a is null ? null : Passive.Model.Items.FirstOrDefault(i => !i.IsParentLink && i.Name == a.Name);
            b = sameName?.RefIn(Passive.Location) ?? CursorRef(Passive);
        }
        if (a is null || b is null || a == b)
        {
            RaiseNotice(Loc.T("Select two files, or place the cursor on one file in each panel."));
            return;
        }
        var diff = new DiffViewModel(Providers);
        var (left, right) = Active == Left ? (a, b) : (b, a);
        await diff.OpenAsync(left, right);
        RequireWindows().ShowDiff(diff);
    }

    // ---- batch rename (F07) ----

    /// <summary>Ctrl+M: batch rename of the marked items (or the cursor item).</summary>
    internal async Task MultiRenameAsync()
    {
        var panel = Active;
        var sources = panel.Model.GetOperationSources();
        if (sources.Count == 0)
            return;
        var items = new List<(FileRef, FileEntry)>();
        foreach (var s in sources)
            items.Add((s, await Providers.Get(s.Parent).StatAsync(s.Parent, s.Name, CancellationToken.None)));
        IReadOnlySet<FileName> Existing(Location dir)
        {
            var names = new HashSet<FileName>();
            foreach (var p in new[] { Left, Right })
                if (p.Location == dir)
                    names.UnionWith(p.Model.Items.Where(i => !i.IsParentLink).Select(i => i.Name));
            return names;
        }
        var rename = new MultiRenameViewModel(Providers, items, Existing)
        {
            LoadTemplates = () => Settings.App.RenameTemplates,
            SaveTemplates = all => Settings.SaveApp(Settings.App with { RenameTemplates = new Dictionary<string, RenameRule>(all) }),
            EditFile = EditAndWaitAsync,
        };
        rename.Renamed += () => _ = Task.WhenAll(Left.Model.ReloadAsync(), Right.Model.ReloadAsync());
        RequireWindows().ShowMultiRename(rename);
    }

    // ---- file tools (F08) ----

    /// <summary>Ctrl+Shift+U: the tools of the cursor or marked files.</summary>
    internal async Task ShowToolsAsync()
    {
        string[] tools =
        [
            Loc.T("Split file…"),
            Loc.T("Combine (from .001 parts)"),
            Loc.T("Create checksum…"),
            Loc.T("Verify checksums (.md5/.sha*)"),
            Loc.T("UUE encode"),
            Loc.T("XXE encode"),
            Loc.T("Base64 (MIME) encode"),
            Loc.T("UUE/XXE/Base64 decode"),
            Loc.T("Export list to file…"),
            Loc.T("Load file list to panel…"),
            Loc.T("Command output to panel…"),
            Loc.T("Set up external editor…"),
            Loc.T("Editor save mode…"),
            Loc.T("Print…"),
        ];
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Tools"), Loc.T("Tool:"), tools);
        switch (choice)
        {
            case 0: await SplitAsync(); break;
            case 1: await MergeAsync(); break;
            case 2: await CreateChecksumsAsync(); break;
            case 3: await VerifyChecksumsAsync(); break;
            case 4: await EncodeAsync("uue"); break;
            case 5: await EncodeAsync("xxe"); break;
            case 6: await EncodeAsync("b64"); break;
            case 7: await DecodeAsync(); break;
            case 8: await ExportListAsync(); break;
            case 9: await LoadFileListAsync(); break;
            case 10: await PanelizeCommandAsync(); break;
            case 11: await ConfigureExternalEditorAsync(); break;
            case 12: await ConfigureSaveStrategyAsync(); break;
            case 13: await PrintAsync(); break;
        }
    }

    private FileTools Tools => new(Providers);

    /// <summary>Runs a tool as a job (progress in the job strip), then refreshes the panels.</summary>
    private Task RunToolAsync(string title, Func<Core.Jobs.JobContext, Task<string?>> work)
    {
        var done = new TaskCompletionSource();
        var job = JobEngine.Enqueue(title, async ctx =>
        {
            string? message;
            try
            {
                message = await work(ctx);
            }
            catch (Exception ex) when (ex is FileSystemException or IOException or FormatException or ArgumentException)
            {
                _post(() => RaiseNotice(ex.Message));
                return new Core.Jobs.JobOutcome(true, [ex.Message]);
            }
            finally
            {
                _post(() =>
                {
                    _ = Left.Model.ReloadAsync();
                    _ = Right.Model.ReloadAsync();
                    done.TrySetResult();
                });
            }
            if (message != null)
                _post(() => RaiseInfo(message));
            return Core.Jobs.JobOutcome.Success;
        });
        Jobs.Track(job);
        return done.Task;
    }

    internal async Task SplitAsync()
    {
        if (CursorRef(Active) is not { } file || Active.Model.CurrentItem!.IsDirectoryLike)
            return;
        var text = await RequireDialogs().PromptAsync(Loc.T("Split file"), Loc.F("Part size for “{0}” (e.g. 100M, 700M, 4G):", file.Name.Display), "100M");
        if (string.IsNullOrWhiteSpace(text))
            return;
        var size = ParseSize(text) ?? throw new ArgumentException(Loc.F("Invalid size: {0}", text));
        var target = Passive.Location;
        await RunToolAsync(Loc.F("Splitting: {0}", file.Name.Display), async ctx =>
        {
            var parts = await Tools.SplitAsync(file, target, size, null, ctx.CancellationToken);
            return string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} parts and a .crc file created."), parts.Count);
        });
    }

    internal static long? ParseSize(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return null;
        var unit = char.ToUpperInvariant(text[^1]) switch { 'K' => 1L << 10, 'M' => 1L << 20, 'G' => 1L << 30, _ => 1L };
        if (unit > 1)
            text = text[..^1];
        return double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 1
            ? (long)(v * unit) : null;
    }

    internal async Task MergeAsync()
    {
        if (CursorRef(Active) is not { } file)
            return;
        await RunToolAsync(Loc.F("Combining: {0}", file.Name.Display), async ctx =>
        {
            var (size, crc) = await Tools.MergeAsync(file, Passive.Location, null, null, ctx.CancellationToken);
            return string.Format(CultureInfo.CurrentCulture, Loc.T("Combined: {0}{1}"), PanelViewModel.FormatSize(size),
                crc == true ? Loc.T(", CRC matches.") : Loc.T(" (no .crc file to verify against)."));
        });
    }

    internal async Task CreateChecksumsAsync()
    {
        var sources = Active.Model.GetOperationSources().Where(s => Active.Model.Items.Any(i => i.RefIn(Active.Location) == s && !i.IsDirectoryLike)).ToList();
        if (sources.Count == 0)
            return;
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Checksum"), Loc.T("Algorithm:"), ["MD5", "SHA-1", "SHA-256", "SHA-512"], 2);
        if (choice is not { } c)
            return;
        var algorithm = (ChecksumAlgorithm)c;
        var defaultName = (sources.Count == 1 ? sources[0].Name.Display : Active.Location.Name?.Display ?? "checksums") + FileTools.Extension(algorithm);
        var name = await RequireDialogs().PromptAsync(Loc.T("Checksum"), Loc.T("Manifest file name:"), defaultName);
        if (string.IsNullOrWhiteSpace(name))
            return;
        var dir = Active.Location;
        await RunToolAsync(Loc.T("Checksum: ") + name, async ctx =>
        {
            await Tools.CreateManifestAsync(sources, algorithm, dir, FileName.FromString(name.Trim()), null, ctx.CancellationToken);
            return string.Format(CultureInfo.CurrentCulture, Loc.T("{0} – {1:N0} files."), name.Trim(), sources.Count);
        });
    }

    internal async Task VerifyChecksumsAsync()
    {
        if (CursorRef(Active) is not { } manifest)
            return;
        IReadOnlyList<ChecksumResult> results = [];
        await RunToolAsync(Loc.T("Verifying: ") + manifest.Name.Display, async ctx =>
        {
            results = await Tools.VerifyManifestAsync(manifest, null, ctx.CancellationToken);
            return null;
        });
        if (results.Count == 0)
        {
            RaiseNotice(Loc.T("The file contains no checksums."));
            return;
        }
        var bad = results.Where(r => r.Status != ChecksumStatus.Ok).ToList();
        var lines = results.Select(r => (r.Status switch { ChecksumStatus.Ok => "✓ ", ChecksumStatus.Mismatch => Loc.T("✗ MISMATCH: "), _ => Loc.T("? MISSING: ") }) + r.Name).ToList();
        await RequireDialogs().ChooseAsync(Loc.T("Verify checksums"), bad.Count == 0
            ? string.Format(CultureInfo.CurrentCulture, Loc.T("All {0:N0} files OK."), results.Count)
            : string.Format(CultureInfo.CurrentCulture, Loc.T("Bad or missing: {0:N0} of {1:N0} files."), bad.Count, results.Count), lines);
    }

    internal async Task EncodeAsync(string kind)
    {
        if (CursorRef(Active) is not { } file || Active.Model.CurrentItem!.IsDirectoryLike)
            return;
        var target = Passive.Location;
        var extension = kind switch { "uue" => ".uue", "xxe" => ".xxe", _ => ".b64" };
        // F08: optional parts of N lines (name.uue, name.u02 …), e.g. for size-limited mail
        var answer = await RequireDialogs().PromptAsync(Loc.T("Encoding"), Loc.T("Lines per part (0: single file):"), "0");
        if (answer is null)
            return;
        if (!int.TryParse(answer.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var lines))
        {
            RaiseNotice(Loc.T("The number of lines must be a non-negative integer."));
            return;
        }
        await RunToolAsync(Loc.F("Encode: {0}", file.Name.Display), async ctx =>
        {
            var data = await Tools.ReadAllAsync(file, ctx.CancellationToken);
            var text = kind == "b64" ? FileTools.Base64Encode(data) : FileTools.UuEncode(data, file.Name.Display, xx: kind == "xxe");
            var parts = FileTools.SplitEncoded(text, lines);
            if (parts.Count > 999)
                throw new ArgumentException(Loc.T("At most 999 parts are allowed; specify more lines per part."));
            for (var i = 0; i < parts.Count; i++)
                await Tools.WriteBytesAsync(target, FileName.FromString(FileTools.PartName(file.Name.Display, extension, i + 1)), Encoding.ASCII.GetBytes(parts[i]), ctx.CancellationToken);
            return parts.Count == 1 ? Loc.F("Done: {0}{1}", file.Name.Display, extension) : Loc.P("Done: {0}{1} and {2} more part|Done: {0}{1} and {2} more parts", parts.Count - 1, file.Name.Display, extension, parts.Count - 1);
        });
    }

    internal async Task DecodeAsync()
    {
        if (CursorRef(Active) is not { } file)
            return;
        var target = Passive.Location;
        await RunToolAsync(Loc.F("Decode: {0}", file.Name.Display), async ctx =>
        {
            var text = Encoding.ASCII.GetString(await Tools.ReadAllAsync(file, ctx.CancellationToken));
            // F08: the follow-up parts next to the first one (name.u02, name.u03 …) are joined in order
            var siblings = new HashSet<string>(StringComparer.Ordinal);
            await foreach (var batch in Providers.Get(file.Parent).ListAsync(file.Parent, ctx.CancellationToken))
                siblings.UnionWith(batch.Select(e => e.Name.Display));
            var follow = FileTools.FollowUpParts(file.Name.Display, siblings.Contains).ToList();
            foreach (var part in follow)
                text += Encoding.ASCII.GetString(await Tools.ReadAllAsync(new FileRef(file.Parent, FileName.FromString(part)), ctx.CancellationToken));
            string name;
            byte[] data;
            if (text.Contains("begin ", StringComparison.Ordinal))
                (name, data) = FileTools.UuDecode(text);
            else
            {
                data = FileTools.Base64Decode(text);
                name = Path.GetFileNameWithoutExtension(file.Name.Display);
            }
            name = Path.GetFileName(name); // never a path from the encoded data
            await Tools.WriteBytesAsync(target, FileName.FromString(name), data, ctx.CancellationToken);
            return Loc.F("Done: {0} ({1})", name, PanelViewModel.FormatSize(data.Length));
        });
    }

    internal async Task ExportListAsync()
    {
        var panel = Active;
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Export list"), Loc.T("Content:"), [Loc.T("Names"), Loc.T("Full paths"), Loc.T("Details (tab-separated)")]);
        if (choice is not { } c)
            return;
        var path = await RequireDialogs().PromptAsync(Loc.T("Export list"), Loc.T("File:"), Path.Combine(panel.Location.Provider == ProviderId.Local ? panel.Location.DisplayPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "lista.txt"));
        if (string.IsNullOrWhiteSpace(path))
            return;
        var items = SelectedItems(panel);
        await File.WriteAllTextAsync(ExpandPath(path), FileClipboard.Format(items, (ListFormat)c));
        await panel.Model.ReloadAsync();
        RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} lines exported."), items.Count));
    }

    /// <summary>
    /// F09: prints the marked files (or the one under the cursor) or the panel's file list through the print
    /// command (CUPS <c>lp</c> by default, settings.json → PrintCommand). Files not on the local disk are
    /// copied to a temporary file first.
    /// </summary>
    internal async Task PrintAsync()
    {
        var panel = Active;
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Print"), Loc.F("Command: {0}", Settings.App.PrintCommand), [Loc.T("Contents of selected files"), Loc.T("File list (names)"), Loc.T("File list (details)")]);
        if (choice is not { } c)
            return;
        var temp = Directory.CreateTempSubdirectory("ravencommander-print-");
        try
        {
            var paths = new List<string>();
            if (c == 0)
            {
                foreach (var (reference, entry) in SelectedItems(panel, allWhenNone: false))
                {
                    if (entry.Kind != FileKind.File)
                        continue;
                    if (reference.Parent.Provider == ProviderId.Local)
                    {
                        paths.Add(reference.DisplayPath);
                        continue;
                    }
                    var local = Path.Combine(temp.FullName, reference.Name.Display);
                    await using (var source = await Providers.Get(reference.Parent).OpenReadAsync(reference.Parent, reference.Name, CancellationToken.None))
                    await using (var target = File.Create(local))
                        await source.CopyToAsync(target);
                    paths.Add(local);
                }
            }
            else
            {
                var list = Path.Combine(temp.FullName, "lista.txt");
                await File.WriteAllTextAsync(list, panel.Location.DisplayPath + "\n\n" + FileClipboard.Format(SelectedItems(panel), c == 1 ? ListFormat.Names : ListFormat.Details));
                paths.Add(list);
            }
            if (paths.Count == 0)
            {
                RaiseInfo(Loc.T("No printable file selected."));
                return;
            }
            var words = DesktopApps.SplitExec(Settings.App.PrintCommand).ToList();
            if (words.Count == 0)
                return;
            var psi = new ProcessStartInfo(words[0]) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var w in words.Skip(1))
                psi.ArgumentList.Add(w);
            psi.ArgumentList.Add("--");
            foreach (var p in paths)
                psi.ArgumentList.Add(p);
            string error;
            int exit;
            try
            {
                using var process = Process.Start(psi) ?? throw new IOException(Loc.T("Cannot start the print command."));
                var stderr = process.StandardError.ReadToEndAsync();
                await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();
                (error, exit) = (await stderr, process.ExitCode);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                (error, exit) = (ex.Message, -1);
            }
            RaiseInfo(exit == 0
                ? string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} files sent to the printer."), paths.Count)
                : Loc.F("Printing failed ({0}): {1}", Settings.App.PrintCommand, error.Trim()));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    /// <summary>The marked items (or all of the panel when none is marked) with their entries.</summary>
    private static List<(FileRef Ref, FileEntry Entry)> SelectedItems(PanelViewModel panel, bool allWhenNone = true)
    {
        var items = panel.Model.Items.Where(i => !i.IsParentLink).ToList();
        var marked = items.Where(panel.Model.IsSelected).ToList();
        var chosen = marked.Count > 0 ? marked : allWhenNone ? items : panel.Model.CurrentItem is { IsParentLink: false } c ? [c] : [];
        return [.. chosen.Select(i => (i.RefIn(panel.Location), i.Entry))];
    }

    internal async Task ConfigureExternalEditorAsync()
    {
        var text = await RequireDialogs().PromptAsync(Loc.T("External editor"), Loc.T("Command for F4 (%f is the file; empty for the internal editor), e.g. “code -w”, “gvim -f”:"),
            Settings.App.ExternalEditor);
        if (text is null)
            return;
        Settings.SaveApp(Settings.App with { ExternalEditor = text.Trim() });
        RaiseInfo(text.Trim().Length == 0 ? Loc.T("F4: internal editor.") : $"F4: {text.Trim()}");
    }

    internal async Task ConfigureSaveStrategyAsync()
    {
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Save mode"), Loc.T("How should the editor write the file back?"),
            [Loc.T("Temporary file, then replace (atomic; new inode, hard links get detached)"),
             Loc.T("Overwrite in place (keeps the inode and links; may be left half-written on a crash)"),
             Loc.T("Backup copy (name~), then atomic replace")], (int)Settings.App.SaveStrategy);
        if (choice is not { } c)
            return;
        Settings.SaveApp(Settings.App with { SaveStrategy = (SaveStrategy)c });
        Editor.SaveStrategy = (SaveStrategy)c;
    }

    // ---- clipboard (F09) ----

    internal async Task CopyFilesToClipboardAsync(bool cut)
    {
        var sources = Active.Model.GetOperationSources();
        if (sources.Count == 0 || Clipboard is null)
            return;
        await Clipboard.SetFilesAsync([.. sources.Select(s => s.AsLocation())], cut);
        RaiseInfo(string.Format(CultureInfo.CurrentCulture, cut ? Loc.T("{0:N0} items cut to the clipboard.") : Loc.T("{0:N0} items copied to the clipboard."), sources.Count));
    }

    /// <summary>Ctrl+V: copies (or after a cut, moves) the files of the clipboard into the active directory.</summary>
    internal async Task PasteFilesAsync()
    {
        if (Clipboard is null)
            return;
        var (files, cut) = await Clipboard.GetFilesAsync();
        var sources = files.Where(f => f.Parent != null && f.Name != null).Select(f => new FileRef(f.Parent!, f.Name!.Value)).ToList();
        if (sources.Count == 0)
        {
            RaiseNotice(Loc.T("No files on the clipboard."));
            return;
        }
        var target = Active.Location;
        var plan = cut ? OperationPlan.Move(sources, target) : OperationPlan.Copy(sources, target);
        Start(plan, string.Format(CultureInfo.CurrentCulture, "{0}: {1} → {2}", cut ? Loc.T("Paste (move)") : Loc.T("Paste"), Describe(sources), target.DisplayPath), Active);
        if (cut)
            await Clipboard.SetTextAsync(string.Empty); // a cut is pasted once
    }

    /// <summary>Copies names, full paths or details of the marked items (or the cursor item) as text.</summary>
    internal async Task CopyNamesAsync(ListFormat format)
    {
        var items = SelectedItems(Active, allWhenNone: false);
        if (items.Count == 0 || Clipboard is null)
            return;
        await Clipboard.SetTextAsync(FileClipboard.Format(items, format).TrimEnd('\n'));
        RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} lines copied to the clipboard."), items.Count));
    }

    // ---- comments (F09) ----

    /// <summary>Ctrl+Z: edits the descript.ion comment of the cursor item.</summary>
    internal async Task EditCommentAsync()
    {
        var panel = Active;
        if (panel.Model.CurrentItem is not { IsParentLink: false } item)
            return;
        var file = item.RefIn(panel.Location);
        var dir = file.Parent;
        var descriptions = await LoadDescriptionsAsync(dir);
        var text = await RequireDialogs().PromptAsync(Loc.T("Comment"), Loc.F("Comment for “{0}” (descript.ion):", file.Name.Display), descriptions.Get(file.Name.Display) ?? string.Empty);
        if (text is null)
            return;
        descriptions.Set(file.Name.Display, text);
        var name = FileName.FromString(Descriptions.FileName);
        if (descriptions.IsEmpty)
        {
            try
            {
                await Providers.Get(dir).DeleteAsync(dir, name, CancellationToken.None);
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
            {
            }
        }
        else
        {
            await Tools.WriteBytesAsync(dir, name, descriptions.ToBytes(), CancellationToken.None);
        }
        await panel.Model.ReloadAsync(item.Name);
    }

    internal async Task<Descriptions> LoadDescriptionsAsync(Location dir)
    {
        try
        {
            return Descriptions.Parse(await Tools.ReadAllAsync(new FileRef(dir, FileName.FromString(Descriptions.FileName)), CancellationToken.None));
        }
        catch (FileSystemException)
        {
            return Descriptions.Parse([]);
        }
    }

    // ---- open with (F10) ----

    /// <summary>Shift+F10: open with the default or another application, or change the default.</summary>
    internal async Task OpenWithAsync()
    {
        var panel = Active;
        if (panel.Model.CurrentItem is not { IsParentLink: false } item)
            return;
        var file = item.RefIn(panel.Location);
        if (file.Parent.Provider != ProviderId.Local)
            throw new InvalidOperationException(Loc.T("Only local files can be opened with an application."));
        var apps = Apps;
        var mime = apps.MimeTypeOf(file.Name.Display, item.IsDirectoryLike);
        var candidates = apps.AppsFor(mime).ToList();
        var others = apps.Applications.Where(a => !candidates.Contains(a)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var defaultApp = apps.DefaultFor(mime);
        var lines = candidates.Select(a => (a == defaultApp ? "★ " : "   ") + a.Name).ToList();
        lines.Add(Loc.T("Other application…"));
        lines.Add(Loc.T("Set default…"));
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Open with"), $"{file.Name.Display} ({mime}):", lines);
        if (choice is not { } c)
            return;
        DesktopApp? app = null;
        if (c < candidates.Count)
            app = candidates[c];
        else if (c == candidates.Count && others.Count > 0)
        {
            var pick = await RequireDialogs().ChooseAsync(Loc.T("Open with"), Loc.T("Application:"), [.. others.Select(a => a.Name)]);
            app = pick is { } p ? others[p] : null;
        }
        else if (c == candidates.Count + 1)
        {
            var all = candidates.Concat(others).ToList();
            var pick = await RequireDialogs().ChooseAsync(Loc.T("Default application"), Loc.F("Application for {0}:", mime), [.. all.Select(a => a.Name)]);
            if (pick is { } p)
            {
                apps.SetDefault(mime, all[p]);
                RaiseInfo($"{mime}: {all[p].Name}");
            }
            return;
        }
        if (app != null)
            DesktopApps.Launch(app, [file.DisplayPath], file.Parent.DisplayPath);
    }

    // ---- drag and drop (F10) ----

    /// <summary>Copies (or moves, or links) dropped files into a panel's directory.</summary>
    public void DropFiles(PanelViewModel target, IReadOnlyList<Location> files, DropAction action)
    {
        var sources = files.Where(f => f.Parent != null && f.Name != null && f.Parent != target.Location)
            .Select(f => new FileRef(f.Parent!, f.Name!.Value)).ToList();
        if (sources.Count == 0)
            return;
        Activate(target);
        if (action == DropAction.Link)
        {
            _ = LinkDroppedAsync(target, sources);
            return;
        }
        var plan = action == DropAction.Move ? OperationPlan.Move(sources, target.Location) : OperationPlan.Copy(sources, target.Location);
        Start(plan, string.Format(CultureInfo.CurrentCulture, "{0}: {1} → {2}", action == DropAction.Move ? Loc.T("Move") : Loc.T("Copy"),
            Describe(sources), target.Location.DisplayPath), target);
    }

    private async Task LinkDroppedAsync(PanelViewModel target, IReadOnlyList<FileRef> sources)
    {
        var provider = Providers.Get(target.Location);
        foreach (var s in sources)
            await provider.MakeLinkAsync(target.Location, s.Name, LinkKind.Symbolic, LinkPaths.Target(target.Location, s.AsLocation(), relative: true), CancellationToken.None);
        await target.Model.ReloadAsync();
    }
}

public enum DropAction
{
    Copy,
    Move,
    Link,
}
