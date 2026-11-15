namespace RavenCommander.Plugins;

/// <summary>The plugin protocol version; a host and a client talk only when the major version matches.</summary>
public static class PluginProtocol
{
    public const int Version = 1;
}

/// <summary>
/// A RavenCommander plugin. A plugin assembly contains one public class implementing this interface and one
/// or more of the role interfaces below (the Total Commander WDX, WLX, WCX and WFX roles). Plugins run in
/// a separate host process: a crash or a hang does not affect the file manager.
/// </summary>
public interface IRavenPlugin
{
    string Name { get; }
}

/// <summary>An entry listed by an archive or file system plugin ("/" separated path).</summary>
public sealed record PluginEntry(string Path, bool IsDirectory, long Size, DateTime Modified);

/// <summary>WDX role: extra fields of files (shown in the information panel and usable in searches).</summary>
public interface IContentPlugin : IRavenPlugin
{
    IReadOnlyList<string> Fields { get; }
    string? GetValue(string path, string field);
}

/// <summary>WLX role: shows a file as text (the viewer uses it for files it cannot show itself).</summary>
public interface IViewerPlugin : IRavenPlugin
{
    bool CanView(string path);
    string Render(string path);
}

/// <summary>WCX role: archive formats (read only).</summary>
public interface IArchivePlugin : IRavenPlugin
{
    IReadOnlyList<string> Extensions { get; }
    IEnumerable<PluginEntry> List(string archivePath);
    byte[] Extract(string archivePath, string entry);
}

/// <summary>WFX role: a whole file system (read only), e.g. a remote service.</summary>
public interface IFileSystemPlugin : IRavenPlugin
{
    string DisplayName { get; }
    IEnumerable<PluginEntry> List(string path);
    byte[] Read(string path);
}
