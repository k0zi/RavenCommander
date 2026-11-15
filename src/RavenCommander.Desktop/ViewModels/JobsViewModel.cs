using RavenCommander.Core.Localization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RavenCommander.Core.Jobs;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>The job strip (F03): running and problematic jobs with progress, pause and cancel.</summary>
public sealed partial class JobsViewModel(Action<Action> post) : ObservableObject
{
    public ObservableCollection<JobItemViewModel> Items { get; } = [];

    public bool HasItems => Items.Count > 0;

    public void Track(Job job)
    {
        var item = new JobItemViewModel(job, post, Remove);
        Items.Add(item);
        OnPropertyChanged(nameof(HasItems));
        item.Update();
    }

    private void Remove(JobItemViewModel item)
    {
        if (Items.Remove(item))
            OnPropertyChanged(nameof(HasItems));
    }
}

public sealed partial class JobItemViewModel : ObservableObject
{
    private readonly Action<Action> _post;
    private readonly Action<JobItemViewModel> _remove;
    private readonly Stopwatch _clock = new();
    private int _updatePending;

    public JobItemViewModel(Job job, Action<Action> post, Action<JobItemViewModel> remove)
    {
        Job = job;
        _post = post;
        _remove = remove;
        job.Changed += _ =>
        {
            // coalesce: at most one pending UI update per job
            if (Interlocked.Exchange(ref _updatePending, 1) == 0)
                _post(Update);
        };
    }

    public Job Job { get; }
    public string Title => Job.Title;

    [ObservableProperty]
    public partial double Percent { get; private set; }

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string StateText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsPaused { get; private set; }

    [ObservableProperty]
    public partial bool IsFinished { get; private set; }

    public string PauseText => IsPaused ? Loc.T("Resume") : Loc.T("Pause");

    internal void Update()
    {
        Interlocked.Exchange(ref _updatePending, 0);
        var p = Job.Progress;
        if (Job.State == JobState.Running && !_clock.IsRunning)
            _clock.Start();
        else if (Job.State != JobState.Running && _clock.IsRunning)
            _clock.Stop();
        Percent = p.TotalBytes > 0 ? 100.0 * p.DoneBytes / p.TotalBytes
            : p.TotalItems > 0 ? 100.0 * p.DoneItems / p.TotalItems : 0;
        var c = CultureInfo.CurrentCulture;
        var text = string.Format(c, Loc.T("{0} / {1} · {2:N0} / {3:N0} items"),
            PanelViewModel.FormatSize(p.DoneBytes), PanelViewModel.FormatSize(p.TotalBytes), p.DoneItems, p.TotalItems);
        var seconds = _clock.Elapsed.TotalSeconds;
        if (seconds > 1 && p.DoneBytes > 0)
        {
            var speed = p.DoneBytes / seconds;
            text += string.Format(c, " · {0}/s", PanelViewModel.FormatSize((long)speed));
            if (p.TotalBytes > p.DoneBytes)
                text += string.Format(c, Loc.T(" · {0:hh\\:mm\\:ss} left"), TimeSpan.FromSeconds((p.TotalBytes - p.DoneBytes) / speed));
        }
        if (p.CurrentItem is { } current && !Job.IsFinished)
            text += " · " + current;
        ProgressText = text;
        IsPaused = Job.State == JobState.Paused;
        IsFinished = Job.IsFinished;
        OnPropertyChanged(nameof(PauseText));
        StateText = Job.State switch
        {
            JobState.Queued => Loc.T("Queued"),
            JobState.Running => Loc.T("Running"),
            JobState.AwaitingDecision => Loc.T("Awaiting decision"),
            JobState.Paused => Loc.T("Paused"),
            JobState.Succeeded => Loc.T("Done"),
            JobState.PartiallySucceeded => Loc.T("Partially succeeded"),
            JobState.Cancelled => Loc.T("Cancelled"),
            JobState.Failed => Loc.T("Error: ") + Job.Error?.Message,
            _ => string.Empty,
        };
        // successful and cancelled jobs leave the strip; problems stay until dismissed
        if (Job.State is JobState.Succeeded or JobState.Cancelled)
            _remove(this);
    }

    [RelayCommand]
    private void PauseResume()
    {
        if (Job.State == JobState.Paused)
            Job.Resume();
        else
            Job.Pause();
    }

    [RelayCommand]
    private void Cancel() => Job.Cancel();

    [RelayCommand]
    private void Dismiss()
    {
        if (Job.IsFinished)
            _remove(this);
    }
}
