using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Plugins;

namespace RavenCommander.Linux.Tests;

public sealed class PluginTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-plugin-").FullName;
    private readonly ProviderRegistry _providers = new();

    public PluginTests() => _providers.Register(new LocalFileSystemProvider());

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static string Host => Path.Combine(AppContext.BaseDirectory, "RavenCommander.PluginHost");

    /// <summary>The sample plugin installed like a user would: its own directory with plugin.json.</summary>
    private string InstallSample()
    {
        var dir = Directory.CreateDirectory(P("plugins", "minta")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "RavenCommander.SamplePlugin.dll"), Path.Combine(dir, "RavenCommander.SamplePlugin.dll"));
        File.WriteAllText(Path.Combine(dir, "plugin.json"), """{"assembly": "RavenCommander.SamplePlugin.dll"}""");
        return dir;
    }

    [Fact, Requirement("M4")]
    public async Task A_plugin_runs_out_of_process_with_all_four_roles()
    {
        InstallSample();
        var found = Assert.Single(PluginManager.Discover(P("plugins")));
        using var manager = new PluginManager(Host);
        var plugin = manager.Add(found.Assembly);
        Assert.Empty(await manager.InitializeAsync());
        Assert.Equal(["content", "viewer", "archive", "filesystem"], plugin.Info!.Roles);
        Assert.Equal(PluginProtocol.Version, plugin.Info.Protocol);

        File.WriteAllText(P("doc.minta"), "első\nmásodik\n");
        var fields = await manager.FieldsAsync(P("doc.minta"));
        Assert.Contains(("Minta: Sorok", "2"), fields);
        Assert.Contains(("Minta: Első sor", "első"), fields);
        Assert.Equal("Minta nézet:\nELSŐ\nMÁSODIK\n", await manager.RenderAsync(P("doc.minta")));

        // WCX: an archive format of the plugin, with the usual safety checks
        File.WriteAllText(P("box.minta"), "a/one.txt=1\nb.txt=2\n../evil=3\n");
        var archives = new PluginArchiveProvider(manager.Plugins);
        _providers.Register(archives);
        var root = await archives.MountAsync(new FileRef(Location.LocalFromPath(_root), FileName.FromString("box.minta")), Ct);
        var names = new List<string>();
        await foreach (var b in archives.ListAsync(root, Ct))
            names.AddRange(b.Select(e => e.Name.Display));
        Assert.Equal(["a", "b.txt"], names.Order());
        await using (var s = await archives.OpenReadAsync(root.Child(FileName.FromString("a")), FileName.FromString("one.txt"), Ct))
            Assert.Equal("1", new StreamReader(s).ReadToEnd());

        // WFX: a plugin file system, copied out with the ordinary file operations
        var fs = new PluginFileSystemProvider(plugin);
        _providers.Register(fs);
        Directory.CreateDirectory(P("out"));
        var (job, report) = new FileOperations(_providers).Enqueue(new JobEngine(), "c",
            OperationPlan.Copy([new FileRef(fs.Root, FileName.FromString("docs")), new FileRef(fs.Root, FileName.FromString("hello.txt"))], Location.LocalFromPath(P("out"))));
        Assert.Empty((await report.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Failures);
        await job.Completion;
        Assert.Equal("hello", File.ReadAllText(P("out", "hello.txt")));
        Assert.Equal("# docs\n", File.ReadAllText(P("out", "docs", "readme.md")));
    }

    [Fact, Requirement("M4")]
    public async Task Crashing_and_hanging_plugins_are_isolated()
    {
        var dir = InstallSample();
        using var plugin = new PluginProcess(Host, Path.Combine(dir, "RavenCommander.SamplePlugin.dll")) { Timeout = TimeSpan.FromSeconds(2) };
        var crashes = 0;
        plugin.Crashed += _ => Interlocked.Increment(ref crashes);
        File.WriteAllText(P("ok.txt"), "x\n");
        File.WriteAllText(P("crash.txt"), "x\n");
        File.WriteAllText(P("hang.txt"), "x\n");
        static System.Text.Json.Nodes.JsonObject Field(string path) => new() { ["path"] = path, ["field"] = "Sorok" };

        Assert.Equal("1", (await plugin.CallAsync("content.get", Field(P("ok.txt"))))!.GetValue<string>());
        var crash = await Assert.ThrowsAsync<PluginException>(() => plugin.CallAsync("content.get", Field(P("crash.txt"))));
        Assert.Contains("The plugin stopped", crash.Message, StringComparison.Ordinal);
        // the next call starts a fresh host
        Assert.Equal("1", (await plugin.CallAsync("content.get", Field(P("ok.txt"))))!.GetValue<string>());
        Assert.Equal(2, plugin.Starts);

        var hang = await Assert.ThrowsAsync<PluginException>(() => plugin.CallAsync("content.get", Field(P("hang.txt"))));
        Assert.Contains("did not respond", hang.Message, StringComparison.Ordinal);
        Assert.Equal("1", (await plugin.CallAsync("content.get", Field(P("ok.txt"))))!.GetValue<string>());

        // crashing again and again disables it
        for (var i = 0; i < PluginProcess.MaxRestarts && !plugin.IsDisabled; i++)
            await Assert.ThrowsAsync<PluginException>(() => plugin.CallAsync("content.get", Field(P("crash.txt"))));
        Assert.True(plugin.IsDisabled);
        await Assert.ThrowsAsync<PluginException>(() => plugin.CallAsync("content.get", Field(P("ok.txt"))));
        Assert.True(crashes >= 2);
    }
}
