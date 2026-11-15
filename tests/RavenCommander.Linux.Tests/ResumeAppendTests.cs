using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Linux.Tests;

/// <summary>The local provider without in-place append: resume and append rewrite the target.</summary>
internal sealed class NoAppendProvider(LocalFileSystemProvider inner) : IFileSystemProvider
{
    public ProviderId Id => inner.Id;
    public ProviderCapabilities GetCapabilities(Location location) => inner.GetCapabilities(location);
    public IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory, CancellationToken cancellationToken) => inner.ListAsync(directory, cancellationToken);
    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) => inner.StatAsync(parent, name, cancellationToken);
    public Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken) => inner.OpenReadAsync(parent, name, cancellationToken);
    public Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken) => inner.BeginWriteAsync(parent, name, options, cancellationToken);
    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken) => inner.MkdirAsync(parent, name, cancellationToken);
    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) =>
        inner.RenameAsync(sourceParent, sourceName, targetParent, targetName, overwrite, cancellationToken);
    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken) => inner.DeleteAsync(parent, name, cancellationToken);
    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) =>
        inner.MakeLinkAsync(parent, name, kind, target, cancellationToken);
    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) => inner.SetMetadataAsync(parent, name, change, cancellationToken);
    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => inner.GetSpaceAsync(location, cancellationToken);
    public IDirectoryWatch? Watch(Location directory) => inner.Watch(directory);
}

public sealed class ResumeAppendTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-resume-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);
    private static FileRef Ref(string path) => new(L(Path.GetDirectoryName(path)!), FileName.FromString(Path.GetFileName(path)));

    private static async Task<OperationReport> Run(bool inPlace, OperationPlan plan, ConflictChoice answer)
    {
        var providers = new ProviderRegistry();
        var local = new LocalFileSystemProvider();
        providers.Register(inPlace ? local : new NoAppendProvider(local));
        var ui = new ScriptedUi { OnConflict = _ => new ConflictDecision(answer) };
        var (job, report) = new FileOperations(providers).Enqueue(new JobEngine(), "t", plan, ui);
        var r = await report.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await job.Completion;
        return r;
    }

    [Theory, Requirement("F02")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resume_completes_a_partial_target_and_append_adds_the_source(bool inPlace)
    {
        var data = new byte[3 * 1024 * 1024 + 123];
        new Random(7).NextBytes(data);
        Directory.CreateDirectory(P("s"));
        Directory.CreateDirectory(P("d"));
        File.WriteAllBytes(P("s", "big.bin"), data);
        File.WriteAllBytes(P("d", "big.bin"), data[..(2 * 1024 * 1024 + 5)]); // an interrupted copy

        var report = await Run(inPlace, OperationPlan.Copy([Ref(P("s", "big.bin"))], L(P("d"))), ConflictChoice.Resume);
        Assert.Empty(report.Failures);
        Assert.Equal(data, File.ReadAllBytes(P("d", "big.bin")));

        // a partial file that is not the beginning of the source is refused and left alone
        var other = data[..1000].ToArray();
        other[^1] ^= 0xFF;
        File.WriteAllBytes(P("d", "big.bin"), other);
        report = await Run(inPlace, OperationPlan.Copy([Ref(P("s", "big.bin"))], L(P("d"))), ConflictChoice.Resume);
        Assert.Single(report.Failures);
        Assert.Equal(other, File.ReadAllBytes(P("d", "big.bin")));

        // a target as long as the source cannot be resumed
        File.WriteAllBytes(P("d", "big.bin"), data);
        report = await Run(inPlace, OperationPlan.Copy([Ref(P("s", "big.bin"))], L(P("d"))), ConflictChoice.Resume);
        Assert.Single(report.Failures);

        File.WriteAllText(P("s", "log.txt"), "új sor\n");
        File.WriteAllText(P("d", "log.txt"), "régi sor\n");
        report = await Run(inPlace, OperationPlan.Copy([Ref(P("s", "log.txt"))], L(P("d"))), ConflictChoice.Append);
        Assert.Empty(report.Failures);
        Assert.Equal("régi sor\núj sor\n", File.ReadAllText(P("d", "log.txt")));
    }
}
