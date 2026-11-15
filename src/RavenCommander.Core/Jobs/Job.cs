namespace RavenCommander.Core.Jobs;

public enum JobState
{
    Queued,
    Running,
    AwaitingDecision,
    Paused,
    Succeeded,
    PartiallySucceeded,
    Cancelled,
    Failed,
}

public readonly record struct JobProgress(long DoneBytes, long TotalBytes, int DoneItems, int TotalItems, string? CurrentItem = null);

/// <summary>Result reported by the work delegate; partial success keeps per-item errors.</summary>
public sealed record JobOutcome(bool PartialSuccess = false, IReadOnlyList<string>? Warnings = null)
{
    public static readonly JobOutcome Success = new();
}

/// <summary>Handle the work delegate uses to report progress and honor pause/cancel.</summary>
public sealed class JobContext
{
    private readonly Job _job;
    internal JobContext(Job job, CancellationToken token)
    {
        _job = job;
        CancellationToken = token;
    }

    public CancellationToken CancellationToken { get; }

    public void Report(JobProgress progress) => _job.SetProgress(progress);

    /// <summary>Cancels the job from inside (e.g. the user chose "abort" in a decision) and throws.</summary>
    public void Abort()
    {
        _job.Cancel();
        CancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Call between steps: waits while the job is paused and throws when it is cancelled.</summary>
    public Task CheckpointAsync() => _job.WaitIfPausedAsync(CancellationToken);

    /// <summary>Marks the job as waiting for a user decision while <paramref name="decision"/> runs.</summary>
    public async Task<T> AwaitDecisionAsync<T>(Func<CancellationToken, Task<T>> decision)
    {
        _job.SetState(JobState.AwaitingDecision);
        try
        {
            return await decision(CancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _job.SetState(JobState.Running);
        }
    }
}

/// <summary>A background task with an observable state machine.</summary>
public sealed class Job
{
    private readonly Func<JobContext, Task<JobOutcome>> _work;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private TaskCompletionSource? _resume;

    internal Job(long id, string title, Func<JobContext, Task<JobOutcome>> work)
    {
        Id = id;
        Title = title;
        _work = work;
    }

    public long Id { get; }
    public string Title { get; }
    public JobState State { get; private set; } = JobState.Queued;
    public JobProgress Progress { get; private set; }
    public Exception? Error { get; private set; }
    public JobOutcome? Outcome { get; private set; }

    public bool IsFinished => State is JobState.Succeeded or JobState.PartiallySucceeded or JobState.Cancelled or JobState.Failed;

    /// <summary>Raised on a background thread on every state or progress change.</summary>
    public event Action<Job>? Changed;

    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Completion => _completion.Task;

    public void Cancel()
    {
        _cts.Cancel();
        lock (_gate)
            _resume?.TrySetResult();
        if (State == JobState.Queued)
            Finish(JobState.Cancelled);
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (State is not (JobState.Running or JobState.Queued))
                return;
            _resume ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        if (State == JobState.Running)
            SetState(JobState.Paused);
    }

    public void Resume()
    {
        TaskCompletionSource? resume;
        lock (_gate)
        {
            resume = _resume;
            _resume = null;
        }
        if (resume is null)
            return;
        if (State == JobState.Paused)
            SetState(JobState.Running);
        resume.TrySetResult();
    }

    internal async Task WaitIfPausedAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task? wait;
        lock (_gate)
            wait = _resume?.Task;
        if (wait != null)
        {
            if (State == JobState.Running)
                SetState(JobState.Paused);
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
    }

    internal async Task RunAsync()
    {
        if (IsFinished)
            return;
        await WaitIfPausedAsync(CancellationToken.None).ConfigureAwait(false);
        if (_cts.IsCancellationRequested)
        {
            Finish(JobState.Cancelled);
            return;
        }
        SetState(JobState.Running);
        try
        {
            var outcome = await _work(new JobContext(this, _cts.Token)).ConfigureAwait(false);
            Outcome = outcome;
            Finish(outcome.PartialSuccess ? JobState.PartiallySucceeded : JobState.Succeeded);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            Finish(JobState.Cancelled);
        }
        catch (Exception ex)
        {
            Error = ex;
            Finish(JobState.Failed);
        }
    }

    internal void SetProgress(JobProgress progress)
    {
        Progress = progress;
        Changed?.Invoke(this);
    }

    internal void SetState(JobState state)
    {
        if (IsFinished || State == state)
            return;
        State = state;
        Changed?.Invoke(this);
    }

    private void Finish(JobState state)
    {
        if (IsFinished)
            return;
        State = state;
        Changed?.Invoke(this);
        _completion.TrySetResult();
    }
}
