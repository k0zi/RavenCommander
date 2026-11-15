using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using RavenCommander.Plugins;

// The plugin host: RavenCommander.PluginHost <plugin assembly>. Requests and answers are JSON lines on
// stdin/stdout: {"id":1,"method":"…","params":{…}} → {"id":1,"result":…} or {"id":1,"error":"…"}.
// a crashing plugin must not write a core dump of the whole runtime (slow, large)
NoCoreDumps.Apply();

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("usage: RavenCommander.PluginHost <plugin.dll>");
    return 2;
}

var context = new PluginLoadContext(Path.GetFullPath(args[0]));
var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
var type = assembly.GetExportedTypes().FirstOrDefault(t => typeof(IRavenPlugin).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null);
if (type is null)
{
    Console.Error.WriteLine("no IRavenPlugin implementation found");
    return 3;
}
var plugin = (IRavenPlugin)Activator.CreateInstance(type)!;
var output = Console.Out;
string? line;
while ((line = Console.In.ReadLine()) != null)
{
    JsonNode? request;
    try
    {
        request = JsonNode.Parse(line);
    }
    catch (System.Text.Json.JsonException)
    {
        continue;
    }
    var id = request?["id"]?.GetValue<long>() ?? 0;
    var parameters = request?["params"] as JsonObject ?? [];
    var response = new JsonObject { ["id"] = id };
    try
    {
        response["result"] = Handle(plugin, request?["method"]?.GetValue<string>() ?? string.Empty, parameters);
    }
    catch (Exception ex)
    {
        response["error"] = ex.Message;
    }
    output.WriteLine(response.ToJsonString());
    output.Flush();
}
return 0;

static JsonNode? Handle(IRavenPlugin plugin, string method, JsonObject p)
{
    string S(string key) => p[key]?.GetValue<string>() ?? throw new ArgumentException($"missing parameter: {key}");
    static JsonArray Entries(IEnumerable<PluginEntry> entries) =>
        [.. entries.Select(e => (JsonNode)new JsonObject
        {
            ["path"] = e.Path,
            ["dir"] = e.IsDirectory,
            ["size"] = e.Size,
            ["modified"] = e.Modified.ToUniversalTime().ToString("O"),
        })];
    return method switch
    {
        "hello" => new JsonObject
        {
            ["name"] = plugin.Name,
            ["protocol"] = PluginProtocol.Version,
            ["roles"] = new JsonArray([.. new[]
            {
                plugin is IContentPlugin ? "content" : null,
                plugin is IViewerPlugin ? "viewer" : null,
                plugin is IArchivePlugin ? "archive" : null,
                plugin is IFileSystemPlugin ? "filesystem" : null,
            }.OfType<string>().Select(r => (JsonNode)r)]),
            ["fields"] = plugin is IContentPlugin c ? new JsonArray([.. c.Fields.Select(f => (JsonNode)f)]) : new JsonArray(),
            ["extensions"] = plugin is IArchivePlugin a ? new JsonArray([.. a.Extensions.Select(x => (JsonNode)x)]) : new JsonArray(),
            ["displayName"] = plugin is IFileSystemPlugin fs ? fs.DisplayName : plugin.Name,
        },
        "content.get" => ((IContentPlugin)plugin).GetValue(S("path"), S("field")),
        "viewer.canView" => ((IViewerPlugin)plugin).CanView(S("path")),
        "viewer.render" => ((IViewerPlugin)plugin).Render(S("path")),
        "archive.list" => Entries(((IArchivePlugin)plugin).List(S("archive"))),
        "archive.extract" => Convert.ToBase64String(((IArchivePlugin)plugin).Extract(S("archive"), S("entry"))),
        "fs.list" => Entries(((IFileSystemPlugin)plugin).List(S("path"))),
        "fs.read" => Convert.ToBase64String(((IFileSystemPlugin)plugin).Read(S("path"))),
        _ => throw new NotSupportedException($"unknown method: {method}"),
    };
}

/// <summary>Loads the plugin and its private dependencies; the abstractions come from the host (shared types).</summary>
internal sealed class PluginLoadContext(string pluginPath) : AssemblyLoadContext(isCollectible: false)
{
    private readonly AssemblyDependencyResolver _resolver = new(pluginPath);

    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name == typeof(IRavenPlugin).Assembly.GetName().Name)
            return null; // shared with the host
        return _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
    }
}

internal static partial class NoCoreDumps
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RLimit
    {
        public ulong Current, Maximum;
    }

    [System.Runtime.InteropServices.LibraryImport("libc", SetLastError = true)]
    private static partial int setrlimit(int resource, in RLimit limit);

    private const int RLIMIT_CORE = 4;

    public static void Apply()
    {
        if (OperatingSystem.IsLinux())
            setrlimit(RLIMIT_CORE, new RLimit());
    }
}
