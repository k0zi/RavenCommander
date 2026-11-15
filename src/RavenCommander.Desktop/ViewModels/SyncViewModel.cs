using RavenCommander.Core.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Sync;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>One row of the plan: the action can be changed before running.</summary>
public sealed partial class SyncRowViewModel(SyncItem item) : ObservableObject
{
    public SyncItem Item { get; } = item;
    public string Path => Item.Path + (Item.IsDirectory ? "/" : string.Empty);
    public string LeftText => Describe(Item.Left);
    public string RightText => Describe(Item.Right);
    public string Reason => Item.Reason ?? string.Empty;

    public static IReadOnlyList<string> ActionNames { get; } = ["=", "→", "←", Loc.T("× right"), Loc.T("× left"), Loc.T("⚠ conflict"), Loc.T("skip")];

    public int ActionIndex
    {
        get => (int)Item.Action;
        set
        {
            Item.Action = (SyncAction)value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActionText));
        }
    }

    public string ActionText => ActionNames[(int)Item.Action];

    private static string Describe(FileEntry? e) => e is null ? string.Empty
        : e.IsDirectoryLike ? "<DIR>"
        : string.Create(CultureInfo.CurrentCulture, $"{e.Size:N0}  {e.Modified.ToLocalTime():yyyy-MM-dd HH:mm:ss}");

    public void Refresh()
    {
        OnPropertyChanged(nameof(ActionIndex));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(Reason));
    }
}

/// <summary>S06: the synchronisation window: options, the plan (editable per row) and running it as a job.</summary>
[Requirement("S06")]
public sealed partial class SyncViewModel(ProviderRegistry providers, FileOperations operations, JobEngine engine, JobsViewModel jobs,
    SettingsStore settings, Action<Action> post, Location left, Location right) : ObservableObject
{
    private SyncPlan? _plan;

    [ObservableProperty] public partial string LeftPath { get; set; } = left.DisplayPath;
    [ObservableProperty] public partial string RightPath { get; set; } = right.DisplayPath;
    /// <summary>0 both ways, 1 left → right, 2 right → left.</summary>
    [ObservableProperty] public partial int DirectionIndex { get; set; }
    [ObservableProperty] public partial bool Recursive { get; set; } = true;
    [ObservableProperty] public partial string Mask { get; set; } = "*";
    [ObservableProperty] public partial string ExcludeDirectories { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IncludeHidden { get; set; } = true;
    [ObservableProperty] public partial bool CompareContent { get; set; }
    [ObservableProperty] public partial bool IgnoreHourShift { get; set; }
    [ObservableProperty] public partial bool MirrorDeletes { get; set; }
    [ObservableProperty] public partial bool ShowEqual { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = Loc.T("Compare builds the plan; each row’s action can be changed.");

    public ObservableCollection<SyncRowViewModel> Rows { get; } = [];
    public IReadOnlyList<string> ActionNames => SyncRowViewModel.ActionNames;
    public IReadOnlyList<string> ProfileNames => [.. settings.LoadSyncProfiles().Select(p => p.Name)];
    private readonly Location _left = left;
    private readonly Location _right = right;

    public event Action? Finished;

    partial void OnShowEqualChanged(bool value) => Fill();

    public SyncOptions Options => new()
    {
        Direction = DirectionIndex switch { 1 => SyncDirection.LeftToRight, 2 => SyncDirection.RightToLeft, _ => SyncDirection.Both },
        Recursive = Recursive,
        Mask = Mask,
        ExcludeDirectories = ExcludeDirectories,
        IncludeHidden = IncludeHidden,
        CompareContent = CompareContent,
        IgnoreHourShift = IgnoreHourShift,
        MirrorDeletes = MirrorDeletes,
    };

    /// <summary>The panel location when the text is unchanged (remote and archive places too), otherwise the typed local path.</summary>
    private Location Place(string text, Location panel) =>
        text == panel.DisplayPath ? panel : Location.LocalFromPath(Path.GetFullPath(StartupOptions.ExpandHome(text.Trim(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))));

    public async Task CompareAsync()
    {
        IsBusy = true;
        StatusText = Loc.T("Comparing…");
        try
        {
            var l = Place(LeftPath, _left);
            var r = Place(RightPath, _right);
            var options = Options;
            _plan = await Task.Run(() => new SyncPlanner(providers).PlanAsync(l, r, options, null, CancellationToken.None));
            Fill();
        }
        catch (Exception ex) when (ex is FileSystemException or IOException or ArgumentException)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Fill()
    {
        Rows.Clear();
        if (_plan is null)
            return;
        foreach (var item in _plan.Items.Where(i => ShowEqual || i.Action != SyncAction.None))
            Rows.Add(new SyncRowViewModel(item));
        StatusText = Summary(_plan);
    }

    private static string Summary(SyncPlan p) => string.Format(CultureInfo.CurrentCulture,
        Loc.T("→ {0:N0} · ← {1:N0} · delete {2:N0} · conflict {3:N0} · equal {4:N0}"),
        p.Count(SyncAction.CopyToRight), p.Count(SyncAction.CopyToLeft), p.Count(SyncAction.DeleteLeft) + p.Count(SyncAction.DeleteRight),
        p.Count(SyncAction.Conflict), p.Count(SyncAction.None));

    /// <summary>Runs the plan as a background job; changed items are not touched (re-checked first).</summary>
    public Task<SyncResult?> RunAsync()
    {
        if (_plan is not { } plan)
            return Task.FromResult<SyncResult?>(null);
        var done = new TaskCompletionSource<SyncResult?>();
        IsBusy = true;
        var job = engine.Enqueue(Loc.F("Synchronize: {0} ⇄ {1}", plan.Left.DisplayPath, plan.Right.DisplayPath), async ctx =>
        {
            SyncResult? result = null;
            try
            {
                result = await new SyncPlanner(providers).ExecuteAsync(plan, operations, ctx);
                return result.Failed.Count > 0 ? new JobOutcome(true, [.. result.Failed.Select(f => f.Message)]) : JobOutcome.Success;
            }
            finally
            {
                post(() =>
                {
                    IsBusy = false;
                    foreach (var row in Rows)
                        row.Refresh();
                    StatusText = result is null ? Loc.T("Cancelled.") : string.Format(CultureInfo.CurrentCulture,
                        Loc.T("Done: {0:N0} operations · {1:N0} changed meanwhile (conflict) · {2:N0} errors"), result.Done.Count, result.Stale.Count, result.Failed.Count);
                    Finished?.Invoke();
                    done.TrySetResult(result);
                });
            }
        });
        jobs.Track(job);
        return done.Task;
    }

    // ---- profiles ----

    public void SaveProfile(string name)
    {
        var profiles = settings.LoadSyncProfiles().Where(p => p.Name != name).ToList();
        profiles.Add(new SyncProfile(name, LeftPath, RightPath, Options));
        settings.SaveSyncProfiles(profiles);
        OnPropertyChanged(nameof(ProfileNames));
    }

    public void LoadProfile(string name)
    {
        if (settings.LoadSyncProfiles().FirstOrDefault(p => p.Name == name) is not { } p)
            return;
        LeftPath = p.Left;
        RightPath = p.Right;
        var o = p.Options;
        DirectionIndex = o.Direction switch { SyncDirection.LeftToRight => 1, SyncDirection.RightToLeft => 2, _ => 0 };
        Recursive = o.Recursive;
        Mask = o.Mask;
        ExcludeDirectories = o.ExcludeDirectories ?? string.Empty;
        IncludeHidden = o.IncludeHidden;
        CompareContent = o.CompareContent;
        IgnoreHourShift = o.IgnoreHourShift;
        MirrorDeletes = o.MirrorDeletes;
    }
}
