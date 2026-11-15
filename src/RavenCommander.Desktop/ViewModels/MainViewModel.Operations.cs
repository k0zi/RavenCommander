using RavenCommander.Core.Localization;
using System.Globalization;
using Avalonia.Threading;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>File operations of the window (F01–F04) and the panel commands that need dialogs.</summary>
public sealed partial class MainViewModel
{
    private string _lastSelectMask = "*.*";

    /// <summary>Set by the window (or a test) before commands that ask the user run.</summary>
    public IDialogService? Dialogs { get; set; }

    private IDialogService RequireDialogs() =>
        Dialogs ?? throw new InvalidOperationException(Loc.T("No dialog service."));

    private static string Describe(IReadOnlyList<FileRef> sources) =>
        sources.Count == 1
            ? $"„{sources[0].Name.Display}”"
            : string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} items"), sources.Count);

    // ---- copy, move, rename ----

    internal async Task CopyOrMoveAsync(bool move)
    {
        var source = Active;
        var sources = source.Model.GetOperationSources();
        if (sources.Count == 0)
            return;
        var title = move ? Loc.T("Move") : Loc.T("Copy");
        var text = await RequireDialogs().PromptAsync(title,
            move ? Loc.F("Move {0} to:", Describe(sources)) : Loc.F("Copy {0} to:", Describe(sources)),
            Passive.Location.DisplayPath.TrimEnd('/') + "/");
        if (string.IsNullOrWhiteSpace(text))
            return;
        var targets = SplitTargets(text.Trim());
        if (targets.Count > 1 && move)
        {
            RaiseInfo(Loc.T("Move accepts only one destination; multiple destinations (separated by “;”) are allowed only when copying."));
            return;
        }
        // F01: one job per target, so each has its own progress and conflicts
        foreach (var target in targets)
        {
            var plan = await BuildTargetPlanAsync(target, sources, move, source.Location);
            Start(plan, string.Format(CultureInfo.CurrentCulture, "{0}: {1} → {2}", title, Describe(sources),
                plan.TargetDirectory!.DisplayPath), source);
        }
    }

    /// <summary>
    /// F01: several targets separated by ";" when every part is an absolute or home path
    /// ("/mnt/a; ~/b"); otherwise the whole text is one target (a name may contain ";").
    /// </summary>
    internal static IReadOnlyList<string> SplitTargets(string text)
    {
        var parts = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && parts.All(p => p.StartsWith('/') || p.StartsWith('~'))
            ? parts.Distinct(StringComparer.Ordinal).ToList()
            : [text];
    }

    /// <summary>
    /// Target text of copy and move (F01): a directory (existing, or ending in '/'), a new name for a
    /// single source, or a name mask such as "*.bak" in the last segment. Relative to the active panel.
    /// </summary>
    internal async Task<OperationPlan> BuildTargetPlanAsync(string text, IReadOnlyList<FileRef> sources, bool move, Location relativeTo)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        text = StartupOptions.ExpandHome(text, home);
        var full = text.StartsWith('/') ? text : relativeTo.DisplayPath.TrimEnd('/') + "/" + text;
        var location = Location.LocalFromPath(full);
        var options = OperationOptions.Default;
        OperationPlan Plan(Location dir) => move ? OperationPlan.Move(sources, dir, options) : OperationPlan.Copy(sources, dir, options);

        if (location.Parent is null)
            return Plan(location);
        if (text.EndsWith('/'))
        {
            // "dir/": a directory, created when missing (also several levels)
            if (!await IsDirectoryAsync(location))
                await CreateMissingAsync(location);
            return Plan(location);
        }
        var last = location.Name!.Value.Display;
        if (TargetNameMask.IsMask(last))
            return Plan(location.Parent) with { NameMask = last };
        if (await IsDirectoryAsync(location))
            return Plan(location);
        if (sources.Count == 1)
            return Plan(location.Parent) with { TargetName = location.Name };
        // several sources into a directory that does not exist yet: create it
        await Operations.CreateDirectoriesAsync(location.Parent, last, CancellationToken.None);
        return Plan(location);
    }

    private async Task CreateMissingAsync(Location location)
    {
        var existing = location.Parent!;
        var missing = new List<string> { location.Name!.Value.Display };
        while (existing.Parent is not null && !await IsDirectoryAsync(existing))
        {
            missing.Insert(0, existing.Name!.Value.Display);
            existing = existing.Parent;
        }
        await Operations.CreateDirectoriesAsync(existing, string.Join('/', missing), CancellationToken.None);
    }

    private async Task<bool> IsDirectoryAsync(Location location)
    {
        try
        {
            var entry = await Providers.Get(location).StatAsync(location.Parent!, location.Name!.Value, CancellationToken.None);
            return entry.IsDirectoryLike;
        }
        catch (FileSystemException)
        {
            return false;
        }
    }

    internal async Task RenameAsync()
    {
        var panel = Active;
        if (panel.Model.CurrentItem is not { IsParentLink: false } item)
            return;
        var old = item.Name.Display;
        var ext = item.IsDirectoryLike ? string.Empty : item.Name.Extension;
        var text = await RequireDialogs().PromptAsync(Loc.T("Rename"), Loc.F("New name for “{0}”:", old), old,
            ext.Length > 0 ? old.Length - ext.Length - 1 : null);
        if (string.IsNullOrWhiteSpace(text) || text == old)
            return;
        if (text.Contains('/', StringComparison.Ordinal))
            throw new ArgumentException(Loc.T("The new name cannot contain “/”; use F6 to move."));
        var newName = FileName.FromString(text);
        var source = item.RefIn(panel.Location);
        Start(OperationPlan.Rename(source, newName), Loc.F("Rename: {0} → {1}", old, text), panel, focus: newName);
    }

    // ---- create, delete ----

    internal async Task MakeDirectoryAsync()
    {
        var panel = Active;
        var text = await RequireDialogs().PromptAsync(Loc.T("New directory"), Loc.T("Name of the new directory (a/b/c creates several levels):"), string.Empty);
        if (string.IsNullOrWhiteSpace(text))
            return;
        text = text.Trim();
        var parent = panel.Location;
        if (text.StartsWith('/'))
        {
            parent = Location.LocalFromPath("/");
            text = text.TrimStart('/');
        }
        var first = await Operations.CreateDirectoriesAsync(parent, text, CancellationToken.None);
        if (parent == panel.Location)
            await panel.Model.ReloadAsync(first);
    }

    internal async Task DeleteAsync(bool permanently)
    {
        var panel = Active;
        var sources = panel.Model.GetOperationSources();
        if (sources.Count == 0)
            return;
        var useTrash = !permanently && Operations.SupportsTrash;
        var hasDirectories = panel.Model.Items.Any(i => i.IsDirectoryLike && !i.IsParentLink && sources.Any(s => s.Name == i.Name));
        var question = useTrash
            ? Loc.F("Move to trash: {0}?", Describe(sources))
            : hasDirectories
                ? Loc.F("Permanently delete {0}? Directories are deleted with all their contents. This cannot be undone.", Describe(sources))
                : Loc.F("Permanently delete {0}? This cannot be undone.", Describe(sources));
        if (!await RequireDialogs().ConfirmAsync(useTrash ? Loc.T("Move to trash") : Loc.T("Delete permanently"), question))
            return;
        Start(OperationPlan.Delete(sources, useTrash), (useTrash ? Loc.T("To trash: ") : Loc.T("Delete: ")) + Describe(sources), panel);
    }

    // ---- running ----

    private void Start(OperationPlan plan, string title, PanelViewModel sourcePanel, FileName? focus = null)
    {
        var journalId = Journal?.Save(plan, title);
        var (job, report) = Operations.Enqueue(JobEngine, title, plan, new DialogOperationUi(this));
        Jobs.Track(job);
        _ = FinishAsync(report, sourcePanel, focus, journalId);
    }

    private async Task FinishAsync(Task<OperationReport> pending, PanelViewModel sourcePanel, FileName? focus, string? journalId)
    {
        var report = await pending;
        if (journalId != null)
            Journal?.Remove(journalId);
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            // processed items lose their mark; Num/ brings the marking back
            sourcePanel.Model.Unselect(report.Completed.Where(c => c.Parent == sourcePanel.Location).Select(c => c.Name));
            var other = sourcePanel == Left ? Right : Left;
            if (focus is { } f)
                await sourcePanel.Model.ReloadAsync(f);
            else
                await sourcePanel.Model.ReloadAsync();
            await other.Model.ReloadAsync();
            if (report.Failures.Count > 0)
            {
                var lines = report.Failures.Take(3).Select(f => f.Message).ToList();
                if (report.Failures.Count > 3)
                    lines.Add(string.Format(CultureInfo.CurrentCulture, Loc.T("… and {0:N0} more errors"), report.Failures.Count - 3));
                RaiseNotice(string.Join('\n', lines));
            }
            else if (report.Warnings.Count > 0)
            {
                RaiseNotice(report.Warnings[0]);
            }
            OperationFinished?.Invoke(report);
        });
    }

    /// <summary>Raised on the UI thread after an operation's panels were refreshed.</summary>
    public event Action<OperationReport>? OperationFinished;

    /// <summary>Forwards the engine's questions to the dialogs on the UI thread.</summary>
    private sealed class DialogOperationUi(MainViewModel owner) : IOperationUi
    {
        public Task<ConflictDecision> ResolveConflictAsync(ConflictInfo conflict, CancellationToken cancellationToken) =>
            Dispatcher.UIThread.InvokeAsync(() => owner.RequireDialogs().ResolveConflictAsync(conflict));

        public Task<ErrorChoice> ResolveErrorAsync(FileRef item, FileSystemException error, CancellationToken cancellationToken) =>
            Dispatcher.UIThread.InvokeAsync(() => owner.RequireDialogs().ResolveErrorAsync(item, error));

        public Task<TrashFallbackDecision> TrashUnavailableAsync(FileRef item, FileSystemException error, CancellationToken cancellationToken) =>
            Dispatcher.UIThread.InvokeAsync(() => owner.RequireDialogs().TrashUnavailableAsync(item, error));
    }

    // ---- selection and panel commands that ask ----

    internal async Task SelectByMaskAsync(bool select)
    {
        var text = await RequireDialogs().PromptAsync(select ? Loc.T("Mark") : Loc.T("Unmark"),
            Loc.T("Mask (e.g. *.txt;*.md, exclusions after |):"), _lastSelectMask);
        if (string.IsNullOrWhiteSpace(text))
            return;
        _lastSelectMask = text.Trim();
        Active.Model.SelectByMask(new FileMask(_lastSelectMask), select);
    }

    /// <summary>Space: marks the cursor item and computes the size of a directory (P07, P08).</summary>
    internal async Task MarkAndMeasureAsync()
    {
        var panel = Active;
        if (panel.Model.CurrentItem is not { IsParentLink: false } item)
            return;
        panel.Model.ToggleSelection();
        if (!item.IsDirectoryLike)
            return;
        var location = panel.Location;
        var size = await Task.Run(() => Operations.MeasureAsync(item.RefIn(location).AsLocation(), CancellationToken.None));
        if (panel.Location == location)
            panel.Model.SetDirectorySize(item.Name, size.Bytes);
    }

    /// <summary>P01: the panels exchange their locations.</summary>
    internal Task SwapPanelsAsync()
    {
        var left = Left.Location;
        var right = Right.Location;
        var leftFocus = Left.Model.CurrentItem is { IsParentLink: false } l ? l.Name : (FileName?)null;
        var rightFocus = Right.Model.CurrentItem is { IsParentLink: false } r ? r.Name : (FileName?)null;
        return Task.WhenAll(Left.NavigateAsync(right, rightFocus), Right.NavigateAsync(left, leftFocus));
    }

    /// <summary>P02: opens the directory under the cursor (or the current one) in the other panel.</summary>
    internal Task OpenInOtherPanelAsync()
    {
        var item = Active.Model.CurrentItem;
        var target = item is { IsParentLink: false, IsDirectoryLike: true } ? item.RefIn(Active.Location).AsLocation() : Active.Location;
        return Passive.NavigateAsync(target);
    }

    internal Task ToggleHiddenAsync()
    {
        var show = !Active.Model.ShowHidden;
        return Task.WhenAll(Left.Model.SetShowHiddenAsync(show), Right.Model.SetShowHiddenAsync(show));
    }
}
