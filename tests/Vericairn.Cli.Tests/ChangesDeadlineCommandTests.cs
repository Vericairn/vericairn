// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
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
/// client passed its deadline wrote only to standard error. A push stopped at its deadline before dispatch answers with its recorded
/// operation and how the same command runs again; a client that stops waiting on a stalled step prints the stage, the operation and the
/// observe command. Time passes only on the runtime's operation clock.
/// </summary>
[Collection("cli")]
public sealed class ChangesDeadlineCommandTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Whether the calling flow's operation was asked to stop at its next safe point, which the protocol keeps internal.
    private static bool StopRequested() => (bool)typeof(ClientOperation).Assembly.GetType("Vericairn.Protocol.ClientOperationActivity", throwOnError: true)!
        .GetProperty("StopRequested", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    [Fact]
    public async Task APushStoppedAtItsDeadlinePrintsItsRecordedNoEffectOutcomeAsJson()
    {
        CliHarness.EnsureHome();
        using var push = new PushBench();
        // Once the intent is recorded, its scan is slowed past the command's deadline.
        push.Scanner.BeforeScan = () =>
        {
            push.Clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true) + TimeSpan.FromMinutes(1));
            Assert.True(SpinWait.SpinUntil(StopRequested, TestTiming.HangTimeout), "The client asks the push to stop at its next safe point.");
        };

        CliHarness.Outcome result = await Task.Run(() => push.Run(), Token).WaitAsync(TestTiming.HangTimeout, Token);

        Assert.True(result.Code == 1, result.Out + result.Err);
        Assert.True("known-failure" == result.Json.GetProperty("status").GetString() && result.Json.GetProperty("problem").ValueKind == JsonValueKind.Object, result.Out);
        Assert.Equal(EstateService.DeadlineStopCode, result.Json.GetProperty("problem").GetProperty("code").GetString());
        string operation = result.Json.GetProperty("operation").GetProperty("id").GetString()!;
        Assert.Equal("known-failure", EstateModel.BodyString(push.Service.Session.Load().Latest(push.Service.Session.Load().ById[operation]), "status"));
        Assert.Contains("--reconciliation", result.Json.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClientThatStopsWaitingStillPrintsOneJsonResultWithTheStageAndOperation()
    {
        CliHarness.EnsureHome();
        using var push = new PushBench();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        // Once the intent is recorded, its scan stalls with no progress.
        push.Scanner.BeforeScan = () =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TestTiming.HangTimeout));
        };

        Task<CliHarness.Outcome> running = Task.Run(() => push.Run(), Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
        push.Clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.ChangesPush), mayHaveEffect: true));
        await Task.Delay(50, Token);
        Assert.False(running.IsCompleted);
        push.Clock.Elapse(ClientOperation.StallLimit);
        CliHarness.Outcome result = await running.WaitAsync(TestTiming.HangTimeout, Token);

        try
        {
            Assert.Equal(124, result.Code);
            JsonElement json = result.Json;
            Assert.False(json.GetProperty("ok").GetBoolean());
            Assert.Equal("uncertain", json.GetProperty("status").GetString());
            Assert.Equal("timed-out", json.GetProperty("problem").GetProperty("code").GetString());
            Assert.True(json.GetProperty("outcomeUnknown").GetBoolean());
            RecordEnvelope intent = push.Service.Session.Load().Current("operation").Single(o => EstateModel.BodyString(o, "action") == "change-push");
            Assert.Equal(intent.Id, json.GetProperty("operation").GetProperty("id").GetString());
            Assert.Equal($"vericairn changes observe --operation {intent.Id} --by {push.Estate.OperatorId}", json.GetProperty("nextStep").GetString());
            Assert.Equal("scanning exactly the push's commits", json.GetProperty("stage").GetString());
            Assert.Contains("stopped waiting after a 15-minute stretch without progress", result.Err, StringComparison.Ordinal);
            Assert.Contains("It last recorded operation " + intent.Id + ".", result.Err, StringComparison.Ordinal);
        }
        finally
        {
            release.Set();
            bool settled = SpinWait.SpinUntil(() => push.Service.Session.Load().Current("operation")
                .Any(o => EstateModel.BodyString(o, "action") == "change-push" && EstateModel.BodyString(o, "status") == "known-failure"), TestTiming.HangTimeout);
            Assert.True(settled, string.Join("; ", push.Service.Session.Load().OfType("operation").Select(o => EstateModel.BodyString(o, "action") + "=" + EstateModel.BodyString(o, "status")))
                + " | " + result.Code + " " + result.Out + " " + result.Err);
        }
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
        }

        internal CliHarness.Outcome Run() => CliHarness.RunWithApi(Service, null, "--estate", Estate.Root, "--json", "changes", "push",
            "--product", product, "--branch", "work/change", "--head", new string('a', 40), "--by", Estate.OperatorId);

        public void Dispose()
        {
            Service.Dispose();
            Estate.Dispose();
        }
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
    }
}
