// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: from an estate on 0.9.6 through its upgrade and conversion to an operator record. A record that its merge could not pass is
/// refused before its first signature, and every way that a refusal or the upgrade's request names is followed to its end. The runtime, the
/// commit, push and history adapters and the guard's judgment run over local Git repositories. The host is a stand-in: a bare repository
/// with pull requests, statuses, branch rules and a merge queue in memory. The secret scanner is one that finds nothing.
/// </summary>
public sealed partial class OperatorRecordSettingsRouteTests
{
    private const string Status = "vericairn/checked-push";
    private const string QueueJob = "vericairn-checked-push";
    private const string MissingStatus = "The repository requires the checked-push status. Add vericairn/checked-push to the declaration's requiredChecks.";

    [Theory]
    [InlineData("status", false)]
    [InlineData("relax", false)]
    [InlineData("status", true)]
    [InlineData("relax", true)]
    public void AfterTheConversionARecordIsRefusedBeforeItsFirstSignatureAndTheNamedRevisionLandsIt(string way, bool queue)
    {
        using var e = new Env(queue: queue, presence: true);
        e.Upgrade();
        e.Convert();
        string before = e.Snapshot();

        OperatorRecordResponse refused = e.Record("First decision");

        OperatorRecordRefusals.AssertSettings(refused, MissingStatus, e.Product, e.By);
        Assert.Equal(before, e.Snapshot());
        Assert.Null(e.Service.OperatorUnfinished().Action);

        // Each step that the refusal names, with the command as it is printed.
        e.WriteRevision(refused, e.Revision(way));
        Assert.True(e.LandByHand("work/settings"));
        if (way == "status")
        {
            // The guide's last step: until the host requires the status too, the action stops at its merge and resumes afterwards.
            OperatorRecordResponse early = e.Record("First decision");
            Assert.Equal("stopped", early.Status);
            Assert.Contains($"The observed target rules must require '{(queue ? QueueJob : Status)}' on this merge route. No merge was requested.", early.Message, StringComparison.Ordinal);
            e.RequireStatus();
            AssertCompleted(e.Record("First decision", "The host's rules now require it."));
        }
        else
        {
            AssertCompleted(e.Record("First decision"));
        }
        Assert.Equal(0, e.Service.Validate().Errors);
    }

    // "convert" is the conversion itself. "name" changes nothing but the product's name, still under 0.9.6 and the single form; "early" does
    // the same after the upgrade, when the conversion has to come first.
    [Theory]
    [InlineData("convert")]
    [InlineData("name")]
    [InlineData("early")]
    [InlineData("status")]
    [InlineData("relax")]
    public void ARevisionOfTheProductThatHoldsTheSettingsIsRefusedBeforeItsSignatureAndLandsByTheNamedRoute(string way)
    {
        using var e = new Env();
        if (way != "name") e.Upgrade();
        if (way is "status" or "relax") e.Convert();
        if (way == "relax")
        {
            e.RelaxationDecision();
            Assert.True(e.LandByHand("work/decision"));
        }
        JsonObject body = way switch { "convert" => e.Conversion(), "name" or "early" => e.Renamed(), _ => e.Revision(way) };
        string product = e.Product;
        string before = e.Snapshot();

        OperatorRecordResponse refused = e.RecordProduct(body, product);

        OperatorRecordRefusals.AssertProduct(refused, product, e.By, way == "early"
            ? "A new product revision must use the checked-change repository list. Convert the existing declaration first." : null);
        Assert.Equal(before, e.Snapshot());

        e.WriteRevision(refused, way == "early" ? e.Conversion() : body);
        Assert.True(e.LandByHand("work/product"));
        Assert.NotEqual(product, e.Product);
        if (way == "status") e.RequireStatus();
        OperatorRecordResponse next = e.Record("The next decision");
        if (way is "convert" or "early") OperatorRecordRefusals.AssertSettings(next, MissingStatus, e.Product, e.By);
        else AssertCompleted(next);
        if (way != "status") return;

        // The host now blocks a later revision, and this operator has no verified presence for its review: the host's rule is lifted for it.
        e.UpdateMain();
        body = e.Renamed();
        OperatorRecordResponse later = e.RecordProduct(body, e.Product);
        OperatorRecordRefusals.AssertProduct(later, e.Product, e.By);
        e.WriteRevision(later, body);
        Assert.False(e.LandByHand("work/later"));
        e.Host.Rules = ["check"];
        Assert.True(e.LandHead("work/later"));
        e.RequireStatus();
        AssertCompleted(e.Record("A decision after it"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhereTheHostRequiresTheStatusTheGuidesReviewRouteLandsBothRevisions(bool queue)
    {
        using var e = new Env(queue: queue, presence: true);
        e.Upgrade();
        e.Convert();
        e.RequireStatus();

        OperatorRecordResponse settings = e.Record("First decision");
        OperatorRecordRefusals.AssertSettings(settings, MissingStatus, e.Product, e.By);
        CarryWithItsReview(settings, e.Revision("status"), "work/settings");
        AssertCompleted(e.Record("First decision"));

        // With the status in force, any later revision of that product meets the second refusal and the same block.
        e.UpdateMain();
        JsonObject renamed = e.Renamed();
        OperatorRecordResponse replaced = e.RecordProduct(renamed, e.Product);
        OperatorRecordRefusals.AssertProduct(replaced, e.Product, e.By);
        CarryWithItsReview(replaced, renamed, "work/name");
        AssertCompleted(e.Record("Second decision"));

        void CarryWithItsReview(OperatorRecordResponse refused, JsonObject body, string branch)
        {
            string main = e.Git("rev-parse", "main");
            e.WriteRevision(refused, body);
            string head = e.CommitNew(branch);
            Assert.False(e.LandHead(branch), "The refusal says that a host with the status blocks this merge.");
            AssertCompleted(e.RecordRangeReview(main, head));
            e.UpdateMain();
            Assert.Contains(JsonNode.Parse(e.Body(e.Product))!["name"]!.GetValue<string>(), body["name"]!.GetValue<string>(), StringComparison.Ordinal);
        }
    }

    // What began before the early refusal goes on as it did: the same answers at its merge, also after its settings are corrected, and the
    // same end. A policy that is not asked before a merge's intent stands for the earlier runtime.
    [Fact]
    public void AnActionThatStoppedAtItsMergeKeepsItsAnswersAndItsEndAfterItsSettingsAreCorrected()
    {
        using var e = new Env();
        e.Upgrade();
        e.Convert();
        e.AskOnlyAtTheMerge(true);
        OperatorRecordResponse stopped = e.Record("The stopped decision");
        Assert.Equal(("stopped", MissingStatus), (stopped.Status, stopped.Message));
        e.AskOnlyAtTheMerge(false);

        string resume = $"vericairn operator record decision --by {e.By} --body - --reconciliation <explanation>";
        OperatorRecordResponse again = e.Record("The stopped decision");
        Assert.Equal(("stopped", "The earlier failure needs an explicit reconciliation before retrying.", "Resolve the known failure, then " + resume),
            (again.Status, again.Message, again.NextStep));
        AssertStillStops("Try the merge again.");
        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(e.Service.OperatorUnfinished().Action);
        Assert.Equal(("merge-failed", $"decision {stopped.Record!.Id}, open as pull request {stopped.Change!.PullRequest}, whose merge failed"), (shown.Stage, shown.Summary));
        Assert.StartsWith("Resolve the merge failure, then rerun vericairn operator record decision ", shown.NextStep, StringComparison.Ordinal);
        OperatorRecordResponse another = e.Record("Another decision");
        Assert.Equal(("refused", $"An earlier operator action is unfinished: {shown.Summary}.", shown.NextStep), (another.Status, another.Message, another.NextStep));

        // The settings are corrected on the target branch. The action keeps those that it began with, on its own branch.
        e.Git("checkout", "main");
        e.NewProduct(e.Revision("status"));
        Assert.True(e.LandByHand("work/settings"));
        e.RequireStatus();
        OperatorRecordResponse fromMain = e.Record("The stopped decision");
        Assert.Equal(("refused", $"An earlier operator action is unfinished: {shown.Summary}; its signed record is missing from this clone."), (fromMain.Status, fromMain.Message));
        e.Git("checkout", stopped.Branch!);
        AssertStillStops("The declaration now names the status.");

        OperatorRecordResponse ended = e.Service.OperatorAbandon(new(e.By, shown.Identity, "Its settings changed."));
        Assert.Equal("abandoned", ended.Status);
        e.Git("checkout", "main");
        AssertCompleted(e.Record("A new decision"));

        void AssertStillStops(string reconciliation)
        {
            OperatorRecordResponse retried = e.Record("The stopped decision", reconciliation);
            Assert.Equal(("stopped", MissingStatus, "Resolve the known failure, then " + resume, stopped.Record!.Id),
                (retried.Status, retried.Message, retried.NextStep, retried.Record?.Id));
        }
    }

    [Theory]
    [InlineData("status", false)]
    [InlineData("relax", false)]
    [InlineData("status", true)]
    public void TheUpgradesRequestNamesTheSecondRevisionAndOneBranchLandsBoth(string way, bool hostRequiresTheStatus)
    {
        using var e = new Env(presence: hostRequiresTheStatus);
        if (hostRequiresTheStatus) e.RequireStatus();
        RecordEnvelope request = e.Upgrade(land: false);
        Assert.Equal("Copy the pinned product revision's body and replace its changes value with the draft here. Name the repository key and choose its role. "
            + "Review the resulting body and sign it with the command below. A list entry has stricter defaults: where the converted entry does not meet them, sign one more "
            + "product revision in the same pull request that meets or relaxes them (docs/changes.md#revise-the-product-that-holds-the-settings-097). "
            + "Close this request after the conversion is recorded.", EstateModel.BodyString(request, "recommendation"));
        JsonElement[] content = [.. request.Body.GetProperty("content").EnumerateArray()];

        JsonObject body = JsonNode.Parse(e.Body(content[1].GetProperty("text").GetString()!.Split(':')[1]))!.AsObject();
        body["changes"] = JsonNode.Parse(content[2].GetProperty("text").GetString()!);
        JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
        (entry["key"], entry["role"]) = ("estate", "estate");
        e.WriteProduct(content[3].GetProperty("text").GetString()!, "<product-body-file>", body);
        e.NewProduct(e.Revision(way));
        WriteOutcome closed = e.Service.OperatorRequestDone(request.Id, new(e.By));
        Assert.True(closed.Ok, closed.Problem?.Message);
        string main = e.Git("rev-parse", "main");
        string head = e.CommitNew("work/upgrade");
        Assert.Equal(!hostRequiresTheStatus, e.LandHead("work/upgrade"));
        if (hostRequiresTheStatus)
        {
            // The guide's route for such a host carries the upgrade, the conversion and the revision with their review.
            AssertCompleted(e.RecordRangeReview(main, head));
            e.UpdateMain();
        }
        else if (way == "status")
        {
            e.RequireStatus();
        }

        AssertCompleted(e.Record("First decision"));
        Assert.Equal(0, e.Service.Validate().Errors);
    }

    private static void AssertCompleted(OperatorRecordResponse response) => Assert.True(response is { Ok: true, Status: "completed" }, response.Message + " " + response.NextStep);

    [GeneratedRegex(@"^vericairn records new product --supersedes (?<supersedes>\S+) --by (?<by>\S+) --body (?<body>\S+)$")]
    private static partial Regex ProductCommand();

    private sealed class Env : IDisposable
    {
        private readonly EstateLineFixture f = new();
        private readonly string scratch = Path.Combine(Path.GetTempPath(), "f273-" + Guid.NewGuid().ToString("N")[..8]);
        private readonly WritePresenceSigner? presence;
        private readonly string repository;
        private readonly string bare;
        private readonly Dictionary<string, JsonElement> decisions = new(StringComparer.Ordinal);
        private static readonly string[] Effects = ["Record the choice."];
        private string? relaxation;
        internal EstateService Service { get; }
        internal HostStandIn Host { get; }
        internal string By => f.Estate.OperatorId;
        internal string Product => Model.Current("product").Single(p => p.Body.TryGetProperty("changes", out _)).Id;
        private string Root => f.Estate.Root;
        private EstateModel Model => Service.Session.Load();

        internal Env(bool queue = false, bool presence = false)
        {
            f.Follow(version: "0.9.6");
            repository = f.Estate.Add("resource", By,
                """{"kind":"repository","name":"Widget estate","role":"Estate","location":{"github":"Example/widget"},"visibility":"private"}""").Id;
            JsonObject body = ReleaseLineFixture.ProductBody();
            body["changes"] = new JsonObject
            {
                ["provider"] = HostStandIn.Id, ["repository"] = repository, ["target"] = "main", ["requiredChecks"] = new JsonArray("check"),
            };
            f.Releases.ReviseProduct(body);
            f.Publish("0.9.7");
            if (!presence) f.Estate.AdmitFileSigner();
            Directory.CreateDirectory(scratch);
            bare = Path.Combine(scratch, "host.git");
            RunGit(Root, "init", "--initial-branch=main");
            RunGit(Root, "config", "core.autocrlf", "false");
            // Keep the clone's object store stable: the runtime's copied view of it refuses while git's background maintenance packs objects.
            Quiet(Root);
            RunGit(Root, "remote", "add", "origin", "https://github.com/Example/widget");
            Host = new HostStandIn(bare, Path.Combine(scratch, "host-work"), queue);
            RepositoryClones.Register(f.Estate.Estate.Id, repository, Root);
            var push = new GitPushAdapter();
            Service = EstateService.Open(Root);
            Service.Providers = new() { RecordCommitAdapter = new GitRecordCommitAdapter(), PushAdapter = push, SecretScanner = new NothingFound() };
            Service.Providers.Register((IPullRequestProvider)Host);
            Service.Providers.Register(new GitCommandAdapter());
            Service.Providers.RegisterIfAbsent((IGuardDestinationProvider)Host);
            SoftwareGuardDestinations.Register(Service.Providers);
            SoftwareEffectReviews.Register(Service.Providers, push.InspectOutgoing, push.ResolveReviewCheckout);
            if (presence)
            {
                this.presence = new WritePresenceSigner(f.Estate, Service, "desktop", charterPresence: null);
                Service.RenderedCutReview = (_, _) => true;
            }
            Assert.False(Model.Findings.HasErrors, string.Join('\n', Model.Findings));
            RunGit(Root, "add", "-A");
            RunGit(Root, "commit", "-m", "An estate on 0.9.6");
            RunGit(Root, "clone", "--quiet", "--no-hardlinks", "--bare", "--", Root, bare);
            Quiet(bare);
            Host.Start();
        }

        internal string Git(params string[] arguments) => RunGit(Root, arguments);
        internal string Body(string record) => Model.ById[record].Body.GetRawText();

        // Everything that a refusal leaves as it was: the clone, the records, the unfinished-action state, the host and the prompts.
        internal string Snapshot() => string.Join('\n',
            Git("status", "--porcelain=v2", "--branch", "--untracked-files=all"), Git("for-each-ref"), Git("rev-parse", "HEAD"),
            string.Join('\n', Model.Records.Select(record => record.Id + " " + record.ComputedHash).Order(StringComparer.Ordinal)),
            "active " + Service.Session.Live.Meta("operator-record:active"), "finished " + Service.Session.Live.Meta("operator-record:finished"),
            "host " + Host.Describe(), "signatures " + presence?.Signatures, "notices " + Service.PresencePrompts(new()).Cursor);

        // The upgrade itself, landed as a person lands it: a branch, a plain push and a merge on the host.
        internal RecordEnvelope Upgrade(bool land = true)
        {
            (UpgradeResponse? upgraded, Problem? problem) = Service.Upgrade(new("0.9.7", By, false));
            Assert.True(problem is null, problem?.Message);
            Assert.True(upgraded!.Applied);
            RecordEnvelope request = Assert.Single(Model.Current("operator-request"));
            if (land) Assert.True(LandByHand("work/upgrade"));
            return request;
        }

        internal void Convert()
        {
            NewProduct(Conversion());
            Assert.True(LandByHand("work/convert"));
        }

        internal JsonObject Conversion()
        {
            JsonObject body = Copy();
            JsonObject entry = body["changes"]!.DeepClone().AsObject();
            (entry["key"], entry["role"]) = ("estate", "estate");
            body["changes"] = new JsonObject { ["repositories"] = new JsonArray(entry) };
            return body;
        }

        internal JsonObject Renamed()
        {
            JsonObject body = Copy();
            body["name"] = body["name"]!.GetValue<string>() + " two";
            return body;
        }

        // The two ways of the guide: name the status, with the queue's job where the target has a queue, or relax the setting.
        internal JsonObject Revision(string way)
        {
            JsonObject body = Copy();
            JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
            if (way == "status")
            {
                entry["requiredChecks"] = new JsonArray("check", Status);
                if (Host.Queue) (entry["mergeQueue"], entry["queueChecks"]) = ("required", new JsonArray(QueueJob));
                return body;
            }
            entry["settings"] = new JsonObject { ["hostStatus"] = "none", ["requiresReader"] = true };
            entry["relaxations"] = new JsonArray(new JsonObject
            {
                ["setting"] = "hostStatus", ["reason"] = "Agents push to this repository with plain git.", ["decision"] = RelaxationDecision(),
            });
            return body;
        }

        private JsonObject Copy() => JsonNode.Parse(Body(Product))!.AsObject();

        internal string RelaxationDecision()
        {
            if (relaxation is not null) return relaxation;
            WriteOutcome written = Service.NewRecord(new("decision", By, DecisionBody("Relax the host status")));
            Assert.True(written.Ok, written.Problem?.Message);
            return relaxation = written.Written!.Id;
        }

        internal void NewProduct(JsonObject body) => WriteProduct($"vericairn records new product --supersedes {Product} --by {By} --body -", "-", body);

        // The command inside the refusal's next step, up to the words that say what its body is.
        internal void WriteRevision(OperatorRecordResponse refused, JsonObject body)
        {
            const string lead = "Write the revision with ";
            Assert.StartsWith(lead, refused.NextStep, StringComparison.Ordinal);
            int end = refused.NextStep.IndexOf(" --body -", StringComparison.Ordinal) + " --body -".Length;
            WriteProduct(refused.NextStep[lead.Length..end], "-", body);
        }

        internal void WriteProduct(string command, string source, JsonObject body)
        {
            Match parsed = ProductCommand().Match(command);
            Assert.True(parsed.Success, command);
            Assert.Equal(source, parsed.Groups["body"].Value);
            WriteOutcome written = Service.NewRecord(new("product", parsed.Groups["by"].Value, JsonSerializer.SerializeToElement(body), Supersedes: parsed.Groups["supersedes"].Value));
            Assert.True(written.Ok, written.Problem?.Message);
        }

        private JsonElement DecisionBody(string title) => JsonSerializer.SerializeToElement(new
        {
            title, statement = "Do it.", stake = "low", decidedBy = By, decidedAt = "2026-10-20T12:00:00Z", summary = title, synthesis = "A test decision.",
            effects = Effects, affects = Array.Empty<string>(), notAuthorized = Array.Empty<string>(),
        });

        // The same name is the same input, so a repeated call resumes the action. Where the host's queue holds the change, it runs once.
        internal OperatorRecordResponse Record(string name, string? reconciliation = null)
        {
            if (!decisions.TryGetValue(name, out JsonElement body)) decisions[name] = body = DecisionBody(name);
            return Run(new("decision", By, body, WaitSeconds: 0, Reconciliation: reconciliation));
        }

        internal OperatorRecordResponse RecordProduct(JsonObject body, string supersedes) =>
            Run(new("product", By, JsonSerializer.SerializeToElement(body), Supersedes: supersedes, WaitSeconds: 0));

        internal OperatorRecordResponse RecordRangeReview(string start, string head)
        {
            RecordEnvelope reviewed = Model.Latest(Model.ById[repository]);
            WorkspaceHistory history = Service.Providers.Workspace("git")!.CheckCommitHistory(Root, head);
            string hash = Assert.IsType<string>(RepositoryCommitCoverage.RenderedHash(reviewed, new(start, head, null, null), history));
            return Run(new("review", By, JsonSerializer.SerializeToElement(new
            {
                independence = "self", outcome = "pass", summary = "Reviewed the commit that carries the product revision.",
                findings = Array.Empty<object>(), range = new { @base = start, head }, renderedHash = hash,
            }), $"resource:{reviewed.Id}:{reviewed.ComputedHash}", WaitSeconds: 0));
        }

        private OperatorRecordResponse Run(OperatorRecordRequest request)
        {
            OperatorRecordResponse response = Service.OperatorRecord(request, TestContext.Current.CancellationToken);
            if (response.Status != "waiting") return response;
            Host.RunQueue();
            return Service.OperatorRecord(request with { Reconciliation = null }, TestContext.Current.CancellationToken);
        }

        internal void RequireStatus() => Host.Rules = ["check", Host.Queue ? QueueJob : Status];

        internal void AskOnlyAtTheMerge(bool earlier) => Service.Providers.CheckedChanges = Service.Providers.CheckedChanges! with
        {
            CheckPolicy = earlier ? new AskedAtTheMerge(() => Model.OfType("operation").Any(o => EstateModel.BodyString(o, "action") == "change-merge")) : CheckedPushPolicy.Instance,
        };

        // Commits the new records and generated files on the named branch, and leaves an earlier action's untracked trail where it is.
        internal string CommitNew(string branch)
        {
            Git("checkout", "-b", branch);
            foreach (string line in Lines(Git("status", "--porcelain=v1", "--untracked-files=all")))
            {
                string path = line.TrimStart()[(line.TrimStart().IndexOf(' ') + 1)..].Trim();
                if (!path.StartsWith("records/operation/", StringComparison.Ordinal)) Git("add", "--", path);
            }
            Git("commit", "-m", "Land " + branch);
            return Git("rev-parse", "HEAD");
        }

        internal bool LandByHand(string branch)
        {
            CommitNew(branch);
            return LandHead(branch);
        }

        // A plain push that the guard judges, a pull request and its merge on the host, and the clone brought up to date.
        internal bool LandHead(string branch)
        {
            string head = Git("rev-parse", "HEAD");
            string remote = Git("ls-remote", bare, "refs/heads/" + branch) is { Length: > 40 } held ? held[..40] : new string('0', 40);
            Service.ChangesGuard(repository, Root, bare,
                GitPrePushUpdates.Read(new StringReader($"refs/heads/{branch} {head} refs/heads/{branch} {remote}\n"), includeTags: true));
            Git("push", bare, $"HEAD:refs/heads/{branch}");
            string number = Host.OpenByHand(branch);
            Host.MergeByHand(number);
            if (Host.Queue) Host.RunQueue();
            if (Host.StateOf(number) != "merged") return false;
            UpdateMain();
            return true;
        }

        internal void UpdateMain()
        {
            Git("checkout", "main");
            Git("fetch", bare, "main");
            Git("merge", "--ff-only", "FETCH_HEAD");
        }

        public void Dispose()
        {
            presence?.Dispose();
            Service.Dispose();
            f.Dispose();
            WorkspaceCleanup.Delete(scratch);
        }
    }

    private sealed class NothingFound : ISecretScanner
    {
        public SecretScan Scan(string directory, PushPlan plan) => new("scanner", "1.0.0", plan.Range, "passed", 0);
    }

    /// <summary>The pack's own policy, whose declaration rule is asked only once a merge has recorded its intent.</summary>
    internal sealed class AskedAtTheMerge(Func<bool> merging) : ICheckedChangeCheckPolicy
    {
        private static readonly CheckedPushPolicy Pack = CheckedPushPolicy.Instance;
        public void RequireDeclaration(ProductChangeDeclaration declaration) { if (merging()) Pack.RequireDeclaration(declaration); }
        public bool RequiresPushHandoff(ProductChangeDeclaration declaration) => Pack.RequiresPushHandoff(declaration);
        public CheckedChangeObservation? PushObservation(ProductChangeDeclaration declaration) => Pack.PushObservation(declaration);
        public CheckedChangeRelaxation? CheckRelaxation(ProductChangeDeclaration declaration) => Pack.CheckRelaxation(declaration);
        public IReadOnlyList<ChangeCheck> FilterHeadChecks(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool queued) =>
            Pack.FilterHeadChecks(declaration, head, checks, queued);
        public IReadOnlyList<string> RefuseHead(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool complete) =>
            Pack.RefuseHead(declaration, head, checks, complete);
        public string? ValidateTarget(EstateService.ChangeConfiguration configuration, bool queued) => Pack.ValidateTarget(configuration, queued);
        public string? QueueEvidence(EstateService.ChangeConfiguration configuration, PullRequestObservation pull, string? targetHead) =>
            Pack.QueueEvidence(configuration, pull, targetHead);
        public CheckedChangeTargetObservation ObserveTarget(EstateService.ChangeConfiguration configuration, bool queued, string commit) =>
            Pack.ObserveTarget(configuration, queued, commit);
        public IReadOnlyList<string> RefuseTarget(ProductChangeDeclaration declaration, bool queued, string head, IReadOnlyList<ChangeCheck> checks, string? qualifiedCheck) =>
            Pack.RefuseTarget(declaration, queued, head, checks, qualifiedCheck);
    }

    private static string RunGit(string directory, params string[] arguments)
    {
        var command = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        command.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(Path.GetTempPath(), "f273-unused-config");
        foreach (string value in new[] { "core.autocrlf=false", "user.name=Test Person", "user.email=person@example.invalid", "commit.gpgsign=false" })
        {
            command.ArgumentList.Add("-c");
            command.ArgumentList.Add(value);
        }
        foreach (string argument in arguments) command.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(command, TestTiming.HangTimeout);
        Assert.True(result.ExitCode == 0, "git " + string.Join(' ', arguments) + ": " + result.StandardError);
        return result.StandardOutput.TrimEnd();
    }

    private static void Quiet(string repository)
    {
        RunGit(repository, "config", "maintenance.auto", "false");
        RunGit(repository, "config", "gc.auto", "0");
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The host: a bare repository, with pull requests, checks, commit statuses, branch rules and a merge queue in memory.</summary>
    private sealed class HostStandIn(string bare, string work, bool queue) : ICheckedPushProvider, ITargetHistoryProvider, IGuardDestinationProvider
    {
        internal const string Id = "memory-pull-requests";

        private sealed class Pull
        {
            internal required string Number; internal required string Branch; internal required string Title; internal required string Body;
            internal string State = "open"; internal string? Merge; internal string? Merged; internal string Place = "absent"; internal string? Reason; internal DateTimeOffset? Removed;
        }

        private readonly List<Pull> pulls = [];
        private readonly HashSet<string> statuses = new(StringComparer.Ordinal);
        private readonly HashSet<string> groups = new(StringComparer.Ordinal);
        internal IReadOnlyList<string> Rules { get; set; } = ["check"];
        internal bool Queue => queue;

        internal void Start()
        {
            RunGit(Path.GetDirectoryName(work)!, "clone", "--quiet", "--no-hardlinks", "--", bare, work);
            Quiet(work);
        }

        private string Bare(params string[] arguments) => RunGit(bare, arguments);
        private string Work(params string[] arguments) => RunGit(work, arguments);
        private string HeadOf(Pull pull) => pull.Merged ?? Bare("rev-parse", "refs/heads/" + pull.Branch);
        private Pull? Find(string numberOrBranch) => pulls.LastOrDefault(p => p.Number == numberOrBranch || p.Branch == numberOrBranch);
        internal string StateOf(string number) => Find(number)!.State;
        internal string Describe() => string.Join("; ", pulls.Select(p => $"{p.Number} {p.Branch} {p.State}")) + "; " + string.Join(' ', statuses) + Bare("for-each-ref");
        internal string OpenByHand(string branch) => Add(branch, branch, "").Number;

        private Pull Add(string branch, string title, string body)
        {
            var pull = new Pull { Number = (pulls.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), Branch = branch, Title = title, Body = body };
            pulls.Add(pull);
            return pull;
        }

        // The web page's merge button: the host applies its own rules. A target with a queue takes the change into it.
        internal bool MergeByHand(string number)
        {
            Pull pull = Find(number)!;
            if (queue) pull.Place = "queued";
            else if (!Rules.Contains(Status) || statuses.Contains(HeadOf(pull))) Land(pull);
            return pull.State == "merged";
        }

        private void Land(Pull pull)
        {
            string head = HeadOf(pull);
            Work("fetch", "--quiet", "origin");
            Work("checkout", "--quiet", "-B", "main", "origin/main");
            Work("merge", "--quiet", "--no-ff", "-m", $"Merge pull request #{pull.Number} from Example/{pull.Branch}\n\n{pull.Title}", head);
            Work("push", "--quiet", "origin", "main");
            (pull.Merged, pull.Merge, pull.State) = (head, Work("rev-parse", "HEAD"), "merged");
            if (queue) groups.Add(pull.Merge);
        }

        // One group for each waiting change. The queue job passes only when the pull request's head carries the status.
        internal void RunQueue()
        {
            foreach (Pull pull in pulls.Where(p => p.State == "open" && p.Place == "queued"))
            {
                if (Rules.Contains(QueueJob) && !statuses.Contains(HeadOf(pull)))
                {
                    (pull.Place, pull.Reason, pull.Removed) = ("failed", "FAILED_CHECKS", DateTimeOffset.UtcNow.AddSeconds(1));
                    continue;
                }
                Land(pull);
                pull.Place = "absent";
            }
        }

        public string Provider => Id;
        public ProviderDescriptor Descriptor { get; } = new("host-stand-in", IPullRequestProvider.Contract, "implemented",
            ["open", "observe", "merge", "observe-target", "enqueue", "observe-queue", "set-checked-push-status", "observe-target-history"], ["A stand-in."], Locations: ["github"]);
        public string PushRemote(string destination) => bare;
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) => new(Add(branch, title, body).Number);

        public PullRequestObservation? Observe(string destination, string numberOrBranch)
        {
            if (Find(numberOrBranch) is not { } pull) return null;
            string head = HeadOf(pull);
            List<ChangeCheck> checks = [new("check", head, "completed", "success")];
            if (Rules.Contains(QueueJob)) checks.Add(new(QueueJob, head, "completed", "skipped") { SourceIdentity = CheckedPushStatus.QueueWorkflow });
            if (statuses.Contains(head)) checks.Add(new(Status, head, "completed", "success") { IsCommitStatus = true });
            return new(pull.Number, pull.Branch, "main", head, pull.State, pull.Merge, checks) { Title = pull.Title, Body = pull.Body, TargetHead = Bare("rev-parse", "refs/heads/main") };
        }

        public ChangeReceipt Merge(string destination, string number, string head)
        {
            if (queue) throw new ProviderRefusedException("The host requires its merge queue.");
            return MergeByHand(number) ? new(number, Find(number)!.Merge) { Target = "main" } : throw new ProviderRefusedException("The host refused the merge.");
        }

        public TargetObservation ObserveTarget(string destination, string branch, string commit) => new(branch, commit, [new("check", commit, "completed", "success")]);

        public MergeQueueObservation ObserveQueue(string destination, string number)
        {
            Pull? pull = Find(number);
            return new(queue, pull?.Place ?? "absent", pull is null ? null : HeadOf(pull), pull?.Reason) { RemovedAt = pull?.Removed };
        }

        public ChangeReceipt Enqueue(string destination, string number, string head)
        {
            Find(number)!.Place = "queued";
            return new(number);
        }

        public TargetObservation ObserveQueuedTarget(string destination, string branch, string commit)
        {
            List<ChangeCheck> checks = [new("check", commit, "completed", "success")];
            if (Rules.Contains(QueueJob) && groups.Contains(commit)) checks.Add(new(QueueJob, commit, "completed", "success") { SourceIdentity = CheckedPushStatus.QueueWorkflow });
            return new(branch, commit, checks);
        }

        public CheckedPushQueueObservation ObserveCheckedPushQueueTarget(string destination, string branch, string commit)
        {
            TargetObservation target = ObserveQueuedTarget(destination, branch, commit);
            return new(target, [.. target.Checks.Where(check => check.Name == QueueJob)]);
        }

        public void SetCheckedPushStatus(string destination, string head) => statuses.Add(head);
        public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) => new(true, Rules, queue);
        public string? ObserveVisibility(string destination) => "private";

        public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through, CancellationToken cancellationToken)
        {
            string endpoint = through ?? Bare("rev-parse", "refs/heads/main");
            string[] landings = Lines(Bare("rev-list", "--first-parent", "--reverse", endpoint, "^" + baseline));
            var additions = new List<TargetHistoryAddition>();
            foreach (string landing in landings)
                foreach (string side in Lines(Bare("rev-list", landing, "^" + landing + "^", "^" + baseline)).Where(sha => sha != landing))
                    additions.Add(new(side, landing, Lines(Bare("rev-list", "--parents", "-n", "1", side).Replace(' ', '\n'))[1..]));
            return new(endpoint, [.. landings.Select(sha => new TargetHistoryCommit(sha, false, Bare("rev-parse", sha + "^")))]) { AdditionalCommits = additions, CommitHistoryRead = true };
        }

        // The guard's view of the address. The runtime judges the push; this only says that the stand-in's path is the recorded repository.
        public GuardDestination? Resolve(JsonElement location) => new(bare, "Example/widget");
        public bool LocationsMatch(JsonElement first, JsonElement second) => first.GetRawText() == second.GetRawText();
        public bool MatchesSource(JsonElement location, string identity, string? address) => true;
        public string? MatchGuardAddress(string expectedAddress, string suppliedAddress) => suppliedAddress == bare ? bare : null;
    }
}
