using EconData.Web.Services;
using NLog;

namespace EconData.Web.Tests;

public class JobServiceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task TryStart_RunsToSuccess()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.Succeed };
        var service = new JobService(executor);
        var request = new JobRequest(JobKind.Check, null, true, false);

        var (started, jobId) = service.TryStart(request);

        Assert.True(started);
        Assert.False(string.IsNullOrEmpty(jobId));
        var status = await WaitForTerminalAsync(service);
        Assert.Equal(JobState.Succeeded, status.State);
        Assert.Equal(jobId, status.JobId);
        Assert.Equal(JobKind.Check, status.Kind);
        Assert.Equal(request, executor.LastRequest);
    }

    [Fact]
    public async Task TryStart_WhileRunning_IsRejected()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.BlockUntilCancelled };
        var service = new JobService(executor);

        var (started, jobId) = service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        Assert.True(started);
        await executor.Started.Task.WaitAsync(Timeout);

        var (secondStarted, secondId) = service.TryStart(new JobRequest(JobKind.Init, null, true, false));
        Assert.False(secondStarted);
        Assert.Equal(jobId, secondId);
        Assert.Equal(JobState.Running, service.Snapshot().State);

        Assert.True(service.Cancel(jobId));
        var status = await WaitForTerminalAsync(service);
        Assert.Equal(JobState.Cancelled, status.State);
    }

    [Fact]
    public async Task ExecutorFailure_TransitionsToFailed()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.Throw };
        var service = new JobService(executor);

        service.TryStart(new JobRequest(JobKind.Check, null, true, false));

        var status = await WaitForTerminalAsync(service);
        Assert.Equal(JobState.Failed, status.State);
        Assert.Equal("fake failure", status.Error);
    }

    [Fact]
    public async Task Progress_IsReflectedInSnapshot()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.EmitProgress };
        var service = new JobService(executor);

        service.TryStart(new JobRequest(JobKind.Vectorize, null, true, false));

        var status = await WaitForTerminalAsync(service);
        Assert.Equal(JobState.Succeeded, status.State);
        Assert.Equal("test", status.Phase);
        Assert.Equal(5, status.Current);
        Assert.Equal(10, status.Total);
    }

    [Fact]
    public async Task Cancel_ImmediatelyAfterStart_StillReachesCancelled()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.BlockUntilCancelled };
        var service = new JobService(executor);

        var (_, jobId) = service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        Assert.True(service.Cancel(jobId));

        var status = await WaitForTerminalAsync(service);
        Assert.Equal(JobState.Cancelled, status.State);
    }

    [Fact]
    public async Task ExecutorThatIgnoresCancellation_IsMarkedCancelled()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.IgnoreCancellationUntilReleased };
        var service = new JobService(executor);

        var (_, jobId) = service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        Assert.True(service.Cancel(jobId));
        executor.Release.SetResult();

        var status = await WaitForTerminalAsync(service);
        Assert.Equal(JobState.Cancelled, status.State);
        Assert.Equal("Cancelled", status.Error);
    }

    [Fact]
    public async Task UnsuccessfulResult_TransitionsToFailed()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.ReturnFailure };
        var service = new JobService(executor);

        service.TryStart(new JobRequest(JobKind.Rebuild, null, true, false));

        var status = await WaitForTerminalAsync(service);
        Assert.Equal(JobState.Failed, status.State);
        Assert.Equal("fake unsuccessful", status.Error);
    }

    [Fact]
    public void Cancel_UnknownJob_ReturnsFalse()
    {
        var service = new JobService(new FakeJobExecutor());

        Assert.False(service.Cancel("missing"));
    }

    [Fact]
    public async Task ProgressSteps_AreUpsertedByIndex()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.EmitSteps };
        var service = new JobService(executor);

        service.TryStart(new JobRequest(JobKind.Extract, null, true, false));

        var status = await WaitForTerminalAsync(service);
        Assert.Equal(2, status.Steps.Count);
        Assert.Equal("done", status.Steps[0].State);
        Assert.Equal(3, status.Steps[0].Upserted);
        Assert.Equal("cpi", status.Steps[1].MetricCode);
    }

    [Fact]
    public async Task Logs_AreTaggedWithTheJobThatProducedThem()
    {
        var sink = new InMemoryLogSink();
        var logger = TestLog.For(sink);
        var executor = new FakeJobExecutor(logger);
        var service = new JobService(executor, sink);

        var (_, first) = service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        await WaitForTerminalAsync(service);
        var (_, second) = service.TryStart(new JobRequest(JobKind.Init, null, true, false));
        await WaitForTerminalAsync(service);

        Assert.Single(sink.Snapshot(first, 0));
        Assert.Single(sink.Snapshot(second, 0));
        Assert.Empty(sink.Snapshot("missing", 0));
        Assert.Equal(2, sink.Snapshot(0).Count);
    }

    [Fact]
    public async Task StaleProgressFromAPreviousJob_IsIgnored()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.CaptureProgress };
        var service = new JobService(executor);

        service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        await WaitForTerminalAsync(service);
        var staleProgress = Assert.Single(executor.CapturedProgresses);

        executor.Behavior = FakeBehavior.BlockUntilCancelled;
        var (_, currentJobId) = service.TryStart(new JobRequest(JobKind.Init, null, true, false));

        staleProgress.Report(new JobProgressUpdate("stale", "old job", 1, 2));

        var current = service.Snapshot();
        Assert.Equal(currentJobId, current.JobId);
        Assert.NotEqual("stale", current.Phase);
        Assert.Equal("starting", current.Phase);

        Assert.True(service.Cancel(currentJobId));
        Assert.Equal(JobState.Cancelled, (await WaitForTerminalAsync(service)).State);
    }

    [Fact]
    public async Task PostJobLogs_AreNotTaggedWithTheFinishedJob()
    {
        var sink = new InMemoryLogSink();
        var logger = TestLog.For(sink);
        var executor = new FakeJobExecutor(logger);
        var service = new JobService(executor, sink);

        var (_, jobId) = service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        await WaitForTerminalAsync(service);
        logger.Info("after the job");

        Assert.Single(sink.Snapshot(jobId, 0));
        Assert.Equal(2, sink.Snapshot(0).Count);
        Assert.Contains(sink.Snapshot(0), entry => entry.Message == "after the job" && entry.JobId is null);
    }

    [Fact]
    public async Task StopAsync_CancelsAndAwaitsBlockingJob()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.BlockUntilCancelled };
        var service = new JobService(executor);
        var (_, jobId) = service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        await executor.Started.Task.WaitAsync(Timeout);

        await service.StopAsync().WaitAsync(Timeout);
        await service.DisposeAsync();

        var status = service.Snapshot();
        Assert.Equal(JobState.Cancelled, status.State);
        Assert.Equal(jobId, status.JobId);
    }

    [Fact]
    public async Task Completion_InvokesInvalidationCallback()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.Succeed };
        var service = new JobService(executor, onCompleted: () => completed.TrySetResult());

        service.TryStart(new JobRequest(JobKind.Check, null, true, false));
        await WaitForTerminalAsync(service);

        await completed.Task.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Changed_RaisesForStartAndTerminal()
    {
        var executor = new FakeJobExecutor { Behavior = FakeBehavior.Succeed };
        var service = new JobService(executor);
        var signals = 0;
        var bothRaised = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler()
        {
            if (Interlocked.Increment(ref signals) >= 2)
            {
                bothRaised.TrySetResult();
            }
        }

        service.Changed += Handler;
        try
        {
            service.TryStart(new JobRequest(JobKind.Check, null, true, false));
            await WaitForTerminalAsync(service);
            await bothRaised.Task.WaitAsync(Timeout);
        }
        finally
        {
            service.Changed -= Handler;
        }
    }

    private static async Task<JobStatus> WaitForTerminalAsync(JobService service)
    {
        var terminal = new TaskCompletionSource<JobStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler()
        {
            var status = service.Snapshot();
            if (status.State is JobState.Succeeded or JobState.Failed or JobState.Cancelled)
            {
                terminal.TrySetResult(status);
            }
        }

        service.Changed += Handler;
        try
        {
            Handler();
            return await terminal.Task.WaitAsync(Timeout);
        }
        finally
        {
            service.Changed -= Handler;
        }
    }
}
