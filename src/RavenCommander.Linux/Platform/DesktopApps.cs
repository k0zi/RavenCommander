using System.Diagnostics;
using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Panels;

namespace RavenCommander.Linux.Platform;

/// <summary>An installed application (an XDG .desktop file).</summary>
public sealed record DesktopApp(string Id, string Name, string Exec, IReadOnlyList<string> MimeTypes, bool Terminal, string Path);

/// <summary>
/// F10: XDG application associations: MIME types by file name (shared-mime-info globs), the installed
/// .desktop applications, and mimeapps.list defaults (read in the spec's order; the user's file is written).
/// </summary>
[Requirement("F10")]
public sealed class DesktopApps
{
    private readonly List<(int Weight, string Mime, string Glob, FileMask Mask)> _globs = [];
    private readonly Dictionary<string, DesktopApp> _apps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _defaults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _added = new(StringComparer.Ordinal);
    private readonly HashSet<(string Mime, string App)> _removed = [];

    public DesktopApps(IReadOnlyList<string> dataDirectories, string configHome, IReadOnlyList<string> configDirectories)
    {
        DataDirectories = dataDirectories;
        ConfigHome = configHome;
        foreach (var dir in dataDirectories.Reverse())
        {
            LoadGlobs(System.IO.Path.Combine(dir, "mime", "globs2"));
            LoadApplications(System.IO.Path.Combine(dir, "applications"), string.Empty);
        }
        // mimeapps.list: the first file listed wins, so read in reverse and let later ones override
        var lists = new List<string> { System.IO.Path.Combine(configHome, "mimeapps.list") };
        lists.AddRange(configDirectories.Select(d => System.IO.Path.Combine(d, "mimeapps.list")));
        lists.AddRange(dataDirectories.Select(d => System.IO.Path.Combine(d, "applications", "mimeapps.list")));
        foreach (var file in Enumerable.Reverse(lists))
            LoadMimeApps(file);
    }

    public IReadOnlyList<string> DataDirectories { get; }
    public string ConfigHome { get; }

    public static DesktopApps FromEnvironment()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;
        var dataHome = Env("XDG_DATA_HOME", System.IO.Path.Combine(home, ".local", "share"));
        var dataDirs = Env("XDG_DATA_DIRS", "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries);
        var configHome = Env("XDG_CONFIG_HOME", System.IO.Path.Combine(home, ".config"));
        var configDirs = Env("XDG_CONFIG_DIRS", "/etc/xdg").Split(':', StringSplitOptions.RemoveEmptyEntries);
        return new DesktopApps([dataHome, .. dataDirs], configHome, configDirs);
    }

    public IReadOnlyCollection<DesktopApp> Applications => _apps.Values;

    // ---- MIME types ----

    private void LoadGlobs(string file)
    {
        if (!File.Exists(file))
            return;
        foreach (var line in File.ReadLines(file))
        {
            if (line.StartsWith('#'))
                continue;
            var parts = line.Split(':');
            if (parts.Length < 3 || !int.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var weight))
                continue;
            var caseSensitive = parts.Length > 3 && parts[3].Contains("cs", StringComparison.Ordinal);
            _globs.Add((weight, parts[1], parts[2], new FileMask(parts[2], caseSensitive)));
        }
    }

    /// <summary>The MIME type of a file name (highest weight, then longest glob); directories are "inode/directory".</summary>
    public string MimeTypeOf(string fileName, bool isDirectory = false)
    {
        if (isDirectory)
            return "inode/directory";
        var best = _globs.Where(g => g.Mask.IsMatch(fileName))
            .OrderByDescending(g => g.Weight).ThenByDescending(g => g.Glob.Length).FirstOrDefault();
        return best.Mime ?? "application/octet-stream";
    }

    // ---- applications ----

    private void LoadApplications(string directory, string prefix)
    {
        if (!Directory.Exists(directory))
            return;
        foreach (var file in Directory.EnumerateFiles(directory, "*.desktop"))
        {
            var id = prefix + System.IO.Path.GetFileName(file);
            if (Parse(file, id) is { } app)
                _apps[id] = app; // later (higher priority) directories override
            else
                _apps.Remove(id);
        }
        foreach (var sub in Directory.EnumerateDirectories(directory))
            LoadApplications(sub, prefix + System.IO.Path.GetFileName(sub) + "-");
    }

    /// <summary>A .desktop file's [Desktop Entry]; null for hidden or non-application entries.</summary>
    public static DesktopApp? Parse(string file, string id)
    {
        string? name = null, exec = null, type = null;
        var mimes = new List<string>();
        bool terminal = false, hidden = false, noDisplay = false;
        var inEntry = false;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inEntry = line == "[Desktop Entry]";
                continue;
            }
            if (!inEntry)
                continue;
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
                continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "Name": name = value; break;
                case "Exec": exec = value; break;
                case "Type": type = value; break;
                case "MimeType": mimes.AddRange(value.Split(';', StringSplitOptions.RemoveEmptyEntries)); break;
                case "Terminal": terminal = value == "true"; break;
                case "Hidden": hidden = value == "true"; break;
                case "NoDisplay": noDisplay = value == "true"; break;
            }
        }
        if (hidden || type != "Application" || exec is null || name is null)
            return null;
        _ = noDisplay; // still usable through an association, only not listed in menus
        return new DesktopApp(id, name, exec, mimes, terminal, file);
    }

    private void LoadMimeApps(string file)
    {
        if (!File.Exists(file))
            return;
        string? section = null;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                section = line;
                continue;
            }
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
                continue;
            var mime = line[..eq].Trim();
            var apps = line[(eq + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            switch (section)
            {
                case "[Default Applications]":
                    _defaults[mime] = apps;
                    break;
                case "[Added Associations]":
                    _added[mime] = [.. apps, .. _added.GetValueOrDefault(mime) ?? []];
                    break;
                case "[Removed Associations]":
                    foreach (var a in apps)
                        _removed.Add((mime, a));
                    break;
            }
        }
    }

    /// <summary>Applications for a MIME type: the default first, then added associations, then those declaring it.</summary>
    public IReadOnlyList<DesktopApp> AppsFor(string mime)
    {
        var ids = new List<string>();
        ids.AddRange(_defaults.GetValueOrDefault(mime) ?? []);
        ids.AddRange(_added.GetValueOrDefault(mime) ?? []);
        ids.AddRange(_apps.Values.Where(a => a.MimeTypes.Contains(mime)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Select(a => a.Id));
        // text/* files can also be opened by text editors
        if (mime.StartsWith("text/", StringComparison.Ordinal) && mime != "text/plain")
            ids.AddRange(_apps.Values.Where(a => a.MimeTypes.Contains("text/plain")).Select(a => a.Id));
        return [.. ids.Distinct().Where(id => !_removed.Contains((mime, id))).Select(id => _apps.GetValueOrDefault(id)).OfType<DesktopApp>()];
    }

    public DesktopApp? DefaultFor(string mime) =>
        (_defaults.GetValueOrDefault(mime) ?? []).Select(id => _apps.GetValueOrDefault(id)).OfType<DesktopApp>().FirstOrDefault();

    /// <summary>Makes <paramref name="app"/> the default for <paramref name="mime"/> in the user's mimeapps.list (other lines are kept).</summary>
    public void SetDefault(string mime, DesktopApp app)
    {
        var file = System.IO.Path.Combine(ConfigHome, "mimeapps.list");
        var lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : [];
        var section = lines.FindIndex(l => l.Trim() == "[Default Applications]");
        if (section < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0)
                lines.Add(string.Empty);
            lines.Add("[Default Applications]");
            section = lines.Count - 1;
        }
        var end = lines.FindIndex(section + 1, l => l.TrimStart().StartsWith('['));
        if (end < 0)
            end = lines.Count;
        var existing = lines.FindIndex(section + 1, end - section - 1, l => l.StartsWith(mime + "=", StringComparison.Ordinal));
        var entry = $"{mime}={app.Id};";
        if (existing >= 0)
            lines[existing] = entry;
        else
            lines.Insert(end, entry);
        Directory.CreateDirectory(ConfigHome);
        var temp = file + ".rc-tmp";
        File.WriteAllLines(temp, lines);
        File.Move(temp, file, overwrite: true);
        _defaults[mime] = [app.Id];
    }

    // ---- launching ----

    /// <summary>
    /// The argument list of an Exec line for the given local paths (field codes %f %F %u %U expanded,
    /// %i %c %k handled, deprecated codes dropped). Quoting follows the Desktop Entry spec.
    /// </summary>
    public static IReadOnlyList<string> ExpandExec(DesktopApp app, IReadOnlyList<string> paths)
    {
        var args = new List<string>();
        var usedFiles = false;
        foreach (var token in SplitExec(app.Exec))
        {
            switch (token)
            {
                case "%f":
                case "%u":
                    if (paths.Count > 0)
                        args.Add(token == "%u" ? ToUri(paths[0]) : paths[0]);
                    usedFiles = true;
                    continue;
                case "%F":
                case "%U":
                    args.AddRange(token == "%U" ? paths.Select(ToUri) : paths);
                    usedFiles = true;
                    continue;
                case "%i":
                    continue;
                case "%c":
                    args.Add(app.Name);
                    continue;
                case "%k":
                    args.Add(app.Path);
                    continue;
            }
            var sb = new StringBuilder();
            for (var i = 0; i < token.Length; i++)
            {
                if (token[i] == '%' && i + 1 < token.Length)
                {
                    i++;
                    if (token[i] == '%')
                        sb.Append('%');
                    else if (token[i] == 'c')
                        sb.Append(app.Name);
                    else if (token[i] == 'k')
                        sb.Append(app.Path);
                    // other field codes inside a word are dropped
                    continue;
                }
                sb.Append(token[i]);
            }
            args.Add(sb.ToString());
        }
        if (!usedFiles)
            args.AddRange(paths); // an Exec without field codes still gets the files
        return args;
    }

    private static string ToUri(string path) => new Uri(path).AbsoluteUri;

    /// <summary>Splits an Exec value into words: double quotes group, backslash escapes inside quotes.</summary>
    public static IReadOnlyList<string> SplitExec(string exec)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var any = false;
        for (var i = 0; i < exec.Length; i++)
        {
            var c = exec[i];
            if (quoted)
            {
                if (c == '\\' && i + 1 < exec.Length)
                    current.Append(exec[++i]);
                else if (c == '"')
                    quoted = false;
                else
                    current.Append(c);
            }
            else if (c == '"')
            {
                quoted = true;
                any = true;
            }
            else if (c is ' ' or '\t')
            {
                if (current.Length > 0 || any)
                    words.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0 || any)
            words.Add(current.ToString());
        return words;
    }

    /// <summary>Starts the application with the files (no shell); terminal applications run in $TERMINAL or x-terminal-emulator.</summary>
    public static void Launch(DesktopApp app, IReadOnlyList<string> paths, string workingDirectory)
    {
        var args = ExpandExec(app, paths).ToList();
        if (app.Terminal)
            args = [Environment.GetEnvironmentVariable("TERMINAL") is { Length: > 0 } t ? t : "x-terminal-emulator", "-e", .. args];
        var psi = new ProcessStartInfo(args[0]) { UseShellExecute = false, WorkingDirectory = workingDirectory };
        foreach (var a in args.Skip(1))
            psi.ArgumentList.Add(a);
        using var _ = Process.Start(psi);
    }
}
