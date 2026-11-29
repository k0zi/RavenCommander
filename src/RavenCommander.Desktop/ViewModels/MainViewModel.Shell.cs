using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core.Commands;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.Services;
using RavenCommander.Linux.Terminal;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>Typed characters go to: a jump in the list, a filter, or the command line (P06/U02).</summary>
public enum TypingMode
{
    Jump,
    Filter,
    CommandLine,
}

/// <summary>M4: command line and terminal (U02/U03), key profiles (U01), palette, user menu, zoom (U06), linked navigation and view profiles (P09).</summary>
public sealed partial class MainViewModel
{
    // ---- command line (U02) ----

    [ObservableProperty]
    public partial string CommandLine { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsTerminalVisible { get; set; }

    [ObservableProperty]
    public partial TypingMode Typing { get; set; }

    private TerminalViewModel? _terminal;
    public TerminalViewModel Terminal => _terminal ??= CreateTerminal();

    private int _historyIndex = -1;

    /// <summary>Raised when the view should focus the command line (or the terminal).</summary>
    public event Action? FocusCommandLineRequested;
    public event Action? FocusTerminalRequested;

    private TerminalViewModel CreateTerminal()
    {
        var terminal = new TerminalViewModel(_post);
        terminal.DirectoryChanged += dir =>
        {
            // the panel follows the shell (the MC subshell)
            if (Active.Location.Provider == ProviderId.Local && Active.Location.DisplayPath != dir && Directory.Exists(dir))
                _ = Active.NavigateAsync(Location.LocalFromPath(dir));
        };
        return terminal;
    }

    private string ActiveLocalDirectory =>
        Active.Location.Provider == ProviderId.Local ? Active.Location.DisplayPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Ctrl+O: shows or hides the terminal (starting the shell on first use).</summary>
    internal void ToggleTerminal()
    {
        IsTerminalVisible = !IsTerminalVisible;
        if (IsTerminalVisible)
        {
            Terminal.Start(ActiveLocalDirectory);
            Terminal.FollowPanel(ActiveLocalDirectory);
            FocusTerminalRequested?.Invoke();
        }
        else
        {
            FocusActiveRequested?.Invoke();
        }
    }

    /// <summary>Enter in the command line: "cd" is built in (also for archives and remote places), the rest runs in the shell.</summary>
    public async Task ExecuteCommandLineAsync()
    {
        var text = CommandLine.Trim();
        if (text.Length == 0)
            return;
        RememberCommand(text);
        CommandLine = string.Empty;
        _historyIndex = -1;
        if (text == "cd" || text.StartsWith("cd ", StringComparison.Ordinal))
        {
            await ChangeDirectoryAsync(text.Length > 2 ? text[3..].Trim() : "~");
            return;
        }
        var command = ExpandMacros(text);
        Terminal.Start(ActiveLocalDirectory);
        Terminal.FollowPanel(ActiveLocalDirectory);
        Terminal.Run(command);
        IsTerminalVisible = true;
    }

    private async Task ChangeDirectoryAsync(string argument)
    {
        var arg = Unquote(argument);
        if (arg == "-")
        {
            await Active.Model.GoBackAsync();
            return;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        arg = StartupOptions.ExpandHome(arg.Length == 0 ? "~" : arg, home);
        if (arg.StartsWith('/'))
        {
            await Active.NavigateAsync(Location.LocalFromPath(Path.GetFullPath(arg)));
            return;
        }
        // relative: along the current location (works inside archives and on remote hosts)
        var target = Active.Location;
        foreach (var part in arg.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            if (part == "..")
            {
                if (target.Parent is { } parent)
                    target = parent;
                else if (Providers.Get(target) is IContainerProvider container && container.OuterOf(target) is { } outer)
                    target = outer.Parent;
                continue;
            }
            target = target.Child(FileName.FromString(part));
        }
        await Active.NavigateAsync(target);
    }

    private static string Unquote(string text) =>
        text.Length >= 2 && (text[0] == '\'' && text[^1] == '\'' || text[0] == '"' && text[^1] == '"') ? text[1..^1] : text;

    private void RememberCommand(string text)
    {
        try
        {
            Settings.SaveApp(Settings.App with { CommandHistory = SettingsStore.Remember(Settings.App.CommandHistory, text) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Up/Down in the command line: older and newer commands.</summary>
    public void HistoryStep(int delta)
    {
        var history = Settings.App.CommandHistory;
        if (history.Count == 0)
            return;
        _historyIndex = Math.Clamp(_historyIndex + delta, -1, history.Count - 1);
        CommandLine = _historyIndex < 0 ? string.Empty : history[_historyIndex];
    }

    /// <summary>
    /// MC macros: %f cursor file, %F the other panel's cursor file, %d / %D the directories, %s / %S the marked
    /// files (or the cursor file), %t / %T only the marked ones, %% a percent sign. Values are shell-quoted.
    /// </summary>
    public string ExpandMacros(string text)
    {
        static string Q(string s) => ShellIntegration.Quote(s);
        string Names(PanelViewModel p, bool markedOnly)
        {
            var marked = p.Model.Items.Where(p.Model.IsSelected).ToList();
            var items = marked.Count > 0 || markedOnly ? marked : p.Model.CurrentItem is { IsParentLink: false } c ? [c] : [];
            return string.Join(' ', items.Select(i => Q(i.RefIn(p.Location).Parent == p.Location ? i.Name.Display : i.RefIn(p.Location).DisplayPath)));
        }
        string Cursor(PanelViewModel p) => p.Model.CurrentItem is { IsParentLink: false } c ? Q(c.Name.Display) : string.Empty;
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '%' || i + 1 >= text.Length)
            {
                sb.Append(text[i]);
                continue;
            }
            var code = text[++i];
            sb.Append(code switch
            {
                'f' => Cursor(Active),
                'F' => Passive.Model.CurrentItem is { IsParentLink: false } c ? Q(c.RefIn(Passive.Location).DisplayPath) : string.Empty,
                'd' => Q(Active.Location.DisplayPath),
                'D' => Q(Passive.Location.DisplayPath),
                's' => Names(Active, false),
                'S' => string.Join(' ', Passive.Model.GetOperationSources().Select(r => Q(r.DisplayPath))),
                't' => Names(Active, true),
                'T' => string.Join(' ', Passive.Model.Items.Where(Passive.Model.IsSelected).Select(x => Q(x.RefIn(Passive.Location).DisplayPath))),
                '%' => "%",
                _ => "%" + code,
            });
        }
        return sb.ToString();
    }

    /// <summary>Tab: completes the last word as a name in the active directory (or a command from PATH for the first word).</summary>
    public string? CompleteCommandLine(string text)
    {
        var start = text.LastIndexOf(' ') + 1;
        var word = text[start..];
        var first = start == 0;
        IEnumerable<string> candidates;
        if (first && !word.Contains('/', StringComparison.Ordinal))
        {
            candidates = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries)
                .Where(Directory.Exists)
                .SelectMany(d =>
                {
                    try
                    {
                        return Directory.EnumerateFiles(d, word + "*").Select(Path.GetFileName);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return [];
                    }
                })
                .OfType<string>()
                .Concat(["cd"]);
        }
        else
        {
            var slash = word.LastIndexOf('/');
            var prefix = slash >= 0 ? word[..(slash + 1)] : string.Empty;
            var namePart = word[(slash + 1)..];
            var dir = Path.Combine(ActiveLocalDirectory, StartupOptions.ExpandHome(prefix, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            try
            {
                candidates = Directory.EnumerateFileSystemEntries(dir, namePart + "*")
                    .Select(p => prefix + Path.GetFileName(p) + (Directory.Exists(p) ? "/" : string.Empty));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        var list = candidates.Distinct().Order(StringComparer.Ordinal).ToList();
        if (list.Count == 0)
            return null;
        // the longest common prefix of all candidates
        var common = list[0];
        foreach (var c in list.Skip(1))
        {
            var n = 0;
            while (n < common.Length && n < c.Length && common[n] == c[n])
                n++;
            common = common[..n];
        }
        if (common.Length <= word.Length)
            return null;
        var completed = text[..start] + common;
        return list.Count == 1 && !common.EndsWith('/') ? completed + " " : completed;
    }

    /// <summary>Ctrl+Enter / Ctrl+Shift+Enter: the cursor name (or full path) into the command line (TC, MC).</summary>
    internal void InsertIntoCommandLine(bool fullPath)
    {
        if (Active.Model.CurrentItem is not { IsParentLink: false } item)
            return;
        var real = item.RefIn(Active.Location);
        var text = ShellIntegration.Quote(fullPath || real.Parent != Active.Location ? real.DisplayPath : real.Name.Display);
        CommandLine = CommandLine.Length == 0 || CommandLine.EndsWith(' ') ? CommandLine + text + " " : CommandLine + " " + text + " ";
        FocusCommandLineRequested?.Invoke();
    }

    internal void FocusCommandLine() => FocusCommandLineRequested?.Invoke();

    /// <summary>Typing in command line mode: the characters go to the command line.</summary>
    public void TypeIntoCommandLine(string text)
    {
        CommandLine += text;
        FocusCommandLineRequested?.Invoke();
    }

    // ---- user menu (U03) ----

    /// <summary>F2 (MC) / Ctrl+Shift+M: the user menu entries that apply to the cursor file.</summary>
    internal async Task ShowUserMenuAsync()
    {
        var name = Active.Model.CurrentItem is { IsParentLink: false } c ? c.Name : (FileName?)null;
        var entries = Settings.App.UserMenu.Where(e => name is null || new FileMask(e.Mask).IsMatch(name.Value)).ToList();
        var sequences = Settings.App.Sequences;
        var items = entries.Select(e => e.Title + "   " + e.Command).Concat(sequences.Select(s => "▶ " + s.Name)).ToList();
        if (items.Count == 0)
        {
            RaiseNotice(Loc.T("The user menu is empty (settings.json: UserMenu, Sequences)."));
            return;
        }
        if (await RequireDialogs().ChooseAsync(Loc.T("User menu"), Loc.T("Command:"), items) is not { } choice)
            return;
        if (choice < entries.Count)
        {
            CommandLine = entries[choice].Command;
            await ExecuteCommandLineAsync();
        }
        else
        {
            await RunSequenceAsync(sequences[choice - entries.Count]);
        }
    }

    /// <summary>U02: runs the commands of a sequence one after the other.</summary>
    public async Task RunSequenceAsync(CommandSequence sequence)
    {
        foreach (var id in sequence.Commands)
        {
            if (!Commands.TryGet(id, out var command))
            {
                RaiseNotice(Loc.F("Unknown command in sequence: {0}", id));
                return;
            }
            await command.ExecuteAsync(this, CommandArgs.Empty, CancellationToken.None);
        }
    }

    // ---- key profiles (U01) ----

    private KeySequenceTracker? _tracker;
    private KeySequenceTracker Tracker => _tracker ??= new KeySequenceTracker(KeyMap);

    /// <summary>The first key of a chord is waiting ("Ctrl+X …").</summary>
    [ObservableProperty]
    public partial string? PendingChord { get; private set; }

    /// <summary>Loads a key profile (with the user's changes) and remembers the choice.</summary>
    public void UseKeyProfile(string profile, bool remember = true)
    {
        KeyMap = KeyProfiles.Create(profile, Settings.LoadKeyOverrides());
        Tracker.Map = KeyMap;
        Tracker.Reset();
        try
        {
            if (remember && Settings.App.KeyProfile != profile)
                Settings.SaveApp(Settings.App with { KeyProfile = profile });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        OnPropertyChanged(nameof(KeyMap));
    }

    /// <summary>Ctrl+Alt+K: profile, new binding (with conflict check), the bindings of a command, factory reset.</summary>
    internal async Task EditKeysAsync()
    {
        var overrides = Settings.LoadKeyOverrides();
        var conflicts = KeyMap.FindConflicts();
        string[] actions =
        [
            Loc.F("Profile: {0} (switch TC ⇄ MC)", KeyMap.Name),
            Loc.T("Assign new key…"),
            Loc.T("Remove key…"),
            conflicts.Count == 0 ? Loc.T("Conflicts: none") : Loc.F("Conflicts: {0}", conflicts.Count),
            Loc.T("Restore defaults"),
        ];
        switch (await RequireDialogs().ChooseAsync(Loc.T("Keys"), Loc.T("Keyboard shortcuts:"), actions))
        {
            case 0:
                UseKeyProfile(KeyMap.Name == KeyProfiles.TotalCommander ? KeyProfiles.MidnightCommander : KeyProfiles.TotalCommander);
                RaiseInfo(Loc.F("Keyboard profile: {0}", KeyMap.Name));
                break;
            case 1:
                var all = Commands.All.OrderBy(c => Loc.T(c.Title), StringComparer.CurrentCulture).ToList();
                if (await RequireDialogs().ChooseAsync(Loc.T("New key"), Loc.T("Command:"), [.. all.Select(c => $"{Loc.T(c.Title)}   {string.Join(", ", KeyMap.GesturesOf(c.Id))}")]) is not { } ci)
                    return;
                var gesture = await RequireDialogs().PromptAsync(Loc.T("New key"), Loc.F("Key for “{0}” (e.g. Ctrl+Shift+J, or chord: Ctrl+X J):", Loc.T(all[ci].Title)), string.Empty);
                if (string.IsNullOrWhiteSpace(gesture))
                    return;
                var normalized = KeyMap.NormalizeSequence(gesture);
                var context = DefaultKeyMap.PanelContext;
                if (KeyMap.Resolve(normalized, context) is { } existing && existing != all[ci].Id
                    && !await RequireDialogs().ConfirmAsync(Loc.T("Conflict"), Loc.F("{0} is already assigned to: {1}. Reassign it?", normalized, Loc.T(Commands.Get(existing).Title))))
                    return;
                overrides = overrides.Profile == KeyMap.Name ? overrides : new KeyOverrides { Profile = KeyMap.Name };
                overrides.Add.RemoveAll(b => b.Gesture == normalized);
                overrides.Add.Add(new KeyBinding(normalized, all[ci].Id, context));
                Settings.SaveKeyOverrides(overrides);
                UseKeyProfile(KeyMap.Name);
                break;
            case 2:
                var bindings = KeyMap.Bindings.OrderBy(b => b.Gesture, StringComparer.Ordinal).ToList();
                if (await RequireDialogs().ChooseAsync(Loc.T("Remove key"), Loc.T("Binding:"),
                        [.. bindings.Select(b => $"{b.Gesture}   {(Commands.TryGet(b.CommandId, out var c) ? Loc.T(c.Title) : b.CommandId)}")]) is not { } bi)
                    return;
                overrides = overrides.Profile == KeyMap.Name ? overrides : new KeyOverrides { Profile = KeyMap.Name };
                overrides.Add.RemoveAll(b => b.Gesture == bindings[bi].Gesture && b.Context == bindings[bi].Context);
                overrides.Remove.Add(bindings[bi]);
                Settings.SaveKeyOverrides(overrides);
                UseKeyProfile(KeyMap.Name);
                break;
            case 3:
                if (conflicts.Count > 0)
                    await RequireDialogs().ChooseAsync(Loc.T("Conflicts"), Loc.T("Same key bound to several commands:"),
                        [.. conflicts.Select(c => $"{c.Gesture} ({c.Context}): {string.Join(", ", c.CommandIds)}")]);
                break;
            case 4:
                if (await RequireDialogs().ConfirmAsync(Loc.T("Defaults"), Loc.F("Delete all custom keys of the {0} profile?", KeyMap.Name)))
                {
                    Settings.SaveKeyOverrides(new KeyOverrides { Profile = KeyMap.Name });
                    UseKeyProfile(KeyMap.Name);
                }
                break;
        }
    }

    // ---- palette (U02) ----

    /// <summary>The commands for the palette (Alt+X, MC F9): title, keys, plan requirements.</summary>
    public IReadOnlyList<(string Id, string Title, string Keys, string Category)> PaletteEntries() =>
        [.. Commands.All
            .Where(c => c.CanExecute(this))
            .Select(c => (c.Id, Loc.T(c.Title), string.Join("  ", KeyMap.GesturesOf(c.Id)), CategoryOf(c.Id)))
            .OrderBy(e => e.Item4, StringComparer.CurrentCulture).ThenBy(e => e.Item2, StringComparer.CurrentCulture)];

    public static string CategoryOf(string id) => id.Split('.')[0] switch
    {
        "file" => Loc.T("File"),
        "panel" => Loc.T("Panel"),
        "select" => Loc.T("Mark"),
        "tab" => Loc.T("Tabs"),
        "view" => Loc.T("View"),
        "places" => Loc.T("Places"),
        "layout" => Loc.T("Layout"),
        "search" => Loc.T("Search"),
        "archive" => Loc.T("Archive"),
        "net" => Loc.T("Network"),
        "sync" => Loc.T("Synchronize"),
        "clipboard" => Loc.T("Clipboard"),
        "shell" => Loc.T("Command line"),
        "jobs" => Loc.T("Jobs"),
        _ => Loc.T("Application"),
    };

    /// <summary>Raised when the palette should open (the view shows it).</summary>
    public event Action? PaletteRequested;
    internal void ShowPalette() => PaletteRequested?.Invoke();

    // ---- zoom (U06) ----

    public double Zoom
    {
        get => Settings.App.Zoom;
        set
        {
            var z = Math.Clamp(Math.Round(value, 2), 0.6, 3);
            try
            {
                Settings.SaveApp(Settings.App with { Zoom = z });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(PanelFontSize));
            OnPropertyChanged(nameof(TerminalFontSize));
        }
    }

    /// <summary>Nerd Font icons before the file names (saved in the settings).</summary>
    public bool ShowFileIcons
    {
        get => Settings.App.ShowFileIcons;
        set
        {
            if (value == ShowFileIcons)
                return;
            try
            {
                Settings.SaveApp(Settings.App with { ShowFileIcons = value });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            OnPropertyChanged();
        }
    }

    public double PanelFontSize => 14 * Zoom;
    public double TerminalFontSize => 13 * Zoom;

    // ---- linked navigation and view profiles (P09) ----

    [ObservableProperty]
    public partial bool LinkedNavigation { get; set; }

    internal void ToggleLinkedNavigation()
    {
        LinkedNavigation = !LinkedNavigation;
        RaiseInfo(LinkedNavigation
            ? Loc.T("Linked navigation: the other panel also enters the subdirectory with the same name.")
            : Loc.T("Linked navigation off."));
    }

    private Location? _linkedFrom;

    /// <summary>P09: after the active panel moved into a subdirectory (or up), the other one follows when it can.</summary>
    private void OnActiveLocationChanged(PanelViewModel panel, Location? before)
    {
        if (!LinkedNavigation || panel != Active || before is null || Passive.Location == panel.Location)
            return;
        var now = panel.Location;
        Location? target = null;
        if (now.Parent == before && now.Name is { } entered)
            target = Passive.Location.Child(entered);
        else if (before.Parent == now)
            target = Passive.Location.Parent;
        if (target is null || _linkedFrom == target)
            return;
        _linkedFrom = target;
        _ = FollowLinkedAsync(target);
    }

    private async Task FollowLinkedAsync(Location target)
    {
        try
        {
            if (target.Parent is { } parent && target.Name is { } name)
            {
                var entry = await Providers.Get(parent).StatAsync(parent, name, CancellationToken.None);
                if (!entry.IsDirectoryLike)
                    throw new FileSystemException(FileSystemError.NotADirectory, name.Display);
            }
            await Passive.NavigateAsync(target);
        }
        catch (FileSystemException)
        {
            RaiseNotice(Loc.F("No such directory in the other panel: {0}", target.DisplayPath));
        }
    }

    /// <summary>P09: applies the first matching view profile rule to a panel that entered a directory.</summary>
    private void ApplyViewProfile(PanelViewModel panel)
    {
        var rule = Settings.App.ViewProfiles.FirstOrDefault(r => new FileMask(r.PathMask).IsMatch(panel.Location.DisplayPath));
        if (rule is null)
            return;
        if (rule.Sort is { } sort && Enum.TryParse<PanelSortKey>(sort, ignoreCase: true, out var key))
            panel.Model.SetSort(panel.Model.Sort with { Key = key, Descending = rule.Descending ?? false });
        if (rule.Brief is { } brief)
            panel.IsBrief = brief;
        if (rule.ShowHidden is { } hidden && hidden != panel.Model.ShowHidden)
            _ = panel.Model.SetShowHiddenAsync(hidden);
    }
}
