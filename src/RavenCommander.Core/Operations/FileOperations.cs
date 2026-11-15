using RavenCommander.Core.Localization;
using System.Buffers;
using System.Globalization;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Operations;

/// <summary>Recursive size of a directory tree (symbolic links are not followed).</summary>
public sealed record TreeSize(long Bytes, int Files, int Directories);

/// <summary>
/// Executes copy, move and delete plans on any providers (F01–F04).
/// <list type="bullet">
/// <item>The source tree is scanned before anything is written, so the work is fixed and a target inside the source cannot recurse.</item>
/// <item>File data goes through <see cref="IFileSystemProvider.BeginWriteAsync"/>: the target appears only after a successful commit; a cancelled or failed copy leaves no partial target.</item>
/// <item>A move is a rename on the same provider; across volumes it is copy-then-delete, and a source is deleted only after its copy committed.</item>
/// <item>Errors are per item: the operation continues and the report lists every failure.</item>
/// </list>
/// </summary>
[Requirement("F01"), Requirement("F02"), Requirement("F03"), Requirement("F04")]
public sealed class FileOperations
{
    public const int BufferSize = 1 << 20;
    /// <summary>Hole detection granularity of sparse copies (a common file system block multiple).</summary>
    public const int SparseBlock = 64 * 1024;

    private readonly ProviderRegistry _providers;
    private readonly ITrash? _trash;

    public FileOperations(ProviderRegistry providers, ITrash? trash = null)
    {
        _providers = providers;
        _trash = trash;
    }

    public bool SupportsTrash => _trash != null;

    /// <summary>F03: shared transfer speed limit of all copies (0 = unlimited); may change while jobs run.</summary>
    public TransferRateLimiter RateLimiter { get; } = new();

    /// <summary>Queues the plan as a job; the second task completes with the report when the job ends.</summary>
    public (Job Job, Task<OperationReport> Report) Enqueue(JobEngine engine, string title, OperationPlan plan, IOperationUi? ui = null)
    {
        var done = new TaskCompletionSource<OperationReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var report = new OperationReport();
        var job = engine.Enqueue(title, async ctx =>
        {
            await ExecuteAsync(plan, ctx, ui, report).ConfigureAwait(false);
            return report.HasProblems
                ? new JobOutcome(true, [.. report.Failures.Select(f => f.Message)])
                : JobOutcome.Success;
        });
        // also covers jobs cancelled before they started
        _ = job.Completion.ContinueWith(_ => done.TrySetResult(report), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return (job, done.Task);
    }

    public Task ExecuteAsync(OperationPlan plan, JobContext job, IOperationUi? ui, OperationReport report) =>
        new Run(this, plan, job, ui, report).ExecuteAsync();

    /// <summary>
    /// Creates a directory path relative to <paramref name="parent"/> ("a/b/c" creates every level);
    /// existing directories on the way are accepted. Returns the first segment's name.
    /// </summary>
    [Requirement("F01")]
    public async Task<FileName> CreateDirectoriesAsync(Location parent, string relativePath, CancellationToken cancellationToken)
    {
        var parts = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        if (parts.Count == 0)
            throw new ArgumentException(Loc.T("Empty directory name."), nameof(relativePath));
        if (parts.Contains(".."))
            throw new ArgumentException(Loc.T("“..” cannot be used in a new directory name."), nameof(relativePath));
        var provider = _providers.Get(parent);
        var current = parent;
        foreach (var part in parts)
        {
            var name = FileName.FromString(part);
            try
            {
                await provider.MkdirAsync(current, name, cancellationToken).ConfigureAwait(false);
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.AlreadyExists && part != parts[^1])
            {
                var existing = await provider.StatAsync(current, name, cancellationToken).ConfigureAwait(false);
                if (!existing.IsDirectoryLike)
                    throw;
            }
            current = current.Child(name);
        }
        return FileName.FromString(parts[0]);
    }

    /// <summary>Total size of a file or directory tree (P08: directory size on demand).</summary>
    [Requirement("P08")]
    public async Task<TreeSize> MeasureAsync(Location directory, CancellationToken cancellationToken)
    {
        var provider = _providers.Get(directory);
        long bytes = 0;
        int files = 0, dirs = 0;
        var pending = new Stack<Location>();
        pending.Push(directory);
        while (pending.TryPop(out var dir))
        {
            try
            {
                await foreach (var batch in provider.ListAsync(dir, cancellationToken).ConfigureAwait(false))
                {
                    foreach (var e in batch)
                    {
                        if (e.Kind == FileKind.Directory)
                        {
                            dirs++;
                            pending.Push(dir.Child(e.Name));
                        }
                        else
                        {
                            files++;
                            if (e.Kind == FileKind.File)
                                bytes += e.Size;
                        }
                    }
                }
            }
            catch (FileSystemException) when (dir != directory)
            {
                // unreadable subdirectory: count what is readable
            }
        }
        return new TreeSize(bytes, files, dirs);
    }

    /// <summary>A scanned source entry with its subtree.</summary>
    private sealed class Node(FileRef reference, FileEntry entry)
    {
        public FileRef Ref { get; } = reference;
        public FileEntry Entry { get; } = entry;
        public List<Node> Children { get; } = [];
        public FileSystemException? ListError { get; set; }
        public bool IsDirectory => Entry.Kind == FileKind.Directory;

        public int Count => 1 + Children.Sum(c => c.Count);
        public long Bytes => (Entry.Kind == FileKind.File ? Entry.Size : 0) + Children.Sum(c => c.Bytes);
    }

    /// <param name="AlreadyDone">Resume: the target already holds this file (same size and time); nothing to copy.</param>
    /// <param name="AppendAt">Resume/append (F02): write into the existing target, skipping this many source bytes.</param>
    private readonly record struct Target(bool Proceed, FileName Name, bool Overwrite, FileEntry? Existing, bool AlreadyDone = false, long? AppendAt = null, bool Resume = false);

    /// <summary>Resume checks this many bytes before the end of the partial target against the source.</summary>
    public const int ResumeCheckBytes = 1 << 20;

    private sealed class Run
    {
        private readonly FileOperations _ops;
        private readonly OperationPlan _plan;
        private readonly JobContext _job;
        private readonly IOperationUi? _ui;
        private readonly OperationReport _report;
        private ConflictChoice? _conflictForAll;
        private bool? _trashFallbackForAll;
        private bool _skipAllErrors;
        private long _totalBytes;
        private long _doneBytes;
        private int _totalItems;
        private int _doneItems;
        private long _lastReport;
        private string? _current;
        /// <summary>F05: first target of each multiply linked source file, so its other names become hard links too.</summary>
        private readonly Dictionary<FileIdentity, (Location Parent, FileName Name)> _linkTargets = [];

        public Run(FileOperations ops, OperationPlan plan, JobContext job, IOperationUi? ui, OperationReport report)
        {
            _ops = ops;
            _plan = plan;
            _job = job;
            _ui = ui;
            _report = report;
            _conflictForAll = plan.Options.Conflicts;
        }

        private CancellationToken Ct => _job.CancellationToken;

        public async Task ExecuteAsync()
        {
            try
            {
                switch (_plan.Kind)
                {
                    case OperationKind.Copy:
                        await CopyAllAsync().ConfigureAwait(false);
                        break;
                    case OperationKind.Move:
                        await MoveAllAsync().ConfigureAwait(false);
                        break;
                    case OperationKind.Delete:
                        await DeleteAllAsync().ConfigureAwait(false);
                        break;
                    case OperationKind.Attributes:
                        await AttributesAllAsync().ConfigureAwait(false);
                        break;
                }
            }
            catch (FileSystemException ex) when (_plan.Sources.Count > 0)
            {
                // a failure outside any single item must not end the job without a report
                Fail(_plan.Sources[0], ex.Error, ex.Message);
            }
            finally
            {
                await FlushBatchesAsync().ConfigureAwait(false);
                _report.ProcessedItems = _doneItems;
                _report.ProcessedBytes = _doneBytes;
                Report(force: true);
            }
        }

        /// <summary>Applies the collected writes of batching providers (archives), even after a cancel or failure.</summary>
        private async Task FlushBatchesAsync()
        {
            var places = new List<Location>();
            if (_plan.TargetDirectory is { } target && _plan.Kind is OperationKind.Copy or OperationKind.Move)
                places.Add(target);
            if (_plan.Kind is OperationKind.Move or OperationKind.Delete or OperationKind.Attributes)
                places.AddRange(_plan.Sources.Select(s => s.Parent));
            foreach (var place in places.Distinct())
            {
                if (_ops._providers.Get(place) is not IBatchingProvider batching)
                    continue;
                try
                {
                    await batching.FlushAsync(place, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is FileSystemException or IOException or InvalidDataException)
                {
                    _report.Fail(new FileRef(place, place.Name ?? FileName.FromString(Loc.T("archive"))), ex is FileSystemException f ? f.Error : FileSystemError.Io,
                        Loc.F("The archive cannot be written back: {0}", ex.Message));
                }
            }
        }

        // ---- copy ----

        private async Task CopyAllAsync()
        {
            var target = _plan.TargetDirectory ?? throw new InvalidOperationException("Copy needs a target directory.");
            var work = new List<Node>();
            foreach (var source in _plan.Sources)
            {
                await _job.CheckpointAsync().ConfigureAwait(false);
                if (!IsValidTarget(source, target))
                    continue;
                if (await StatSourceAsync(source).ConfigureAwait(false) is not { } entry)
                    continue;
                var node = await ScanAsync(source, entry).ConfigureAwait(false);
                work.Add(node);
                _totalItems += node.Count;
                _totalBytes += node.Bytes;
            }
            Report(force: true);
            foreach (var node in work)
            {
                var name = TargetNameFor(node.Ref);
                if (node.Ref.Parent == target && node.Ref.Name == name)
                {
                    Fail(node.Ref, FileSystemError.InvalidArgument, Loc.F("An item cannot be copied onto itself: {0}", node.Ref.DisplayPath));
                    SkipProgress(node);
                    continue;
                }
                if (await CopyNodeAsync(node, target, name, move: false).ConfigureAwait(false))
                    _report.Complete(node.Ref);
            }
        }

        private async Task<bool> CopyNodeAsync(Node node, Location targetParent, FileName name, bool move)
        {
            await _job.CheckpointAsync().ConfigureAwait(false);
            _current = node.Ref.DisplayPath;
            try
            {
                return node.Entry.Kind switch
                {
                    FileKind.Directory => await CopyDirectoryAsync(node, targetParent, name, move).ConfigureAwait(false),
                    FileKind.File => await CopyFileAsync(node, targetParent, name, move).ConfigureAwait(false),
                    FileKind.SymbolicLink => await CopyLinkAsync(node, targetParent, name, move).ConfigureAwait(false),
                    _ => Unsupported(node),
                };
            }
            catch (FileSystemException ex)
            {
                // e.g. the target could not even be checked (a lost connection): this item fails, the rest goes on
                Fail(node.Ref, ex.Error, ex.Message);
                return false;
            }
        }

        private bool Unsupported(Node node)
        {
            Fail(node.Ref, FileSystemError.NotSupported, Loc.F("Special files (device, FIFO, socket) cannot be copied: {0}", node.Ref.DisplayPath));
            SkipProgress(node);
            return false;
        }

        private async Task<bool> CopyDirectoryAsync(Node node, Location targetParent, FileName name, bool move)
        {
            var target = await ResolveTargetAsync(node, targetParent, name).ConfigureAwait(false);
            if (!target.Proceed)
            {
                SkipProgress(node);
                return false;
            }
            var dst = _ops._providers.Get(targetParent);
            if (target.Existing is null
                && !await AttemptAsync(node.Ref, () => dst.MkdirAsync(targetParent, target.Name, Ct)).ConfigureAwait(false))
            {
                SkipProgress(node);
                return false;
            }
            _doneItems++;
            var ok = true;
            if (node.ListError is { } listError)
            {
                Fail(node.Ref, listError.Error, listError.Message);
                ok = false;
            }
            var targetDir = targetParent.Child(target.Name);
            foreach (var child in node.Children)
                ok &= await CopyNodeAsync(child, targetDir, child.Ref.Name, move).ConfigureAwait(false);
            // after the children, so their creation does not touch the preserved times
            await PreserveAsync(node, targetParent, target.Name).ConfigureAwait(false);
            if (move && ok)
                ok = await DeleteSourceAsync(node.Ref).ConfigureAwait(false);
            Report();
            return ok;
        }

        private async Task<bool> CopyFileAsync(Node node, Location targetParent, FileName name, bool move)
        {
            var target = await ResolveTargetAsync(node, targetParent, name).ConfigureAwait(false);
            if (!target.Proceed)
            {
                SkipProgress(node);
                return false;
            }
            if (target.AlreadyDone)
            {
                _doneBytes += node.Entry.Size;
                _doneItems++;
                Report();
                return !move || await DeleteSourceAsync(node.Ref).ConfigureAwait(false);
            }
            if (target.AppendAt is null && await TryHardLinkAsync(node, targetParent, target).ConfigureAwait(false))
            {
                _doneBytes += node.Entry.Size;
                _doneItems++;
                Report();
                return !move || await DeleteSourceAsync(node.Ref).ConfigureAwait(false);
            }
            var src = _ops._providers.Get(node.Ref.Parent);
            var dst = _ops._providers.Get(targetParent);
            var startBytes = _doneBytes;
            var ok = await AttemptAsync(node.Ref, async () =>
            {
                _doneBytes = startBytes; // a retry starts over
                await CopyDataAsync(src, node, dst, targetParent, target).ConfigureAwait(false);
            }).ConfigureAwait(false);
            _doneBytes = startBytes + node.Entry.Size;
            _doneItems++;
            if (ok && _plan.Options.PreserveHardLinks && node.Entry is { LinkCount: > 1, Identity: { } identity })
                _linkTargets.TryAdd(identity, (targetParent, target.Name));
            if (ok)
            {
                await PreserveAsync(node, targetParent, target.Name).ConfigureAwait(false);
                if (move)
                    ok = await DeleteSourceAsync(node.Ref).ConfigureAwait(false);
            }
            Report();
            return ok;
        }

        /// <summary>
        /// F02 resume / append: the source (from <see cref="Target.AppendAt"/>) goes after the end of the existing
        /// target, in place when the backend can append, otherwise through a rewritten temporary file.
        /// </summary>
        private async Task AppendDataAsync(IFileSystemProvider src, Node node, IFileSystemProvider dst, Location targetParent, Target target)
        {
            // a retry looks at the target again: resume continues from where it is now, append refuses to write twice
            var now = await TryStatAsync(targetParent, target.Name).ConfigureAwait(false)
                ?? throw new FileSystemException(FileSystemError.NotFound, Loc.F("The target has disappeared: {0}", targetParent.Child(target.Name).DisplayPath));
            if (!target.Resume && now.Size != target.Existing!.Size)
                throw new FileSystemException(FileSystemError.InvalidArgument, Loc.F("The target changed in the meantime, not appending again: {0}", targetParent.Child(target.Name).DisplayPath));
            var skip = target.Resume ? now.Size : 0;
            if (target.Resume && skip >= node.Entry.Size)
                throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Cannot resume: the target is not shorter than the source: {0}", targetParent.Child(target.Name).DisplayPath));
            var existingSize = now.Size;
            var input = await src.OpenReadAsync(node.Ref.Parent, node.Ref.Name, Ct).ConfigureAwait(false);
            await using (input.ConfigureAwait(false))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try
                {
                    if (skip > 0)
                    {
                        // resume: the end of the partial target must match the source at the same place
                        var check = (int)Math.Min(ResumeCheckBytes, skip);
                        var expected = await ReadRangeAsync(input, skip - check, check, buffer).ConfigureAwait(false);
                        var existingStream = await dst.OpenReadAsync(targetParent, target.Name, Ct).ConfigureAwait(false);
                        byte[] actual;
                        await using (existingStream.ConfigureAwait(false))
                            actual = await ReadRangeAsync(existingStream, skip - check, check, buffer).ConfigureAwait(false);
                        if (!expected.AsSpan().SequenceEqual(actual))
                            throw new FileSystemException(FileSystemError.InvalidArgument,
                                Loc.F("Cannot resume: the partial target differs from the source: {0}", targetParent.Child(target.Name).DisplayPath));
                        _doneBytes += skip;
                        Report();
                    }

                    async Task CopyRestAsync(Stream output)
                    {
                        int n;
                        while ((n = await input.ReadAsync(buffer.AsMemory(0, _ops.RateLimiter.ChunkSize(BufferSize)), Ct).ConfigureAwait(false)) > 0)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, n), Ct).ConfigureAwait(false);
                            _doneBytes += n;
                            Report();
                            await _ops.RateLimiter.WaitAsync(n, Ct).ConfigureAwait(false);
                            await _job.CheckpointAsync().ConfigureAwait(false);
                        }
                    }

                    if (dst is IAppendProvider appender)
                    {
                        var output = await appender.OpenAppendAsync(targetParent, target.Name, Ct).ConfigureAwait(false);
                        await using (output.ConfigureAwait(false))
                        {
                            await CopyRestAsync(output).ConfigureAwait(false);
                            await output.FlushAsync(Ct).ConfigureAwait(false);
                        }
                        return;
                    }
                    // no in-place append: existing content + rest into a new file that replaces the target
                    var options = new WriteOptions { Overwrite = true, Mode = now.Mode, ExpectedLength = existingSize + node.Entry.Size - skip };
                    var session = await dst.BeginWriteAsync(targetParent, target.Name, options, Ct).ConfigureAwait(false);
                    await using (session.ConfigureAwait(false))
                    {
                        var old = await dst.OpenReadAsync(targetParent, target.Name, Ct).ConfigureAwait(false);
                        await using (old.ConfigureAwait(false))
                            await old.CopyToAsync(session.Stream, Ct).ConfigureAwait(false);
                        await CopyRestAsync(session.Stream).ConfigureAwait(false);
                        await session.CommitAsync(Ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }

        /// <summary>
        /// Reads <paramref name="count"/> bytes at <paramref name="offset"/>; a stream that cannot seek is read from
        /// its current position, which must not be past the offset (it is left right after the range).
        /// </summary>
        private async Task<byte[]> ReadRangeAsync(Stream stream, long offset, int count, byte[] buffer)
        {
            if (stream.CanSeek)
                stream.Seek(offset, SeekOrigin.Begin);
            else
            {
                var toSkip = offset;
                while (toSkip > 0)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, toSkip)), Ct).ConfigureAwait(false);
                    if (n == 0)
                        throw new FileSystemException(FileSystemError.Io, Loc.T("The file is shorter than expected."));
                    toSkip -= n;
                }
            }
            var result = new byte[count];
            var read = 0;
            while (read < count)
            {
                var n = await stream.ReadAsync(result.AsMemory(read), Ct).ConfigureAwait(false);
                if (n == 0)
                    throw new FileSystemException(FileSystemError.Io, Loc.T("The file is shorter than expected."));
                read += n;
            }
            return result;
        }

        private async Task CopyDataAsync(IFileSystemProvider src, Node node, IFileSystemProvider dst, Location targetParent, Target target)
        {
            if (target.AppendAt is not null)
            {
                await AppendDataAsync(src, node, dst, targetParent, target).ConfigureAwait(false);
                return;
            }
            // N01: server to server (FXP) when the backend can; otherwise, or when the servers refuse, streamed
            if (ReferenceEquals(src, dst) && src is IServerCopyProvider direct && direct.CanCopyDirect(node.Ref.Parent, targetParent))
            {
                try
                {
                    await direct.CopyDirectAsync(node.Ref.Parent, node.Ref.Name, targetParent, target.Name, target.Overwrite, Ct).ConfigureAwait(false);
                    _doneBytes += node.Entry.Size;
                    Report();
                    return;
                }
                catch (FileSystemException ex) when (ex.Error == FileSystemError.NotSupported)
                {
                }
            }
            var options = new WriteOptions
            {
                Overwrite = target.Overwrite,
                Mode = _plan.Options.PreserveMode ? node.Entry.Mode : null,
                ExpectedLength = node.Entry.Size,
            };
            var input = await src.OpenReadAsync(node.Ref.Parent, node.Ref.Name, Ct).ConfigureAwait(false);
            await using (input.ConfigureAwait(false))
            {
                var session = await dst.BeginWriteAsync(targetParent, target.Name, options, Ct).ConfigureAwait(false);
                await using (session.ConfigureAwait(false))
                {
                    var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    // F05: a sparse source keeps its holes: zero blocks are skipped by seeking, the length is set at the end
                    var sparse = _plan.Options.KeepSparse && node.Entry.IsSparse && session.Stream.CanSeek;
                    long length = 0;
                    try
                    {
                        int n;
                        while ((n = await input.ReadAsync(buffer.AsMemory(0, sparse ? SparseBlock : _ops.RateLimiter.ChunkSize(BufferSize)), Ct).ConfigureAwait(false)) > 0)
                        {
                            length += n;
                            if (sparse && buffer.AsSpan(0, n).IndexOfAnyExcept((byte)0) < 0)
                                session.Stream.Seek(n, SeekOrigin.Current);
                            else
                                await session.Stream.WriteAsync(buffer.AsMemory(0, n), Ct).ConfigureAwait(false);
                            _doneBytes += n;
                            Report();
                            await _ops.RateLimiter.WaitAsync(n, Ct).ConfigureAwait(false);
                            await _job.CheckpointAsync().ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                    if (sparse)
                        session.Stream.SetLength(length); // a trailing hole
                    // re-check right before replacing: the target may have appeared since the conflict check
                    await session.CommitAsync(Ct).ConfigureAwait(false);
                }
            }
        }

        private async Task<bool> CopyLinkAsync(Node node, Location targetParent, FileName name, bool move)
        {
            if (node.Entry.LinkTarget is not { } linkTarget)
            {
                Fail(node.Ref, FileSystemError.Io, Loc.F("Cannot read the link target: {0}", node.Ref.DisplayPath));
                SkipProgress(node);
                return false;
            }
            var target = await ResolveTargetAsync(node, targetParent, name).ConfigureAwait(false);
            if (!target.Proceed)
            {
                SkipProgress(node);
                return false;
            }
            var dst = _ops._providers.Get(targetParent);
            var ok = await AttemptAsync(node.Ref, async () =>
            {
                if (target.Overwrite && await TryStatAsync(targetParent, target.Name).ConfigureAwait(false) is not null)
                    await dst.DeleteAsync(targetParent, target.Name, Ct).ConfigureAwait(false);
                await dst.MakeLinkAsync(targetParent, target.Name, LinkKind.Symbolic, linkTarget, Ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            _doneItems++;
            if (ok && move)
                ok = await DeleteSourceAsync(node.Ref).ConfigureAwait(false);
            Report();
            return ok;
        }

        private async Task PreserveAsync(Node node, Location targetParent, FileName name)
        {
            if (_plan.Options.PreserveExtendedAttributes && node.Entry.Kind is FileKind.File or FileKind.Directory)
                await CopyExtendedAttributesAsync(node, targetParent, name).ConfigureAwait(false);
            var change = new MetadataChange
            {
                Mode = _plan.Options.PreserveMode ? node.Entry.Mode : null,
                Modified = _plan.Options.PreserveTimes ? node.Entry.Modified : null,
                Accessed = _plan.Options.PreserveTimes ? node.Entry.Accessed : null,
            };
            if (change.Mode is null && change.Modified is null)
                return;
            try
            {
                await _ops._providers.Get(targetParent).SetMetadataAsync(targetParent, name, change, Ct).ConfigureAwait(false);
            }
            catch (FileSystemException ex)
            {
                // the data arrived; only the attributes are partial (F05)
                _report.Warn(Loc.F("Attributes cannot be preserved: {0} ({1})", targetParent.Child(name).DisplayPath, ex.Message));
            }
        }

        /// <summary>
        /// A source file whose other name was already copied in this run becomes a hard link to that copy
        /// (on the same target provider). False when it has to be copied normally.
        /// </summary>
        private async Task<bool> TryHardLinkAsync(Node node, Location targetParent, Target target)
        {
            if (!_plan.Options.PreserveHardLinks || target.Overwrite || node.Entry is not { LinkCount: > 1, Identity: { } identity }
                || !_linkTargets.TryGetValue(identity, out var first) || first.Parent.Provider != targetParent.Provider)
                return false;
            var firstPath = first.Parent.Child(first.Name).ToPathBytes();
            try
            {
                await _ops._providers.Get(targetParent).MakeLinkAsync(targetParent, target.Name, LinkKind.Hard, firstPath, Ct).ConfigureAwait(false);
                return true;
            }
            catch (FileSystemException ex)
            {
                // e.g. another volume or no hard links there: a separate copy keeps the data
                _report.Warn(Loc.F("Cannot create hard link, making a separate copy: {0} ({1})", targetParent.Child(target.Name).DisplayPath, ex.Message));
                return false;
            }
        }

        /// <summary>Attribute names left to the target system (cp --preserve=xattr does the same).</summary>
        private static bool IsSkippedAttribute(string name) => name == "security.selinux";

        /// <summary>F05: xattrs and ACLs; what cannot be copied is a warning, the data is already there.</summary>
        private async Task CopyExtendedAttributesAsync(Node node, Location targetParent, FileName name)
        {
            if (_ops._providers.Get(node.Ref.Parent) is not IExtendedAttributeProvider src
                || _ops._providers.Get(targetParent) is not IExtendedAttributeProvider dst)
                return;
            IReadOnlyList<ExtendedAttribute> attributes;
            try
            {
                attributes = await src.GetExtendedAttributesAsync(node.Ref.Parent, node.Ref.Name, Ct).ConfigureAwait(false);
            }
            catch (FileSystemException)
            {
                return; // the source has none we can read
            }
            var failed = new List<string>();
            foreach (var attribute in attributes.Where(a => !IsSkippedAttribute(a.Name)))
            {
                try
                {
                    await dst.SetExtendedAttributeAsync(targetParent, name, attribute, Ct).ConfigureAwait(false);
                }
                catch (FileSystemException ex)
                {
                    failed.Add($"{attribute.Name}: {ex.Error}");
                }
            }
            if (failed.Count > 0)
                _report.Warn(Loc.F("Some extended attributes could not be copied: {0} ({1})", targetParent.Child(name).DisplayPath, string.Join(", ", failed)));
        }

        private Task<bool> DeleteSourceAsync(FileRef source) =>
            AttemptAsync(source, () => _ops._providers.Get(source.Parent).DeleteAsync(source.Parent, source.Name, Ct));

        // ---- move ----

        private async Task MoveAllAsync()
        {
            var target = _plan.TargetDirectory ?? throw new InvalidOperationException("Move needs a target directory.");
            _totalItems = _plan.Sources.Count;
            foreach (var source in _plan.Sources)
            {
                await _job.CheckpointAsync().ConfigureAwait(false);
                if (!IsValidTarget(source, target))
                    continue;
                var name = TargetNameFor(source);
                if (source.Parent == target && source.Name == name)
                {
                    _report.Skip(source);
                    continue;
                }
                if (await StatSourceAsync(source).ConfigureAwait(false) is not { } entry)
                    continue;
                if (await MoveEntryAsync(source, entry, target, name).ConfigureAwait(false))
                    _report.Complete(source);
            }
        }

        private async Task<bool> MoveEntryAsync(FileRef source, FileEntry entry, Location targetParent, FileName name)
        {
            await _job.CheckpointAsync().ConfigureAwait(false);
            _current = source.DisplayPath;
            var src = _ops._providers.Get(source.Parent);
            var dst = _ops._providers.Get(targetParent);
            if (ReferenceEquals(src, dst))
            {
                var renamed = await TryRenameAsync(source, entry, targetParent, name).ConfigureAwait(false);
                if (renamed is { } done)
                    return done;
            }
            // another volume or provider: copy, then delete what was copied
            var node = await ScanAsync(source, entry).ConfigureAwait(false);
            _totalItems += node.Count - 1;
            _totalBytes += node.Bytes;
            return await CopyNodeAsync(node, targetParent, name, move: true).ConfigureAwait(false);
        }

        /// <summary>Renames on the same provider. Null means "not possible here, copy instead".</summary>
        private async Task<bool?> TryRenameAsync(FileRef source, FileEntry entry, Location targetParent, FileName name)
        {
            var provider = _ops._providers.Get(source.Parent);
            var overwrite = false;
            while (true)
            {
                try
                {
                    await provider.RenameAsync(source.Parent, source.Name, targetParent, name, overwrite, Ct).ConfigureAwait(false);
                    _doneItems++;
                    Report();
                    return true;
                }
                catch (FileSystemException ex) when (ex.Error == FileSystemError.CrossDevice)
                {
                    return null;
                }
                catch (FileSystemException ex) when (ex.Error == FileSystemError.AlreadyExists && !overwrite)
                {
                    var target = await ResolveTargetAsync(new Node(source, entry), targetParent, name).ConfigureAwait(false);
                    if (!target.Proceed)
                    {
                        _doneItems++;
                        return false;
                    }
                    if (target.Existing is { } existing && !target.Overwrite)
                        return await MergeDirectoryAsync(source, targetParent.Child(target.Name), existing).ConfigureAwait(false);
                    name = target.Name;
                    overwrite = target.Overwrite;
                }
                catch (FileSystemException ex)
                {
                    var choice = await DecideErrorAsync(source, ex).ConfigureAwait(false);
                    if (choice == ErrorChoice.Retry)
                        continue;
                    Fail(source, ex.Error, ex.Message);
                    _doneItems++;
                    return false;
                }
            }
        }

        /// <summary>Moves the children of a directory into an existing directory of the same name, then removes the emptied source.</summary>
        private async Task<bool> MergeDirectoryAsync(FileRef source, Location targetDir, FileEntry existing)
        {
            var provider = _ops._providers.Get(source.Parent);
            var children = new List<FileEntry>();
            try
            {
                await foreach (var batch in provider.ListAsync(source.AsLocation(), Ct).ConfigureAwait(false))
                    children.AddRange(batch);
            }
            catch (FileSystemException ex)
            {
                Fail(source, ex.Error, ex.Message);
                return false;
            }
            _totalItems += children.Count;
            var ok = true;
            foreach (var child in children)
                ok &= await MoveEntryAsync(new FileRef(source.AsLocation(), child.Name, child.Identity), child, targetDir, child.Name).ConfigureAwait(false);
            _doneItems++;
            return ok && await DeleteSourceAsync(source).ConfigureAwait(false);
        }

        // ---- delete ----

        private async Task DeleteAllAsync()
        {
            _totalItems = _plan.Sources.Count;
            foreach (var source in _plan.Sources)
            {
                await _job.CheckpointAsync().ConfigureAwait(false);
                _current = source.DisplayPath;
                if (await StatSourceAsync(source).ConfigureAwait(false) is not { } entry)
                    continue;
                if (_plan.Options.UseTrash && _ops._trash is { } trash)
                {
                    var trashed = await TryTrashAsync(trash, source).ConfigureAwait(false);
                    if (trashed is { } t)
                    {
                        _doneItems++;
                        if (t)
                            _report.Complete(source);
                        Report();
                        continue;
                    }
                }
                var node = await ScanAsync(source, entry).ConfigureAwait(false);
                _totalItems += node.Count - 1;
                if (await DeleteNodeAsync(node).ConfigureAwait(false))
                    _report.Complete(source);
            }
        }

        /// <summary>True: trashed; false: skipped or failed; null: delete permanently instead.</summary>
        private async Task<bool?> TryTrashAsync(ITrash trash, FileRef source)
        {
            while (true)
            {
                try
                {
                    await trash.TrashAsync(source, Ct).ConfigureAwait(false);
                    return true;
                }
                catch (FileSystemException ex) when (ex.Error is FileSystemError.CrossDevice or FileSystemError.NotSupported)
                {
                    var permanently = _trashFallbackForAll;
                    if (permanently is null)
                    {
                        if (_ui is null)
                        {
                            permanently = false;
                        }
                        else
                        {
                            var d = await _job.AwaitDecisionAsync(ct => _ui.TrashUnavailableAsync(source, ex, ct)).ConfigureAwait(false);
                            permanently = d.DeletePermanently;
                            if (d.ApplyToAll)
                                _trashFallbackForAll = d.DeletePermanently;
                        }
                    }
                    if (permanently == true)
                        return null;
                    _report.Skip(source);
                    return false;
                }
                catch (FileSystemException ex)
                {
                    if (await DecideErrorAsync(source, ex).ConfigureAwait(false) == ErrorChoice.Retry)
                        continue;
                    Fail(source, ex.Error, ex.Message);
                    return false;
                }
            }
        }

        private async Task<bool> DeleteNodeAsync(Node node)
        {
            await _job.CheckpointAsync().ConfigureAwait(false);
            _current = node.Ref.DisplayPath;
            if (node.IsDirectory)
            {
                if (node.ListError is { } listError)
                {
                    Fail(node.Ref, listError.Error, listError.Message);
                    _doneItems += node.Count;
                    return false;
                }
                var ok = true;
                foreach (var child in node.Children)
                    ok &= await DeleteNodeAsync(child).ConfigureAwait(false);
                if (!ok)
                {
                    _doneItems++;
                    return false; // the directory still holds what could not be deleted
                }
            }
            var deleted = await DeleteSourceAsync(node.Ref).ConfigureAwait(false);
            _doneItems++;
            Report();
            return deleted;
        }

        // ---- attributes ----

        private async Task AttributesAllAsync()
        {
            var change = _plan.Attributes ?? throw new InvalidOperationException("Attribute plan without a change.");
            var work = new List<Node>();
            foreach (var source in _plan.Sources)
            {
                await _job.CheckpointAsync().ConfigureAwait(false);
                if (await StatSourceAsync(source).ConfigureAwait(false) is not { } entry)
                    continue;
                var node = change.Recursive ? await ScanAsync(source, entry).ConfigureAwait(false) : new Node(source, entry);
                work.Add(node);
                _totalItems += node.Count;
            }
            foreach (var node in work)
                if (await ChangeNodeAsync(node, change, top: true).ConfigureAwait(false))
                    _report.Complete(node.Ref);
        }

        private async Task<bool> ChangeNodeAsync(Node node, AttributeChange change, bool top)
        {
            await _job.CheckpointAsync().ConfigureAwait(false);
            _current = node.Ref.DisplayPath;
            var ok = true;
            if (node.ListError is { } listError)
            {
                Fail(node.Ref, listError.Error, listError.Message);
                ok = false;
            }
            // children first: clearing x or r on a directory must not lock us out of it
            foreach (var child in node.Children)
                ok &= await ChangeNodeAsync(child, change, top: false).ConfigureAwait(false);
            var e = node.Entry;
            var isLink = e.Kind == FileKind.SymbolicLink;
            var modeApplies = change.ChangesMode && !isLink && (top || change.ModeOnDirectories || !node.IsDirectory);
            var newMode = modeApplies ? change.Apply(e.Mode) : e.Mode;
            var metadata = new MetadataChange
            {
                Mode = newMode != e.Mode ? newMode : null,
                Uid = change.Uid is { } u && u != e.Uid ? u : null,
                Gid = change.Gid is { } g && g != e.Gid ? g : null,
                Modified = change.Modified,
                InodeFlagsSet = isLink ? 0 : change.FlagsSet,
                InodeFlagsClear = isLink ? 0 : change.FlagsClear,
            };
            if (metadata.Mode != null || metadata.Uid != null || metadata.Gid != null || metadata.Modified != null
                || (metadata.InodeFlagsSet | metadata.InodeFlagsClear) != 0)
            {
                var provider = _ops._providers.Get(node.Ref.Parent);
                ok &= await AttemptAsync(node.Ref, () => provider.SetMetadataAsync(node.Ref.Parent, node.Ref.Name, metadata, Ct)).ConfigureAwait(false);
            }
            _doneItems++;
            Report();
            return ok;
        }

        // ---- shared ----

        private bool IsValidTarget(FileRef source, Location target)
        {
            if (!target.IsSameOrDescendantOf(source.AsLocation()))
                return true;
            Fail(source, FileSystemError.InvalidArgument,
                Loc.F("A directory cannot be copied or moved into itself or its own subdirectory: {0}", source.DisplayPath));
            return false;
        }

        private FileName TargetNameFor(FileRef source) =>
            _plan.TargetName ?? (_plan.NameMask is { } mask ? TargetNameMask.Apply(mask, source.Name) : source.Name);

        private async Task<FileEntry?> StatSourceAsync(FileRef source)
        {
            while (true)
            {
                try
                {
                    return await _ops._providers.Get(source.Parent).StatAsync(source.Parent, source.Name, Ct).ConfigureAwait(false);
                }
                catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound && _plan.Options.Resume)
                {
                    _report.Complete(source); // processed before the interruption
                    return null;
                }
                catch (FileSystemException ex)
                {
                    if (await DecideErrorAsync(source, ex).ConfigureAwait(false) == ErrorChoice.Retry)
                        continue;
                    Fail(source, ex.Error, ex.Message);
                    return null;
                }
            }
        }

        private async Task<FileEntry?> TryStatAsync(Location parent, FileName name)
        {
            try
            {
                return await _ops._providers.Get(parent).StatAsync(parent, name, Ct).ConfigureAwait(false);
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
            {
                return null;
            }
        }

        private async Task<Node> ScanAsync(FileRef reference, FileEntry entry)
        {
            var node = new Node(reference, entry);
            if (!node.IsDirectory)
                return node;
            var location = reference.AsLocation();
            var provider = _ops._providers.Get(location);
            var entries = new List<FileEntry>();
            try
            {
                await foreach (var batch in provider.ListAsync(location, Ct).ConfigureAwait(false))
                    entries.AddRange(batch);
            }
            catch (FileSystemException ex)
            {
                node.ListError = ex;
            }
            foreach (var child in entries)
                node.Children.Add(await ScanAsync(new FileRef(location, child.Name, child.Identity), child).ConfigureAwait(false));
            return node;
        }

        /// <summary>Decides what happens with an existing target name: proceed (possibly renamed or overwriting), merge directories, or skip.</summary>
        private async Task<Target> ResolveTargetAsync(Node node, Location targetParent, FileName name)
        {
            var existing = await TryStatAsync(targetParent, name).ConfigureAwait(false);
            if (existing is null)
                return new Target(true, name, false, null);
            if (node.Entry.Identity is { } id && existing.Identity == id)
            {
                Fail(node.Ref, FileSystemError.InvalidArgument, Loc.F("Source and target are the same: {0}", node.Ref.DisplayPath));
                return default;
            }
            if (node.IsDirectory && existing.IsDirectoryLike)
                return new Target(true, name, false, existing); // directories merge
            if (_plan.Options.Resume && node.Entry.Kind == FileKind.File && existing.Kind == FileKind.File
                && existing.Size == node.Entry.Size
                && Math.Abs((existing.Modified - node.Entry.Modified).TotalSeconds) < 1)
                return new Target(true, name, true, existing, AlreadyDone: true);

            var targetRef = new FileRef(targetParent, name, existing.Identity);
            var choice = await DecideConflictAsync(new ConflictInfo(_plan.Kind, node.Ref, node.Entry, targetRef, existing)).ConfigureAwait(false);
            switch (choice)
            {
                case ConflictChoice.Overwrite:
                    break;
                case ConflictChoice.OverwriteOlder when existing.Modified < node.Entry.Modified:
                    break;
                case ConflictChoice.OverwriteDifferentSize when existing.Size != node.Entry.Size:
                    break;
                case ConflictChoice.RenameNew:
                    return new Target(true, await FreeNameAsync(targetParent, name).ConfigureAwait(false), false, null);
                case ConflictChoice.Resume or ConflictChoice.Append when node.Entry.Kind == FileKind.File && existing.Kind == FileKind.File:
                    if (choice == ConflictChoice.Append)
                        return new Target(true, name, true, existing, AppendAt: 0);
                    if (existing.Size >= node.Entry.Size)
                    {
                        Fail(node.Ref, FileSystemError.AlreadyExists, Loc.F("Cannot resume: the target is not shorter than the source: {0}", targetRef.DisplayPath));
                        return default;
                    }
                    return new Target(true, name, true, existing, AppendAt: existing.Size, Resume: true);
                case ConflictChoice.Resume or ConflictChoice.Append:
                    Fail(node.Ref, FileSystemError.IsADirectory, Loc.F("Only files can be resumed or appended: {0}", targetRef.DisplayPath));
                    return default;
                default:
                    _report.Skip(node.Ref);
                    return default;
            }
            if (existing.Kind == FileKind.Directory || node.IsDirectory)
            {
                Fail(node.Ref, FileSystemError.IsADirectory,
                    Loc.F("A file and a directory cannot overwrite each other: {0}", targetRef.DisplayPath));
                return default;
            }
            return new Target(true, name, true, existing);
        }

        private async Task<ConflictChoice> DecideConflictAsync(ConflictInfo conflict)
        {
            if (_conflictForAll is { } preset)
                return preset;
            if (_ui is null)
                return ConflictChoice.Skip;
            var decision = await _job.AwaitDecisionAsync(ct => _ui.ResolveConflictAsync(conflict, ct)).ConfigureAwait(false);
            if (decision.Choice == ConflictChoice.Cancel)
                _job.Abort();
            if (decision.ApplyToAll)
                _conflictForAll = decision.Choice;
            return decision.Choice;
        }

        private async Task<ErrorChoice> DecideErrorAsync(FileRef item, FileSystemException error)
        {
            if (_skipAllErrors || _ui is null)
                return ErrorChoice.Skip;
            var choice = await _job.AwaitDecisionAsync(ct => _ui.ResolveErrorAsync(item, error, ct)).ConfigureAwait(false);
            switch (choice)
            {
                case ErrorChoice.Abort:
                    _job.Abort();
                    break;
                case ErrorChoice.SkipAll:
                    _skipAllErrors = true;
                    break;
            }
            return choice;
        }

        /// <summary>Runs one step with the user's retry / skip / abort choice on failure.</summary>
        private async Task<bool> AttemptAsync(FileRef item, Func<Task> action)
        {
            while (true)
            {
                FileSystemException error;
                try
                {
                    await action().ConfigureAwait(false);
                    return true;
                }
                catch (FileSystemException ex)
                {
                    error = ex;
                }
                catch (IOException ex)
                {
                    error = new FileSystemException(ClassifyIo(ex), ex.Message, ex.HResult, ex);
                }
                if (await DecideErrorAsync(item, error).ConfigureAwait(false) == ErrorChoice.Retry)
                    continue;
                Fail(item, error.Error, error.Message);
                return false;
            }
        }

        /// <summary>On Linux, .NET puts the errno into an IOException's HResult (ENOSPC 28, EDQUOT 122).</summary>
        private static FileSystemError ClassifyIo(IOException ex) => ex.HResult switch
        {
            28 or 122 => FileSystemError.NoSpace,
            30 => FileSystemError.ReadOnly,
            _ => FileSystemError.Io,
        };

        private async Task<FileName> FreeNameAsync(Location parent, FileName name)
        {
            var bytes = name.Bytes;
            var dot = bytes.LastIndexOf((byte)'.');
            if (dot <= 0)
                dot = bytes.Length;
            for (var i = 2; ; i++)
            {
                var suffix = System.Text.Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $" ({i})"));
                var candidate = FileName.FromBytes([.. name.Bytes[..dot], .. suffix, .. name.Bytes[dot..]]);
                if (await TryStatAsync(parent, candidate).ConfigureAwait(false) is null)
                    return candidate;
            }
        }

        private void Fail(FileRef item, FileSystemError error, string message) => _report.Fail(item, error, message);

        private void SkipProgress(Node node)
        {
            _doneItems += node.Count;
            _doneBytes += node.Bytes;
            Report();
        }

        private void Report(bool force = false)
        {
            var now = Environment.TickCount64;
            if (!force && now - _lastReport < 100)
                return;
            _lastReport = now;
            _job.Report(new JobProgress(_doneBytes, Math.Max(_totalBytes, _doneBytes), _doneItems, Math.Max(_totalItems, _doneItems), _current));
        }
    }
}
