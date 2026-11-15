using RavenCommander.Core.Localization;
using RavenCommander.Core.Locations;

namespace RavenCommander.Desktop;

/// <summary>What the program opens: the file manager, or only one tool window (V05 prep: rc --view/--edit/--diff).</summary>
public enum StartupTool
{
    None,
    View,
    Edit,
    Diff,
}

/// <summary>
/// Command line: up to two start locations (left, right; missing ones default to the home directory), or
/// "--view FILE", "--edit FILE", "--diff LEFT RIGHT" for a single tool window.
/// </summary>
public sealed record StartupOptions(Location Left, Location Right)
{
    public StartupTool Tool { get; init; }
    public IReadOnlyList<string> ToolFiles { get; init; } = [];
    /// <summary>The places given on the command line (none: the last session or the home directory).</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];
    /// <summary>--keys tc|mc: the key profile for this run.</summary>
    public string? KeyProfile { get; init; }
    /// <summary>--printwd FILE: the active panel's directory is written there at exit (for a shell "cd" wrapper).</summary>
    public string? PrintWorkingDirectoryFile { get; init; }
    /// <summary>--new-instance: do not hand over to a running window.</summary>
    public bool NewInstance { get; init; }
    /// <summary>--search PATTERN: opens the search window with this name pattern and starts it.</summary>
    public string? Search { get; init; }
    /// <summary>--sync PROFILE: opens the synchronisation window with a saved profile.</summary>
    public string? SyncProfile { get; init; }

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
            home = "/";
        string Full(string p) => Path.GetFullPath(ExpandHome(p, home));
        var tool = StartupTool.None;
        var rest = new List<string>();
        string? keys = null, printwd = null, search = null, sync = null;
        var newInstance = false;
        string Value(ref int i, string name) => i + 1 < args.Count ? args[++i] : throw new ArgumentException(Loc.F("{0}: missing value.", name));
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            switch (a)
            {
                case "--view": tool = StartupTool.View; break;
                case "--edit": tool = StartupTool.Edit; break;
                case "--diff": tool = StartupTool.Diff; break;
                case "--keys": keys = Value(ref i, a); break;
                case "--printwd": printwd = Value(ref i, a); break;
                case "--search": search = Value(ref i, a); break;
                case "--sync": sync = Value(ref i, a); break;
                case "--new-instance": newInstance = true; break;
                default:
                    if (!a.StartsWith("--", StringComparison.Ordinal))
                        rest.Add(a);
                    break;
            }
        }
        if (keys is not (null or "tc" or "mc"))
            throw new ArgumentException(Loc.T("--keys: tc or mc."));
        var needed = tool switch { StartupTool.None => 0, StartupTool.Diff => 2, _ => 1 };
        if (rest.Count < needed)
            throw new ArgumentException(tool == StartupTool.Diff ? Loc.T("--diff: two files are required.") : Loc.F("--{0}: missing file.", tool.ToString().ToLowerInvariant()));
        var paths = tool == StartupTool.None ? rest.Take(2).ToList() : [];
        Location ToLocation(int i) => Location.LocalFromPath(i < paths.Count ? Full(paths[i]) : home);
        return new StartupOptions(ToLocation(0), ToLocation(1))
        {
            Tool = tool,
            ToolFiles = [.. rest.Take(needed).Select(Full)],
            Paths = [.. paths.Select(Full)],
            KeyProfile = keys,
            PrintWorkingDirectoryFile = printwd is null ? null : Full(printwd),
            NewInstance = newInstance,
            Search = search,
            SyncProfile = sync,
        };
    }

    public static string ExpandHome(string path, string home) =>
        path == "~" ? home : path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, path[2..]) : path;
}
