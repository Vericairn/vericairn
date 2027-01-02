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
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273's estate on 0.9.6 with its clone and its host, for the tests that go from the upgrade to an operator record. The runtime, the commit,
/// push and history adapters and the guard's judgment run over local Git repositories. The host is a stand-in: a bare repository with pull
/// requests, statuses, branch rules and a merge queue in memory. The secret scanner is one that finds nothing.
/// </summary>
internal static partial class OperatorRecordSettingsRoute
{
    internal const string Status = "vericairn/checked-push";
    internal const string QueueJob = "vericairn-checked-push";

    internal sealed class Env : IDisposable
    {
        private readonly EstateLineFixture f = new();
        private readonly string scratch = Path.Combine(Path.GetTempPath(), "f273-" + Guid.NewGuid().ToString("N")[..8]);
        private readonly WritePresenceSigner? presence;
        private readonly StoreSigner? root;
        private readonly string repository;
        private readonly string bare;
        private readonly Dictionary<string, JsonElement> decisions = new(StringComparer.Ordinal);
        private static readonly string[] Effects = ["Record the choice."];
        private string? relaxation;
        private int branches;
        internal EstateService Service { get; }
        internal HostStandIn Host { get; }
        internal string By => f.Estate.OperatorId;
        internal string Product => Model.Current("product").Single(p => p.Body.TryGetProperty("changes", out JsonElement changes)
            && changes.GetRawText().Contains(repository, StringComparison.Ordinal)).Id;
        private string Root => f.Estate.Root;
        private EstateModel Model => Service.Session.Load();

        // Whether the guard judges a person's own push. What another machine without the guard landed was not judged.
        internal bool Guarded { get; set; } = true;
        // Whether a scan of the history comes to its end.
        internal bool ScanCompletes { get; set; } = true;
        // What the guard said when it held a push for a scan of a public repository's history.
        internal string? HeldForAScan { get; private set; }

        internal Env(bool queue = false, bool presence = false, bool anotherProduct = false, bool isPublic = false)
        {
            f.Follow(version: "0.9.6");
            repository = f.Estate.Add("resource", By,
                $$"""{"kind":"repository","name":"Widget estate","role":"Estate","location":{"github":"Example/widget"},"visibility":"{{(isPublic ? "public" : "private")}}"}""").Id;
            JsonObject body = ReleaseLineFixture.ProductBody();
            body["changes"] = new JsonObject
            {
                ["provider"] = HostStandIn.Id, ["repository"] = repository, ["target"] = "main", ["requiredChecks"] = new JsonArray("check"),
            };
            f.Releases.ReviseProduct(body);
            if (anotherProduct)
            {
                string other = f.Estate.Add("resource", By,
                    """{"kind":"repository","name":"Atlas","role":"Source","location":{"github":"Example/atlas"},"visibility":"private"}""").Id;
                f.Estate.Add("product", By, """{"name":"Atlas","slug":"atlas","summary":"An atlas.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"Book","slug":"book","summary":"Pages."}],"changes":"""
                    + new JsonObject { ["provider"] = HostStandIn.Id, ["repository"] = other, ["target"] = "main", ["requiredChecks"] = new JsonArray("check") }.ToJsonString() + "}");
            }
            f.Publish("0.9.7");
            root = presence ? null : f.Estate.AdmitFileSigner();
            Directory.CreateDirectory(scratch);
            bare = Path.Combine(scratch, "host.git");
            RunGit(Root, "init", "--initial-branch=main");
            RunGit(Root, "config", "core.autocrlf", "false");
            // Keep the clone's object store stable: the runtime's copied view of it refuses while git's background maintenance packs objects.
            Quiet(Root);
            RunGit(Root, "remote", "add", "origin", "https://github.com/Example/widget");
            Host = new HostStandIn(bare, Path.Combine(scratch, "host-work"), queue) { IsPublic = isPublic };
            RepositoryClones.Register(f.Estate.Estate.Id, repository, Root);
            var push = new GitPushAdapter();
            Service = EstateService.Open(Root);
            Service.Providers = new() { RecordCommitAdapter = new GitRecordCommitAdapter(), PushAdapter = push, SecretScanner = new NothingFound(() => ScanCompletes) };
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
            RecordEnvelope request = RequestFor(Product);
            if (land) Assert.True(LandByHand("work/upgrade"));
            return request;
        }

        private RecordEnvelope RequestFor(string product) => Model.Current("operator-request")
            .Single(request => request.Body.GetProperty("content")[1].GetProperty("text").GetString()!.Contains(product, StringComparison.Ordinal));

        internal void Convert()
        {
            NewProduct(Conversion());
            Assert.True(LandByHand("work/convert"));
        }

        // The converted body that the upgrade's request asks for, with the command that it prints.
        internal void SignRequested(RecordEnvelope request)
        {
            JsonElement[] content = [.. request.Body.GetProperty("content").EnumerateArray()];
            JsonObject body = JsonNode.Parse(Body(content[1].GetProperty("text").GetString()!.Split(':')[1]))!.AsObject();
            body["changes"] = JsonNode.Parse(content[2].GetProperty("text").GetString()!);
            JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
            (entry["key"], entry["role"]) = ("estate", "estate");
            WriteProduct(content[3].GetProperty("text").GetString()!, "<product-body-file>", body);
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
            Relax(entry);
            return body;
        }

        private void Relax(JsonObject entry)
        {
            entry["settings"] = new JsonObject { ["hostStatus"] = "none", ["requiresReader"] = true };
            entry["relaxations"] = Relaxation();
        }

        private JsonArray Relaxation() => new(new JsonObject
        {
            ["setting"] = "hostStatus", ["reason"] = "Agents push to this repository with plain git.", ["decision"] = RelaxationDecision(),
        });

        private JsonObject Copy() => JsonNode.Parse(Body(Product))!.AsObject();

        internal string RelaxationDecision()
        {
            if (relaxation is not null) return relaxation;
            WriteOutcome written = Service.NewRecord(new("decision", By, DecisionBody("Relax the host status")));
            Assert.True(written.Ok, written.Problem?.Message);
            return relaxation = written.Written!.Id;
        }

        // Another person with the operator role and a device of their own on this machine. Only the first one, the estate's root, converts.
        internal string SecondOperator()
        {
            string second = f.Estate.Add("principal", By, """{"kind":"human","name":"Second Operator","roles":["operator"]}""").Id;
            f.Estate.AdmitFileSigner(second, root);
            Assert.True(LandByHand("work/operator"));
            return second;
        }

        internal void NewProduct(JsonObject body) => WriteProduct($"vericairn records new product --supersedes {Product} --by {By} --body -", "-", body);

        // Does what the refusal says and nothing else, as a person who knows whether their own host has a merge queue, and who believes words
        // that state one as a fact. The guide's section counts as said where the words send there. A replaced product comes with a body of the
        // person's own. Without the workflow, the person requires the queue's job although nothing reports it.
        internal void Follow(OperatorRecordResponse refused, bool relax = false, JsonObject? own = null, bool workflow = true)
        {
            // Whoever takes one way leaves out what the row of the other one says.
            string words = string.Join('\n', (refused.Message + "\n" + refused.NextStep).Split('\n')
                .Where(row => !row.StartsWith("- ", StringComparison.Ordinal) || !row.Contains(relax ? "that status" : "Or relax it", StringComparison.Ordinal)));
            bool Says(string text) => words.Contains(text, StringComparison.Ordinal);
            foreach (Match waiting in WaitingConversion().Matches(words)) SignRequested(Model.ById[waiting.Groups["request"].Value]);
            JsonObject body = own ?? Copy();
            if (body["changes"]?["repositories"]?[0] is JsonObject entry)
            {
                if (Says("Add requiresReader: true to settings")) entry["settings"]!["requiresReader"] = true;
                else if (relax && own is null)
                {
                    if (Says("hostStatus: none and requiresReader: true in settings"))
                        entry["settings"] = new JsonObject { ["hostStatus"] = "none", ["requiresReader"] = true };
                    if (Says("a decision in relaxations (guide, step 1)")) entry["relaxations"] = Relaxation();
                }
                else if (!relax && Says("Add that status to requiredChecks")) entry["requiredChecks"] = new JsonArray("check", CommitStatus().Match(words).Groups["status"].Value);
                if ((Host.Queue || Says("The target has a merge queue")) && QueueNeeds().Match(words) is { Success: true } needs)
                {
                    entry["mergeQueue"] = "required";
                    string rest = needs.Groups["rest"].Value;
                    if (rest.StartsWith("taken out of queueChecks", StringComparison.Ordinal) || relax && rest.EndsWith("or taken out if you relax", StringComparison.Ordinal))
                        entry["queueChecks"] = new JsonArray([.. (entry["queueChecks"]?.AsArray() ?? []).Select(name => name!.GetValue<string>())
                            .Where(name => name != needs.Groups["job"].Value).Select(name => (JsonNode)name)]);
                    else entry["queueChecks"] = new JsonArray(needs.Groups["job"].Value);
                }
                if (!Host.Queue && Says("Without a merge queue take mergeQueue and queueChecks out")) Assert.True(entry.Remove("mergeQueue") | entry.Remove("queueChecks"));
            }
            WriteProduct(ProductCommand().Match(refused.NextStep).Value, "-", body);

            if (!relax && Host.Queue && workflow && Says("once a workflow you add (see guide) reports it")) WriteQueueWorkflow();
            string main = Git("rev-parse", "main"), branch = $"work/followed-{++branches}";
            CommitNew(branch, Says("Commit every new record and generated file") ? _ => true : IsProductRevision);
            string number = Offer(branch);
            if (!MergeOnTheHost(number))
            {
                Assert.True(Says("also for a merge the host blocks") && Says("docs/changes.md#revise-the-product-that-holds-the-settings-097"));
                if (relax || presence is null)
                {
                    IReadOnlyList<string> rules = Host.Rules;
                    Host.Rules = ["check"];
                    Assert.True(MergeOnTheHost(number));
                    if (!relax) Host.Rules = rules;
                }
                else
                {
                    // The scan of a public repository can have put its record on the branch too.
                    OperatorRecordResponse carried = RecordRangeReview(main, Git("rev-parse", "HEAD"));
                    Assert.True(carried.Ok, carried.Message);
                }
            }
            if (!relax && Says("make the host's rules for main require it") && (!Host.Queue || Says("With a queue: the job"))) RequireStatus();
            if (Says("Check out main and update it")) UpdateMain();
        }

        // The answer of a merge whose declaration names a queue that the host does not have. Its first way is the one that a reader takes.
        internal void FollowFirstWay(OperatorRecordResponse stopped)
        {
            int host = stopped.Message.IndexOf("equire the queue on the host", StringComparison.Ordinal);
            int fields = stopped.Message.IndexOf("ake mergeQueue and queueChecks out", StringComparison.Ordinal);
            Assert.True(host > 0 && fields > 0, stopped.Message);
            if (fields < host)
            {
                LandWithoutTheQueue(stopped.Branch!);
                return;
            }
            Host.Queue = true;
            AddQueueWorkflow(stopped.Branch!);
        }

        // The other way: the fields taken out by hand, landed, and the action's own branch checked out again.
        internal void LandWithoutTheQueue(string branch)
        {
            Git("checkout", "main");
            JsonObject body = Copy();
            JsonObject entry = body["changes"]!["repositories"]![0]!.AsObject();
            Assert.True(entry.Remove("mergeQueue") && entry.Remove("queueChecks"));
            NewProduct(body);
            IReadOnlyList<string> rules = Host.Rules;
            Host.Rules = ["check"];
            Assert.True(LandByHand("work/without-the-queue"));
            Host.Rules = rules;
            Git("checkout", branch);
        }

        // The example of the guide's queue job contract, word for word. A person adds it to the repository, since nothing in the product supplies it.
        private void WriteQueueWorkflow(bool listed = true)
        {
            string? repository = AppContext.BaseDirectory;
            while (repository is not null && !File.Exists(Path.Combine(repository, "Vericairn.slnx"))) repository = Path.GetDirectoryName(repository);
            string guide = File.ReadAllText(Path.Combine(repository!, "docs", "changes.md")).ReplaceLineEndings("\n");
            string contract = guide[guide.IndexOf("#### Queue job contract\n", StringComparison.Ordinal)..];
            string example = WorkflowExample().Match(contract).Groups["workflow"].Value;
            Assert.Contains("    name: vericairn-checked-push\n    if: github.event_name == 'merge_group'\n", example, StringComparison.Ordinal);
            string path = Path.Combine([Root, .. CheckedPushStatus.QueueWorkflow.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, example);
            // What the guide says below the example of the list that the workflow policy asks for.
            Assert.Contains("""
                This workflow uses no action, so a list that is
                there needs no change. If there is none, add it in the same push. It can stay
                empty if the repository has no other workflow. Otherwise the policy's rules hold
                for the others too: list the full pin of each action that they use.
                """.ReplaceLineEndings("\n"), contract, StringComparison.Ordinal);
            string list = AllowList();
            if (File.Exists(list)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(list)!);
            File.WriteAllLines(list, listed ? Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.yml")
                .SelectMany(workflow => ActionPin().Matches(File.ReadAllText(workflow)).Select(pin => pin.Groups["pin"].Value)).Distinct() : []);
        }

        // The path of the default list, or of the one that the repository's entry selects.
        internal string AllowList()
        {
            JsonNode entry = Copy()["changes"]!["repositories"]![0]!;
            string selected = entry["settings"]?["workflows"]?["allowList"]?.GetValue<string>() ?? ".github/workflows/actions.allow";
            return Path.Combine([Root, .. selected.Split('/')]);
        }

        // A workflow of the repository's own that uses an action, with or without a list, as it stood there before the policy.
        internal void AddOwnWorkflow(bool list)
        {
            const string pin = "actions/checkout@0123456789abcdef0123456789abcdef01234567";
            string directory = Path.Combine(Root, ".github", "workflows");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "estate.yml"),
                $"name: Estate\non: pull_request\npermissions: {{}}\njobs:\n  check:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: {pin} # v7\n");
            if (list) File.WriteAllText(Path.Combine(directory, "actions.allow"), "# Reviewed.\n" + pin + "\n");
            (bool guarded, Guarded) = (Guarded, false);
            Assert.True(LandByHand("work/own-workflow"));
            Guarded = guarded;
        }

        // Lands that workflow by hand while the host requires neither the job nor the status, and then requires the job unless told otherwise.
        // An action that has begun goes on from its own branch.
        internal void AddQueueWorkflow(string branch = "main", bool require = true, bool listed = true)
        {
            Git("checkout", "main");
            WriteQueueWorkflow(listed);
            Host.Rules = ["check"];
            Assert.True(LandByHand("work/queue-workflow"));
            if (require) RequireStatus();
            Git("checkout", branch);
        }

        internal void WriteProduct(string command, string source, JsonObject body)
        {
            Match parsed = ProductCommand().Match(command);
            Assert.Equal(command, parsed.Value);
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
        internal OperatorRecordResponse Record(string name, string? reconciliation = null, bool updated = false)
        {
            if (updated) UpdateMain();
            if (!decisions.TryGetValue(name, out JsonElement body)) decisions[name] = body = DecisionBody(name);
            return Run(new("decision", By, body, WaitSeconds: 0, Reconciliation: reconciliation));
        }

        internal OperatorRecordResponse RecordProduct(JsonObject body, string supersedes, string? by = null) =>
            Run(new("product", by ?? By, JsonSerializer.SerializeToElement(body), Supersedes: supersedes, WaitSeconds: 0));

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

        // The rule for the status, or with a merge queue for the job that checks it.
        internal void RequireStatus() => Host.Rules = ["check", Host.Queue ? QueueJob : Status];

        internal void AskOnlyAtTheMerge(bool earlier) => Service.Providers.CheckedChanges = Service.Providers.CheckedChanges! with
        {
            CheckPolicy = earlier ? new AskedAtTheMerge(() => Model.OfType("operation").Any(o => EstateModel.BodyString(o, "action") == "change-merge")) : CheckedPushPolicy.Instance,
        };

        // Commits the new records and every generated file on the named branch. Unless told otherwise, an action's untracked trail stays.
        internal string CommitNew(string branch, Func<string, bool>? takes = null)
        {
            Git("checkout", "-b", branch);
            foreach (string line in Lines(Git("status", "--porcelain=v1", "--untracked-files=all")))
            {
                string path = line.TrimStart()[(line.TrimStart().IndexOf(' ') + 1)..].Trim();
                if (!path.StartsWith("records/", StringComparison.Ordinal) || (takes?.Invoke(path) ?? !path.StartsWith("records/operation/", StringComparison.Ordinal)))
                    Git("add", "--", path);
            }
            Git("commit", "-m", "Land " + branch);
            return Git("rev-parse", "HEAD");
        }

        private bool IsProductRevision(string path) => path.Contains(Product, StringComparison.Ordinal);

        internal bool LandByHand(string branch)
        {
            CommitNew(branch);
            return LandHead(branch);
        }

        // A plain push that the guard judges, a pull request and its merge on the host, and the clone brought up to date.
        internal bool LandHead(string branch)
        {
            if (!MergeOnTheHost(Offer(branch))) return false;
            UpdateMain();
            return true;
        }

        private string Offer(string branch)
        {
            string head = Git("rev-parse", "HEAD");
            string remote = Git("ls-remote", bare, "refs/heads/" + branch) is { Length: > 40 } held ? held[..40] : new string('0', 40);
            void Judge() => Service.ChangesGuard(repository, Root, bare,
                GitPrePushUpdates.Read(new StringReader($"refs/heads/{branch} {head} refs/heads/{branch} {remote}\n"), includeTags: true));
            if (Guarded)
            {
                try { Judge(); }
                catch (GuardRefusedException unscanned) when (unscanned.Code == "change.public-unscanned")
                {
                    // The scan leaves a signed record, which the guide's step 3 puts on the same branch before the push is tried again.
                    string scan = ScanAsTold(HeldForAScan = unscanned.Message);
                    Git("add", "--", scan);
                    Git("commit", "-m", "Land the scan's record");
                    head = Git("rev-parse", "HEAD");
                    Judge();
                }
            }
            Git("push", bare, $"HEAD:refs/heads/{branch}");
            return Host.OpenByHand(branch);
        }

        // Runs the scan with the command that the refusal names, and returns the path of its record.
        internal string ScanAsTold(string refusal, bool completes = true)
        {
            Match command = HistoryScanCommand().Match(refusal);
            Assert.True(command.Success, refusal);
            ChangeResponse scanned = Service.ChangesScan(new(command.Groups["product"].Value, command.Groups["by"].Value, command.Groups["key"].Value));
            Assert.True(scanned.Ok == completes, scanned.Message);
            return Assert.IsType<RecordWritten>(scanned.Operation ?? scanned.Observation).Path;
        }

        internal string Scan() => Service.ChangesScan(new(Product, By, "estate")).Operation!.Path;

        internal string Write(string relative, string text)
        {
            string path = Path.Combine([Root, .. relative.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return relative;
        }

        internal void Remove(string relative) => File.Delete(Path.Combine([Root, .. relative.Split('/')]));

        // Git does not show this file as a change, so no action takes it along.
        internal void Ignore(string relative) => File.AppendAllText(Path.Combine(Root, ".git", "info", "exclude"), "/" + relative + "\n");

        internal string NewDecision(string title)
        {
            WriteOutcome written = Service.NewRecord(new("decision", By, DecisionBody(title)));
            Assert.True(written.Ok, written.Problem?.Message);
            return written.Written!.Path;
        }

        // As from another machine without the guard.
        internal void PushMainToTheHost() => Git("push", bare, "main:refs/heads/main");

        private bool MergeOnTheHost(string number)
        {
            Host.MergeByHand(number, Host.Squashes);
            if (Host.Queue) Host.RunQueue();
            return Host.StateOf(number) == "merged";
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

    private sealed class NothingFound(Func<bool> completes) : ISecretScanner, IHistorySecretScanner
    {
        public SecretScan ScanHistory(string directory, string refsDigest) =>
            completes() ? new("scanner", "1.0.0", refsDigest, "passed", 0) : new("scanner", "1.0.0", refsDigest, "unavailable", null);
        public SecretScan Scan(string directory, PushPlan plan) => new("scanner", "1.0.0", plan.Range, "passed", 0);
    }

    [GeneratedRegex(@"vericairn records new product --supersedes (?<supersedes>\S+) --by (?<by>\S+) --body (?<body>\S+)")]
    private static partial Regex ProductCommand();

    [GeneratedRegex(@"Sign the waiting conversion of product \S+ first, with the command in vericairn records show (?<request>\S+)\.")]
    private static partial Regex WaitingConversion();

    [GeneratedRegex(@"lack (the commit|the queue's job for the) status (?<status>\S+)\.")]
    private static partial Regex CommitStatus();

    [GeneratedRegex(@"needs mergeQueue: required, and its job, (?<job>\S+), (?<rest>[^.\n]+)\.")]
    private static partial Regex QueueNeeds();

    [GeneratedRegex(@"Run vericairn changes scan --history --repository (?<key>\S+) --product (?<product>\S+) --by (?<by>\S+), then (commit its record on this branch, then push again|push again|run the same operator record command again)\.")]
    private static partial Regex HistoryScanCommand();

    [GeneratedRegex(@"uses: (?<pin>[^\s#]+@[0-9a-f]{40})")]
    private static partial Regex ActionPin();

    [GeneratedRegex(@"```yaml\n(?<workflow>.+?)```", RegexOptions.Singleline)]
    private static partial Regex WorkflowExample();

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

    /// <summary>
    /// The host: a bare repository, with pull requests, checks, commit statuses, branch rules and a merge queue in memory. The queue's job
    /// reports only where the repository holds its workflow, and a change whose required job nothing reports does not enter the queue.
    /// </summary>
    internal sealed class HostStandIn(string bare, string work, bool queue) : ICheckedPushProvider, ITargetHistoryProvider, IGuardDestinationProvider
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
        internal bool Queue { get; set; } = queue;
        // Whether a change that the host keeps out of its queue is told why. A provider that only sees its command fail cannot say it.
        internal bool SaysWhy { get; set; } = true;
        internal bool IsPublic { get; init; }
        // Whether a person's own merge on the host's page lands as one new commit. A checked merge asks for a merge commit.
        internal bool Squashes { get; set; }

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
        internal bool MergeByHand(string number, bool squash = false)
        {
            Pull pull = Find(number)!;
            if (Queue)
            {
                if (!JobIsMissing(HeadOf(pull))) pull.Place = "queued";
            }
            else if (!Rules.Contains(Status) || statuses.Contains(HeadOf(pull))) Land(pull, squash);
            return pull.State == "merged";
        }

        // A pull request's workflows are those of its merge with the target.
        private bool RunsQueueJob(string head) =>
            new[] { head, "refs/heads/main" }.Any(at => Bare("ls-tree", "--name-only", at, "--", CheckedPushStatus.QueueWorkflow).Length > 0);
        private bool JobIsMissing(string head) => Rules.Contains(QueueJob) && !RunsQueueJob(head);

        private void Land(Pull pull, bool squash = false)
        {
            string head = HeadOf(pull);
            Work("fetch", "--quiet", "origin");
            Work("checkout", "--quiet", "-B", "main", "origin/main");
            if (squash)
            {
                Work("merge", "--quiet", "--squash", head);
                Work("commit", "--quiet", "-m", pull.Title);
            }
            else Work("merge", "--quiet", "--no-ff", "-m", $"Merge pull request #{pull.Number} from Example/{pull.Branch}\n\n{pull.Title}", head);
            Work("push", "--quiet", "origin", "main");
            (pull.Merged, pull.Merge, pull.State) = (head, Work("rev-parse", "HEAD"), "merged");
            if (Queue) groups.Add(pull.Merge);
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
            if (RunsQueueJob(head)) checks.Add(new(QueueJob, head, "completed", "skipped") { SourceIdentity = CheckedPushStatus.QueueWorkflow });
            if (statuses.Contains(head)) checks.Add(new(Status, head, "completed", "success") { IsCommitStatus = true });
            return new(pull.Number, pull.Branch, "main", head, pull.State, pull.Merge, checks) { Title = pull.Title, Body = pull.Body, TargetHead = Bare("rev-parse", "refs/heads/main") };
        }

        public ChangeReceipt Merge(string destination, string number, string head)
        {
            if (Queue) throw new ProviderRefusedException("The host requires its merge queue.");
            return MergeByHand(number) ? new(number, Find(number)!.Merge) { Target = "main" } : throw new ProviderRefusedException("The host refused the merge.");
        }

        public TargetObservation ObserveTarget(string destination, string branch, string commit) => new(branch, commit, [new("check", commit, "completed", "success")]);

        public MergeQueueObservation ObserveQueue(string destination, string number)
        {
            Pull? pull = Find(number);
            return new(Queue, pull?.Place ?? "absent", pull is null ? null : HeadOf(pull), pull?.Reason) { RemovedAt = pull?.Removed };
        }

        public ChangeReceipt Enqueue(string destination, string number, string head)
        {
            if (JobIsMissing(head))
                throw SaysWhy ? new ProviderRefusedException($"The host expects the required check '{QueueJob}', and nothing has reported it.")
                    : new ProviderUncertainException("The host's command failed and said nothing more.");
            Find(number)!.Place = "queued";
            return new(number);
        }

        public TargetObservation ObserveQueuedTarget(string destination, string branch, string commit)
        {
            List<ChangeCheck> checks = [new("check", commit, "completed", "success")];
            if (groups.Contains(commit) && RunsQueueJob(commit))
                checks.Add(new(QueueJob, commit, "completed", statuses.Contains(pulls.Single(p => p.Merge == commit).Merged!) ? "success" : "failure") { SourceIdentity = CheckedPushStatus.QueueWorkflow });
            return new(branch, commit, checks);
        }

        public CheckedPushQueueObservation ObserveCheckedPushQueueTarget(string destination, string branch, string commit)
        {
            TargetObservation target = ObserveQueuedTarget(destination, branch, commit);
            return new(target, [.. target.Checks.Where(check => check.Name == QueueJob)]);
        }

        public void SetCheckedPushStatus(string destination, string head) => statuses.Add(head);
        public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) => new(true, Rules, Queue);
        public string? ObserveVisibility(string destination) => IsPublic ? "public" : "private";
        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default) =>
            IsPublic ? RepositoryVisibility.Public : RepositoryVisibility.Private;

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
