// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

/// <summary>
/// From 0.9.6 (FIX-204; decision 01M9JRWET1HRMXKNP3FBAGZBDE): <c>changes push --json</c> prints one JSON result on standard output on
/// every path, the client's timeout included. On December 11, 2026 the estate flow read "no valid JSON response" because a push whose
/// client passed its deadline wrote only to standard error. A push stalled past its deadline before dispatch answers with its recorded
/// no-effect outcome and how the same command runs again, and the command answers only once that is recorded; a push that stalls before
/// its intent stops waiting, saying truthfully that nothing was written and the same command runs again. Time passes only on the
/// runtime's operation clock. The legacy scanner and transport outcomes come from the checked pipeline fixture because a public
/// standalone push now renders and holds before ordinary preparation.
/// </summary>
[Collection("cli")]
public sealed class ChangesDeadlineCommandTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APushStoppedAtItsDeadlinePrintsItsRecordedNoEffectOutcomeAsJson()
    {
        CliHarness.EnsureHome();
        using var push = new PushBench();
        // Once the intent is recorded, its scan stalls past the command's deadline and a stretch without progress.
        push.Scanner.BeforeScan = () =>
        {
            push.Clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true) + ClientOperation.StallLimit + TimeSpan.FromMinutes(1));
            Assert.True(SpinWait.SpinUntil(() => ClientOperationActivity.StopRequested, TestTiming.HangTimeout), "The client asks the push to stop at its next safe point.");
        };

        CliHarness.Outcome result = await Task.Run(() => push.Run(checkedTransport: true), Token).WaitAsync(TestTiming.HangTimeout, Token);

        Assert.True(result.Code == 1, result.Out + result.Err);
        Assert.True("known-failure" == result.Json.GetProperty("status").GetString() && result.Json.GetProperty("problem").ValueKind == JsonValueKind.Object, result.Out);
        Assert.Equal(EstateService.DeadlineStopCode, result.Json.GetProperty("problem").GetProperty("code").GetString());
        string operation = result.Json.GetProperty("operation").GetProperty("id").GetString()!;
        Assert.Equal("known-failure", EstateModel.BodyString(push.Service.Session.Load().Latest(push.Service.Session.Load().ById[operation]), "status"));
        Assert.Contains("--reconciliation", result.Json.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APushStalledAfterItsIntentAnswersOnlyOnceTheIntentIsSettled()
    {
        CliHarness.EnsureHome();
        var push = new PushBench();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        bool released = false;
        // Once the intent is recorded, its scan stalls with no progress.
        push.Scanner.BeforeScan = () =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            released = true;
        };

        Task<CliHarness.Outcome> running = Task.Run(() => push.Run(checkedTransport: true), Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
        for (int i = 0; i < 3; i++)
        {
            push.Clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true) + ClientOperation.StallLimit);
            await Task.Delay(50, Token);
        }

        // The intent is written, so the command keeps waiting however long the step stalls.
        Assert.False(running.IsCompleted);
        release.Set();
        CliHarness.Outcome result = await running.WaitAsync(TestTiming.HangTimeout, Token);

        // The command answered only after the step ended and the intent was settled at the next safe point: what it printed is what is
        // recorded at the moment its process would end. The runtime is closed right away, as the process's end closes it.
        Assert.True(released);
        RecordEnvelope intent = push.Service.Session.Load().Current("operation").Single(o => EstateModel.BodyString(o, "action") == "change-push");
        push.Dispose();
        Assert.Equal(1, result.Code);
        Assert.Equal("known-failure", result.Json.GetProperty("status").GetString());
        Assert.Equal(EstateService.DeadlineStopCode, result.Json.GetProperty("problem").GetProperty("code").GetString());
        Assert.Equal(intent.Id, result.Json.GetProperty("operation").GetProperty("id").GetString());
        Assert.Equal("known-failure", EstateModel.BodyString(intent, "status"));
        Assert.DoesNotContain("error:", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APushStalledBeforeItsIntentSaysNothingWasWrittenAndTheSameCommandRunsAgain()
    {
        CliHarness.EnsureHome();
        using var push = new PushBench();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        long writes = push.Service.Session.Writes;
        int stalled = 0;
        // The first judgment, before the intent is written, stalls with no progress.
        push.Service.Session.Judged = _ =>
        {
            if (Interlocked.Exchange(ref stalled, 1) == 1) return;
            entered.TrySetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            throw new IOException("The command's process ended.");
        };

        Task<CliHarness.Outcome> running = Task.Run(() => push.Run(), Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
        push.Clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true));
        await Task.Delay(50, Token);
        Assert.False(running.IsCompleted);
        push.Clock.Elapse(ClientOperation.StallLimit);
        CliHarness.Outcome result = await running.WaitAsync(TestTiming.HangTimeout, Token);
        long written = push.Service.Session.Writes;
        release.Set();
        await Task.Delay(100, Token);

        Assert.Equal(writes, written);
        Assert.Equal(124, result.Code);
        const string Resumes = "This command ran it in its own process, which ends here, so the action resumes with the same command: run it again.";
        // It says nothing was written first, never that the outcome is unknown, and names the command as typed.
        Assert.StartsWith("error: The command stopped before the operation wrote anything, so nothing was written. The vericairn changes push command passed its 15-minute deadline",
            Diagnostic(result.Err), StringComparison.Ordinal);
        Assert.EndsWith(Resumes, Diagnostic(result.Err), StringComparison.Ordinal);
        Assert.DoesNotContain("unknown", result.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("another process", result.Err, StringComparison.Ordinal);
        JsonElement json = result.Json;
        Assert.Equal("stopped-before-writing", json.GetProperty("status").GetString());
        Assert.Equal("stopped-before-writing", json.GetProperty("problem").GetProperty("code").GetString());
        Assert.False(json.GetProperty("outcomeUnknown").GetBoolean());
        Assert.False(json.TryGetProperty("operation", out _));
        Assert.Equal(Resumes, json.GetProperty("nextStep").GetString());
        Assert.Contains("judging the estate", json.GetProperty("stage").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OperatorDoneStalledBeforeItWritesNamesItselfAndSaysNothingWasWritten()
    {
        // The command is operator done: the stop names the command as typed, never an operation's internal name.
        CliHarness.EnsureHome();
        using var f = new OperatorCloseFixture();
        var clock = new ClientClock();
        f.Api.OperationClock = clock;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        int stalled = 0;
        f.Api.Session.Judged = _ =>
        {
            if (Interlocked.Exchange(ref stalled, 1) == 1) return;
            entered.TrySetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
            throw new IOException("The command's process ended.");
        };

        Task<CliHarness.Outcome> running = Task.Run(() => CliHarness.RunWithApi(f.Api, null, "--estate", f.Estate.Root, "--json", "operator", "done",
            new string('0', 26), "--by", f.Estate.OperatorId), Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
        clock.Elapse(ClientOperation.EffectDeadline);
        await Task.Delay(50, Token);
        clock.Elapse(ClientOperation.StallLimit);
        CliHarness.Outcome result = await running.WaitAsync(TestTiming.HangTimeout, Token);
        release.Set();
        await Task.Delay(100, Token);

        Assert.Equal(124, result.Code);
        Assert.StartsWith("error: The command stopped before the operation wrote anything, so nothing was written. The vericairn operator done command passed its 6-minute deadline",
            Diagnostic(result.Err), StringComparison.Ordinal);
        Assert.DoesNotContain("operator request done", result.Err, StringComparison.Ordinal);
        Assert.Equal("stopped-before-writing", result.Json.GetProperty("status").GetString());
    }

    [Fact]
    public void WhatTheClientSaysWhenItStopsWaitingIsTrueOfWhereTheOperationRan()
    {
        TimeSpan deadline = TimeSpan.FromMinutes(15);
        StoppedWrite Stopped(string? recorded, string? next, bool inProcess, bool interrupted, bool committed = true, bool ceiling = false) =>
            new("OperatorAct", deadline, ClientOperation.StallLimit, "judging the estate", recorded, next, inProcess, interrupted) { Committed = committed, Ceiling = ceiling };

        // In this process, before any record: the same command runs again, for operator act, close, answer and done alike.
        Assert.True(Stopped(null, null, true, false, committed: false).NothingWritten);
        Assert.Equal("This command ran it in its own process, which ends here, so the action resumes with the same command: run it again.",
            ClientBoundary.NextStep(Stopped(null, null, true, false, committed: false)));
        Assert.StartsWith("The vericairn operator act command passed its 15-minute deadline, and its client stopped waiting after a 15-minute stretch without progress while the runtime was judging the estate.",
            ClientBoundary.Describe(Stopped(null, null, true, false, committed: false), "operator act"), StringComparison.Ordinal);
        // At the ceiling, after it began writing: its records may be part-written, and the record's own step reconciles them.
        StoppedWrite ceiling = Stopped("01M9JJ4R3M793QQ2H718F7JX68", "Operation 01M9JJ4R3M793QQ2H718F7JX68 is recorded dispatched; observe it with vericairn changes observe --operation 01M9JJ4R3M793QQ2H718F7JX68 --by X",
            true, false, ceiling: true);
        Assert.False(ceiling.NothingWritten);
        Assert.StartsWith("The vericairn changes push command reached its 2-hour ceiling after the operation had begun writing", ClientBoundary.Describe(ceiling, "changes push"), StringComparison.Ordinal);
        Assert.Equal("Its records may be part-written. Operation 01M9JJ4R3M793QQ2H718F7JX68 is recorded dispatched; observe it with vericairn changes observe --operation 01M9JJ4R3M793QQ2H718F7JX68 --by X.",
            ClientBoundary.NextStep(ceiling));
        Assert.Equal("Its records may be part-written. Read what it recorded, with vericairn status, before running it again.",
            ClientBoundary.NextStep(Stopped(null, null, true, false, ceiling: true)));
        // Stopped at once by a second interrupt after it began writing: what it wrote stands.
        Assert.StartsWith("A second interrupt stopped it at once while the runtime was judging the estate.", ClientBoundary.Describe(Stopped(null, null, true, true)), StringComparison.Ordinal);
        Assert.Contains("the records it had written stand", ClientBoundary.NextStep(Stopped(null, null, true, true)), StringComparison.Ordinal);
        // A runtime in another process keeps running; only then is that said.
        Assert.StartsWith("The runtime serving it runs in another process", ClientBoundary.NextStep(Stopped(null, null, false, false)), StringComparison.Ordinal);
        // A step the runtime named stands first.
        Assert.Equal("The action resumes with the same command: vericairn operator record decision --by X --body -.",
            ClientBoundary.NextStep(Stopped("01M9JJ4R3M793QQ2H718F7JX68", "The action resumes with the same command: vericairn operator record decision --by X --body -", true, false)));
    }

    [Theory]
    [InlineData(ConsoleSpecialKey.ControlC)]
    [InlineData(ConsoleSpecialKey.ControlBreak)]
    public void TheConsoleInterruptKeepsTheProcessRunningAndASecondForcesTheStopOnEveryPlatform(ConsoleSpecialKey key)
    {
        // Lesson L-044: Console.CancelKeyPress raises Ctrl+C and Ctrl+Break on Windows and SIGINT and SIGQUIT elsewhere through the same
        // handler; it must keep the process running each time, so that the second interrupt reaches it and forces the stop.
        using var boundary = new ClientBoundary(TextWriter.Null);
        ConsoleCancelEventArgs Args() => (ConsoleCancelEventArgs)Activator.CreateInstance(typeof(ConsoleCancelEventArgs),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [key], null)!;
        boundary.Invoke(() =>
        {
            CancellationToken force = ClientInterrupt.Active!.Force;
            ConsoleCancelEventArgs first = Args();
            boundary.OnInterrupt(null, first);
            Assert.True(first.Cancel);
            Assert.True(boundary.Token.IsCancellationRequested);
            Assert.False(force.IsCancellationRequested);
            ConsoleCancelEventArgs second = Args();
            boundary.OnInterrupt(null, second);
            Assert.True(second.Cancel);
            Assert.True(force.IsCancellationRequested);
            return 0;
        }, json: false, output: null);
    }

    [Fact]
    public void ASecondInterruptForcesTheStopAfterTheFirstCancels()
    {
        using var boundary = new ClientBoundary(TextWriter.Null);
        CancellationToken force = default;
        int code = boundary.Invoke(() =>
        {
            force = ClientInterrupt.Active!.Force;
            boundary.Interrupt();
            Assert.True(boundary.Token.IsCancellationRequested);
            Assert.False(force.IsCancellationRequested);
            boundary.Interrupt();
            Assert.True(force.IsCancellationRequested);
            return 0;
        }, json: false, output: null);
        Assert.Equal(0, code);
        Assert.Null(ClientInterrupt.Active);
    }

    [Fact]
    public void APromptOnADeviceSaysTheCommandWaitsForThePersonsPresenceThereOnce()
    {
        var reader = new PresenceNoticeReader();
        PresenceNotice Prompt(int index, string? device) => new(index, "prompt", "operator record", 2, index - 1, [new("operation", "branch b", "records the push")],
            $"Signature {index} of 2: operation branch b: records the push", index) { Device = device, DeviceName = device is null ? null : "Operator Mac" };

        IReadOnlyList<PresenceLine> lines = reader.Read([Prompt(1, "01M4V4AB0CHYZ1230HF1STQ5H1"), Prompt(2, "01M4V4AB0CHYZ1230HF1STQ5H1")]);

        Assert.Equal("runtime: Signature 1 of 2: operation branch b: records the push\nruntime: asks on device Operator Mac (01M4V4AB0CHYZ1230HF1STQ5H1)\n"
            + PresenceNoticeReader.WaitingLine, lines[0].Text);
        Assert.Equal("runtime: Signature 2 of 2: operation branch b: records the push", lines[1].Text);
        Assert.Contains("up to 5 minutes for each signature", PresenceNoticeReader.WaitingLine, StringComparison.Ordinal);
        Assert.Equal("runtime: Signature 1 of 2: operation branch b: records the push", new PresenceNoticeReader().Read([Prompt(1, null)])[0].Text);
    }

    // The diagnostic line a command printed on standard error, beside the release-check notice every estate command may write.
    private static string Diagnostic(string error) => error.Split('\n').Single(line => line.StartsWith("error:", StringComparison.Ordinal));

    // An estate whose product declares the estate's own folder as its repository's clone, pushed through stand-ins for git and the scan.
    private sealed class PushBench : IDisposable
    {
        internal TestEstate Estate { get; } = new(3);
        internal EstateService Service { get; }
        internal ClientClock Clock { get; } = new();
        internal StandInScanner Scanner { get; } = new();
        private readonly string product;

        internal PushBench()
        {
            string repository = Estate.Add("resource", Estate.OperatorId,
                """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""").Id;
            product = Estate.Add("product", Estate.OperatorId, $$"""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
                 "changes":{"provider":"memory-pull-requests","repository":"{{repository}}","target":"main","requiredChecks":[]} }
                """).Id;
            RepositoryClones.Register(Estate.Estate.Id, repository, Estate.Root);
            Service = EstateService.Open(Estate.Root);
            Service.HostsEmbedded = true;
            Service.OperationClock = Clock;
            Service.Providers = new() { PushAdapter = new StandInPushAdapter(), SecretScanner = Scanner };
            Service.Providers.Register(new MemoryPullRequestProvider());
            SoftwareEffectReviews.Register(Service.Providers);
        }

        internal CliHarness.Outcome Run(bool checkedTransport = false)
        {
            IEstateApi api = Service;
            if (checkedTransport)
            {
                api = DispatchProxy.Create<IEstateApi, CheckedPushApi>();
                ((CheckedPushApi)api).Service = Service;
            }

            return CliHarness.RunWithApi(api, null, "--estate", Estate.Root, "--json", "changes", "push",
                "--product", product, "--branch", "work/change", "--head", new string('a', 40), "--by", Estate.OperatorId);
        }

        public void Dispose()
        {
            Service.Dispose();
            Estate.Dispose();
        }
    }

    public class CheckedPushApi : DispatchProxy
    {
        internal EstateService Service { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IEstateApi.ChangesPushAsync) && args is [ChangesPushRequest request, CancellationToken token]
                ? Service.ExerciseCheckedPushAsync(request, token)
                : targetMethod.Invoke(Service, args);
    }

    private sealed class StandInScanner : ISecretScanner
    {
        internal Action? BeforeScan { get; set; }

        public SecretScan Scan(string directory, PushPlan plan)
        {
            BeforeScan?.Invoke();
            return new("scanner", "1.0.0", plan.Range, "passed", 0);
        }
    }

    private sealed class StandInPushAdapter : IPushAdapter
    {
        private static readonly string Basis = new('b', 40);
        private string? remoteHead;

        public PushPlan Prepare(string directory, string remote, string branch, string target, string head) => Prepare(directory, remote, branch, target, head, []);

        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded) =>
            new(branch, target, head, Basis, remoteHead, Basis);

        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) => Push(directory, remote, plan, scan, []);

        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded) => remoteHead = plan.Head;

        public string? Observe(string directory, string remote, string branch) => remoteHead;

        public IReadOnlyList<PushedCommit> CommitMessages(string directory, PushPlan plan) => [new(plan.Head, "Fixture push.")];
    }
}
