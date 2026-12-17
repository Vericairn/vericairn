// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class ChangesApiTests
{
    private static readonly string Head = new('a', 40);
    private static readonly string Merged = new('b', 40);
    private static readonly string Basis = new('c', 40);

    public ChangesApiTests() => DaemonTestHome.Ensure();

    [Theory(Timeout = TestTiming.HangTimeoutMilliseconds)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoteApiWithholdsCheckoutDetailsFromResponsesAndReceipts(bool overListener)
    {
        const string summary = "The worktree is not a checkout of this repository's registered clone at the branch and head.";
        const string missingDetail = "The worktree path must name a readable, absolute directory.";
        const string nestedDetail = "The worktree path must name the root of the checkout.";
        var log = new ConcurrentQueue<string>();
        TestPrerequisites.RequireGit();
        await using RemoteApiFixture fixture = await RemoteApiFixture.StartAsync(overListener, log.Enqueue);
        TestEstate estate = fixture.Estate;
        EstateService service = fixture.Service;
        string repository = estate.Add("resource", estate.OperatorId,
            """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""").Id;
        string product = estate.Add("product", estate.OperatorId, $$"""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"provider":"memory-pull-requests","repository":"{{repository}}","target":"main","requiredChecks":[]} }
            """).Id;
        string head = EstateGit.Init(estate.Root, service);
        RepositoryClones.Register(estate.Estate.Id, repository, estate.Root);
        service.Providers = new() { PushAdapter = new GitPushAdapter(), SecretScanner = new LocalStandIn() };
        service.Providers.Register(new MemoryPullRequestProvider());
        using VericairnClient remote = fixture.Phone(estate.OperatorId, "Operator phone");
        string missing = Path.Combine(estate.Root, "missing");
        string nested = Directory.CreateDirectory(Path.Combine(estate.Root, "nested")).FullName;

        CancellationToken token = TestContext.Current.CancellationToken;
        await AssertRefusalAsync(await remote.ChangesPushAsync(new(product, "work/missing", head, estate.OperatorId) { Worktree = missing }, token), summary);
        await AssertRefusalAsync(await remote.ChangesPushAsync(new(product, "work/nested", head, estate.OperatorId) { Worktree = nested }, token), summary);
        Assert.Contains(missingDetail, log);
        Assert.Contains(nestedDetail, log);
        var local = new ChangesPushRequest(product, "work/local", head, estate.OperatorId) { Worktree = missing };
        ChangeResponse localRefusal;
        if (fixture.LocalSocket is { } socket) localRefusal = await socket.ChangesPushAsync(local, token);
        else
        {
            using IDisposable scope = service.ForLocalSocketRequest();
            localRefusal = service.ChangesPush(local);
        }
        await AssertRefusalAsync(localRefusal, missingDetail);

        async Task AssertRefusalAsync(ChangeResponse response, string message)
        {
            Assert.False(response.Ok);
            Assert.Equal("known-failure", response.Status);
            Assert.Equal(message, response.Message);
            RecordResponse receipt = Assert.IsType<RecordResponse>(await remote.RecordAsync(response.Operation!.Id, token));
            Assert.Equal(summary, receipt.Envelope.GetProperty("body").GetProperty("observed").GetProperty("summary").GetString());
        }
    }

    [Theory(Timeout = TestTiming.HangTimeoutMilliseconds)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllFourSdkOperationsRoundTripTheirRecordedOutcomesThroughTheLocalApi(bool multipleRepositories)
    {
        using var estate = new TestEstate(3);
        string repository = estate.Add("resource", estate.OperatorId, """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""").Id;
        string declaration = $$"""{"provider":"memory-pull-requests","repository":"{{repository}}","target":"main","requiredChecks":["tests"]}""";
        if (multipleRepositories)
        {
            string tools = estate.Add("resource", estate.OperatorId,
                """{"kind":"repository","name":"Tools","role":"Source","location":{"github":"Example/tools"},"visibility":"private"}""").Id;
            declaration = $$"""
                {"repositories":[
                  {"key":"tools","role":"tools","provider":"memory-pull-requests","repository":"{{tools}}","target":"main","requiredChecks":[]},
                  {"key":"code","role":"code",{{declaration[1..]}}
                ]}
                """;
        }
        string? selection = multipleRepositories ? "code" : null;
        string product = estate.Add("product", estate.OperatorId, $$"""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{{declaration}} }
            """).Id;
        string clone = estate.Root;
        string? worktree = null;
        string head = Head;
        if (multipleRepositories)
        {
            TestPrerequisites.RequireGit();
            clone = Directory.CreateDirectory(Path.Combine(estate.Root, "code")).FullName;
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(clone, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            EstateGit.Run(clone, "init", "-q", "--initial-branch=main");
            EstateGit.Run(clone, "config", "core.autocrlf", "false");
            head = EstateGit.Commit(clone, "Initial fixture");
            worktree = Path.Combine(estate.Root, "linked");
            EstateGit.Run(clone, "worktree", "add", "-q", "-b", "work/change", worktree);
        }
        RepositoryClones.Register(estate.Estate.Id, repository, clone);
        if (worktree is not null)
        {
            GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(clone);
            GitPushGuardHooks.Install(location, estate.Root, repository, [Environment.ProcessPath!], keepExisting: false);
            using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(estate.Estate.Id);
            inventory.Register(repository, clone, repository, location.Identity);
        }

        var provider = new MemoryPullRequestProvider { Checks = [new("tests", head, "completed", "success")] };
        var push = new LocalStandIn();
        TestContext.Current.TestOutputHelper!.WriteLine("Starting the local daemon.");
        await using DaemonHost host = await DaemonTestHome.StartAsync(estate.Root, loopback: false, cancellationToken: TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper!.WriteLine("The local daemon started.");
        host.Service.Providers = new() { PushAdapter = push, SecretScanner = push };
        host.Service.Providers.Register(provider);
        using var api = new VericairnClient(host.Endpoint);
        TestContext.Current.TestOutputHelper!.WriteLine("Checking the API's authority refusal.");
        Assert.False(api.ChangesPush(new(product, "work/change", head, estate.BuilderId)).Ok);
        if (multipleRepositories)
        {
            ChangeResponse refused = api.ChangesPush(new(product, "work/change", head, estate.OperatorId));
            Assert.False(refused.Ok);
            Assert.Contains("--repository", refused.Message, StringComparison.Ordinal);
        }
        ChangeResponse pushed = api.ChangesPush(new(product, "work/change", head, estate.OperatorId) { Repository = selection, Worktree = worktree });
        TestContext.Current.TestOutputHelper!.WriteLine("The API returned the push outcome.");
        Assert.True(pushed.Ok, pushed.Message);
        Assert.NotNull(pushed.Operation);
        Assert.NotNull(pushed.Observation);
        Assert.Equal(worktree, push.Worktree);
        ChangeResponse opened = api.ChangesOpen(new(product, "work/change", head, "Change", "Review it.", estate.OperatorId) { Repository = selection });
        TestContext.Current.TestOutputHelper!.WriteLine("The API returned the opening outcome.");
        Assert.True(opened.Ok, opened.Message);
        provider.Set("Example/widget", provider.Observe("Example/widget", opened.PullRequest!)! with { TargetHead = head });
        ChangeResponse merged = api.ChangesMerge(new(product, opened.PullRequest!, head, estate.OperatorId) { Repository = selection });
        TestContext.Current.TestOutputHelper!.WriteLine("The API returned the merge outcome.");
        Assert.Equal("observed-success", merged.Status);
        Assert.False(merged.Ok);
        Assert.Equal("pending", merged.CheckStatus);
        Assert.Equal(Merged, merged.MergeCommit);
        provider.SetTarget("Example/widget", new("main", Merged, [new("tests", Merged, "completed", "success")]));
        ChangeResponse observed = api.ChangesObserve(new(merged.Operation!.Id, estate.OperatorId));
        TestContext.Current.TestOutputHelper!.WriteLine("The API returned the target observation.");
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(merged.Identity, observed.Identity);
        Assert.Equal(merged.Operation, observed.Operation);
        Assert.Equal("passed", observed.CheckStatus);
        Assert.Equal(2, provider.Effects);
        Assert.Equal(0, host.Service.Validate().Errors);
    }

    private sealed class LocalStandIn : IPushGuardAdapter, ISecretScanner
    {
        private readonly IPushGuardAdapter guard = new GitPushAdapter { GuardCommandLine = () => [Environment.ProcessPath!] };
        private string? remoteHead;
        internal string? Worktree { get; private set; }
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded, string? worktree)
        {
            Worktree = worktree;
            return Prepare(directory, remote, branch, target, head, recorded);
        }
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded, string? worktree)
        {
            Assert.Equal(Worktree, worktree);
            Push(directory, remote, plan, scan, recorded);
        }
        public void PushWithGuardHandoff(string directory, string remote, PushPlan plan, SecretScan scan,
            IReadOnlyList<string> recorded, string worktree, Action handoff)
        {
            handoff();
            Push(directory, remote, plan, scan, recorded, worktree);
        }
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head) =>
            throw new InvalidOperationException("The runtime prepares a push with the records' heads.");
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded) => new(branch, target, head, Basis, null, Basis);
        public SecretScan Scan(string directory, PushPlan plan) => new("stand-in", "1.0.0", plan.Range, "passed", 0);
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) =>
            throw new InvalidOperationException("The runtime pushes with the records' heads.");
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded)
        {
            Assert.True(scan.Passed(plan));
            remoteHead = plan.Head;
        }
        public string? Observe(string directory, string remote, string branch) => remoteHead;

        public void RequireWorktreeGuard(string directory, string registeredDirectory, string? registeredIdentity, string estateRoot, string repository) =>
            guard.RequireWorktreeGuard(directory, registeredDirectory, registeredIdentity, estateRoot, repository);

        public string ObserveDefaultBranch(string directory, string remote) => throw new NotSupportedException();
        public PushPlan? PrepareGuard(string directory, string remote, GuardUpdate update, string target, IReadOnlyList<string> recorded) =>
            throw new NotSupportedException();
    }
}
