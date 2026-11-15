using System.Collections.ObjectModel;

namespace RavenCommander.Core.Jobs;

/// <summary>
/// Runs background jobs off the UI thread with a concurrency limit (1 = one after another).
/// </summary>
public sealed class JobEngine
{
    private readonly SemaphoreSlim _slots;
    private readonly List<Job> _jobs = [];
    private long _nextId;

    public JobEngine(int maxParallel = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallel, 1);
        _slots = new SemaphoreSlim(maxParallel, maxParallel);
    }

    public event Action<Job>? JobAdded;

    public IReadOnlyList<Job> Jobs
    {
        get
        {
            lock (_jobs)
                return new ReadOnlyCollection<Job>([.. _jobs]);
        }
    }

    public Job Enqueue(string title, Func<JobContext, Task<JobOutcome>> work)
    {
        var job = new Job(Interlocked.Increment(ref _nextId), title, work);
        lock (_jobs)
            _jobs.Add(job);
        JobAdded?.Invoke(job);
        // the slot is requested here, in enqueue order (SemaphoreSlim serves waiters first come, first served);
        // waiting inside Task.Run would let a later job overtake an earlier one
        var slot = _slots.WaitAsync();
        _ = Task.Run(async () =>
        {
            await slot.ConfigureAwait(false);
            try
            {
                await job.RunAsync().ConfigureAwait(false);
            }
            finally
            {
                _slots.Release();
            }
        });
        return job;
    }
}
