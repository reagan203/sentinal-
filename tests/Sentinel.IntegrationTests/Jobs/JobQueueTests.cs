using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Entities;
using Sentinel.IntegrationTests.Persistence;
using Sentinel.Worker;
using Sentinel.Worker.Jobs;

namespace Sentinel.IntegrationTests.Jobs;

/// <summary>PL-10: Postgres job queue, leases, fencing, durable timers and the worker loop.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class JobQueueTests(PostgresFixture postgres)
{
    private const string BlockKind = "test.block";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Lease 2 s, heartbeat 0.5 s (playbook test settings).</summary>
    private static JobOptions Fast(string worker, Action<JobOptions>? tweak = null)
    {
        var o = new JobOptions
        {
            WorkerId = worker, Slots = 1, LeaseDuration = TimeSpan.FromSeconds(2), HeartbeatInterval = TimeSpan.FromMilliseconds(500),
            PollInterval = TimeSpan.FromMilliseconds(100), RetryBaseDelay = TimeSpan.FromMilliseconds(200), ShutdownGrace = TimeSpan.FromSeconds(1),
        };
        tweak?.Invoke(o);
        return o;
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Runner_WorkerFreezesPastLease_OtherWorkerFinishesAndZombieWriteIsFenced()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var jobId = await Scheduler(factory).EnqueueAsync(BlockKind, Guid.NewGuid(), null, null, CancellationToken.None);

        // Worker A claims the job and then "dies": its heartbeat never runs (as after kill -9 or a long pause) and its
        // handler hangs. Options are built directly so the 1 h heartbeat skips validation.
        var aStarted = new TaskCompletionSource();
        var aRelease = new TaskCompletionSource();
        var aLog = new ListLogger<JobRunner>();
        var a = Runner(factory, Fast("worker-a", o => o.HeartbeatInterval = TimeSpan.FromHours(1)),
            new DelegateHandler(BlockKind, async (_, _) => { aStarted.TrySetResult(); await aRelease.Task; }), aLog);
        await a.StartAsync(CancellationToken.None);
        await aStarted.Task.WaitAsync(Timeout);
        (await LoadAsync(factory, jobId)).ShouldSatisfyAllConditions(
            j => j.Status.ShouldBe(JobStatus.Running),
            j => j.LeaseOwner.ShouldBe("worker-a"),
            j => j.FencingToken.ShouldBe(1));

        // Worker B may only take it once A's lease (2 s, database clock) has expired.
        var bRan = new TaskCompletionSource<long>();
        var b = Runner(factory, Fast("worker-b"), new DelegateHandler(BlockKind, (ctx, _) => { bRan.TrySetResult(ctx.FencingToken); return Task.CompletedTask; }));
        var sw = Stopwatch.StartNew();
        await b.StartAsync(CancellationToken.None);
        (await bRan.Task.WaitAsync(Timeout)).ShouldBe(2);
        sw.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(1));

        var done = await WaitForAsync(factory, jobId, j => j.Status == JobStatus.Done);
        done.LeaseOwner.ShouldBe("worker-b");
        done.FencingToken.ShouldBe(2);
        done.Attempts.ShouldBe(2);

        // A wakes up and tries to complete with its stale token: zero rows, nothing changes.
        aRelease.SetResult();
        await WaitUntilAsync(() => aLog.Messages.Any(m => m.Contains("Lost the lease", StringComparison.Ordinal)));
        (await new JobQueue(factory, Options.Create(Fast("x"))).CompleteAsync(jobId, 1, [], CancellationToken.None)).ShouldBeFalse();
        var after = await LoadAsync(factory, jobId);
        after.CompletedAt.ShouldBe(done.CompletedAt);
        after.FencingToken.ShouldBe(2);

        await StopAsync(a, b);
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Runner_LeaseTakenWhileRunning_HandlerCancelledByHeartbeat()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var jobId = await Scheduler(factory).EnqueueAsync(BlockKind, null, null, null, CancellationToken.None);
        var started = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        var runner = Runner(factory, Fast("worker-a"), new DelegateHandler(BlockKind, async (_, ct) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        }));
        await runner.StartAsync(CancellationToken.None);
        await started.Task.WaitAsync(Timeout);

        // Another owner fenced the job (what a second worker's claim does).
        await ExecAsync(cs, $"""UPDATE "Jobs" SET "FencingToken" = "FencingToken" + 1, "LeaseOwner" = 'thief' WHERE "Id" = '{jobId}'""");

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var job = await LoadAsync(factory, jobId);
        job.Status.ShouldBe(JobStatus.Running); // untouched: it belongs to the thief now
        job.LeaseOwner.ShouldBe("thief");
        await StopAsync(runner);
    }

    [Fact]
    [Trait("Id", "PL-T21")]
    public async Task Runners_TwoQueuedJobsForOneIncident_NeverRunningAtTheSameTime()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var incident = Guid.NewGuid();
        var other = Guid.NewGuid();

        // The unique index already stops two active jobs per incident; drop it here to prove the claim query's own
        // guard (defence in depth, and the state legacy rows or manual inserts could produce).
        await ExecAsync(cs, """DROP INDEX "UX_Jobs_ActivePerIncident" """);
        await ExecAsync(cs, $"""
            INSERT INTO "Jobs" ("Id", "Kind", "IncidentId", "Status", "NotBefore", "FencingToken", "Attempts", "CreatedAt") VALUES
            (gen_random_uuid(), '{BlockKind}', '{incident}', 'Queued', now(), 0, 0, now()),
            (gen_random_uuid(), '{BlockKind}', '{incident}', 'Queued', now(), 0, 0, now()),
            (gen_random_uuid(), '{BlockKind}', '{other}', 'Queued', now(), 0, 0, now())
            """);

        var running = new ConcurrentDictionary<Guid, int>();
        DelegateHandler Handler() => new(BlockKind, async (ctx, ct) =>
        {
            running.AddOrUpdate(ctx.IncidentId!.Value, 1, (_, n) => n + 1);
            await Task.Delay(TimeSpan.FromMilliseconds(800), ct);
            running.AddOrUpdate(ctx.IncidentId!.Value, 0, (_, n) => n - 1);
        });

        var a = Runner(factory, Fast("worker-a", o => o.Slots = 2), Handler());
        var b = Runner(factory, Fast("worker-b", o => o.Slots = 2), Handler());
        await a.StartAsync(CancellationToken.None);
        await b.StartAsync(CancellationToken.None);

        var maxRunning = 0;
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            var (runningForIncident, remaining) = await CountAsync(cs, incident);
            maxRunning = Math.Max(maxRunning, runningForIncident);
            if (remaining == 0)
            {
                break;
            }

            await Task.Delay(50);
        }

        maxRunning.ShouldBe(1);
        (await CountAsync(cs, incident)).Remaining.ShouldBe(0);
        (await LoadAllAsync(factory)).ShouldAllBe(j => j.Status == JobStatus.Done);
        await StopAsync(a, b);
    }

    [Fact]
    [Trait("Id", "PL-T21")]
    public async Task Enqueue_SecondActiveJobForIncident_ReturnsExistingId()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var scheduler = Scheduler(factory);
        var incident = Guid.NewGuid();

        var first = await scheduler.EnqueueAsync(JobKinds.IncidentRun, incident, null, null, CancellationToken.None);
        var second = await scheduler.EnqueueAsync(JobKinds.IncidentRun, incident, null, null, CancellationToken.None);
        var unrelated = await scheduler.EnqueueAsync(JobKinds.IncidentRun, Guid.NewGuid(), null, null, CancellationToken.None);

        second.ShouldBe(first);
        unrelated.ShouldNotBe(first);
        (await LoadAllAsync(factory)).Count.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Claim_JobWithFutureNotBefore_NotClaimedEarlyThenClaimed()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var queue = new JobQueue(factory, Options.Create(Fast("timer")));
        var dbNow = await DbNowAsync(cs);
        var jobId = await Scheduler(factory).EnqueueAsync("test.timer", null, null, dbNow.AddSeconds(2), CancellationToken.None);

        (await queue.ClaimAsync("timer", CancellationToken.None)).ShouldBeNull();
        await Task.Delay(TimeSpan.FromSeconds(1));
        (await queue.ClaimAsync("timer", CancellationToken.None)).ShouldBeNull();

        ClaimedJob? claimed = null;
        await WaitUntilAsync(async () => (claimed = await queue.ClaimAsync("timer", CancellationToken.None)) is not null);
        claimed!.Id.ShouldBe(jobId);
        (await DbNowAsync(cs)).ShouldBeGreaterThanOrEqualTo(dbNow.AddSeconds(2));
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Enqueue_WithinActivity_StoresW3CTraceParentAndRunnerContinuesTrace()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is "Sentinel.Worker" or "test",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        using var source = new ActivitySource("test");

        Guid jobId;
        ActivityTraceId traceId;
        using (var parent = source.StartActivity("api request"))
        {
            parent.ShouldNotBeNull();
            traceId = parent.TraceId;
            jobId = await Scheduler(factory).EnqueueAsync(BlockKind, null, null, null, CancellationToken.None);
        }

        (await LoadAsync(factory, jobId)).TraceParent.ShouldStartWith($"00-{traceId}-");

        var seen = new TaskCompletionSource<ActivityTraceId>();
        var runner = Runner(factory, Fast("w"), new DelegateHandler(BlockKind, (_, _) =>
        {
            seen.TrySetResult(Activity.Current!.TraceId);
            return Task.CompletedTask;
        }));
        await runner.StartAsync(CancellationToken.None);
        (await seen.Task.WaitAsync(Timeout)).ShouldBe(traceId);
        await StopAsync(runner);
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Runner_HandlerSchedulesTimerForOwnIncident_InsertedOnCompletion()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var scheduler = Scheduler(factory);
        var incident = Guid.NewGuid();
        var jobId = await scheduler.EnqueueAsync(JobKinds.IncidentRun, incident, null, null, CancellationToken.None);
        var nextId = new TaskCompletionSource<Guid>();

        // What Dev 2's orchestrator does: "wait 3 healthy minutes" = schedule itself with a future NotBefore.
        var runner = Runner(factory, Fast("w"), new DelegateHandler(JobKinds.IncidentRun, async (_, ct) =>
        {
            var payload = JsonDocument.Parse("""{"step":"verify"}""").RootElement;
            nextId.TrySetResult(await scheduler.EnqueueAsync(JobKinds.IncidentRun, incident, payload, DateTimeOffset.UtcNow.AddMinutes(3), ct));
        }));
        await runner.StartAsync(CancellationToken.None);

        var next = await nextId.Task.WaitAsync(Timeout);
        next.ShouldNotBe(jobId);
        await WaitForAsync(factory, jobId, j => j.Status == JobStatus.Done);
        var timer = await WaitForAsync(factory, next, j => j.Status == JobStatus.Queued);
        timer.IncidentId.ShouldBe(incident);
        timer.Payload.ShouldNotBeNull().ShouldContain("verify");
        timer.NotBefore.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(2));
        await StopAsync(runner);
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Runner_HandlerKeepsFailing_RetriedWithBackoffThenDead()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var jobId = await Scheduler(factory).EnqueueAsync(BlockKind, null, null, null, CancellationToken.None);
        var attempts = 0;
        var log = new ListLogger<JobRunner>();
        var runner = Runner(factory, Fast("w", o => o.MaxAttempts = 3), new DelegateHandler(BlockKind, (_, _) =>
        {
            Interlocked.Increment(ref attempts);
            throw new InvalidOperationException("boom");
        }), log);
        await runner.StartAsync(CancellationToken.None);

        var dead = await WaitForAsync(factory, jobId, j => j.Status == JobStatus.Dead);
        dead.Attempts.ShouldBe(3);
        dead.LastError.ShouldNotBeNull().ShouldContain("boom");
        dead.CompletedAt.ShouldNotBeNull();
        attempts.ShouldBe(3);
        log.Messages.ShouldContain(m => m.Contains("gave up", StringComparison.Ordinal));
        await StopAsync(runner);
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Runner_UnknownKind_FailedWithoutRetry()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var jobId = await Scheduler(factory).EnqueueAsync("no.such.kind", null, null, null, CancellationToken.None);
        var runner = Runner(factory, Fast("w"), new DelegateHandler(BlockKind, (_, _) => Task.CompletedTask));
        await runner.StartAsync(CancellationToken.None);

        var failed = await WaitForAsync(factory, jobId, j => j.Status == JobStatus.Failed);
        failed.Attempts.ShouldBe(1);
        failed.LastError.ShouldNotBeNull().ShouldContain("no.such.kind");
        await StopAsync(runner);
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Runner_GracefulShutdown_ReleasesRunningJobWithoutSpendingAnAttempt()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        var jobId = await Scheduler(factory).EnqueueAsync(BlockKind, null, null, null, CancellationToken.None);
        var started = new TaskCompletionSource();
        var runner = Runner(factory, Fast("w", o => o.ShutdownGrace = TimeSpan.FromMilliseconds(300)), new DelegateHandler(BlockKind, async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout, ct);
        }));
        await runner.StartAsync(CancellationToken.None);
        await started.Task.WaitAsync(Timeout);

        await runner.StopAsync(CancellationToken.None);

        var job = await LoadAsync(factory, jobId);
        job.Status.ShouldBe(JobStatus.Queued);
        job.Attempts.ShouldBe(0);
        job.LeaseOwner.ShouldBeNull();
        runner.Dispose();
    }

    [Fact]
    [Trait("Id", "PL-T20")]
    public async Task Prune_OldAndNewTelemetry_DeletesOnlyOldInBatchesAndReschedules()
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var factory = PostgresFixture.CreateFactory(cs);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            var old = DateTimeOffset.UtcNow.AddHours(-7);
            var fresh = DateTimeOffset.UtcNow.AddMinutes(-5);
            for (var i = 0; i < 5; i++)
            {
                db.Add(new TelemetryLog { ServiceName = "s", Environment = "e", Timestamp = old, Severity = "Info", Body = "old" });
                db.Add(new TelemetrySpan { TraceId = "t" + i, SpanId = "s" + i, ServiceName = "s", Name = "old", StartTime = old, DurationMs = 1 });
            }

            db.Add(new TelemetryLog { ServiceName = "s", Environment = "e", Timestamp = fresh, Severity = "Info", Body = "new" });
            db.Add(new TelemetrySpan { TraceId = "tn", SpanId = "sn", ServiceName = "s", Name = "new", StartTime = fresh, DurationMs = 1 });
            await db.SaveChangesAsync();
        }

        var handler = new TelemetryPruneHandler(factory, Options.Create(new PruneOptions { BatchSize = 2, BatchPause = TimeSpan.FromMilliseconds(10) }),
            new ListLogger<TelemetryPruneHandler>());
        var context = new JobContext(Guid.NewGuid(), JobKinds.TelemetryPrune, null, null, 1, 1, null);
        await handler.HandleAsync(context, CancellationToken.None);

        await using (var db = PostgresFixture.CreateContext(cs))
        {
            (await db.Set<TelemetryLog>().Select(l => l.Body).ToListAsync()).ShouldBe(["new"]);
            (await db.Set<TelemetrySpan>().Select(s => s.Name).ToListAsync()).ShouldBe(["new"]);
        }

        context.Continuations.ShouldHaveSingleItem().Kind.ShouldBe(JobKinds.TelemetryPrune);
        context.Continuations[0].NotBefore.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(9));

        // Seeding the chain twice leaves one queued prune job.
        await TelemetryPruneHandler.EnsureScheduledAsync(factory, CancellationToken.None);
        await TelemetryPruneHandler.EnsureScheduledAsync(factory, CancellationToken.None);
        (await LoadAllAsync(factory)).Count(j => j.Kind == JobKinds.TelemetryPrune).ShouldBe(1);
    }

    private static PostgresJobScheduler Scheduler(IDbContextFactory<SentinelDbContext> factory) =>
        new(new JobQueue(factory, Options.Create(new JobOptions())));

    private static JobRunner Runner(IDbContextFactory<SentinelDbContext> factory, JobOptions options, IJobHandler handler, ILogger<JobRunner>? logger = null)
    {
        var services = new ServiceCollection().AddSingleton<IJobHandler>(handler).BuildServiceProvider();
        return new JobRunner(
            new JobQueue(factory, Options.Create(options)),
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options),
            new OpenGate(),
            [],
            logger ?? new ListLogger<JobRunner>());
    }

    private static async Task StopAsync(params JobRunner[] runners)
    {
        foreach (var runner in runners)
        {
            await runner.StopAsync(CancellationToken.None);
            runner.Dispose();
        }
    }

    private static async Task<Job> LoadAsync(IDbContextFactory<SentinelDbContext> factory, Guid id)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Set<Job>().AsNoTracking().SingleAsync(j => j.Id == id);
    }

    private static async Task<List<Job>> LoadAllAsync(IDbContextFactory<SentinelDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Set<Job>().AsNoTracking().ToListAsync();
    }

    private static async Task<Job> WaitForAsync(IDbContextFactory<SentinelDbContext> factory, Guid id, Func<Job, bool> condition)
    {
        Job? job = null;
        await WaitUntilAsync(async () => condition(job = await LoadAsync(factory, id)));
        return job!;
    }

    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not met in time.");
            }

            await Task.Delay(50);
        }
    }

    private static async Task<(int Running, int Remaining)> CountAsync(string cs, Guid incident)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """SELECT count(*) FILTER (WHERE "Status" = 'Running'), count(*) FILTER (WHERE "Status" IN ('Queued', 'Running')) FROM "Jobs" WHERE "IncidentId" = @i""", conn);
        cmd.Parameters.AddWithValue("i", incident);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return ((int)reader.GetInt64(0), (int)reader.GetInt64(1));
    }

    private static async Task<DateTimeOffset> DbNowAsync(string cs)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT now()", conn);
        return new DateTimeOffset((DateTime)(await cmd.ExecuteScalarAsync())!, TimeSpan.Zero);
    }

    private static async Task ExecAsync(string cs, string sql)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class DelegateHandler(string kind, Func<JobContext, CancellationToken, Task> run) : IJobHandler
    {
        public string Kind => kind;

        public Task HandleAsync(JobContext context, CancellationToken ct) => run(context, ct);
    }

    private sealed class OpenGate : IStartupGate
    {
        public Task WaitAsync(CancellationToken ct) => Task.CompletedTask;
    }
}

/// <summary>Collects formatted log messages.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<string> _messages = new();

    public IReadOnlyCollection<string> Messages => _messages;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        _messages.Enqueue(formatter(state, exception));
}
