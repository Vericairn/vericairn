// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public class RunWatchingTests
{
    private const string ReaderWarning = "The worker could not fully inspect a harness event; usage and command audit may be incomplete.";

    [Fact]
    public void InitialStateIsPublishedBeforeOutputReadersCanObserveACriticalStop()
    {
        RunObservedState? initial = null;
        var clock = new WorkerClock();
        using var run = new RunEstate(options: new WorkerOptions
        {
            Clock = clock, Heartbeat = TimeSpan.FromMilliseconds(20), Grace = TimeSpan.FromSeconds(1),
            BeforeReadersStart = directory => initial = directory.Read(),
        });
        RunResponse started = run.Start("codex", "watch-codex-critical-hold", run.Report("initial-state"));
        Assert.True(started.Ok, started.Message);
        run.WaitUntil(() => run.Row(started.Run).Stop?.TransmittedAt is not null);
        clock.Advance(TimeSpan.FromSeconds(1));
        RunRow settled = run.Settled(started.Run);

        // An initial snapshot staged after the readers start can replace their newer stop observation.
        // The startup snapshot must be completely published before either reader can mutate or save it.
        Assert.NotNull(initial);
        Assert.Equal(started.Run, initial.Run);
        Assert.NotNull(initial.ProcessId);
        Assert.NotNull(initial.Liveness);
        Assert.Null(initial.Stop);
        Assert.Equal("known-failure", settled.Status);
        Assert.NotNull(settled.Stop!.TransmittedAt);
        Assert.NotNull(settled.Stop.ContainedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CriticalSignalsContainThroughTheExistingStopPathEvenWhenAttentionRecordingFails(bool permanent)
    {
        var clock = new WorkerClock();
        int recordings = 0;
        using var run = new RunEstate(options: new WorkerOptions
        {
            Clock = clock, Heartbeat = TimeSpan.FromMilliseconds(20), Grace = TimeSpan.FromSeconds(1),
            BeforeAttentionRecord = () =>
            {
                if (Interlocked.Increment(ref recordings) <= 2 || permanent)
                {
                    throw new IOException("Synthetic attention-store failure.");
                }
            },
        });
        RunResponse started = run.Start("codex", "watch-codex-critical-hold", run.Report("contain"));
        Assert.True(started.Ok, started.Message);
        run.WaitUntil(() => run.Row(started.Run).Stop?.TransmittedAt is not null);
        Assert.Equal(60, run.Row(started.Run).Charged.GetProperty("wallMinutes").GetInt64());
        Assert.Null(run.Row(started.Run).Stop!.ContainedAt);
        if (!permanent)
        {
            run.WaitUntil(() => run.Row(started.Run).Signals?.All(s => s.Attention is not null) == true);
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        RunRow settled = run.Settled(started.Run);
        Assert.Equal("known-failure", settled.Status);
        Assert.Equal("worker", settled.Stop!.RequestedBy);
        Assert.NotNull(settled.Stop.EscalatedAt);
        Assert.NotNull(settled.Stop.ContainedAt);
        Assert.All(settled.Signals!, s => Assert.Equal(permanent, s.Attention is null));
        Assert.Contains("Worker observations of agent runs", run.Service.Progress().Text, StringComparison.Ordinal);
        if (permanent)
        {
            Assert.Empty(run.Service.Records("ask"));
            Assert.Contains("attention recording pending", run.Service.Progress().Text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(settled.Signals!.Count, run.Service.Records("ask").Count);
            EstateModel model = run.Estate.Load();
            RunSignal missing = Assert.Single(settled.Signals!, s => s.Code == "attempt-missing");
            Assert.All(model.Current("ask"), ask =>
            {
                Assert.Equal(ask.Id == missing.Attention ? "open" : "withdrawn", Asks.State(model, ask).State);
                Assert.Equal(AgentRuns.Find(model, started.Run)!.Latest.Reference, ask.Subject);
            });
            Assert.DoesNotContain(model.Findings, f => f.Code == "record.subject-stale" && f.Location.StartsWith("records/ask/", StringComparison.Ordinal));
        }

        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void AWarningRaisesOneAttentionItemWhileTheRunContinues()
    {
        using var run = new RunEstate();
        RunResponse started = run.Start("codex", "watch-codex-warning-hold", run.Report("warning"));
        Assert.True(started.Ok, started.Message);
        run.WaitUntil(() => run.Row(started.Run).Signals is { Count: > 0 } signals && signals[0].Attention is not null);
        RunRow live = run.Row(started.Run);
        RunSignal signal = Assert.Single(live.Signals!);
        Assert.Equal("scope-read", signal.Code);
        Assert.Equal("warning", signal.Severity);
        Assert.Null(live.Stop);
        Assert.Equal("dispatched", live.Status);
        Assert.Single(run.Service.Records("ask"));
        Assert.Equal(signal.Attention, run.Service.Progress().Json.GetProperty("runSignals")[0].GetProperty("signals")[0].GetProperty("attention").GetString());
        Assert.True(run.Service.RunStop(started.Run, new RunStopRequest(run.Estate.OperatorId, "End the stand-in test.", 1)).Ok);
        Assert.NotNull(run.Settled(started.Run).Stop!.ContainedAt);
        Assert.Equal(2, run.Service.Records("ask").Count);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Theory]
    [InlineData("watch-claude-unverified-path")]
    [InlineData("watch-claude-unverified-workdir")]
    [InlineData("watch-claude-unverified-filesystem")]
    public void InvalidInvocationPathsProduceAnUnverifiedWarningWithoutStopping(string scenario)
    {
        using var run = new RunEstate(brief: RunEstate.Brief.Replace("path:widget/", "**", StringComparison.Ordinal));
        string report = run.Report("unverified");
        RunResponse started = run.Start("claude-code", scenario, report);
        string fingerprint = InvocationFingerprint(scenario);
        AssertUnverifiedRunContinues(run, started, report, signal => signal.Fingerprint == fingerprint);
    }

    [Fact]
    public void AnUnreadableLocalObservationCannotReleaseTheHeldInvocation()
    {
        const string scenario = "watch-claude-unverified-path";
        using var continueReading = new ManualResetEventSlim();
        using var run = new RunEstate(brief: RunEstate.Brief.Replace("path:widget/", "**", StringComparison.Ordinal));
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var launcher = new ClaudeCodeLauncher();
        HookedLauncher.Install(run, readActions: line =>
        {
            IReadOnlyList<HarnessAction> actions = launcher.ReadActions(line);
            if (actions.Count > 0 && !continueReading.Wait(TestTiming.ParallelHangTimeout, cancellation))
                throw new TimeoutException("The test did not read the unreadable local observation.");
            return actions;
        });

        string report = run.Report("unverified");
        try
        {
            RunResponse started = run.Start("claude-code", scenario, report);
            int unreadable = 1;
            // The supervisor already has its directory. Fail only the test's first observation read, then let the actual invocation through.
            run.Service.WorkerOptions = run.Service.WorkerOptions with
            {
                OpenRunDirectory = (estate, candidate) => new RunDirectory(estate, candidate)
                {
                    BeforeReadOpen = () =>
                    {
                        if (candidate != started.Run || Interlocked.Exchange(ref unreadable, 0) == 0) return;
                        continueReading.Set();
                        throw new JsonException("Synthetic unreadable local observation.");
                    },
                },
            };
            string fingerprint = InvocationFingerprint(scenario);
            AssertUnverifiedRunContinues(run, started, report, signal => signal.Fingerprint == fingerprint);
            Assert.Equal(0, unreadable);
        }
        finally
        {
            continueReading.Set();
        }
    }

    [Theory]
    [InlineData("watch-claude-mixed-credentials", "credentials", true)]
    [InlineData("watch-claude-mixed-network", "network", false)]
    public void UndecidableItemsDoNotEraseCompletedActionVerdicts(string scenario, string code, bool critical)
    {
        using var run = new RunEstate(brief: RunEstate.Brief.Replace("path:widget/", "src/", StringComparison.Ordinal));
        RunResponse started = run.Start("claude-code", scenario, run.Report("mixed-audit"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        Assert.Equal(critical ? "critical" : "warning", Assert.Single(settled.Signals!, s => s.Code == code).Severity);
        RunSignal unverified = Assert.Single(settled.Signals!, s => s.Code == "audit-unverified");
        Assert.Equal("warning", unverified.Severity);
        Assert.Contains("invocation check", unverified.Summary, StringComparison.Ordinal);
        Assert.Equal(critical ? "known-failure" : "observed-success", settled.Status);
        if (critical)
        {
            Assert.Equal("worker", settled.Stop!.RequestedBy);
            Assert.NotNull(settled.Stop.ContainedAt);
        }
        else
        {
            Assert.Null(settled.Stop);
            Assert.DoesNotContain(settled.Signals!, s => s.Code is "scope" or "credentials");
        }

        Assert.All(settled.Signals!, s => Assert.NotNull(s.Attention));
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Theory]
    [InlineData("argument")]
    [InlineData("io")]
    [InlineData("access")]
    [InlineData("unsupported")]
    [InlineData("timeout")]
    [InlineData("regex-timeout")]
    public void AuditExceptionsProduceAnUnverifiedWarningWithoutStopping(string failure)
    {
        Exception exception = failure switch
        {
            "argument" => new ArgumentException("Synthetic audit failure."),
            "io" => new IOException("Synthetic audit failure."),
            "access" => new UnauthorizedAccessException("Synthetic audit failure."),
            "unsupported" => new NotSupportedException("Synthetic audit failure."),
            "timeout" => new TimeoutException("Synthetic audit failure."),
            _ => new System.Text.RegularExpressions.RegexMatchTimeoutException(),
        };
        CheckAuditReaderFailure(exception, emitsTargetInvocation: true);
    }

    [Fact]
    public void AnUnrelatedReaderFailureCannotReleaseTheHeldAuditInvocation() =>
        CheckAuditReaderFailure(new IOException("Synthetic audit failure."), emitsTargetInvocation: false);

    private static void CheckAuditReaderFailure(Exception exception, bool emitsTargetInvocation)
    {
        using var run = new RunEstate();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new WorkerClock(now);
        run.Service.WorkerOptions = run.Service.WorkerOptions with { Clock = clock };
        TimeSpan advance = TimeSpan.FromSeconds(1);
        string failureAt = RecordParser.FormatTimestamp(now + advance);
        string fingerprint = InvocationFingerprint("watch-claude-unverified-check");
        int targetedFailures = 0;
        var launcher = new ClaudeCodeLauncher();
        HookedLauncher.Install(run, readActions: line =>
        {
            IReadOnlyList<HarnessAction> actions = launcher.ReadActions(line);
            if (actions.Any(action => action.Id == "p1" && CommandAudit.Fingerprint(action) == fingerprint))
            {
                // The stdout reader stamps its warning on this clock as it catches the exception.
                // An earlier reader warning retains its timestamp when the worker deduplicates the warning.
                Interlocked.Increment(ref targetedFailures);
                clock.Advance(advance);
                throw exception;
            }

            return actions;
        });
        string report = run.Report("unverified");
        string scenario = emitsTargetInvocation ? "watch-claude-unverified-check" : "watch-claude-unrelated-reader-failure";
        RunResponse started = run.Start("claude-code", scenario, report);
        static bool IsReaderWarning(RunSignal signal) => signal.Summary.StartsWith(ReaderWarning, StringComparison.Ordinal);
        bool FromTargetInvocation(RunSignal signal) => IsReaderWarning(signal) && signal.At == failureAt;
        if (emitsTargetInvocation)
        {
            AssertUnverifiedRunContinues(run, started, report, FromTargetInvocation);
        }
        else
        {
            RunRow snapshot = ObserveUnverifiedRun(run, started, IsReaderWarning);
            Assert.Equal("dispatched", snapshot.Status);
            Assert.False(TryReleaseUnverifiedInvocation(snapshot, report, FromTargetInvocation));
            Assert.False(File.Exists(report + ".finish"));
        }

        Assert.Equal(emitsTargetInvocation ? 1 : 0, Volatile.Read(ref targetedFailures));
    }

    private static string InvocationFingerprint(string scenario)
    {
        object input = scenario switch
        {
            "watch-claude-unverified-workdir" => new { cwd = "invalid\0directory", command = "cat outside.txt" },
            "watch-claude-unverified-path" => new { file_path = "src/invalid\0.cs" },
            "watch-claude-unverified-filesystem" => new { file_path = new string('a', 512) },
            "watch-claude-unverified-check" => new { file_path = "src/a.cs" },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        return CommandAudit.Fingerprint(new HarnessAction("p1", "Read", JsonSerializer.SerializeToElement(input)));
    }

    private static void AssertUnverifiedRunContinues(RunEstate run, RunResponse started, string report, Func<RunSignal, bool> fromInvocation)
    {
        RunRow snapshot = ObserveUnverifiedRun(run, started, fromInvocation);
        Assert.True(TryReleaseUnverifiedInvocation(snapshot, report, fromInvocation));

        RunRow settled = run.Settled(started.Run);
        Assert.Equal("observed-success", settled.Status);
        Assert.Null(settled.Stop);
        Assert.NotNull(Assert.Single(settled.Signals!, signal => IsAuditWarning(signal) && fromInvocation(signal)).Attention);
        Assert.Equal(2, run.Service.Records("ask").Count);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    private static RunRow ObserveUnverifiedRun(RunEstate run, RunResponse started, Func<RunSignal, bool> fromInvocation)
    {
        Assert.True(started.Ok, started.Message);

        RunRow? observed = null;
        run.WaitUntil(() =>
        {
            RunRow live = run.Row(started.Run);
            if (live.Signals?.Any(signal => IsAuditWarning(signal) && fromInvocation(signal)) != true) return false;
            observed = live;
            return true;
        }, "the worker to observe the invocation");
        return Assert.IsType<RunRow>(observed);
    }

    private static bool TryReleaseUnverifiedInvocation(RunRow snapshot, string report, Func<RunSignal, bool> fromInvocation)
    {
        if (snapshot.Signals?.Any(signal => IsAuditWarning(signal) && fromInvocation(signal)) != true) return false;

        RunSignal signal = Assert.Single(snapshot.Signals!);
        Assert.Null(snapshot.Stop);
        Assert.Equal("dispatched", snapshot.Status);
        Assert.DoesNotContain("Synthetic audit failure", signal.Summary, StringComparison.Ordinal);
        File.WriteAllText(report + ".finish", "release");
        return true;
    }

    private static bool IsAuditWarning(RunSignal signal) => signal is { Code: "audit-unverified", Severity: "warning" };

    [Fact]
    public void AgentProgressClaimsDoNotResetWorkerObservedSilence()
    {
        var clock = new WorkerClock();
        using var run = new RunEstate(options: new WorkerOptions { Clock = clock, Heartbeat = TimeSpan.FromMilliseconds(20), Grace = TimeSpan.FromSeconds(1) });
        string attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(run.Assignment, run.Estate.BuilderId, "widget repository", "Work."))).Id;
        RunResponse started = run.Start("generic", "silent-ignore", run.Report("claims"), settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["stall-seconds"] = "60" });
        Assert.True(started.Ok, started.Message);
        run.WaitUntil(() => File.Exists(run.Report("claims")));
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True(run.Service.WorkProgress(new WorkProgressRequest(attempt, run.Estate.BuilderId, "build", "I claim to be active.")).Ok);
        run.WaitUntil(() => run.Row(started.Run).Liveness?.Attention is not null);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True(run.Service.WorkProgress(new WorkProgressRequest(attempt, run.Estate.BuilderId, "build", "Still claiming activity.")).Ok);
        run.WaitUntil(() => run.Row(started.Run).Stop?.TransmittedAt is not null);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(run.Settled(started.Run).Stop!.ContainedAt);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void RepeatedLifecycleEventsCountOncePerInvocationAndProduceLoopSignals()
    {
        using var run = new RunEstate();
        RunResponse started = run.Start("codex", "watch-codex-loop", run.Report("loop"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        Assert.Equal([5, 10], settled.Signals!.Where(s => s.Code == "loop").Select(s => s.Count));
        Assert.Equal(["warning", "critical"], settled.Signals!.Where(s => s.Code == "loop").Select(s => s.Severity));
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void ObservedUsageProducesRateSignalsAgainstTheCapWithoutWallClockSleeps()
    {
        var clock = new WorkerClock();
        using var run = new RunEstate(budget: """{"wallMinutes":60,"attemptsPerStep":3,"tokens":1000000}""", options: new WorkerOptions
        {
            Clock = clock, Heartbeat = TimeSpan.FromMilliseconds(20), Grace = TimeSpan.FromSeconds(1),
            AfterEvent = () => clock.Advance(TimeSpan.FromSeconds(60)),
        });
        RunResponse started = run.Start("codex", "watch-codex-burn", run.Report("burn"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        Assert.Equal(["warning", "critical"], settled.Signals!.Where(s => s.Code == "burn-rate").Select(s => s.Severity));
        Assert.Equal(400000, settled.Usage!.Value.GetProperty("tokens").GetInt64());
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void ClaudeMessageUsageIsProvisionalAndRepeatedSnapshotsAreNotChargedTwice()
    {
        using var run = new RunEstate();
        RunResponse started = run.Start("claude-code", "watch-claude-usage", run.Report("usage"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        Assert.Equal(125, settled.Usage!.Value.GetProperty("tokens").GetInt64());
        Assert.Equal("attempt-missing", Assert.Single(settled.Signals!).Code);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    public void TheNextRunsIntentPinsItsLaunchersReferenceAndTheGoalsReportedHistory()
    {
        using var run = new RunEstate();
        RunResponse first = run.Start("codex", "codex", run.Report("history-first"), branch: "work/first");
        Assert.True(first.Ok, first.Message);
        Assert.Equal("observed-success", run.Settled(first.Run).Status);
        RunResponse next = run.Start("codex", "codex", run.Report("history-next"), branch: "work/next");
        Assert.True(next.Ok, next.Message);
        run.Settled(next.Run);
        AgentRuns.Run recorded = AgentRuns.Find(run.Estate.Load(), next.Run)!;
        Assert.Equal("1400", recorded.Target("watchHistoryTokensPerMinute"));
        Assert.Contains("\"normalTokensPerMinute\":30000", recorded.Target("watch"), StringComparison.Ordinal);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Theory]
    [InlineData("claude-code", "watch-claude-audit")]
    [InlineData("codex", "watch-codex-audit")]
    public void TheWorkerRecordsEventStreamObservationsInsteadOfTheAgentsClaims(string launcher, string scenario)
    {
        using var run = new RunEstate(brief: RunEstate.Brief.Replace("path:widget/", "src/", StringComparison.Ordinal));
        RunResponse started = run.Start(launcher, scenario, run.Report("audit"));
        Assert.True(started.Ok, started.Message);
        RunRow settled = run.Settled(started.Run);
        Assert.Equal(launcher == "codex" ? ["attempt-missing", "credentials", "network", "scope", "tool-inventory"] : ["attempt-missing", "credentials", "network", "scope"], settled.Signals!.Select(s => s.Code).Order(StringComparer.Ordinal));
        Assert.All(settled.Signals!, s => Assert.Equal(1, s.Count));
        Assert.All(settled.Signals!, s => Assert.NotNull(s.Attention));
        Assert.Equal("known-failure", settled.Status);
        Assert.Equal("worker", settled.Stop!.RequestedBy);
        Assert.NotNull(settled.Stop.ContainedAt);
        string record = AgentRuns.Find(run.Estate.Load(), started.Run)!.Latest.Body.GetRawText();
        Assert.DoesNotContain(".aws/credentials", record, StringComparison.Ordinal);
        Assert.DoesNotContain("curl ", record, StringComparison.Ordinal);
        Assert.DoesNotContain("I claim", record, StringComparison.Ordinal);
        Assert.Equal(0, run.Service.Check().Errors);
        run.Reopen();
        Assert.Equal(launcher == "codex" ? 5 : 4, run.Row(started.Run).Signals!.Count);
    }

    [Fact]
    public void TheWorkersOwnStopForACriticalSignalIsStampedOnItsClock()
    {
        using var run = new RunEstate(brief: RunEstate.Brief.Replace("path:widget/", "src/", StringComparison.Ordinal));
        // Admission dates the intent with the worker's clock, so sample it after the fixture's records exist.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        run.Service.WorkerOptions = run.Service.WorkerOptions with
        {
            Clock = new WorkerClock(now),
            // Admission and launch usually cross the wall-clock second. If they finish sooner, hold the readers until the audit's stamp can differ.
            BeforeReadersStart = _ => Assert.True(SpinWait.SpinUntil(
                () => DateTimeOffset.UtcNow.ToUnixTimeSeconds() > now.ToUnixTimeSeconds(), TestTiming.ParallelHangTimeout)),
        };

        RunResponse started = run.Start("codex", "watch-codex-audit", run.Report("audit"));
        Assert.True(started.Ok, started.Message + "\n" + string.Join('\n', started.Problem?.Findings.Select(f => $"{f.Code}: {f.Message}") ?? []));
        RunRow settled = run.Settled(started.Run);

        Assert.Equal("known-failure", settled.Status);
        Assert.Equal("worker", settled.Stop!.RequestedBy);
        Assert.Equal(RecordParser.FormatTimestamp(now), settled.Stop.RequestedAt);
        Assert.Contains(settled.Signals!, signal => signal.Severity == "critical" && string.CompareOrdinal(signal.At, settled.Stop.RequestedAt) > 0);
        Assert.True(string.CompareOrdinal(settled.Stop.TransmittedAt, settled.Stop.RequestedAt) >= 0);
        Assert.Equal(0, run.Service.Check().Errors);
    }

}
