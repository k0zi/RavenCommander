using RavenCommander.Plugins;

namespace RavenCommander.SamplePlugin;

/// <summary>
/// A test plugin with every role. Files named "*crash*" make it crash and "*hang*" make it hang,
/// so the tests can check that the file manager survives misbehaving plugins.
/// </summary>
public sealed class SamplePlugin : IContentPlugin, IViewerPlugin, IArchivePlugin, IFileSystemPlugin
{
    public string Name => "Minta";
    public string DisplayName => "minta";
    public IReadOnlyList<string> Fields { get; } = ["Sorok", "Első sor"];
    public IReadOnlyList<string> Extensions { get; } = [".minta"];

    private static void Misbehave(string path)
    {
        if (path.Contains("crash", StringComparison.Ordinal))
            Environment.FailFast("sample plugin crash");
        if (path.Contains("hang", StringComparison.Ordinal))
            Thread.Sleep(Timeout.Infinite);
    }

    public string? GetValue(string path, string field)
    {
        Misbehave(path);
        var lines = File.ReadAllLines(path);
        return field == "Sorok" ? lines.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : lines.FirstOrDefault();
    }

    public bool CanView(string path) => path.EndsWith(".minta", StringComparison.Ordinal);

    public string Render(string path)
    {
        Misbehave(path);
        return "Minta nézet:\n" + File.ReadAllText(path).ToUpperInvariant();
    }

    // an ".minta" archive is a text file: every line "path=content"
    public IEnumerable<PluginEntry> List(string archivePath)
    {
        Misbehave(archivePath);
        foreach (var line in File.ReadAllLines(archivePath))
        {
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
                yield return new PluginEntry(line[..eq], false, line.Length - eq - 1, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }
    }

    public byte[] Extract(string archivePath, string entry) =>
        System.Text.Encoding.UTF8.GetBytes(File.ReadAllLines(archivePath).First(l => l.StartsWith(entry + "=", StringComparison.Ordinal))[(entry.Length + 1)..]);

    IEnumerable<PluginEntry> IFileSystemPlugin.List(string path) => path == "/"
        ? [new PluginEntry("/hello.txt", false, 5, DateTime.UtcNow), new PluginEntry("/docs", true, 0, DateTime.UtcNow)]
        : path == "/docs" ? [new PluginEntry("/docs/readme.md", false, 7, DateTime.UtcNow)] : [];

    public byte[] Read(string path) => System.Text.Encoding.UTF8.GetBytes(path == "/hello.txt" ? "hello" : "# docs\n");
}
