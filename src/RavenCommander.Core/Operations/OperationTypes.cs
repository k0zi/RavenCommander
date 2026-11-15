using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Operations;

public enum OperationKind
{
    Copy,
    Move,
    Delete,
    Attributes,
}

/// <summary>
/// F05: a permission, owner and time change. Bits in <see cref="ModeSet"/> are set and bits in
/// <see cref="ModeClear"/> cleared on every item, so a recursive change keeps the other bits of
/// each file (e.g. directories keep their x bits). Null fields stay unchanged.
/// </summary>
public sealed record AttributeChange
{
    public uint ModeSet { get; init; }
    public uint ModeClear { get; init; }
    public uint? Uid { get; init; }
    public uint? Gid { get; init; }
    public DateTimeOffset? Modified { get; init; }
    public bool Recursive { get; init; }
    /// <summary>When false, a recursive mode change only touches files (owner and times still apply to directories).</summary>
    public bool ModeOnDirectories { get; init; } = true;
    /// <summary>Linux inode flags (chattr: a, i, A, d, ...) to set and to clear; links are skipped.</summary>
    public uint FlagsSet { get; init; }
    public uint FlagsClear { get; init; }

    public bool ChangesMode => (ModeSet | ModeClear) != 0;
    public bool ChangesFlags => (FlagsSet | FlagsClear) != 0;

    public uint Apply(uint mode) => ((mode & ~ModeClear) | ModeSet) & 0xFFF;
}

/// <summary>What to do when the target name already exists (F02).</summary>
public enum ConflictChoice
{
    Overwrite,
    Skip,
    /// <summary>Overwrite only when the existing target is older than the source.</summary>
    OverwriteOlder,
    /// <summary>Overwrite only when the size differs.</summary>
    OverwriteDifferentSize,
    /// <summary>Keep both: the new item gets a free name ("name (2).ext").</summary>
    RenameNew,
    Cancel,
    /// <summary>
    /// Continue an interrupted copy: the target is shorter and holds the beginning of the source; only the
    /// rest is written (its end is checked against the source first).
    /// </summary>
    Resume,
    /// <summary>The source is written after the end of the existing target.</summary>
    Append,
}

public sealed record ConflictInfo(OperationKind Kind, FileRef Source, FileEntry SourceEntry, FileRef Target, FileEntry TargetEntry)
{
    /// <summary>A file meets a directory (or the other way round).</summary>
    public bool KindMismatch => (SourceEntry.Kind == FileKind.Directory) != (TargetEntry.Kind == FileKind.Directory);
}

public sealed record ConflictDecision(ConflictChoice Choice, bool ApplyToAll = false);

public enum ErrorChoice
{
    Retry,
    Skip,
    SkipAll,
    Abort,
}

/// <summary>Answer when an item cannot be moved to the trash (other volume, no trash): delete it for good or keep it.</summary>
public sealed record TrashFallbackDecision(bool DeletePermanently, bool ApplyToAll = false);

/// <summary>
/// The user's side of a running operation. Called from the job's thread; implementations marshal
/// to the UI themselves. Without an implementation conflicts are skipped and errors are recorded.
/// </summary>
public interface IOperationUi
{
    Task<ConflictDecision> ResolveConflictAsync(ConflictInfo conflict, CancellationToken cancellationToken);
    Task<ErrorChoice> ResolveErrorAsync(FileRef item, FileSystemException error, CancellationToken cancellationToken);
    Task<TrashFallbackDecision> TrashUnavailableAsync(FileRef item, FileSystemException error, CancellationToken cancellationToken);
}

/// <summary>Moves items to a trash can (F04); implemented by the platform layer.</summary>
public interface ITrash
{
    /// <summary>Throws <see cref="FileSystemException"/> (e.g. <see cref="FileSystemError.CrossDevice"/>) when the item cannot be trashed.</summary>
    Task TrashAsync(FileRef item, CancellationToken cancellationToken);
}

public sealed record OperationOptions
{
    public static readonly OperationOptions Default = new();

    /// <summary>Preset answer for every conflict; null asks the user.</summary>
    public ConflictChoice? Conflicts { get; init; }
    public bool PreserveMode { get; init; } = true;
    public bool PreserveTimes { get; init; } = true;
    /// <summary>Copy extended attributes and POSIX ACLs (not the SELinux label, which the target's policy sets).</summary>
    public bool PreserveExtendedAttributes { get; init; } = true;
    /// <summary>Files that are hard links of each other in the source are linked the same way in the target.</summary>
    public bool PreserveHardLinks { get; init; } = true;
    /// <summary>The holes of a sparse source stay holes in the target (zero blocks are skipped, not written).</summary>
    public bool KeepSparse { get; init; } = true;
    /// <summary>Delete: move to the trash instead of deleting.</summary>
    public bool UseTrash { get; init; }
    /// <summary>
    /// Resuming an interrupted operation (F03): sources that no longer exist were already processed and
    /// are skipped silently; an existing target file with the source's size and time is taken as done.
    /// </summary>
    public bool Resume { get; init; }
}

/// <summary>
/// An operation as decided when the user confirmed it: the sources are fixed at that moment and
/// do not follow later changes of the panel's selection.
/// </summary>
public sealed record OperationPlan
{
    public required OperationKind Kind { get; init; }
    public required IReadOnlyList<FileRef> Sources { get; init; }
    /// <summary>Target directory of copy and move.</summary>
    public Location? TargetDirectory { get; init; }
    /// <summary>New name for a single source (copy as / rename).</summary>
    public FileName? TargetName { get; init; }
    /// <summary>Name mask applied to every top-level source (e.g. "*.bak"); ignored when <see cref="TargetName"/> is set.</summary>
    public string? NameMask { get; init; }
    public OperationOptions Options { get; init; } = OperationOptions.Default;
    /// <summary>The change of an <see cref="OperationKind.Attributes"/> plan.</summary>
    public AttributeChange? Attributes { get; init; }

    public static OperationPlan ChangeAttributes(IReadOnlyList<FileRef> sources, AttributeChange change) =>
        new() { Kind = OperationKind.Attributes, Sources = sources, Attributes = change };

    public static OperationPlan Copy(IReadOnlyList<FileRef> sources, Location target, OperationOptions? options = null) =>
        new() { Kind = OperationKind.Copy, Sources = sources, TargetDirectory = target, Options = options ?? OperationOptions.Default };

    public static OperationPlan Move(IReadOnlyList<FileRef> sources, Location target, OperationOptions? options = null) =>
        new() { Kind = OperationKind.Move, Sources = sources, TargetDirectory = target, Options = options ?? OperationOptions.Default };

    public static OperationPlan Rename(FileRef source, FileName newName) =>
        new() { Kind = OperationKind.Move, Sources = [source], TargetDirectory = source.Parent, TargetName = newName };

    public static OperationPlan Delete(IReadOnlyList<FileRef> sources, bool useTrash, OperationOptions? options = null) =>
        new() { Kind = OperationKind.Delete, Sources = sources, Options = (options ?? OperationOptions.Default) with { UseTrash = useTrash } };
}

public sealed record OperationFailure(FileRef Item, FileSystemError Error, string Message);

/// <summary>Per-item outcome of an operation: what failed, what was skipped, and warnings (e.g. metadata not preserved).</summary>
public sealed class OperationReport
{
    private readonly List<OperationFailure> _failures = [];
    private readonly List<FileRef> _skipped = [];
    private readonly List<string> _warnings = [];

    public IReadOnlyList<OperationFailure> Failures => _failures;
    public IReadOnlyList<FileRef> Skipped => _skipped;
    public IReadOnlyList<string> Warnings => _warnings;
    /// <summary>Top-level sources that were fully processed.</summary>
    public IReadOnlyList<FileRef> Completed => _completed;
    private readonly List<FileRef> _completed = [];

    public int ProcessedItems { get; internal set; }
    public long ProcessedBytes { get; internal set; }

    public bool HasProblems => _failures.Count > 0;

    internal void Fail(FileRef item, FileSystemError error, string message)
    {
        lock (_failures)
            _failures.Add(new OperationFailure(item, error, message));
    }

    internal void Skip(FileRef item)
    {
        lock (_skipped)
            _skipped.Add(item);
    }

    internal void Warn(string message)
    {
        lock (_warnings)
            _warnings.Add(message);
    }

    internal void Complete(FileRef item)
    {
        lock (_completed)
            _completed.Add(item);
    }
}
