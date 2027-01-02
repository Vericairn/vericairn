// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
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
        const string summary = "The worktree is not a checkout of this repository's registered clone at the branch and head. "
            + "Select the registered worktree at the intended branch and head, then prepare the hold again.";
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
        var push = new GitPushAdapter();
        service.Providers = new() { PushAdapter = push };
        service.Providers.Register(new MemoryPullRequestProvider());
        SoftwareEffectReviews.Register(service.Providers, push.InspectOutgoing);
        using VericairnClient remote = fixture.Phone(estate.OperatorId, "Operator phone");
        string missing = Path.Combine(estate.Root, "missing");
        string nested = Directory.CreateDirectory(Path.Combine(estate.Root, "nested")).FullName;

        CancellationToken token = TestContext.Current.CancellationToken;
        await AssertHeldAsync(await remote.ChangesPushAsync(new(product, "work/missing", head, estate.OperatorId) { Worktree = missing }, token), missing);
        await AssertHeldAsync(await remote.ChangesPushAsync(new(product, "work/nested", head, estate.OperatorId) { Worktree = nested }, token), nested);
        var local = new ChangesPushRequest(product, "work/local", head, estate.OperatorId) { Worktree = missing };
        ChangeResponse localRefusal;
        if (fixture.LocalSocket is { } socket) localRefusal = await socket.ChangesPushAsync(local, token);
        else
        {
            using IDisposable scope = service.ForLocalSocketRequest();
            localRefusal = service.ChangesPush(local);
        }
        await AssertHeldAsync(localRefusal, missing);
        Assert.DoesNotContain(missingDetail, log);
        Assert.DoesNotContain(nestedDetail, log);

        async Task AssertHeldAsync(ChangeResponse response, string worktree)
        {
            Assert.False(response.Ok);
            Assert.Equal("not-started", response.Status);
            Assert.Contains(summary, response.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(worktree, response.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(missingDetail, response.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(nestedDetail, response.Message, StringComparison.Ordinal);
            RecordResponse receipt = Assert.IsType<RecordResponse>(await remote.RecordAsync(response.Operation!.Id, token));
            var body = receipt.Envelope.GetProperty("body");
            Assert.False(body.TryGetProperty("dispatchedAt", out _));
            Assert.Equal(summary, body.GetProperty("target").GetProperty("effectReviewProblem").GetString());
            Assert.DoesNotContain(worktree, body.GetRawText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task HistoryScanRoutesTheSelectedRepositoryAndReportsItsGaps()
    {
        using var estate = new TestEstate(3);
        string repository = estate.Add("resource", estate.OperatorId,
            """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""").Id;
        string product = estate.Add("product", estate.OperatorId, $$"""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"repositories":[{"key":"code","role":"code","provider":"memory-pull-requests","repository":"{{repository}}","target":"main","requiredChecks":[]}]} }
            """).Id;
        using EstateService service = EstateService.Open(estate.Root);
        service.Providers = new();
        SoftwareEffectReviews.Register(service.Providers);
        var scope = new RequestScope(service, new LocalNetworkLedger(estate.Root));
        using var client = new VericairnClient(new HttpClient(new PolicyAdoptionApiTests.RouteHandler(service, scope)) { BaseAddress = new Uri("http://fixture.invalid") });
        var request = new ChangesScanRequest(product, estate.OperatorId, "tools");

        ChangeResponse response = await client.ChangesScanAsync(request, TestContext.Current.CancellationToken);

        Assert.True(RequestScope.Covers("POST /v1/changes/scan"));
        Assert.True(RequestScope.Covers(request.GetType()));
        Assert.False(response.Ok);
        Assert.Equal("change.history-scan", response.Problem?.Code);
        Assert.Contains("The selected repository declaration key is unavailable.", response.Message, StringComparison.Ordinal);
        AssertHistoryScanGaps(response.Message);
        Assert.Empty(service.Records("operation"));
    }

    [Fact]
    public async Task HistoryScanAcceptsAnUndeclaredRepositoryRecordId()
    {
        using var estate = new TestEstate(3);
        const string remote = "https://example.invalid/widget.git";
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, $$"""
            {"kind":"repository","name":"Widget","role":"Source","location":{"url":"{{remote}}"},"visibility":"private"}
            """);
        estate.AdmitFileSigner();
        RepositoryClones.Register(estate.Estate.Id, repository.Id, estate.Root);
        using EstateService service = EstateService.Open(estate.Root);
        var adapter = new LocalStandIn();
        service.Providers = new() { PushAdapter = adapter, SecretScanner = adapter };
        SoftwareEffectReviews.Register(service.Providers);
        SoftwareGuardDestinations.Register(service.Providers);
        var scope = new RequestScope(service, new LocalNetworkLedger(estate.Root));
        using var client = new VericairnClient(new HttpClient(new PolicyAdoptionApiTests.RouteHandler(service, scope)) { BaseAddress = new Uri("http://fixture.invalid") });

        ChangeResponse response = await client.ChangesScanAsync(new(null, estate.OperatorId, repository.Id), TestContext.Current.CancellationToken);

        Assert.True(response.Ok, response.Message);
        Assert.Equal((estate.Root, remote), Assert.Single(adapter.HistoryScans));
        RecordEnvelope observation = estate.Load().ById[response.Operation!.Id];
        Assert.Equal(repository.Reference, observation.Subject);
        AssertHistoryScanGaps(response.Message);
        Assert.Equal(response.Message, observation.Body.GetProperty("observed").GetProperty("summary").GetString());
        Assert.Equal(0, service.Validate().Errors);
    }

    private static void AssertHistoryScanGaps(string message)
    {
        Assert.Contains("objects unreachable from advertised refs", message, StringComparison.Ordinal);
        Assert.Contains("pull-request, issue and discussion text, release assets, Actions logs and artifacts, and the wiki", message, StringComparison.Ordinal);
        Assert.Contains("repositories that submodules point to", message, StringComparison.Ordinal);
        Assert.Contains("contents of compressed archives", message, StringComparison.Ordinal);
        Assert.Contains("files kept in large-file storage", message, StringComparison.Ordinal);
    }

    [Theory(Timeout = TestTiming.HangTimeoutMilliseconds)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TheLocalApiHoldsStandalonePushAndPreservesOpeningMergingAndObservation(bool multipleRepositories, bool overListener)
    {
        using var estate = new TestEstate(3);
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, """{"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}""");
        string requiredChecks = multipleRepositories ? """["tests","vericairn/checked-push"]""" : """["tests"]""";
        string declaration = $$"""{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":{{requiredChecks}}}""";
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
        RecordEnvelope product = estate.Add("product", estate.OperatorId, $$"""
            {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{{declaration}} }
            """);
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
            GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(clone);
            GitPushGuardHooks.Install(location, estate.Root, repository.Id, [Environment.ProcessPath!], keepExisting: false);
            using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(estate.Estate.Id);
            inventory.Register(repository.Id, clone, repository.Id, location.Identity);
        }
        else
        {
            RepositoryClones.Register(estate.Estate.Id, repository.Id, clone);
            AddHistoricalScannedPush(estate, product, repository, selection);
        }
        var provider = new StatusProvider(head);
        var push = new LocalStandIn();
        await using DaemonHost? host = overListener
            ? await DaemonTestHome.StartAsync(estate.Root, loopback: false, cancellationToken: TestContext.Current.CancellationToken) : null;
        using EstateService? inProcess = host is null ? EstateService.Open(estate.Root) : null;
        EstateService service = host?.Service ?? inProcess!;
        service.Providers = new() { PushAdapter = push, SecretScanner = push };
        service.Providers.Register(provider);
        using IDisposable? local = inProcess?.ForLocalSocketRequest();
        using VericairnClient api = host is null ? new(new HttpClient(new PolicyAdoptionApiTests.RouteHandler(service,
            new RequestScope(service, new LocalNetworkLedger(estate.Root)))) { BaseAddress = new Uri("http://localhost/") }) : new(host.Endpoint);
        Assert.False(api.ChangesPush(new(product.Id, "work/hold", head, estate.BuilderId)).Ok);
        if (multipleRepositories)
        {
            ChangeResponse refused = api.ChangesPush(new(product.Id, "work/hold", head, estate.OperatorId));
            Assert.False(refused.Ok);
            Assert.Contains("--repository", refused.Message, StringComparison.Ordinal);
        }
        var standalone = new ChangesPushRequest(product.Id, "work/hold", head, estate.OperatorId) { Repository = selection, Worktree = worktree };
        ChangeResponse missingPolicy = api.ChangesPush(standalone);
        Assert.False(missingPolicy.Ok);
        Assert.Contains("effect-review policy", missingPolicy.Message, StringComparison.Ordinal);
        Assert.Null(missingPolicy.Operation);
        Assert.Equal((0, 0, 0), (push.Preparations, push.Inspections, push.Pushes));

        SoftwareEffectReviews.Register(service.Providers, push.InspectOutgoing);
        ChangeResponse held = api.ChangesPush(standalone);
        Assert.False(held.Ok);
        Assert.Equal("not-started", held.Status);
        Assert.NotNull(held.Operation);
        Assert.Null(held.Observation);
        Assert.Equal((0, 1, 0), (push.Preparations, push.Inspections, push.Pushes));
        Assert.Equal(worktree, push.Worktree);
        RecordEnvelope stop = service.Session.Load().ById[held.Operation.Id];
        Assert.Equal(head, stop.Body.GetProperty("target").GetProperty("head").GetString());
        Assert.False(stop.Body.TryGetProperty("dispatchedAt", out _));

        if (worktree is not null)
        {
            // Exercise the same guarded transport used after the operator-record workflow verifies its authored commit.
            // The public API above continues to offer only preparation for standalone pushes.
            using IDisposable guardProfile = service.ForLocalSocketRequest();
            ChangeResponse pushed = ExerciseCheckedPush(service,
                new(product.Id, "work/change", head, estate.OperatorId) { Repository = selection, Worktree = worktree });
            Assert.True(pushed.Ok, pushed.Message);
            Assert.NotNull(pushed.Operation);
            Assert.NotNull(pushed.Observation);
            Assert.Equal(2, push.GuardChecks);
        }

        Assert.Equal(worktree is null ? 0 : 1, provider.StatusRequests);

        ChangeResponse opened = api.ChangesOpen(new(product.Id, "work/change", head, "Change", "Review it.", estate.OperatorId) { Repository = selection });
        TestContext.Current.TestOutputHelper!.WriteLine("The API returned the opening outcome.");
        Assert.True(opened.Ok, opened.Message);
        provider.Memory.Set("Example/widget", provider.Observe("Example/widget", opened.PullRequest!)! with { TargetHead = head });
        ChangeResponse merged = api.ChangesMerge(new(product.Id, opened.PullRequest!, head, estate.OperatorId) { Repository = selection });
        TestContext.Current.TestOutputHelper!.WriteLine("The API returned the merge outcome.");
        Assert.Equal("observed-success", merged.Status);
        Assert.False(merged.Ok);
        Assert.Equal("pending", merged.CheckStatus);
        Assert.Equal(Merged, merged.MergeCommit);
        Assert.NotNull(merged.Audit);
        Assert.Null(merged.AuditAsk);
        provider.Memory.SetTarget("Example/widget", new("main", Merged, [new("tests", Merged, "completed", "success")]));
        ChangeResponse observed = api.ChangesObserve(new(merged.Operation!.Id, estate.OperatorId));
        TestContext.Current.TestOutputHelper!.WriteLine("The API returned the target observation.");
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(merged.Identity, observed.Identity);
        Assert.Equal(merged.Operation, observed.Operation);
        Assert.Equal("passed", observed.CheckStatus);
        Assert.Equal(2, provider.Memory.Effects);
        Assert.Equal(worktree is null ? 0 : 1, push.Pushes);

        var auditRequest = new ChangesAuditRequest(product.Id, estate.OperatorId) { Repository = selection, From = Basis };
        ChangeResponse audited = await api.ChangesAuditAsync(auditRequest, TestContext.Current.CancellationToken);
        Assert.True(audited.Ok, audited.Message);
        Assert.NotNull(audited.Observation);
        Assert.NotNull(audited.Ask);
        Assert.Equal("observed-success", audited.Status);
        Assert.Contains(head, service.Record(audited.Ask.Id)!.Envelope.GetProperty("body").GetProperty("question").GetString(), StringComparison.Ordinal);
        OperatorAnswerItem candidate = Assert.Single(api.OperatorAnswerCandidates(estate.OperatorId).Items, item => item.Ask.Id == audited.Ask.Id);
        Assert.Contains(candidate.SubjectEvidence!, finding => finding.Contains(head, StringComparison.Ordinal));
        OperatorActItem ready = Assert.Single(api.OperatorActItems(estate.OperatorId).Items, item => item.Subject.Id == audited.Ask.Id);
        Assert.Equal(candidate.SubjectEvidence, ready.SubjectEvidence);
        AttentionNotice notice = Assert.Single(api.AttentionGet(estate.OperatorId).Items, item => item.SubjectId == audited.Ask.Id);
        Assert.Equal(candidate.SubjectEvidence, notice.Ask!.SubjectEvidence);
        Assert.Equal(0, service.Validate().Errors);
    }

    private static ChangeResponse ExerciseCheckedPush(EstateService service, ChangesPushRequest request)
    {
        var checkedPush = typeof(EstateService).GetMethod("ChangesPushChecked",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(EstateService), "ChangesPushChecked");
        return (ChangeResponse)checkedPush.Invoke(service, [request, null, null])!;
    }

    private static void AddHistoricalScannedPush(TestEstate estate, RecordEnvelope product, RecordEnvelope repository, string? declaration)
    {
        const string branch = "work/change";
        var target = new JsonObject
        {
            ["product"] = product.Id, ["productHash"] = product.ComputedHash,
            ["repository"] = repository.Id, ["repositoryHash"] = repository.ComputedHash,
            ["destination"] = "Example/widget", ["target"] = "main", ["head"] = Head, ["branch"] = branch,
            ["base"] = Basis, ["remoteHead"] = "", ["targetHead"] = Basis, ["basis"] = "merge-base",
        };
        ProductChangeDeclaration entry = Assert.Single(ProductChanges.Read(product.Body)!, item => item.Key == (declaration ?? "default"));
        target["declaration"] = entry.Key;
        target["declarationHash"] = entry.Hash;
        var body = new JsonObject
        {
            ["provider"] = "memory-pull-requests", ["action"] = "change-push",
            ["identity"] = $"memory-pull-requests:{repository.Id}:change-push:{branch}:{Head}:{product.ComputedHash[7..]}",
            ["intent"] = "Push the scanned head to the declared repository.", ["target"] = target, ["status"] = "not-started",
            ["requiredChecks"] = new JsonArray("tests"), ["evidence"] = new JsonArray(),
        };
        RecordEnvelope intent = estate.Add("operation", estate.OperatorId, body.ToJsonString(), product.Reference);
        body["status"] = "dispatched";
        body["dispatchedAt"] = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1));
        body["scan"] = new JsonObject { ["tool"] = "stand-in", ["version"] = "1.0.0", ["range"] = Basis + ".." + Head, ["verdict"] = "passed", ["findingCount"] = 0 };
        RecordEnvelope dispatched = estate.Add("operation", estate.OperatorId, body.ToJsonString(), product.Reference, supersedes: intent.Id);
        body["status"] = "observed-success";
        body["observed"] = new JsonObject { ["summary"] = "The scanned head was observed at the remote branch.", ["at"] = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1)) };
        estate.Add("operation", estate.OperatorId, body.ToJsonString(), product.Reference, supersedes: dispatched.Id);
    }

    private sealed class StatusProvider(string head) : ICheckedPushProvider, ITargetHistoryProvider
    {
        internal MemoryPullRequestProvider Memory { get; } = new() { Checks = [new("tests", head, "completed", "success")] };
        internal int StatusRequests { get; private set; }
        public string Provider => Memory.Provider;
        public ProviderDescriptor Descriptor => Memory.Descriptor;
        public string PushRemote(string destination) => Memory.PushRemote(destination);
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) =>
            Memory.Open(destination, branch, target, head, title, body);
        public PullRequestObservation? Observe(string destination, string numberOrBranch) => Memory.Observe(destination, numberOrBranch);
        public ChangeReceipt Merge(string destination, string number, string head) => Memory.Merge(destination, number, head);
        public TargetObservation ObserveTarget(string destination, string branch, string commit) => Memory.ObserveTarget(destination, branch, commit);
        public void SetCheckedPushStatus(string destination, string head)
        {
            Memory.SetCommitStatus(destination, head, CheckedPushStatus.Context);
            StatusRequests++;
        }
        public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) => new(true, [CheckedPushStatus.Context], false);
        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default) =>
            Memory.ObserveRepositoryVisibility(destination, cancellationToken);
        public string ObserveVisibility(string destination) => "private";
        public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through = null,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal("Example/widget", destination);
            Assert.Equal("main", branch);
            if (through is not null)
            {
                Assert.Equal(Merged, through);
                Assert.Equal(head, baseline);
                return new(Merged, [new(Merged, false, head)]) { CommitHistoryRead = true };
            }
            Assert.Equal(Basis, baseline);
            return new(Merged, [new(head, false, Basis), new(Merged, false, head)]) { CommitHistoryRead = true };
        }
    }

    private sealed class LocalStandIn : IPushGuardAdapter, ISecretScanner, IRepositoryHistoryAdapter
    {
        private readonly IPushGuardAdapter guard = new GitPushAdapter { GuardCommandLine = () => [Environment.ProcessPath!] };
        private static readonly string AdvertisedRefs = Vericairn.Records.Hashing.ContentHash.Sha256("fixture advertised refs"u8);
        internal List<(string Directory, string Remote)> HistoryScans { get; } = [];

        public RepositoryHistoryScan ScanHistory(string directory, string remote, ISecretScanner scanner)
        {
            HistoryScans.Add((directory, remote));
            return new(AdvertisedRefs, new("stand-in", "1.0.0", AdvertisedRefs, "passed", 0), []);
        }

        public string ObserveHistory(string remote) => AdvertisedRefs;

        private string? remoteHead;
        internal int Preparations { get; private set; }
        internal int Inspections { get; private set; }
        internal int Pushes { get; private set; }
        internal int GuardChecks { get; private set; }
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
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded)
        {
            Preparations++;
            return new(branch, target, head, Basis, null, Basis);
        }
        public (PushPlan Plan, string? ReceiverIdentity, string Text)? InspectOutgoing(string directory, string destination, string branch, string target, string head,
            IReadOnlyList<string> recorded, string? worktree)
        {
            Inspections++;
            Worktree = worktree;
            return (new(branch, target, head, Basis, null, Basis), null, $"commit {head}\nFixture payload.\n");
        }
        public SecretScan Scan(string directory, PushPlan plan) => new("stand-in", "1.0.0", plan.Range, "passed", 0);
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) =>
            throw new InvalidOperationException("The runtime pushes with the records' heads.");
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded)
        {
            Assert.True(scan.Passed(plan));
            Pushes++;
            remoteHead = plan.Head;
        }
        public string? Observe(string directory, string remote, string branch) => remoteHead;

        public IReadOnlyList<PushedCommit> CommitMessages(string directory, PushPlan plan) => [new(plan.Head, "Fixture payload.")];

        public void RequireWorktreeGuard(string directory, string registeredDirectory, string? registeredIdentity, string estateRoot, string repository)
        {
            guard.RequireWorktreeGuard(directory, registeredDirectory, registeredIdentity, estateRoot, repository);
            GuardChecks++;
        }

        public string ObserveDefaultTarget(string directory, string remote) => throw new NotSupportedException();
        public GuardPreparation PrepareGuard(string directory, string remote, GuardUpdate update,
            string target, Func<IReadOnlyList<string>> recorded, GuardRules rules) =>
            throw new NotSupportedException();
    }
}
