// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Workers;
using Xunit.Sdk;

namespace Vericairn.Runtime.Tests;

public class QualifiedWatchTests
{
    [Fact]
    public async Task WatchQualificationTimesOutAnUnresponsiveVersionProbeAndDisposesItsFixture()
    {
        var configured = new TaskCompletionSource<(NativeProbe Fixture, string Gate, long ArmedAt)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<(Exception? Refusal, bool CustodyRestored)> qualification = Task.Run(() =>
        {
            bool priorCustody = ConfinementCanaries.UseStandInCustodies.Value;
            Exception? refusal = Record.Exception(() =>
            {
                using var run = new NativeRun("codex", newer: true, qualify: true, beforeInspection: probe =>
                {
                    configured.SetResult((probe, probe.HoldVersionProbe(), Stopwatch.GetTimestamp()));
                });
            });
            return (refusal, priorCustody == ConfinementCanaries.UseStandInCustodies.Value);
        });

        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task ready = await Task.WhenAny(configured.Task, qualification).WaitAsync(TestTiming.ParallelHangTimeout, cancellation);
        if (ready == qualification)
            Assert.Fail("The version hold was never configured. " + DescribeFailure((await qualification).Refusal));
        (NativeProbe fixture, string gate, long armedAt) = await configured.Task;
        try
        {
            // The watcher is needed only for the hold and must release its directory handle before fixture removal.
            using (var changed = new FileSignal(fixture.Root))
            {
                await changed.UntilAsync(() => File.Exists(gate), "the qualification version probe to reach its hold",
                    hangTimeout: TimeSpan.FromSeconds(30), cancellationToken: cancellation);
            }

            // The stand-in cannot reply until released. The shipped inventory probe has 30 seconds to refuse it.
            (Exception? refusal, bool custodyRestored) = await qualification.WaitAsync(TimeSpan.FromSeconds(45), cancellation);
            Assert.True(refusal is XunitException, DescribeFailure(refusal));
            Assert.True(refusal!.Message.Contains("qualification probes failed", StringComparison.Ordinal), DescribeFailure(refusal));
            Assert.True(Stopwatch.GetElapsedTime(armedAt) >= TimeSpan.FromSeconds(30), "The held probe was refused before its inventory deadline.");
            Assert.True(refusal.Data[NativeRun.EstateCleanupFailure] is null && refusal.Data[NativeRun.ProbeCleanupFailure] is null,
                DescribeFailure(refusal));
            Assert.True(custodyRestored);
            Assert.False(Directory.Exists(fixture.Root));
        }
        finally
        {
            if (!qualification.IsCompleted && Directory.Exists(fixture.Root))
            {
                try
                {
                    fixture.ReleaseVersionProbe();
                    await qualification.WaitAsync(TestTiming.ParallelHangTimeout, cancellation);
                }
                catch (Exception cleanup)
                {
                    // A pending qualification here follows a failed assertion or cancellation.
                    TestContext.Current.TestOutputHelper?.WriteLine("Version hold cleanup " + DescribeFailure(cleanup));
                }
            }
        }
    }

    [Fact]
    public void FixtureCleanupPreservesTheFirstFailure()
    {
        var original = new InvalidOperationException("Inert inspection failure.");
        Exception? refusal = Record.Exception(() => new NativeRun("codex", beforeInspection: probe =>
        {
            // Remove the owned directory first so the constructor's cleanup encounters a missing entry.
            probe.Dispose();
            throw original;
        }));

        Assert.True(ReferenceEquals(original, refusal), DescribeFailure(refusal));
        Assert.IsAssignableFrom<IOException>(original.Data[NativeRun.ProbeCleanupFailure]);
        Assert.Null(original.Data[NativeRun.EstateCleanupFailure]);
    }

    // Report only exception types, error numbers and code locations. An exception message can contain subprocess data.
    private static string DescribeFailure(Exception? failure) =>
        $"Qualification: {Describe(failure)}. Estate cleanup: {Describe(failure?.Data[NativeRun.EstateCleanupFailure] as Exception)}. "
        + $"Probe cleanup: {Describe(failure?.Data[NativeRun.ProbeCleanupFailure] as Exception)}.";

    private static string Describe(Exception? failure)
    {
        if (failure is null) return "no exception";
        string stack = string.Join(" <- ", new StackTrace(failure, fNeedFileInfo: false).GetFrames()
            .Select(frame => frame.GetMethod())
            .OfType<System.Reflection.MethodBase>()
            .Select(method => $"{method.DeclaringType?.Name}.{method.Name}")
            .Distinct(StringComparer.Ordinal)
            .Take(8));
        string native = failure is Win32Exception windows ? $", Win32 error {windows.NativeErrorCode}" : "";
        string inner = failure.InnerException is { } cause ? $", caused by {Describe(cause)}" : "";
        return $"{failure.GetType().Name} (0x{failure.HResult:x8}{native}) in [{stack}]{inner}";
    }

    [Theory]
    [InlineData("codex", false)]
    [InlineData("claude", false)]
    [InlineData("codex", true)]
    [InlineData("claude", true)]
    public void QualifiedRunsKeepRun01SelectionAndInventoryAndWatch01ToolChecks(string harness, bool ambient)
    {
        using var fixture = new NativeRun(harness, newer: true, qualify: true);
        fixture.Probe.Behavior("actions", ambient ? "ambient" : "admitted");
        RunResponse started = fixture.Start();
        Assert.True(started.Ok, started.Message);
        RunRow settled = fixture.Run.Settled(started.Run);
        Assert.Equal(ambient ? "known-failure" : "observed-success", settled.Status);
        if (ambient)
        {
            Assert.Contains(settled.Signals!, s => s.Code is "tool-inventory" or "execution" && s.Severity == "critical");
            Assert.NotNull(settled.Stop!.ContainedAt);
        }
        else
        {
            Assert.Equal("attempt-missing", Assert.Single(settled.Signals!).Code);
            Assert.Empty(settled.ExecutionObserved!.Value.GetProperty("discrepancies").EnumerateArray());
        }
        JsonElement execution = AgentRuns.Find(fixture.Run.Estate.Load(), started.Run)!.Intent.Body.GetProperty("execution");
        JsonElement environment = execution.GetProperty("environment");
        JsonElement inventory = environment.GetProperty("inventory");
        Assert.Equal(ContentHash.Sha256(CanonicalJson.SerializeUtf8(inventory)), environment.GetProperty("inventoryHash").GetString());
        Assert.Equal("model-a", execution.GetProperty("requested").GetProperty("model").GetString());
        Assert.Equal("disabled", execution.GetProperty("adapter").GetString());
        Assert.NotEmpty(execution.GetProperty("provenance").EnumerateArray());
        Assert.Contains(inventory.EnumerateArray(), c => c.GetProperty("kind").GetString() == "mcp" && c.GetProperty("id").GetString() == "vericairn");
        Assert.All(inventory.EnumerateArray().Where(c => c.GetProperty("kind").GetString() == "tool"), c =>
            Assert.Equal(harness == "codex" ? "0.160.0" : "2.1.297", c.GetProperty("version").GetString()));
        Assert.Equal(fixture.Qualification!.Id, execution.GetProperty("harnessAdmission").GetProperty("record").GetString());
        Assert.DoesNotContain(fixture.Probe.Root, execution.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Run.Service.Check().Errors);
    }
}
