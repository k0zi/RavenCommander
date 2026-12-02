using RavenCommander.Core.Localization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;

namespace RavenCommander.Desktop.Services;

/// <summary>A saved directory of the hotlist (P08); the path is kept as raw bytes (base64). Entries with a group are listed under it.</summary>
public sealed record HotlistEntry(string Name, string Path64, string? Group = null)
{
    public Location ToLocation() => Location.LocalFromPathBytes(Convert.FromBase64String(Path64));
    public static HotlistEntry From(Location l) => new(l.Name?.Display ?? l.DisplayPath, Convert.ToBase64String(l.ToPathBytes()));
}

public sealed record TabState(string Path64, string? Title, string Lock);

/// <summary>P03: the tabs of both sides, saved under a name.</summary>
public sealed record TabSet(List<TabState> Left, List<TabState> Right, int LeftIndex, int RightIndex);

/// <summary>How the editor writes a file back (V04).</summary>
public enum SaveStrategy
{
    /// <summary>New file next to it, then renamed over it: atomic, but a new inode (hard links separate).</summary>
    TempAndRename,
    /// <summary>The existing file is overwritten: same inode and links, but a crash can leave it half written.</summary>
    InPlace,
    /// <summary>The old version is kept as "name~", then the new one is written atomically.</summary>
    Backup,
}

/// <summary>A saved search (S01): the fields of the search window as text.</summary>
public sealed record SearchTemplate(string Name, Dictionary<string, string> Fields);

/// <summary>S06: a saved synchronisation (the two places and the options).</summary>
public sealed record SyncProfile(string Name, string Left, string Right, RavenCommander.Core.Sync.SyncOptions Options);

/// <summary>U03: an entry of the user menu (F2 in MC): a command line with macros, shown when the cursor file matches the mask.</summary>
public sealed record UserMenuEntry(string Title, string Command, string Mask = "*");

/// <summary>U02: a named sequence of commands (ids of the command registry) run one after the other.</summary>
public sealed record CommandSequence(string Name, List<string> Commands, string? Gesture = null);

/// <summary>P09: view settings applied when a panel enters a matching directory.</summary>
public sealed record ViewProfileRule(string PathMask, string? Sort = null, bool? Descending = null, bool? Brief = null, bool? ShowHidden = null);

/// <summary>U04: a button of the function key bar.</summary>
public sealed record FunctionButton(string Label, string Command);


/// <summary>A ribbon button: a command, its size, and an optional label (the command title when empty).</summary>
public sealed record RibbonItemSpec(string Command, RibbonItemSize Size = RibbonItemSize.Medium, string? Label = null);

/// <summary>A named group of ribbon buttons.</summary>
public sealed record RibbonGroupSpec(string Title, List<RibbonItemSpec> Items);

/// <summary>A ribbon tab. Built-in titles are English and are translated when shown.</summary>
public sealed record RibbonTabSpec(string Title, List<RibbonGroupSpec> Groups);

public enum RibbonItemSize
{
    Large,
    Medium,
    Small,
}

/// <summary>
/// General settings (settings.json). The properties are "set", not "init": the JSON source generator assigns every
/// init property, so a key missing from the file (written by an older version) would lose its default value.
/// </summary>
public sealed record AppSettings
{
    /// <summary>Command for F4 instead of the built-in editor ("code -w", "gvim -f"); empty: built-in.</summary>
    public string ExternalEditor { get; set; } = string.Empty;
    public SaveStrategy SaveStrategy { get; set; } = SaveStrategy.TempAndRename;
    public List<string> SearchHistory { get; set; } = [];
    public List<string> ContentHistory { get; set; } = [];
    public List<SearchTemplate> SearchTemplates { get; set; } = [];
    /// <summary>Viewer filters by name mask: command with %f for the file (MC style), e.g. "*.1;*.2;*.8" → "man -l -P cat %f".</summary>
    public Dictionary<string, string> ViewerFilters { get; set; } = new()
    {
        ["*.1;*.2;*.3;*.4;*.5;*.6;*.7;*.8;*.9;*.man"] = "man -l -P cat %f",
    };
    /// <summary>U01: "tc" or "mc".</summary>
    public string KeyProfile { get; set; } = "tc";
    public List<string> CommandHistory { get; set; } = [];
    public List<UserMenuEntry> UserMenu { get; set; } =
    [
        new(Loc.T("Pack to tar.gz"), "tar czf %d.tar.gz %s"),
        new(Loc.T("Unpack here (tar)"), "tar xf %f", "*.tar;*.tar.gz;*.tgz;*.tar.bz2;*.tar.xz;*.tar.zst"),
        new(Loc.T("Make executable"), "chmod +x %s"),
        new(Loc.T("Disk usage"), "du -sh %s"),
        new(Loc.T("Git status"), "git status"),
    ];
    public List<CommandSequence> Sequences { get; set; } = [];
    public List<ViewProfileRule> ViewProfiles { get; set; } = [];
    /// <summary>
    /// Nerd Font icons before the file names of the panels. Not stored as "ShowFileIcons": 26.12.1 saved a false under
    /// that key for everyone who updated from an older version.
    /// </summary>
    [JsonPropertyName("FileIcons")]
    public bool ShowFileIcons { get; set; } = true;
    /// <summary>U06: scale of the panel and terminal text (1 = default).</summary>
    public double Zoom { get; set; } = 1;
    /// <summary>U04: the language code; empty = the system language.</summary>
    public string Language { get; set; } = "";
    /// <summary>U05: reopen the tabs of the last session at start.</summary>
    public bool RestoreSession { get; set; } = true;
    /// <summary>U04: the function key bar; empty: the built-in one.</summary>
    public List<FunctionButton> FunctionBar { get; set; } = [];
    /// <summary>The ribbon, as edited; empty = the built-in one.</summary>
    public List<RibbonTabSpec> Ribbon { get; set; } = [];
    /// <summary>The ribbon shows only its tabs.</summary>
    public bool RibbonMinimized { get; set; }
    /// <summary>F07: saved batch rename rules by name.</summary>
    public Dictionary<string, RavenCommander.Core.Tools.RenameRule> RenameTemplates { get; set; } = [];
    /// <summary>F09: the print command; the files are appended (CUPS lp by default).</summary>
    public string PrintCommand { get; set; } = "lp";
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<RavenCommander.Network.RemoteProfile>))]
[JsonSerializable(typeof(List<SyncProfile>))]
[JsonSerializable(typeof(RavenCommander.Desktop.Input.KeyOverrides))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(List<HotlistEntry>))]
[JsonSerializable(typeof(TabSet))]
[JsonSerializable(typeof(List<ColorRule>))]
[JsonSerializable(typeof(JournalEntry))]
internal sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>Per-user settings files under $XDG_CONFIG_HOME/RavenCommander (written atomically).</summary>
public sealed class SettingsStore(string directory)
{
    public string Directory { get; } = directory;

    public static string DefaultDirectory()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config) || !Path.IsPathRooted(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "RavenCommander");
    }

    private string TabSetDirectory => Path.Combine(Directory, "tabsets");

    public List<HotlistEntry> LoadHotlist() =>
        Read(Path.Combine(Directory, "hotlist.json"), SettingsJson.Default.ListHotlistEntry) ?? [];

    public void SaveHotlist(List<HotlistEntry> entries) =>
        Write(Path.Combine(Directory, "hotlist.json"), entries, SettingsJson.Default.ListHotlistEntry);

    /// <summary>P06: color rules from colors.json (a list of {Mask, Color, Kind}); the built-in set when the file is missing or invalid.</summary>
    public ColorRuleSet LoadColorRules() =>
        Read(Path.Combine(Directory, "colors.json"), SettingsJson.Default.ListColorRule) is { } rules
            ? new ColorRuleSet(rules)
            : ColorRuleSet.Default;

    private AppSettings? _app;

    /// <summary>settings.json, read once and cached.</summary>
    public AppSettings App => _app ??= Read(Path.Combine(Directory, "settings.json"), SettingsJson.Default.AppSettings) ?? new AppSettings();

    /// <summary>Forgets cached settings (after an import).</summary>
    public void Reload() => _app = null;

    public void SaveApp(AppSettings settings)
    {
        _app = settings;
        Write(Path.Combine(Directory, "settings.json"), settings, SettingsJson.Default.AppSettings);
    }

    /// <summary>Adds a history entry (most recent first, at most 30, no duplicates).</summary>
    public static List<string> Remember(List<string> history, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return history;
        return [value, .. history.Where(h => h != value).Take(29)];
    }

    /// <summary>N01/N02: saved connections (no passwords).</summary>
    public List<RavenCommander.Network.RemoteProfile> LoadProfiles() =>
        Read(Path.Combine(Directory, "connections.json"), SettingsJson.Default.ListRemoteProfile) ?? [];

    public void SaveProfiles(List<RavenCommander.Network.RemoteProfile> profiles) =>
        Write(Path.Combine(Directory, "connections.json"), profiles, SettingsJson.Default.ListRemoteProfile);

    public List<SyncProfile> LoadSyncProfiles() =>
        Read(Path.Combine(Directory, "sync.json"), SettingsJson.Default.ListSyncProfile) ?? [];

    public void SaveSyncProfiles(List<SyncProfile> profiles) =>
        Write(Path.Combine(Directory, "sync.json"), profiles, SettingsJson.Default.ListSyncProfile);

    /// <summary>U01: the user's key changes (keys.json).</summary>
    public RavenCommander.Desktop.Input.KeyOverrides LoadKeyOverrides() =>
        Read(Path.Combine(Directory, "keys.json"), SettingsJson.Default.KeyOverrides) ?? new RavenCommander.Desktop.Input.KeyOverrides();

    public void SaveKeyOverrides(RavenCommander.Desktop.Input.KeyOverrides overrides) =>
        Write(Path.Combine(Directory, "keys.json"), overrides, SettingsJson.Default.KeyOverrides);

    public IReadOnlyList<string> TabSetNames() =>
        System.IO.Directory.Exists(TabSetDirectory)
            ? [.. System.IO.Directory.GetFiles(TabSetDirectory, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.CurrentCulture)]
            : [];

    public TabSet? LoadTabSet(string name) => Read(TabSetPath(name), SettingsJson.Default.TabSet);

    public void SaveTabSet(string name, TabSet set) => Write(TabSetPath(name), set, SettingsJson.Default.TabSet);

    private string TabSetPath(string name)
    {
        if (name.Length == 0 || name.IndexOfAny(['/', '\0']) >= 0 || name is "." or "..")
            throw new ArgumentException(Loc.T("Invalid name."), nameof(name));
        return Path.Combine(TabSetDirectory, name + ".json");
    }

    internal static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, type);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static void Write<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, value, type);
        File.Move(temp, path, overwrite: true);
    }
}
