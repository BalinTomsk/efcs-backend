using System.Runtime.CompilerServices;
using EnvService.Configuration;
using EnvService.Data;
using EnvService.Jobs;
using EnvService.Reads;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TUnit.Core;

namespace EnvService.Tests;

internal sealed class FakeEnv : IEnvStore
{
    public List<PendingJob> Pending { get; } = [];
    public List<StationStateRow> States { get; } = [];
    public List<StationDayRow> Days { get; } = [];
    public List<long> Marked { get; } = [];
    public List<int> Mirrored { get; } = [];
    public int FlowCalls;
    public int PressureCalls;

    public Task<int> MirrorStationsAsync(IReadOnlyList<StationMaster> stations, CancellationToken ct)
    {
        Mirrored.Add(stations.Count);
        return Task.FromResult(stations.Count);
    }

    public Task<FillResult> FillFlowAsync(CancellationToken ct)
    {
        FlowCalls++;
        return Task.FromResult(new FillResult(7));
    }

    public Task<FillResult> FillPressureAsync(CancellationToken ct)
    {
        PressureCalls++;
        return Task.FromResult(new FillResult(0));
    }

    public Task<IReadOnlyList<PendingJob>> PendingJobsAsync(CancellationToken ct) =>
        Task.FromResult((IReadOnlyList<PendingJob>)Pending.ToList());

    public Task<int> MarkHandedOverAsync(long upToJobRunId, CancellationToken ct)
    {
        Marked.Add(upToJobRunId);
        int n = Pending.RemoveAll(p => p.JobRunId <= upToJobRunId);
        return Task.FromResult(n);
    }

    public Task<IReadOnlyList<StationStateRow>> StationStatesAsync(CancellationToken ct) =>
        Task.FromResult((IReadOnlyList<StationStateRow>)States.ToList());

    public async IAsyncEnumerable<StationDayRow> StationDaysAsync([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (StationDayRow d in Days)
        {
            await Task.Yield();
            yield return d;
        }
    }
}

internal sealed class FakeFish : IFishStore
{
    public List<int> StateBatches { get; } = [];
    public List<int> DayBatches { get; } = [];
    public List<DateOnly> Trims { get; } = [];
    public List<StationMaster> Stations { get; } = [];
    public Exception? FailDays { get; set; }
    public int SpeciesResult { get; set; } = -1;
    public int ProbabilityResult { get; set; } = 1234;
    public List<string> FishCalls { get; } = [];

    public Task<int> PushSpeciesAsync(CancellationToken ct)
    {
        FishCalls.Add("species");
        return Task.FromResult(SpeciesResult);
    }

    public List<int[]> OnDayBefore { get; } = [];

    public Task<int> UpdateProbabilityAsync(IReadOnlyList<int> onDayBefore, CancellationToken ct)
    {
        OnDayBefore.Add([.. onDayBefore]);
        FishCalls.Add("probability");
        return Task.FromResult(ProbabilityResult);
    }

    public Task<IReadOnlyList<StationMaster>> StationListAsync(CancellationToken ct) =>
        Task.FromResult((IReadOnlyList<StationMaster>)Stations.ToList());

    public Task<int> PushStationStatesAsync(IReadOnlyList<StationStateRow> rows, CancellationToken ct)
    {
        StateBatches.Add(rows.Count);
        return Task.FromResult(rows.Count);
    }

    public Task<int> PushStationDaysAsync(IReadOnlyList<StationDayRow> rows, CancellationToken ct)
    {
        if (FailDays is not null)
        {
            return Task.FromException<int>(FailDays);
        }
        DayBatches.Add(rows.Count);
        return Task.FromResult(rows.Count);
    }

    public Task<int> TrimStationDaysAsync(DateOnly from, CancellationToken ct)
    {
        Trims.Add(from);
        return Task.FromResult(3);
    }
}

public class HandOverJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private static (HandOverJob Job, FakeEnv Env, FakeFish Fish, JobStatus Status, FakeTimeProvider Clock) Make(
        int batch = 2, StationCache? stations = null, DateTimeOffset? at = null)
    {
        var env = new FakeEnv();
        var fish = new FakeFish();
        var status = new JobStatus();
        var clock = new FakeTimeProvider(at ?? Now);
        var job = new HandOverJob(env, fish, stations ?? new StationCache(), status,
            Options.Create(new EnvOptions { PushBatchSize = batch, HandOverMaxAgeMinutes = 60 }), clock,
            NullLogger<HandOverJob>.Instance);
        return (job, env, fish, status, clock);
    }

    private static StationStateRow State(int sid) =>
        new(sid, "M" + sid, Now.UtcDateTime, 1, null, 8, null, 1, "STABLE", 1, 1, 1, 1, null, Now.UtcDateTime);

    private static StationDayRow Day(int sid, int d) =>
        new(sid, DateOnly.FromDateTime(Now.UtcDateTime).AddDays(d), 5, 7, 2, 10, 1, 755.3m, "STABLE", null, null, 1, 1, 1);

    [Test]
    public async Task PendingCycles_ArePushedInBatches_TrimmedAndMarkedUpToTheNewest()
    {
        var (job, env, fish, status, _) = Make(batch: 2);
        env.Pending.AddRange([new(10, "waterservice", "water-ca", Now.UtcDateTime), new(12, "weather", "open-ca", Now.UtcDateTime)]);
        env.States.AddRange([State(1), State(2), State(3)]);
        env.Days.AddRange([Day(1, 0), Day(1, 1), Day(2, 0), Day(2, 1), Day(3, 0)]);

        await job.RunOnceAsync(force: false, CancellationToken.None);

        await Assert.That(fish.StateBatches).IsEquivalentTo(new[] { 2, 1 });
        await Assert.That(fish.DayBatches).IsEquivalentTo(new[] { 2, 2, 1 });
        await Assert.That(fish.Trims).IsEquivalentTo(new[] { new DateOnly(2026, 11, 22) });
        await Assert.That(env.Marked).IsEquivalentTo(new[] { 12L });
        await Assert.That(env.FlowCalls).IsEqualTo(1);
        await Assert.That(env.PressureCalls).IsEqualTo(1);
        await Assert.That(status.Get(HandOverJob.Name)!.LastOk).IsEqualTo(true);
        await Assert.That(status.Get(HandOverJob.Name)!.LastResult!).Contains("cycles=2 flow=7 pressure=0-or-fresh states=3 days=5");
        await Assert.That(status.Get(HandOverJob.Name)!.LastResult!).Contains("probability=legacy");
    }

    [Test]
    public async Task LegacySource_RunsOnlyTheSpeciesCheck_NotTheProbabilityUpdate()
    {
        // env.sp_push_species answers -1 while env.Setting probability_source is legacy: then the update is not called.
        var (job, _, fish, _, _) = Make();
        await job.RunOnceAsync(force: true, CancellationToken.None);

        await Assert.That(fish.FishCalls).IsEquivalentTo(new[] { "species" });
    }

    [Test]
    public async Task EnvSource_PushesSpeciesThenUpdatesProbability_AfterThePushes()
    {
        var (job, env, fish, status, _) = Make();
        env.States.Add(State(1));
        fish.SpeciesResult = 0;

        await job.RunOnceAsync(force: true, CancellationToken.None);

        await Assert.That(fish.FishCalls).IsEquivalentTo(new[] { "species", "probability" });
        await Assert.That(fish.StateBatches).HasCount().EqualTo(1);
        await Assert.That(status.Get(HandOverJob.Name)!.LastResult!).Contains("probability=1234");
    }

    /// <summary>1 = Ontario, 2 = British Columbia, 3 = a station with no known zone (always the UTC date).</summary>
    private static StationCache ThreeStations()
    {
        StationInfo At(int sid, string? state, double lat, double lon) =>
            new(sid, "x", "x", "CA", state, lat, lon, 0, 2, "x", null, "", null, null, true, true, null, null);
        var cache = new StationCache();
        cache.Load([At(2, "BC", 49.20, -122.91), At(3, null, 49, -100), At(1, "ON", 43.47, -80.51)], Now.UtcDateTime);
        return cache;
    }

    [Test]
    [Arguments("2026-12-30T15:00:00Z", "")]
    [Arguments("2026-12-31T02:39:00Z", "1 2")] // 21:39 in Ontario, 18:39 in British Columbia, both on December 30
    [Arguments("2026-12-31T05:30:00Z", "2")]   // past midnight in Ontario only
    [Arguments("2026-07-01T04:30:00Z", "2")]   // daylight saving: 00:30 and 21:30
    [Arguments("2026-12-31T08:00:00Z", "")]
    public async Task Probability_StationsStillOnTheDayBeforeAreNamed(string utc, string expected)
    {
        var (job, _, fish, _, _) = Make(stations: ThreeStations(),
            at: DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));
        fish.SpeciesResult = 0;

        await job.RunOnceAsync(force: false, CancellationToken.None);

        await Assert.That(string.Join(' ', fish.OnDayBefore.Single())).IsEqualTo(expected);
    }

    [Test]
    public async Task Probability_MovesToTheNewDayAtEachMidnight_WithoutWaitingForACycle()
    {
        var (job, _, fish, _, clock) = Make(stations: ThreeStations(), at: new(2026, 12, 30, 23, 55, 0, TimeSpan.Zero));
        fish.SpeciesResult = 0;

        for (int poll = 0; poll < 110; poll++) // 9 hours of polls, 5 minutes apart
        {
            await job.RunOnceAsync(force: false, CancellationToken.None);
            clock.Advance(TimeSpan.FromMinutes(5));
        }

        string[] changes = [.. fish.OnDayBefore.Select(sids => string.Join(' ', sids))
            .Aggregate(new List<string>(), (seen, s) => { if (seen.Count == 0 || seen[^1] != s) seen.Add(s); return seen; })];
        await Assert.That(changes).IsEquivalentTo(new[] { "", "1 2", "2", "" });
        // the hourly runs plus at most one more for each of the three date changes
        await Assert.That(fish.OnDayBefore.Count).IsLessThanOrEqualTo(13);
    }

    [Test]
    public async Task Probability_AStationsMidnightRunsAtTheNextPoll()
    {
        var (job, _, fish, _, clock) = Make(stations: ThreeStations(), at: new(2026, 12, 31, 4, 57, 0, TimeSpan.Zero));
        fish.SpeciesResult = 0;

        await job.RunOnceAsync(force: false, CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(5));
        await job.RunOnceAsync(force: false, CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(5));
        await job.RunOnceAsync(force: false, CancellationToken.None);

        await Assert.That(fish.OnDayBefore.Select(s => string.Join(' ', s))).IsEquivalentTo(new[] { "1 2", "2" });
    }

    [Test]
    public async Task Probability_WithoutAStationListUsesTheUtcDate_ThenRunsAgain()
    {
        var stations = new StationCache();
        var (job, _, fish, _, clock) = Make(stations: stations, at: new(2026, 12, 31, 2, 39, 0, TimeSpan.Zero));
        fish.SpeciesResult = 0;

        await job.RunOnceAsync(force: false, CancellationToken.None);
        stations.Load([.. ThreeStations().Current!.BySid.Values], clock.GetUtcNow().UtcDateTime);
        clock.Advance(TimeSpan.FromMinutes(5));
        await job.RunOnceAsync(force: false, CancellationToken.None);

        await Assert.That(fish.OnDayBefore.Select(s => string.Join(' ', s))).IsEquivalentTo(new[] { "", "1 2" });
    }

    [Test]
    public async Task NothingPendingAndRecent_DoesNothing()
    {
        var (job, env, fish, _, clock) = Make();
        await job.RunOnceAsync(force: false, CancellationToken.None);     // first run: never handed over -> runs
        fish.StateBatches.Clear();
        env.FlowCalls = 0;
        clock.Advance(TimeSpan.FromMinutes(10));

        await job.RunOnceAsync(force: false, CancellationToken.None);

        await Assert.That(env.FlowCalls).IsEqualTo(0);
        await Assert.That(fish.Trims).HasCount().EqualTo(1);
    }

    [Test]
    public async Task NothingPendingButOlderThanMaxAge_RunsAnyway()
    {
        // The forecast window moves at midnight even when no collector finished a cycle.
        var (job, env, _, _, clock) = Make();
        await job.RunOnceAsync(force: false, CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(61));

        await job.RunOnceAsync(force: false, CancellationToken.None);

        await Assert.That(env.FlowCalls).IsEqualTo(2);
    }

    [Test]
    public async Task Force_RunsWithNothingPending_AndMarksNothing()
    {
        var (job, env, _, _, _) = Make();
        await job.RunOnceAsync(force: false, CancellationToken.None);
        await job.RunOnceAsync(force: true, CancellationToken.None);

        await Assert.That(env.FlowCalls).IsEqualTo(2);
        await Assert.That(env.Marked).HasCount().EqualTo(0);
    }

    [Test]
    public async Task AFailedPush_LeavesTheCyclesPending_AndIsRecorded()
    {
        var (job, env, fish, status, _) = Make();
        env.Pending.Add(new(5, "weather", "open-ca", Now.UtcDateTime));
        env.Days.Add(Day(1, 0));
        fish.FailDays = new TimeoutException("SQL Server timeout");

        JobRun? run = await job.RunOnceAsync(force: false, CancellationToken.None);

        await Assert.That(env.Marked).HasCount().EqualTo(0);
        await Assert.That(env.Pending).HasCount().EqualTo(1);
        await Assert.That(run!.LastOk).IsEqualTo(false);
        await Assert.That(run.Failures).IsEqualTo(1L);
        await Assert.That(run.LastResult!).Contains("SQL Server timeout");
    }

    [Test]
    public async Task Describe_NamesSkippedAndLockedFills()
    {
        // 0 = skipped (younger than 6 h) OR ran with no station qualifying: the procedure returns 0 for both.
        await Assert.That(HandOverJob.Describe(new FillResult(0))).IsEqualTo("0-or-fresh");
        await Assert.That(HandOverJob.Describe(new FillResult(-1))).IsEqualTo("locked");
        await Assert.That(HandOverJob.Describe(new FillResult(42))).IsEqualTo("42");
        await Assert.That(HandOverJob.DescribeProbability(-1)).IsEqualTo("legacy");
        await Assert.That(HandOverJob.DescribeProbability(-2)).IsEqualTo("locked");
    }
}

public class StationMirrorJobTests
{
    [Test]
    public async Task Mirror_SendsTheWholeMasterList_AndRecordsIt()
    {
        var env = new FakeEnv();
        var fish = new FakeFish();
        fish.Stations.Add(new StationMaster(1, "A", Guid.NewGuid(), "CA", "ON", 45, -79, -5, 2, "x", null, "", null, null,
            true, true, DateTime.UtcNow));
        fish.Stations.Add(fish.Stations[0] with { Sid = 2, Mli = "B" });
        var status = new JobStatus();
        var job = new StationMirrorJob(fish, env, status, Options.Create(new EnvOptions()),
            NullLogger<StationMirrorJob>.Instance);

        JobRun? run = await job.RunOnceAsync(CancellationToken.None);

        await Assert.That(env.Mirrored).IsEquivalentTo(new[] { 2 });
        await Assert.That(run!.LastOk).IsEqualTo(true);
        await Assert.That(run.LastResult!).StartsWith("stations=2");
    }
}
