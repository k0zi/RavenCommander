using RavenCommander.Core.Localization;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Search;

namespace RavenCommander.Core.Sync;

public enum SyncDirection
{
    LeftToRight,
    RightToLeft,
    Both,
}

public enum SyncAction
{
    /// <summary>Equal: nothing to do.</summary>
    None,
    CopyToRight,
    CopyToLeft,
    DeleteRight,
    DeleteLeft,
    /// <summary>Both changed, or the target is newer: the user decides.</summary>
    Conflict,
    /// <summary>Excluded, or left out by the user.</summary>
    Skip,
}

/// <summary>S06: what and how to synchronise (a saved profile is this plus the two locations).</summary>
public sealed record SyncOptions
{
    public SyncDirection Direction { get; init; } = SyncDirection.Both;
    public bool Recursive { get; init; } = true;
    public int? MaxDepth { get; init; }
    /// <summary>Files taken into account (with "|" exclusions); directories always.</summary>
    public string Mask { get; init; } = "*";
    /// <summary>Directory names left out entirely.</summary>
    public string? ExcludeDirectories { get; init; }
    public bool IncludeHidden { get; init; } = true;
    /// <summary>Equal size with different times: compare the bytes (slow) instead of trusting the time.</summary>
    public bool CompareContent { get; init; }
    /// <summary>Times closer than this are equal (FAT stores 2 s steps; DST shifts of exactly one hour optional).</summary>
    public TimeSpan TimeTolerance { get; init; } = TimeSpan.FromSeconds(2);
    public bool IgnoreHourShift { get; init; }
    /// <summary>One-way: delete on the target what the source does not have (mirror).</summary>
    public bool MirrorDeletes { get; init; }
}

/// <summary>One line of the plan. The planned action can be changed by the user before running.</summary>
public sealed class SyncItem(string path, FileEntry? left, FileEntry? right, SyncAction action, string? reason)
{
    /// <summary>Path relative to the two roots, "/" separated.</summary>
    public string Path { get; } = path;
    public FileEntry? Left { get; } = left;
    public FileEntry? Right { get; } = right;
    public SyncAction Planned { get; } = action;
    public SyncAction Action { get; set; } = action;
    public string? Reason { get; set; } = reason;
    /// <summary>A directory present on one side only: handled as a whole.</summary>
    public bool IsDirectory => (Left ?? Right)?.IsDirectoryLike == true;
}

public sealed record SyncPlan(Location Left, Location Right, SyncOptions Options, IReadOnlyList<SyncItem> Items)
{
    public int Count(SyncAction action) => Items.Count(i => i.Action == action);
}

/// <summary>What happened when a plan ran.</summary>
public sealed class SyncResult
{
    public List<SyncItem> Done { get; } = [];
    /// <summary>Items that changed since planning: not touched, reported as conflicts.</summary>
    public List<SyncItem> Stale { get; } = [];
    public List<(SyncItem Item, string Message)> Failed { get; } = [];
}

/// <summary>
/// S06: compares two trees and plans copies and deletes in either or both directions. Running a plan checks
/// every item again first: whatever changed since the plan was made becomes a conflict instead of being
/// overwritten. The copies themselves go through <see cref="FileOperations"/> (atomic writes, metadata).
/// </summary>
[Requirement("S06")]
public sealed class SyncPlanner(ProviderRegistry providers)
{
    public async Task<SyncPlan> PlanAsync(Location left, Location right, SyncOptions options, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var items = new List<SyncItem>();
        var mask = new FileMask(options.Mask.Length == 0 ? "*" : options.Mask);
        var excluded = options.ExcludeDirectories is { Length: > 0 } x ? new FileMask(x) : null;
        await CompareAsync(left, right, string.Empty, 0, options, mask, excluded, items, progress, cancellationToken).ConfigureAwait(false);
        return new SyncPlan(left, right, options, items);
    }

    private async Task<Dictionary<string, FileEntry>> ListAsync(Location? dir, CancellationToken ct)
    {
        var result = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        if (dir is null)
            return result;
        try
        {
            await foreach (var batch in providers.Get(dir).ListAsync(dir, ct).ConfigureAwait(false))
                foreach (var e in batch)
                    result[e.Name.Display] = e;
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
        {
        }
        return result;
    }

    private async Task CompareAsync(Location left, Location right, string prefix, int depth, SyncOptions o, FileMask mask, FileMask? excluded,
        List<SyncItem> items, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report(prefix.Length == 0 ? left.DisplayPath : prefix);
        var a = await ListAsync(left, ct).ConfigureAwait(false);
        var b = await ListAsync(right, ct).ConfigureAwait(false);
        foreach (var name in a.Keys.Union(b.Keys).Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            a.TryGetValue(name, out var l);
            b.TryGetValue(name, out var r);
            var any = (l ?? r)!;
            if (!o.IncludeHidden && any.IsHidden)
                continue;
            var path = prefix.Length == 0 ? name : prefix + "/" + name;
            var isDir = l?.Kind == FileKind.Directory || r?.Kind == FileKind.Directory;
            if (isDir && excluded?.IsMatch(any.Name) == true)
                continue;
            if (!isDir && !mask.IsMatch(any.Name))
                continue;
            if (l?.Kind == FileKind.Directory && r?.Kind == FileKind.Directory)
            {
                if (o.Recursive && (o.MaxDepth is null || depth < o.MaxDepth))
                    await CompareAsync(left.Child(l.Name), right.Child(r.Name), path, depth + 1, o, mask, excluded, items, progress, ct).ConfigureAwait(false);
                continue;
            }
            if (l != null && r != null && (l.Kind == FileKind.Directory) != (r.Kind == FileKind.Directory))
            {
                items.Add(new SyncItem(path, l, r, SyncAction.Conflict, Loc.T("File on one side, directory on the other.")));
                continue;
            }
            items.Add(await DecideAsync(left, right, path, l, r, o, ct).ConfigureAwait(false));
        }
    }

    private async Task<SyncItem> DecideAsync(Location leftDir, Location rightDir, string path, FileEntry? l, FileEntry? r, SyncOptions o, CancellationToken ct)
    {
        var toRight = o.Direction != SyncDirection.RightToLeft;
        var toLeft = o.Direction != SyncDirection.LeftToRight;
        if (r is null)
            return new SyncItem(path, l, r,
                toRight ? SyncAction.CopyToRight : o.MirrorDeletes ? SyncAction.DeleteLeft : SyncAction.Skip,
                toRight ? Loc.T("Only on the left side.") : Loc.T("Only on the left side (one-way: skipped)."));
        if (l is null)
            return new SyncItem(path, l, r,
                toLeft ? SyncAction.CopyToLeft : o.MirrorDeletes ? SyncAction.DeleteRight : SyncAction.Skip,
                toLeft ? Loc.T("Only on the right side.") : Loc.T("Only on the right side (one-way: skipped)."));
        var newer = Newer(l, r, o);
        if (l.Size == r.Size && (newer == 0 || o.CompareContent
                && await SameContentAsync(new FileRef(leftDir, l.Name), new FileRef(rightDir, r.Name), ct).ConfigureAwait(false)))
            return new SyncItem(path, l, r, SyncAction.None, newer == 0 ? Loc.T("Identical.") : Loc.T("Content identical (only the time differs)."));
        return (newer, o.Direction) switch
        {
            (> 0, not SyncDirection.RightToLeft) => new SyncItem(path, l, r, SyncAction.CopyToRight, Loc.T("Left is newer.")),
            (< 0, not SyncDirection.LeftToRight) => new SyncItem(path, l, r, SyncAction.CopyToLeft, Loc.T("Right is newer.")),
            (< 0, SyncDirection.LeftToRight) => new SyncItem(path, l, r, SyncAction.Conflict, Loc.T("The target (right) is newer than the source.")),
            (> 0, SyncDirection.RightToLeft) => new SyncItem(path, l, r, SyncAction.Conflict, Loc.T("The target (left) is newer than the source.")),
            _ => new SyncItem(path, l, r, SyncAction.Conflict, Loc.T("Same time, different size.")),
        };
    }

    private static int Newer(FileEntry l, FileEntry r, SyncOptions o)
    {
        var d = (l.Modified - r.Modified).Duration();
        if (d <= o.TimeTolerance || o.IgnoreHourShift && (d - TimeSpan.FromHours(1)).Duration() <= o.TimeTolerance)
            return 0;
        return l.Modified > r.Modified ? 1 : -1;
    }

    private Task<bool> SameContentAsync(FileRef a, FileRef b, CancellationToken ct) => new DuplicateFinder(providers).SameBytesAsync(a, b, ct);

    private static Location At(Location root, string path)
    {
        var l = root;
        foreach (var part in path.Split('/'))
            l = l.Child(FileName.FromString(part));
        return l;
    }

    /// <summary>Whether an entry still looks as it did when planned (null: it should still be absent).</summary>
    private async Task<bool> UnchangedAsync(Location root, string path, FileEntry? planned, CancellationToken ct)
    {
        var location = At(root, path);
        FileEntry? now;
        try
        {
            now = await providers.Get(location).StatAsync(location.Parent!, location.Name!.Value, ct).ConfigureAwait(false);
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
        {
            now = null;
        }
        if (planned is null || now is null)
            return planned is null && now is null;
        return now.Kind == planned.Kind && (now.IsDirectoryLike || now.Size == planned.Size && now.Modified == planned.Modified);
    }

    /// <summary>Runs the plan's actions (after checking each item again) inside a job.</summary>
    public async Task<SyncResult> ExecuteAsync(SyncPlan plan, FileOperations operations, JobContext job, IOperationUi? ui = null)
    {
        var result = new SyncResult();
        foreach (var item in plan.Items.Where(i => i.Action is SyncAction.CopyToRight or SyncAction.CopyToLeft or SyncAction.DeleteLeft or SyncAction.DeleteRight))
        {
            await job.CheckpointAsync().ConfigureAwait(false);
            if (!await UnchangedAsync(plan.Left, item.Path, item.Left, job.CancellationToken).ConfigureAwait(false)
                || !await UnchangedAsync(plan.Right, item.Path, item.Right, job.CancellationToken).ConfigureAwait(false))
            {
                item.Reason = Loc.T("Changed since the plan was made; not overwritten.");
                item.Action = SyncAction.Conflict;
                result.Stale.Add(item);
                continue;
            }
            var (fromRoot, toRoot) = item.Action is SyncAction.CopyToRight or SyncAction.DeleteLeft ? (plan.Left, plan.Right) : (plan.Right, plan.Left);
            var source = At(fromRoot, item.Path);
            var report = new OperationReport();
            OperationPlan op = item.Action switch
            {
                SyncAction.CopyToRight or SyncAction.CopyToLeft => OperationPlan.Copy([new FileRef(source.Parent!, source.Name!.Value)],
                    await EnsureDirectoryAsync(At(toRoot, item.Path).Parent!, job.CancellationToken).ConfigureAwait(false),
                    new OperationOptions { Conflicts = ConflictChoice.Overwrite }),
                SyncAction.DeleteLeft => OperationPlan.Delete([ToRef(At(plan.Left, item.Path))], useTrash: false),
                _ => OperationPlan.Delete([ToRef(At(plan.Right, item.Path))], useTrash: false),
            };
            await operations.ExecuteAsync(op, job, ui, report).ConfigureAwait(false);
            if (report.Failures.Count > 0)
                result.Failed.Add((item, report.Failures[0].Message));
            else
                result.Done.Add(item);
        }
        return result;
    }

    private static FileRef ToRef(Location l) => new(l.Parent!, l.Name!.Value);

    /// <summary>Creates the target directory chain of a copy when a whole subtree is new.</summary>
    private async Task<Location> EnsureDirectoryAsync(Location dir, CancellationToken ct)
    {
        if (dir.Parent is { } parent && dir.Name is { } name)
        {
            try
            {
                var entry = await providers.Get(parent).StatAsync(parent, name, ct).ConfigureAwait(false);
                if (entry.IsDirectoryLike)
                    return dir;
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
            {
            }
            await EnsureDirectoryAsync(parent, ct).ConfigureAwait(false);
            await providers.Get(parent).MkdirAsync(parent, name, ct).ConfigureAwait(false);
        }
        return dir;
    }
}
