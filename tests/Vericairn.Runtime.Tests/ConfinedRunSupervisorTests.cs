// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class ConfinedRunSupervisorTests
{
    [Theory]
    [InlineData("network", """{"url":"https://example.invalid/"}""")]
    [InlineData("scope-read", """{"file_path":"../outside-marker"}""")]
    [InlineData("credentials", """{"file_path":".aws/credentials"}""")]
    public async Task AConfinedObservationStopsTheHarnessAndInvalidatesItsQualification(string code, string input)
    {
        using var fixture = new RunEstate();
        string estate = fixture.Service.Session.Manifest.Estate;
        string qualification = Ulid.NewUlid().Value;
        string run = Ulid.NewUlid().Value;
        var directory = new RunDirectory(estate, run);
        directory.Create();
        string report = fixture.Report("confined-action");
        File.WriteAllText(report + ".action", input);
        var execution = RunEstate.Json($$$"""{"confinement":{"record":"{{{qualification}}}"}}""");
        using var changed = new FileSignal(directory.Path);
        using var abandon = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        RunSupervisor supervisor = RunSupervisor.Start(run, FakeHarness.Command("watch-claude-confined", report), fixture.Clone,
            fixture.Service.WorkerOptions.Environment!, new ClaudeCodeLauncher(), directory, fixture.Service.WorkerOptions, 60, null, execution: execution);
        Task<RunOutcome?> observing = Task.Run(() => supervisor.Supervise(abandon.Token), CancellationToken.None);
        try
        {
            await changed.UntilAsync(() => directory.Read()?.Signals.Any(signal => signal.Code == code) == true,
                "the confined action to reach the supervisor", TestContext.Current.CancellationToken);
            Assert.Contains(directory.Read()!.Signals, signal => signal.Code == code && signal.Severity == "critical");
            RunOutcome outcome = Assert.IsType<RunOutcome>(await observing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
            Assert.StartsWith($"Critical {code} signal", outcome.Stop?.Reason, StringComparison.Ordinal);
            Assert.NotNull(outcome.Stop?.ContainedAt);
            string marker = Path.Combine(VericairnHome.Path(), "estates", estate, "confinement", qualification + ".unverified");
            Assert.True(File.Exists(marker), "The supervisor must persist the confinement invalidation.");
        }
        finally
        {
            File.WriteAllText(report + ".finish", "exit");
            await abandon.CancelAsync();
            await supervisor.WhenNativeResourcesClosed.WaitAsync(TestTiming.HangTimeout, CancellationToken.None);
        }
    }
}
