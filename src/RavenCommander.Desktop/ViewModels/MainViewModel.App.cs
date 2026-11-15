using RavenCommander.Core;
using RavenCommander.Core.Localization;
using System.Globalization;
using System.IO.Compression;
using RavenCommander.Archives;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>M4: help (U04), settings, configuration export/import and sessions (U05), hex and remote editing (V05).</summary>
public sealed partial class MainViewModel
{
    // ---- help (U04) ----

    /// <summary>The help text (Markdown) that comes with the program, in the chosen language (English when missing).</summary>
    public static string HelpText()
    {
        var assembly = typeof(MainViewModel).Assembly;
        using var stream = assembly.GetManifestResourceStream($"help.{Loc.Language}.md") ?? assembly.GetManifestResourceStream("help.en.md");
        return stream is null ? Loc.T("# Help\n\nNot found.") : new StreamReader(stream).ReadToEnd();
    }

    /// <summary>Help topics: the index of their "## " section, the same in every language.</summary>
    private static readonly Dictionary<string, int> HelpTopics = new(StringComparer.Ordinal)
    {
        ["panel"] = 0, ["files"] = 1, ["search"] = 2, ["viewer"] = 3, ["editor"] = 4, ["terminal"] = 5, ["network"] = 6, ["settings"] = 7,
    };

    /// <summary>The anchor of a help topic in the help of the chosen language (the heading, as a slug).</summary>
    internal static string HelpAnchor(string topic, string? markdown = null)
    {
        if (!HelpTopics.TryGetValue(topic, out var index))
            return topic;
        var headings = (markdown ?? HelpText()).Split('\n').Where(l => l.StartsWith("## ", StringComparison.Ordinal)).ToList();
        if (index >= headings.Count)
            return topic;
        var text = headings[index][3..].Trim().ToLowerInvariant();
        var slug = new System.Text.StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
                slug.Append(c);
            else if (char.IsWhiteSpace(c))
                slug.Append('-');
        }
        return slug.ToString();
    }

    /// <summary>F1: the help, at the section of what has the keyboard (panel, viewer, editor…).</summary>
    internal void ShowHelp(string? topic = null) =>
        RequireWindows().ShowHelp(HelpAnchor(topic ?? (IsTerminalVisible ? "terminal" : "panel")));

    // ---- hex editing and remote editing (V05) ----

    /// <summary>Ctrl+Shift+F3: hex editing of the cursor file (remote files through a local copy).</summary>
    internal async Task HexEditAsync()
    {
        if (CursorRef(Active) is not { } file || Active.Model.CurrentItem!.IsDirectoryLike)
            return;
        var hex = new HexEditorViewModel(Providers, file);
        await hex.OpenAsync();
        RequireWindows().ShowHexEditor(hex);
    }

    /// <summary>
    /// F4 with an external editor on a remote or archived file: the editor gets a local copy; when it is saved,
    /// the user is asked and the original is written back (after checking that it did not change meanwhile).
    /// </summary>
    internal async Task EditRemoteExternallyAsync(string command, FileRef file)
    {
        var session = new RemoteEditSession(Providers, file);
        var local = await session.DownloadAsync();
        var words = Linux.Platform.DesktopApps.SplitExec(command).ToList();
        var psi = new System.Diagnostics.ProcessStartInfo(words[0]) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(local)! };
        var used = false;
        foreach (var w in words.Skip(1))
        {
            used |= w.Contains("%f", StringComparison.Ordinal);
            psi.ArgumentList.Add(w.Replace("%f", local, StringComparison.Ordinal));
        }
        if (!used)
            psi.ArgumentList.Add(local);
        var process = System.Diagnostics.Process.Start(psi);
        RaiseInfo(Loc.F("“{0}” is edited as a local copy; you will be asked about writing it back on save.", file.Name.Display));
        _ = WatchRemoteEditAsync(session, process);
    }

    private async Task WatchRemoteEditAsync(RemoteEditSession session, System.Diagnostics.Process? process)
    {
        try
        {
            while (true)
            {
                await Task.Delay(1000);
                var exited = process is null || process.HasExited;
                if (session.LocalChanged())
                {
                    var tcs = new TaskCompletionSource<bool>();
                    _post(async () => tcs.TrySetResult(await RequireDialogs().ConfirmAsync(Loc.T("Remote file"),
                        Loc.F("The local copy of “{0}” has changed. Write it back to {1}?", session.Origin.Name.Display, session.Origin.DisplayPath))));
                    if (await tcs.Task)
                    {
                        var unchanged = await session.OriginUnchangedAsync();
                        var write = unchanged;
                        if (!unchanged)
                        {
                            var confirm = new TaskCompletionSource<bool>();
                            _post(async () => confirm.TrySetResult(await RequireDialogs().ConfirmAsync(Loc.T("Conflict"),
                                Loc.T("The original file has also changed since you downloaded it. Overwrite anyway?"))));
                            write = await confirm.Task;
                        }
                        if (write)
                        {
                            await session.UploadAsync();
                            _post(() => RaiseInfo(Loc.F("Written back: {0}", session.Origin.DisplayPath)));
                        }
                    }
                }
                if (exited)
                    break;
            }
        }
        catch (Exception ex) when (ex is FileSystemException or IOException or InvalidOperationException)
        {
            _post(() => RaiseNotice(Loc.T("Write-back failed: ") + ex.Message));
        }
        finally
        {
            session.Dispose();
            process?.Dispose();
        }
    }

    // ---- settings (U04, U05, U06) ----

    /// <summary>The native name of a language setting ("" = the system language).</summary>
    internal static string LanguageName(string code) =>
        Loc.SupportedLanguages.FirstOrDefault(l => l.Code == code).Name ?? Loc.F("Automatic ({0})", Loc.SupportedLanguages.First(l => l.Code == Loc.ResolveSystemLanguage()).Name);

    /// <summary>Asked after a language change; true restarts the program (set by the app).</summary>
    public Func<Task>? RestartRequested { get; set; }

    /// <summary>U04: the language of the program; it takes effect after a restart.</summary>
    [Requirement("U04")]
    internal async Task ChooseLanguageAsync()
    {
        string[] codes = ["", .. Loc.SupportedLanguages.Select(l => l.Code)];
        var names = codes.Select(LanguageName).ToList();
        if (await RequireDialogs().ChooseAsync(Loc.T("Language"), Loc.T("Language of the program:"), names) is not { } l || codes[l] == Settings.App.Language)
            return;
        Settings.SaveApp(Settings.App with { Language = codes[l] });
        if (RestartRequested is { } restart
            && await RequireDialogs().ConfirmAsync(Loc.T("Language"), Loc.T("The new language takes effect after a restart. Restart now?")))
            await restart();
    }


    internal async Task ShowSettingsAsync()
    {
        var app = Settings.App;
        string[] items =
        [
            Loc.F("Keyboard profile: {0}", KeyMap.Name),
            Loc.F("Language: {0}", LanguageName(app.Language)),
            Loc.F("Restore session on startup: {0}", (app.RestoreSession ? Loc.T("yes") : Loc.T("no"))),
            Loc.F("Zoom: {0:P0}", app.Zoom),
            Loc.T("Edit settings (settings.json)…"),
            Loc.T("Export settings…"),
            Loc.T("Import settings…"),
        ];
        switch (await RequireDialogs().ChooseAsync(Loc.T("Settings"), Loc.T("Setting:"), items))
        {
            case 0:
                if (await RequireDialogs().ChooseAsync(Loc.T("Keyboard profile"), Loc.T("Profile:"), ["Total Commander (tc)", "Midnight Commander (mc)"]) is { } p)
                    UseKeyProfile(KeyProfiles.Names[p]);
                break;
            case 1:
                await ChooseLanguageAsync();
                break;
            case 2:
                Settings.SaveApp(Settings.App with { RestoreSession = !app.RestoreSession });
                break;
            case 3:
                Zoom = 1;
                break;
            case 4:
                var path = Path.Combine(Settings.Directory, "settings.json");
                if (!File.Exists(path))
                    Settings.SaveApp(Settings.App);
                var location = Location.LocalFromPath(path);
                await Editor.OpenAsync(new FileRef(location.Parent!, location.Name!.Value));
                RequireWindows().ShowEditor(Editor);
                break;
            case 5:
                var target = await RequireDialogs().PromptAsync(Loc.T("Export"), Loc.T("Settings ZIP file:"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ravencommander-beallitasok.zip"));
                if (!string.IsNullOrWhiteSpace(target))
                {
                    await ExportSettingsAsync(ExpandPath(target));
                    RaiseInfo(Loc.T("Settings exported."));
                }
                break;
            case 6:
                var source = await RequireDialogs().PromptAsync(Loc.T("Import"), Loc.T("Settings ZIP file (overwrites the current ones):"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ravencommander-beallitasok.zip"));
                if (!string.IsNullOrWhiteSpace(source) && await RequireDialogs().ConfirmAsync(Loc.T("Import"), Loc.T("Overwrite the current settings?")))
                {
                    var count = await ImportSettingsAsync(ExpandPath(source));
                    RaiseInfo(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} settings files imported; some settings take effect after a restart."), count));
                }
                break;
        }
    }

    /// <summary>U05: the configuration directory as a ZIP (passwords are not in it: they live in the keyring).</summary>
    public async Task ExportSettingsAsync(string zipPath)
    {
        var dir = Location.LocalFromPath(Settings.Directory);
        var sources = Directory.Exists(Settings.Directory)
            ? Directory.EnumerateFileSystemEntries(Settings.Directory).Select(p => new FileRef(dir, FileName.FromString(Path.GetFileName(p)))).ToList()
            : [];
        var target = Location.LocalFromPath(zipPath);
        await new ArchiveWriter(Providers).CreateAsync(sources, target.Parent!, target.Name!.Value, ArchiveFormat.Zip, CompressionLevel.Optimal, null, CancellationToken.None);
    }

    /// <summary>Restores an exported configuration (only plain files below the configuration directory).</summary>
    public async Task<int> ImportSettingsAsync(string zipPath)
    {
        var count = 0;
        await using var stream = File.OpenRead(zipPath);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var root = Path.GetFullPath(Settings.Directory) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/'))
                continue;
            var target = Path.GetFullPath(Path.Combine(Settings.Directory, entry.FullName));
            if (!target.StartsWith(root, StringComparison.Ordinal))
                continue; // nothing outside the configuration directory
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = File.Create(target);
            await input.CopyToAsync(output);
            count++;
        }
        Settings.Reload();
        return count;
    }

    // ---- sessions (U05) ----

    public const string SessionTabSet = "_munkamenet";

    /// <summary>Saves both sides' tabs (called when the window closes).</summary>
    public void SaveSession()
    {
        static List<TabState> Of(PanelSideViewModel side) =>
            [.. side.Tabs.Where(t => t.Location.Provider == ProviderId.Local)
                .Select(t => new TabState(Convert.ToBase64String(t.Location.ToPathBytes()), t.CustomTitle, t.Model.Lock.ToString()))];
        var left = Of(LeftSide);
        var right = Of(RightSide);
        if (left.Count == 0 || right.Count == 0)
            return;
        try
        {
            Settings.SaveTabSet(SessionTabSet, new TabSet(left, right,
                Math.Clamp(LeftSide.Tabs.IndexOf(Left), 0, left.Count - 1), Math.Clamp(RightSide.Tabs.IndexOf(Right), 0, right.Count - 1)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Reopens the tabs of the last session (when enabled and no start places were given).</summary>
    public async Task<bool> RestoreSessionAsync()
    {
        if (!Settings.App.RestoreSession || Settings.LoadTabSet(SessionTabSet) is not { } set)
            return false;
        static List<(Location, string?, TabLock)> Of(List<TabState> tabs) =>
            [.. tabs.Select(t => (Location.LocalFromPathBytes(Convert.FromBase64String(t.Path64)), t.Title,
                Enum.TryParse<TabLock>(t.Lock, out var l) ? l : TabLock.None))
                .Where(t => Directory.Exists(t.Item1.DisplayPath))];
        var left = Of(set.Left);
        var right = Of(set.Right);
        if (left.Count == 0 || right.Count == 0)
            return false;
        await Task.WhenAll(LeftSide.ReplaceTabsAsync(left, Math.Min(set.LeftIndex, left.Count - 1)),
            RightSide.ReplaceTabsAsync(right, Math.Min(set.RightIndex, right.Count - 1)));
        return true;
    }

    /// <summary>U05 (MC --printwd): the active panel's directory into a file when the program ends, for a shell wrapper to cd to.</summary>
    public void PrintWorkingDirectory(string file)
    {
        if (Active.Location.Provider != ProviderId.Local)
            return;
        try
        {
            File.WriteAllText(file, Active.Location.DisplayPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>U05: places sent by another start of the program (single instance): opened in new tabs.</summary>
    public async Task OpenForwardedAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
                await ActiveSide.OpenTabAsync(Location.LocalFromPath(path));
            else if (File.Exists(path) && Location.LocalFromPath(path) is { Parent: { } parent, Name: { } name })
                await ActiveSide.OpenTabAsync(parent, name);
        }
    }
}
