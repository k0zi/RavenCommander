using RavenCommander.Core;
using RavenCommander.Core.Jobs;

namespace RavenCommander.Core.Tests;

[Requirement("F03")]
public class JobEngineTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Successful_job_reports_progress_and_succeeds()
    {
        var engine = new JobEngine();
        var job = engine.Enqueue("ok", ctx =>
        {
            ctx.Report(new JobProgress(5, 10, 1, 2));
            return Task.FromResult(JobOutcome.Success);
        });
        await job.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(5, job.Progress.DoneBytes);
    }

    [Fact]
    public async Task Failure_and_partial_success_are_distinct_states()
    {
        var engine = new JobEngine(maxParallel: 2);
        var failed = engine.Enqueue("fail", _ => throw new IOException("boom"));
        var partial = engine.Enqueue("partial", _ => Task.FromResult(new JobOutcome(PartialSuccess: true)));
        await Task.WhenAll(failed.Completion, partial.Completion).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Failed, failed.State);
        Assert.IsType<IOException>(failed.Error);
        Assert.Equal(JobState.PartiallySucceeded, partial.State);
    }

    [Fact]
    public async Task Cancel_running_job()
    {
        var engine = new JobEngine();
        var started = new TaskCompletionSource();
        var job = engine.Enqueue("long", async ctx =>
        {
            started.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, ctx.CancellationToken);
            return JobOutcome.Success;
        });
        await started.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        job.Cancel();
        await job.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, job.State);
    }

    [Fact]
    public async Task Queued_jobs_run_one_after_another_and_a_queued_job_can_be_cancelled()
    {
        var engine = new JobEngine(maxParallel: 1);
        var gate = new TaskCompletionSource();
        var first = engine.Enqueue("first", async _ =>
        {
            await gate.Task;
            return JobOutcome.Success;
        });
        var second = engine.Enqueue("second", _ => Task.FromResult(JobOutcome.Success));
        var third = engine.Enqueue("third", _ => Task.FromResult(JobOutcome.Success));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, second.State);
        third.Cancel();
        gate.SetResult();
        await Task.WhenAll(first.Completion, second.Completion, third.Completion).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Succeeded, second.State);
        Assert.Equal(JobState.Cancelled, third.State);
    }

    [Fact]
    public async Task Pause_holds_the_job_at_a_checkpoint_until_resumed()
    {
        var engine = new JobEngine();
        var atCheckpoint = new TaskCompletionSource();
        var steps = 0;
        var job = engine.Enqueue("pausable", async ctx =>
        {
            atCheckpoint.SetResult();
            await Task.Delay(50, ctx.CancellationToken);
            await ctx.CheckpointAsync();
            steps++;
            return JobOutcome.Success;
        });
        await atCheckpoint.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        job.Pause();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Paused, job.State);
        Assert.Equal(0, steps);
        job.Resume();
        await job.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, steps);
    }
}
