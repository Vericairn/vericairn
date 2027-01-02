// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ChangesFlowTests
{
    internal static readonly string Head = new('a', 40);
    internal static readonly string Basis = new('c', 40);
    internal static readonly string Merged = new('b', 40);
    private static readonly string[] ScanFields = ["findingCount", "range", "tool", "verdict", "version"];
    private static readonly string[] ExposureKinds = ["holds", "reads", "sends"];
    internal static readonly string[] Required = ["tests (linux)", "tests (macos)", "tests (windows)"];

    [Fact]
    public void PushOpeningMergeAndEveryObservationHaveIntentBeforeEffectAndOutcomeAfter()
    {
        using var f = new Fixture();
        f.Adapter.BeforePrepare = () => f.IntentExists("change-push");
        f.Scanner.BeforeScan = () => f.IntentExists("change-push");
        f.Adapter.BeforePush = () =>
        {
            RecordEnvelope operation = f.Current("change-push");
            Assert.Equal("dispatched", EstateModel.BodyString(operation, "status"));
            Assert.Equal(Basis + ".." + Head, operation.Body.GetProperty("scan").GetProperty("range").GetString());
        };
        f.Provider.BeforeEffect = action => Assert.Equal("dispatched", EstateModel.BodyString(f.Current(action), "status"));
        f.Provider.BeforeRead = () => Assert.Equal("dispatched", EstateModel.BodyString(f.Current("change-observe"), "status"));

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(pushed.Ok, pushed.Message);
        ChangeResponse opened = f.Service.ChangesOpen(f.Open);
        Assert.True(opened.Ok, opened.Message);
        ChangeResponse merged = f.Service.ChangesMerge(f.Merge with { PullRequest = opened.PullRequest! });
        Assert.True(merged.Ok, merged.Message);
        Assert.Equal(Merged, merged.MergeCommit);
        Assert.Equal("passed", merged.CheckStatus);
        Assert.Equal(Head, f.Provider.MergedHead);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(Merged, f.Provider.ObservedTarget);
        Assert.DoesNotContain(f.Service.Validate().Findings, finding => finding.Severity == "error");
        foreach (IGrouping<string?, RecordEnvelope> chain in f.Service.Session.Load().OfType("operation").GroupBy(o => EstateModel.BodyString(o, "identity")))
        {
            RecordEnvelope first = chain.Single(o => o.Supersedes is null);
            Assert.Equal("not-started", EstateModel.BodyString(first, "status"));
            RecordEnvelope last = f.Service.Session.Load().Latest(first);
            JsonElement target = last.Body.GetProperty("target");
            bool audit = target.TryGetProperty("observation", out JsonElement kind) && kind.ValueEquals("target-history");
            Assert.Equal(audit ? "uncertain" : "observed-success", EstateModel.BodyString(last, "status"));
            if (audit)
            {
                Assert.Equal(merged.Audit?.Id, last.Id);
                Assert.Equal(merged.Operation?.Id, target.GetProperty("operation").GetString());
                Assert.Equal("The provider has no target history and visibility capability.", target.GetProperty("gap").GetString());
            }
            Assert.True(last.Body.TryGetProperty("observed", out _));
            Assert.Equal("default", first.Body.GetProperty("target").GetProperty("declaration").GetString());
            Assert.True(ContentHash.IsValid(first.Body.GetProperty("target").GetProperty("declarationHash").GetString()));
            if (EstateModel.BodyString(first, "action") != "change-observe")
            {
                JsonElement exposure = first.Body.GetProperty("exposure");
                Assert.Equal("pass", exposure.GetProperty("verdict").GetString());
                Assert.Contains(exposure.GetProperty("facts").EnumerateArray(), fact =>
                    fact.GetProperty("kind").ValueEquals("sends") && fact.GetProperty("state").ValueEquals("present"));
                Assert.True(JsonElement.DeepEquals(exposure, last.Body.GetProperty("exposure")));
            }
        }
    }

    [Fact]
    public void AddingAnEntryDuringScanKeepsTheSelectedIdentityAndDispatchPin()
    {
        using var f = new Fixture();
        var first = f.Entry("code");
        string product = f.Declare(f.Product, first);
        string? revised = null;
        f.Scanner.BeforeScan = () => revised = f.Declare(product, first, f.OtherEntry());
        string digest = ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(first)));

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push with { Product = product });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.NotNull(revised);
        Assert.Equal($"memory-pull-requests:{first["repository"]!.GetValue<string>()}:change-push:work/change:{Head}:{digest[7..]}", pushed.Identity);
        foreach (RecordEnvelope revision in f.Service.Session.Load().OfType("operation"))
        {
            JsonElement target = revision.Body.GetProperty("target");
            Assert.Equal(product, target.GetProperty("product").GetString());
            Assert.Equal("code", target.GetProperty("declaration").GetString());
            Assert.Equal(digest, target.GetProperty("declarationHash").GetString());
        }
        ChangeResponse duplicate = f.Service.ExerciseCheckedPush(f.Push with { Product = revised, Repository = "code" });
        Assert.False(duplicate.Ok);
        Assert.Equal(pushed.Identity, duplicate.Identity);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void ChangingTheSelectedListEntryDuringScanRefusesBeforePushing()
    {
        using var f = new Fixture();
        var selected = f.Entry("code");
        var other = f.OtherEntry();
        string product = f.Declare(f.Product, selected, other);
        f.Scanner.BeforeScan = () =>
        {
            selected["requiredChecks"] = new JsonArray("updated");
            f.Declare(product, selected, other);
        };

        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "code" });

        Assert.Equal("known-failure", result.Status);
        Assert.Contains("repository declaration changed", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("change.workflow-policy")]
    [InlineData("change.edition-policy")]
    public void WorkflowPolicyFailureStopsTheExactPushBeforeDispatch(string code)
    {
        using var f = new Fixture();
        f.Adapter.WorkflowCheck = () => "The workflow declares write-all permissions.";
        f.Adapter.CheckedPolicyCode = code;

        ChangeResponse refused = f.Service.ExerciseCheckedPush(f.Push);

        Assert.False(refused.Ok);
        Assert.Equal("known-failure", refused.Status);
        Assert.Equal(code, refused.Problem?.Code);
        Assert.Contains("write-all", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Null(f.Adapter.RemoteHead);
        (string directory, PushPlan plan, string allowList) = Assert.Single(f.Adapter.WorkflowChecks);
        Assert.Equal(f.Estate.Root, directory);
        Assert.Equal(Head, plan.Head);
        Assert.Equal(Basis + ".." + Head, plan.Range);
        Assert.Equal(".github/workflows/actions.allow", allowList);
        RecordEnvelope operation = f.Current("change-push");
        Assert.Equal("known-failure", EstateModel.BodyString(operation, "status"));
        Assert.False(operation.Body.TryGetProperty("dispatchedAt", out _));
        Assert.Equal("The workflow policy did not pass. Nothing was pushed.", operation.Body.GetProperty("observed").GetProperty("summary").GetString());
    }

    [Theory]
    [InlineData(null, ".github/workflows/actions.allow")]
    [InlineData(".github/policy/allowed-actions", ".github/policy/allowed-actions")]
    public void CheckedPushUsesTheSelectedDeclarationWorkflowAllowList(string? configured, string expected)
    {
        using var f = new Fixture();
        JsonObject selected = f.OtherEntry();
        if (configured is not null)
            selected["settings"] = new JsonObject { ["workflows"] = new JsonObject { ["allowList"] = configured } };
        string product = f.Declare(f.Product, f.Entry("code"), selected);

        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "tools" });

        Assert.True(result.Ok, result.Message);
        Assert.Equal(expected, Assert.Single(f.Adapter.WorkflowChecks).AllowList);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void CheckedPushHonorsAWorkflowOptOutWithARecordedDecision()
    {
        using var f = new Fixture();
        f.Adapter.WorkflowCheck = () => "The workflow policy would refuse the push.";
        Assert.Equal("change.workflow-policy", f.Service.ExerciseCheckedPush(f.Push).Problem?.Code);
        using var signing = new CommitMessageTests.Signing(f.Estate);
        RecordEnvelope decision = f.Estate.Add("decision", f.Estate.OperatorId, $$"""
            {"title":"Workflow exception","statement":"Allow pushes without workflow checks.","summary":"Recorded opt-out.",
             "synthesis":"Use a separately checked CI service.","effects":["Allow the workflow policy opt-out."],"affects":[],
             "decidedBy":"{{f.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":[]}
            """, signer: signing.Signer);
        JsonObject entry = f.Entry("code");
        var settings = new JsonObject { ["workflows"] = "none" };
        entry["settings"] = settings;
        entry["relaxations"] = new JsonArray(new JsonObject
        {
            ["setting"] = "workflows", ["reason"] = "A separate CI service checks the workflows.", ["decision"] = decision.Id,
        });
        string unmarked = f.Declare(f.Product, entry);
        Assert.Equal("change.workflow-policy", f.Service.ExerciseCheckedPush(f.Push with { Product = unmarked }).Problem?.Code);

        settings["requiresReader"] = true;
        string product = f.Declare(unmarked, signing.Signer, entry);
        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { Product = product });

        Assert.True(result.Ok, result.Message);
        Assert.Equal(2, f.Adapter.WorkflowChecks.Count);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Contains(f.Estate.Load().ById[result.Operation!.Id].Body.GetProperty("evidence").EnumerateArray(),
            item => item.GetProperty("summary").GetString()!.Contains($"relaxation workflows applied under decision {decision.Id}", StringComparison.Ordinal));
    }

    [Fact]
    public void ARegisteredAdapterWithoutAPushPolicyStillDispatches()
    {
        using var f = new Fixture();
        f.Service.Providers.PushAdapter = new PushWithoutWorkflowSource(f.Adapter);

        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("observed-success", result.Status);
        Assert.Equal(1, f.Adapter.Pushes);
        Assert.Equal(Head, f.Adapter.RemoteHead);
        Assert.Empty(f.Adapter.WorkflowChecks);
    }

    [Fact]
    public void CheckedPushRefusesWhenTheWorkflowPolicyCannotReadTheRange()
    {
        using var f = new Fixture();
        f.Adapter.WorkflowCheck = () => throw new ProviderRefusedException("The workflow tree is unavailable.");

        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push);

        Assert.False(result.Ok);
        Assert.Equal("change.workflow-policy", result.Problem?.Code);
        Assert.Contains("exact push range and committed head", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void EveryMutationRequiresAnExplicitSelectionWhenThereAreTwoEntries()
    {
        using var f = new Fixture();
        string product = f.Declare(f.Product, f.Entry("code"), f.OtherEntry());
        ChangeResponse[] refusals = [
            f.Service.ExerciseCheckedPush(f.Push with { Product = product }),
            f.Service.ChangesOpen(f.Open with { Product = product }),
            f.Service.ChangesMerge(f.Merge with { Product = product }),
        ];
        Assert.All(refusals, result =>
        {
            Assert.False(result.Ok);
            Assert.Contains("--repository", result.Message, StringComparison.Ordinal);
        });
        Assert.False(f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "unknown" }).Ok);
        Assert.Empty(f.Service.Session.Load().OfType("operation"));
        Assert.True(f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "code" }).Ok);
        Assert.False(f.Service.ChangesOpen(f.Open with { Product = product, Repository = "tools" }).Ok);
        Assert.Equal(0, f.Provider.Memory.Effects);
        ChangeResponse second = f.Service.ExerciseCheckedPush(f.Push with { Product = product, Repository = "tools" });
        Assert.True(second.Ok, second.Message);
        Assert.Equal("tools", f.Current("change-push").Body.GetProperty("target").GetProperty("declaration").GetString());
        Assert.Equal(2, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("change-push")]
    [InlineData("change-open")]
    [InlineData("change-merge")]
    public void OutwardChangesStopForAGrantedAgentWithoutAnAdmittedRun(string action)
    {
        using var f = new Fixture(renderAndHold: action == "change-push");
        string by = f.Estate.BuilderId;
        f.Grant();
        foreach (string principal in new[] { f.Estate.OperatorId, by })
        {
            WriteOutcome device = f.Service.DeviceCreate(new(principal, "Test signing device", "file"));
            Assert.True(device.Ok, device.Problem?.Message);
            WriteOutcome admitted = f.Service.DeviceAdmit(new(device.Written!.Id, f.Estate.OperatorId, "Admit the test signing device."));
            Assert.True(admitted.Ok, admitted.Problem?.Message);
        }
        if (action == "change-open") Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        else if (action == "change-merge") f.SeedPull();
        int preparations = f.Adapter.Preparations, pushes = f.Adapter.Pushes;
        int reads = 0;
        f.Provider.BeforeRead = () => reads++;
        ChangeResponse Run(string actor, string? reconciliation = null) => action switch
        {
            "change-push" => f.Service.ChangesPush(f.Push with { By = actor, Reconciliation = reconciliation }),
            "change-open" => f.Service.ChangesOpen(f.Open with { By = actor, Reconciliation = reconciliation }),
            _ => f.Service.ChangesMerge(f.Merge with { By = actor, Reconciliation = reconciliation }),
        };

        ChangeResponse stopped = Run(by);

        Assert.False(stopped.Ok);
        Assert.Equal("not-started", stopped.Status);
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope operation = model.ById[stopped.Operation!.Id];
        Assert.Null(operation.Supersedes);
        Assert.Equal(action, EstateModel.BodyString(operation, "action"));
        if (action == "change-open")
            Assert.Equal(ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(new { f.Open.Title, f.Open.Body })),
                operation.Body.GetProperty("target").GetProperty("contentHash").GetString());
        JsonElement exposure = operation.Body.GetProperty("exposure");
        Assert.Equal("stop", exposure.GetProperty("verdict").GetString());
        Assert.Equal(stopped.Problem!.Code, exposure.GetProperty("code").GetString());
        Assert.Equal(ExposureKinds,
            exposure.GetProperty("facts").EnumerateArray().Select(fact => fact.GetProperty("kind").GetString())
                .Distinct().Order(StringComparer.Ordinal));
        RecordEnvelope request = Assert.Single(model.Current("operator-request"));
        Assert.Equal(operation.Reference, request.Subject);
        Assert.Equal(f.Estate.OperatorId, EstateModel.BodyString(request, "to"));
        JsonElement shown = Assert.Single(f.Service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Equal(request.Id, shown.GetProperty("request").GetProperty("id").GetString());

        f.Reopen();
        ChangeResponse retry = Run(f.Estate.OperatorId, "Attempt to retry the held effect.");
        Assert.Equal(stopped.Problem.Code, retry.Problem?.Code);
        Assert.Equal(stopped.Operation, retry.Operation);
        ChangeResponse observation = f.Service.ChangesObserve(new(operation.Id, f.Estate.OperatorId));
        Assert.Equal(stopped.Problem.Code, observation.Problem?.Code);
        EstateModel after = f.Service.Session.Load();
        Assert.Equal(operation.Id, after.Latest(operation).Id);
        Assert.Equal(request.Id, Assert.Single(after.Current("operator-request")).Id);
        Assert.Equal(preparations, f.Adapter.Preparations);
        Assert.Equal(action == "change-push" ? 1 : 0, f.Adapter.Inspections);
        Assert.Equal(pushes, f.Adapter.Pushes);
        Assert.Equal(0, reads);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AFormerlyPassingIntentCannotBeRetriedByAnExposedAgent()
    {
        using var f = new Fixture();
        f.Grant();
        f.Scanner.Result = new("scanner", "1.2.3", Basis + ".." + Head, "findings", 1);
        ChangeResponse failed = f.Service.ExerciseCheckedPush(f.Push);
        Assert.Equal("known-failure", failed.Status);
        f.Scanner.Result = null;
        const string reconciliation = "The scan failed before dispatch.";

        ChangeResponse stopped = f.Service.ExerciseCheckedPush(f.Push with { By = f.Estate.BuilderId, Reconciliation = reconciliation });

        Assert.False(stopped.Ok);
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope original = model.ById[failed.Operation!.Id];
        Assert.Equal(original.Id, model.Latest(original).Id);
        RecordEnvelope operation = model.ById[stopped.Operation!.Id];
        Assert.Null(operation.Supersedes);
        Assert.Equal("stop", operation.Body.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Equal(operation.Reference, Assert.Single(model.Current("operator-request")).Subject);
        ChangeResponse retry = f.Service.ExerciseCheckedPush(f.Push with { Reconciliation = reconciliation });
        Assert.Equal(stopped.Operation, retry.Operation);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AReadingIntervalThatOpensDuringTheScanStopsBeforePushDispatch()
    {
        using var f = new Fixture();
        string by = f.Estate.OperatorId;
        WriteOutcome device = f.Service.DeviceCreate(new(by, "Test signing device", "file"));
        Assert.True(device.Ok, device.Problem?.Message);
        WriteOutcome admitted = f.Service.DeviceAdmit(new(device.Written!.Id, by, "Admit the test signing device."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        RecordEnvelope order = f.Estate.Add("work-order", by, HandoffTests.Order);
        RecordEnvelope assignment = f.Estate.Add("assignment", by,
            $$$"""{"contributor":"{{{f.Estate.BuilderId}}}","brief":{{{RunEstate.Brief.Replace("path:widget/", "the work order", StringComparison.Ordinal)}}}}""",
            order.Reference);
        f.Scanner.BeforeScan = () =>
        {
            f.Scanner.BeforeScan = null;
            WriteOutcome opened = f.Service.NewRecord(new NewRecordRequest("operation", by, RunEstate.Json($$"""
                {"action":"agent-run","provider":"fixture","identity":"agent-run:legacy","intent":"A run from before exposure was recorded.",
                 "status":"not-started","evidence":[],"cap":{"wallMinutes":1},
                 "target":{"assignment":"{{assignment.Id}}","principal":"{{f.Estate.BuilderId}}","workspace":"Fixture workspace"}
                }
                """), $"assignment:{assignment.Id}:{assignment.ComputedHash}"));
            Assert.True(opened.Ok, opened.Problem?.Message);
        };

        ChangeResponse stopped = f.Service.ExerciseCheckedPush(f.Push);

        Assert.False(stopped.Ok);
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope intent = model.ById[stopped.Operation!.Id];
        Assert.Equal("not-started", EstateModel.BodyString(intent, "status"));
        Assert.Equal("stop", intent.Body.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Equal(intent.Reference, Assert.Single(model.Current("operator-request")).Subject);
        RecordEnvelope original = Assert.Single(model.Current("operation"), record =>
            record.Id != intent.Id && EstateModel.BodyString(record, "action") == "change-push");
        Assert.Equal("known-failure", EstateModel.BodyString(original, "status"));
        Assert.Equal("pass", original.Body.GetProperty("exposure").GetProperty("verdict").GetString());
        Assert.Equal(1, f.Adapter.Preparations);
        Assert.Equal(0, f.Adapter.Pushes);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("change-push")]
    [InlineData("change-open")]
    [InlineData("change-merge")]
    public void AChangeChargesTheUncoveredCommitItCarries(string action)
    {
        using var f = new Fixture(rangeEvidence: false);
        if (action == "change-open") Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        if (action == "change-merge") f.SeedPull();
        int pushed = f.Adapter.Pushes;
        f.Service.Providers.Register(new ChangeHistory());

        ChangeResponse result = action switch
        {
            "change-push" => f.Service.ExerciseCheckedPush(f.Push),
            "change-open" => f.Service.ChangesOpen(f.Open),
            _ => f.Service.ChangesMerge(f.Merge),
        };

        Assert.False(result.Ok);
        Assert.Equal(action == "change-merge" ? "operation.range-review" : "operation.exposure", result.Problem?.Code);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope intent = model.ById[result.Operation!.Id];
        JsonElement facts = intent.Body.GetProperty("exposure").GetProperty("facts");
        Assert.Contains(facts.EnumerateArray(), fact => fact.GetProperty("kind").ValueEquals("reads")
            && fact.GetProperty("source").GetString()!.Contains(Head, StringComparison.Ordinal));
        Assert.DoesNotContain(facts.EnumerateArray(), fact => fact.GetProperty("kind").ValueEquals("reads")
            && fact.GetProperty("source").GetString()!.Contains(Basis, StringComparison.Ordinal));
        Assert.Equal(intent.Reference, Assert.Single(model.Current("operator-request")).Subject);
        Assert.Equal(pushed, f.Adapter.Pushes);
        Assert.Equal(0, f.Provider.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckedPushChargesReleaseNotesAtTheCarriedCommit(bool changed)
    {
        using var f = new Fixture(visibility: "public");
        const string path = "docs/releases/1.0.0/release-notes.md";
        byte[] notes = System.Text.Encoding.UTF8.GetBytes("A proposed change quoted from the estate.\n");
        byte[] carried = changed ? System.Text.Encoding.UTF8.GetBytes("The note bytes changed.\n") : notes;
        RecordEnvelope ask = f.Estate.Add("ask", f.Estate.BuilderId, $$"""
            {"to":"{{f.Estate.OperatorId}}","question":"A proposed change.","recommendation":"Review the proposal.",
             "consequence":"The release waits.","state":"open"}
            """);
        ReleaseNoteExposure.Remember(f.Service.Session.Home, f.Estate.Estate.Id, notes, [ask.Reference]);
        f.Service.Providers.Register(new ChangeHistory());
        f.Service.Providers.Register(new ReleaseGateSource(Head, file => file == path ? carried : null));
        f.Adapter.Paths = new Dictionary<string, IReadOnlyList<string>> { [Head] = [path] };

        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push);

        Assert.False(result.Ok);
        Assert.StartsWith("operation.exposure", result.Problem?.Code, StringComparison.Ordinal);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope intent = model.ById[result.Operation!.Id];
        Assert.Contains(intent.Body.GetProperty("exposure").GetProperty("facts").EnumerateArray(), fact =>
            fact.GetProperty("kind").ValueEquals("reads") && fact.GetProperty("source").GetString()!.Contains(
                changed ? ContentHash.Sha256(carried) : ask.Reference.ToString(), StringComparison.Ordinal));
        Assert.Equal(intent.Reference, Assert.Single(model.Current("operator-request")).Subject);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    internal sealed class ChangeHistory : IWorkspaceProvider
    {
        public ProviderDescriptor Descriptor { get; } = new("test-history", IWorkspaceProvider.Contract, "implemented", [], []);

        public WorkspaceHistory CheckCommitHistory(string clone, string head) => new(head,
            head == Head ? [Head, Basis] : [Basis], [Basis], null)
        {
            Parents = head == Head ? new Dictionary<string, IReadOnlyList<string>> { [Head] = [Basis], [Basis] = [] }
                : new Dictionary<string, IReadOnlyList<string>> { [Basis] = [] },
            Remote = "https://github.com/Example/widget",
        };

        public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void WithPresenceSessionsEachChangeCommandAsksOneCheckForItsStepByKindBoundToItsHead()
    {
        // ID-16: the operator's device needs presence, its file key held by a recording stand-in for that custody; the helper is a stand-in.
        using var f = new Fixture();
        WriteOutcome created = f.Service.DeviceCreate(new(f.Estate.OperatorId, "Operator device", "file"));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        Assert.True(f.Service.DeviceAdmit(new(device, f.Estate.OperatorId, "Admit the operator's own device.")).Ok);
        var custody = new RecordingCustody(Vericairn.Records.Signing.VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = d => d == device;
        var helpers = new List<PresenceHelperStandIn>();
        f.Service.HostsEmbedded = true;
        f.Service.PresenceHost = StandInSessions.Host(helpers);

        ChangeResponse pushed = f.Service.ExerciseCheckedPush(f.Push);
        ChangeResponse opened = f.Service.ChangesOpen(f.Open);
        ChangeResponse merged = f.Service.ChangesMerge(f.Merge with { PullRequest = opened.PullRequest! });

        Assert.True(pushed.Ok && opened.Ok && merged.Ok, pushed.Message + opened.Message + merged.Message);
        Assert.Empty(custody.Reasons);
        Assert.Equal([6, 3, 12], helpers.Select(h => h.SignedHashes.Count));
        Vericairn.Records.Signing.PresenceSessionRules push = Vericairn.Records.Signing.PresenceSessionRules.ReadTerms(helpers[0].Terms[0]);
        Assert.Equal("changes push", push.Action);
        Assert.Equal(Head, push.Entries[0].Fixed["head"]);
        Assert.Equal("work/change", push.Entries[0].Fixed["branch"]);
        Assert.Equal("push-head", push.Entries[1].Observation);
        Vericairn.Records.Signing.PresenceSessionRules merge = Vericairn.Records.Signing.PresenceSessionRules.ReadTerms(helpers[2].Terms[0]);
        Assert.Equal(opened.PullRequest, merge.Entries[0].Fixed["pullRequest"]);
        Assert.Contains(merge.Entries, entry => entry.Observation == "target-history" && entry.Observes == 0);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("pending")]
    [InlineData("failed")]
    [InlineData("other-head")]
    [InlineData("other-failed")]
    [InlineData("head-moved")]
    [InlineData("none-declared")]
    [InlineData("incomplete")]
    [InlineData("wrong-target")]
    [InlineData("skipped")]
    public void MergeRefusesEveryUnqualifiedHead(string failure)
    {
        using var f = new Fixture(failure == "none-declared" ? [] : Required);
        IReadOnlyList<ChangeCheck> checks = Checks(Head);
        checks = failure switch
        {
            "missing" => checks.Take(2).ToArray(),
            "pending" => [checks[0] with { Status = "in_progress", Conclusion = null }, .. checks.Skip(1)],
            "failed" => [checks[0] with { Conclusion = "failure" }, .. checks.Skip(1)],
            "other-head" => [checks[0] with { Head = Basis }, .. checks.Skip(1)],
            "other-failed" => [.. checks, new("extra", Head, "completed", "failure")],
            "skipped" => [checks[0] with { Conclusion = "skipped" }, .. checks.Skip(1)],
            _ => checks,
        };
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", failure == "wrong-target" ? "other" : "main",
            failure == "head-moved" ? Basis : Head, "open", null, checks, failure != "incomplete"));
        ChangeResponse result = f.Service.ChangesMerge(f.Merge);
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Status);
        Assert.Equal(0, f.Provider.Memory.Effects);
        Assert.Equal("not-started", EstateModel.BodyString(f.Service.Session.Load().OfType("operation").First(), "status"));
        Assert.DoesNotContain(f.Service.Validate().Findings, finding => finding.Severity == "error");
    }

    [Fact]
    public void HeadMovingAfterObservationCannotBeMerged()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.BeforeEffect = _ => f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Basis, "open", null, Checks(Basis)));
        ChangeResponse result = f.Service.ChangesMerge(f.Merge);
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Status);
        Assert.Equal(0, f.Provider.Memory.Effects);
    }

    [Theory]
    [InlineData("findings", 1, false)]
    [InlineData("unavailable", null, false)]
    [InlineData("incomplete", null, false)]
    [InlineData("passed", 0, true)]
    [InlineData("passed", 1, false)]
    public void PushRequiresASuccessfulScanOfExactlyItsCommits(string verdict, int? count, bool otherRange)
    {
        using var f = new Fixture();
        f.Scanner.Result = new("scanner", "1.2.3", otherRange ? Basis + ".." + Merged : Basis + ".." + Head, verdict, count);
        ChangeResponse response = f.Service.ExerciseCheckedPush(f.Push);
        Assert.False(response.Ok);
        Assert.Equal("known-failure", response.Status);
        Assert.Equal(0, f.Adapter.Pushes);
        JsonElement scan = f.Current("change-push").Body.GetProperty("scan");
        Assert.Equal(ScanFields.Where(n => count is not null || n != "findingCount").Order(), scan.EnumerateObject().Select(p => p.Name).Order());
        Assert.DoesNotContain(f.Estate.Root, scan.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingScannerRefusesBeforeAnyRemoteObservation()
    {
        using var f = new Fixture();
        f.Service.Providers.SecretScanner = null;
        ChangeResponse response = f.Service.ExerciseCheckedPush(f.Push);
        Assert.False(response.Ok);
        Assert.Equal(0, f.Adapter.Preparations);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Theory]
    [InlineData("push")]
    [InlineData("open")]
    [InlineData("merge")]
    public void UnknownEffectsStayUnknownAcrossRestartAndCannotBeRetried(string action)
    {
        using var f = new Fixture();
        if (action == "open") Assert.True(f.Service.ExerciseCheckedPush(f.Push).Ok);
        f.SeedPull(pushed: action != "push");
        if (action == "push") f.Adapter.Uncertain = true;
        else f.Provider.Uncertain = true;
        ChangeResponse Run() => action switch { "push" => f.Service.ExerciseCheckedPush(f.Push), "open" => f.Service.ChangesOpen(f.Open), _ => f.Service.ChangesMerge(f.Merge) };
        ChangeResponse first = Run();
        Assert.Equal("uncertain", first.Status);
        f.Reopen();
        int effects = f.Provider.Calls + f.Adapter.Pushes;
        ChangeResponse retry = Run();
        Assert.False(retry.Ok);
        Assert.Equal("uncertain", retry.Status);
        Assert.Equal(first.Identity, retry.Identity);
        Assert.Equal(effects, f.Provider.Calls + f.Adapter.Pushes);
        f.Provider.ReadUnavailable = true;
        f.Adapter.RemoteHead = null;
        ChangeResponse observation = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));
        Assert.False(observation.Ok);
        Assert.Equal("uncertain", EstateModel.BodyString(f.Current("change-" + action), "status"));
    }

    [Fact]
    public void AConfirmedMergeCanBeRecoveredWithoutRepeatingItsEffect()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Uncertain = true;
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        f.Provider.Uncertain = false;
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, Checks(Head)));
        ChangeResponse observed = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(1, f.Provider.Calls);
    }

    [Fact]
    public void FailureAtTheMergeCommitRaisesOneOperatorAskAndKeepsTheSuccessfulMerge()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.SetTarget("Example/widget", new("main", Merged, [Checks(Merged)[0] with { Conclusion = "failure" }, .. Checks(Merged).Skip(1)]));
        ChangeResponse result = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("observed-success", result.Status);
        Assert.Equal("failed", result.CheckStatus);
        Assert.NotNull(result.Ask);
        Assert.False(result.Ok);
        ChangeResponse again = f.Service.ChangesObserve(new(result.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal(result.Ask.Id, again.Ask!.Id);
        Assert.Single(f.Service.Session.Load().OfType("ask"));
        Assert.Equal(Merged, f.Provider.ObservedTarget);
    }

    [Fact]
    public void PendingTargetChecksRemainPendingAndDoNotRepeatTheMerge()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.SetTarget("Example/widget", new("main", Merged, []));
        ChangeResponse result = f.Service.ChangesMerge(f.Merge);
        Assert.False(result.Ok);
        Assert.Equal("pending", result.CheckStatus);
        Assert.Empty(f.Service.Session.Load().OfType("ask"));
        f.Provider.Memory.SetTarget("Example/widget", new("main", Merged, Checks(Merged)));
        Assert.True(f.Service.ChangesObserve(new(result.Operation!.Id, f.Estate.OperatorId)).Ok);
        Assert.Equal(1, f.Provider.Memory.Effects);
    }

    [Fact]
    public void RepositoryWriteAuthorityIsRequiredBeforeAllProviderCalls()
    {
        using var f = new Fixture(renderAndHold: true);
        f.Provider.BeforeRead = () => Assert.Fail("No provider observation was authorized.");
        Assert.False(f.Service.ChangesPush(f.Push with { By = f.Estate.BuilderId }).Ok);
        Assert.False(f.Service.ChangesOpen(f.Open with { By = f.Estate.BuilderId }).Ok);
        Assert.False(f.Service.ChangesMerge(f.Merge with { By = f.Estate.BuilderId }).Ok);
        Assert.False(f.Service.ChangesObserve(new(f.Estate.Estate.Id, f.Estate.BuilderId)).Ok);
        Assert.Empty(f.Service.Session.Load().OfType("operation"));
    }

    [Fact]
    public void MissingRequestPinsRefuseWithoutInvokingAProvider()
    {
        using var f = new Fixture(renderAndHold: true);
        Assert.False(f.Service.ChangesPush(f.Push with { Head = null! }).Ok);
        Assert.False(f.Service.ChangesOpen(f.Open with { Product = null! }).Ok);
        Assert.False(f.Service.ChangesMerge(f.Merge with { PullRequest = null! }).Ok);
        Assert.False(f.Service.ChangesObserve(new(null!, f.Estate.OperatorId)).Ok);
        Assert.Equal(0, f.Adapter.Preparations);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Empty(f.Service.Session.Load().OfType("operation"));
    }

    [Fact]
    public void ARepositoryWriteGrantIsRecheckedAfterTheScan()
    {
        using var f = new Fixture();
        string engineer = f.HumanEngineer();
        RecordEnvelope authority = f.Grant(engineer);
        bool scanned = false;
        f.Scanner.BeforeScan = () =>
        {
            scanned = true;
            f.Estate.SetClock(DateTimeOffset.UtcNow);
            f.Estate.Add("authority", f.Estate.OperatorId,
                authority.Body.GetRawText().Replace("repository-write", "local-engineering", StringComparison.Ordinal), supersedes: authority.Id);
        };
        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { By = engineer });
        Assert.True(scanned);
        Assert.False(result.Ok);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    [Fact]
    public void AGrantInForceAdmitsACleanPersonWithoutGrantingPublication()
    {
        using var f = new Fixture();
        string engineer = f.HumanEngineer();
        f.Grant(engineer);
        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { By = engineer });
        Assert.True(result.Ok, result.Message);
    }

    [Fact]
    public void ADeclarationChangedAfterObservationRefusesBeforeTheMerge()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.BeforeRead = () =>
        {
            f.Provider.BeforeRead = null;
            JsonObject product = JsonNode.Parse(f.Estate.Load().ById[f.Product].Body.GetRawText())!.AsObject();
            product["changes"]!["requiredChecks"] = new JsonArray("another check");
            f.Estate.SetClock(DateTimeOffset.UtcNow);
            f.Estate.Add("product", f.Estate.OperatorId, product.ToJsonString(), supersedes: f.Product);
        };
        ChangeResponse result = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("known-failure", result.Status);
        Assert.Equal(0, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void RecoveryKeepsTheOriginalDeclarationAfterTheProductChanges()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.AfterEffect = () => throw new IOException("The receipt was interrupted.");
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        JsonObject product = JsonNode.Parse(f.Estate.Load().ById[f.Product].Body.GetRawText())!.AsObject();
        product["changes"]!["provider"] = "unavailable-provider";
        product["changes"]!["requiredChecks"] = new JsonArray("another check");
        f.Estate.SetClock(DateTimeOffset.UtcNow);
        f.Estate.Add("product", f.Estate.OperatorId, product.ToJsonString(), supersedes: f.Product);
        f.Reopen();
        ChangeResponse observed = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(first.Identity, observed.Identity);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void OpeningWithoutARecordedScannedPushIsRefused()
    {
        using var f = new Fixture();
        Assert.False(f.Service.ChangesOpen(f.Open).Ok);
        Assert.Equal(0, f.Provider.Calls);
    }

    [Fact]
    public void AFailedGateCanBeRetriedOnlyWithReconciliationAndANewObservation()
    {
        using var f = new Fixture();
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "open", null, []));
        Assert.Equal("known-failure", f.Service.ChangesMerge(f.Merge).Status);
        f.SeedPull();
        Assert.False(f.Service.ChangesMerge(f.Merge).Ok);
        ChangeResponse retried = f.Service.ChangesMerge(f.Merge with { Reconciliation = "The earlier gate refused before any merge; the checks have now completed." });
        Assert.True(retried.Ok, retried.Message);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AnExpiredGrantAdmitsNoProviderCall()
    {
        using var f = new Fixture();
        RecordEnvelope grant = f.Grant();
        JsonObject body = JsonNode.Parse(grant.Body.GetRawText())!.AsObject();
        body["expires"] = "2026-10-13T13:00:00Z";
        f.Estate.Add("authority", f.Estate.OperatorId, body.ToJsonString(), supersedes: grant.Id);
        Assert.False(f.Service.ExerciseCheckedPush(f.Push with { By = f.Estate.BuilderId }).Ok);
        Assert.Equal(0, f.Adapter.Preparations);
    }

    [Fact]
    public void AFutureDatedGrantIsNotYetInForce()
    {
        using var f = new Fixture();
        f.Estate.SetClock(DateTimeOffset.UtcNow.AddHours(1));
        f.Grant();
        Assert.False(f.Service.ExerciseCheckedPush(f.Push with { By = f.Estate.BuilderId }).Ok);
        Assert.Equal(0, f.Adapter.Preparations);
    }

    [Fact]
    public void AnUnavailablePreMergeObservationRecordsItsUncertaintyWithoutClaimingAMergeWasSent()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.ReadUnavailable = true;
        ChangeResponse response = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("known-failure", response.Status);
        Assert.Equal("uncertain", EstateModel.BodyString(f.Current("change-observe"), "status"));
        Assert.Equal(0, f.Provider.Calls);
        f.Provider.ReadUnavailable = false;
        Assert.True(f.Service.ChangesMerge(f.Merge with { Reconciliation = "The earlier attempt stopped at observation before any merge request." }).Ok);
    }

    [Fact]
    public void AnUnknownTargetConclusionStaysUncertainAndIsNotCalledAFailure()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.SetTarget("Example/widget", new("main", Merged, [Checks(Merged)[0] with { Conclusion = "unknown" }, .. Checks(Merged).Skip(1)]));
        ChangeResponse response = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", response.CheckStatus);
        Assert.Equal("observed-success", response.Status);
        Assert.Null(response.Ask);
        Assert.False(response.Ok);
    }

    [Fact]
    public void ANewHeadCannotBypassAnUnresolvedPush()
    {
        using var f = new Fixture();
        f.Adapter.Uncertain = true;
        Assert.Equal("uncertain", f.Service.ExerciseCheckedPush(f.Push).Status);
        Assert.False(f.Service.ExerciseCheckedPush(f.Push with { Head = Merged, Reconciliation = "A new head is ready." }).Ok);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public void ANewResourceForTheSameDestinationCannotBypassAnUnresolvedPush()
    {
        using var f = new Fixture();
        f.Adapter.Uncertain = true;
        ChangeResponse first = f.Service.ExerciseCheckedPush(f.Push);
        JsonObject product = JsonNode.Parse(f.Estate.Load().ById[f.Product].Body.GetRawText())!.AsObject();
        RecordEnvelope original = f.Estate.Load().ById[product["changes"]!["repository"]!.GetValue<string>()];
        f.Estate.SetClock(DateTimeOffset.UtcNow);
        RecordEnvelope alias = f.Estate.Add("resource", f.Estate.OperatorId, original.Body.GetRawText(), supersedes: original.Id);
        product["changes"]!["repository"] = alias.Id;
        RecordEnvelope revised = f.Estate.Add("product", f.Estate.OperatorId, product.ToJsonString(), supersedes: f.Product);
        RepositoryClones.Register(f.Estate.Estate.Id, alias.Id, f.Estate.Root);
        ChangeResponse second = f.Service.ExerciseCheckedPush(f.Push with { Product = revised.Id, Head = Merged });
        Assert.Equal("uncertain", second.Status);
        Assert.Equal(first.Identity, second.Identity);
        Assert.Equal(1, f.Adapter.Pushes);
    }

    [Fact]
    public async Task AnInFlightMergeCannotBeRepeatedOrReconciledAndDoesNotHoldReaders()
    {
        using var f = new Fixture();
        f.SeedPull();
        var entered = TestTiming.Signal();
        using var finish = new ManualResetEventSlim();
        f.Provider.BeforeEffect = _ => { entered.SetResult(); Assert.True(finish.Wait(TestTiming.HangTimeout)); };
        Task<ChangeResponse> first = Task.Factory.StartNew(() => f.Service.ChangesMerge(f.Merge), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            await Task.Run(() => f.Service.Health()).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            ChangeResponse overlapping = await Task.Run(() => f.Service.ChangesMerge(f.Merge)).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.False(first.IsCompleted, "The first effect must still be held while the service answers.");
            Assert.False(overlapping.Ok);
            Assert.False(f.Service.ChangesObserve(new(f.Current("change-merge").Id, f.Estate.OperatorId)).Ok);
        }
        finally
        {
            finish.Set();
            await first.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        }
        Assert.True((await first).Ok);
        Assert.Equal(1, f.Provider.Memory.Effects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInterruptedMergeReceiptIsRecordedAsUncertainAndRecoveredWithoutRetry(bool accessDenied)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.AfterEffect = () => throw (accessDenied ? new UnauthorizedAccessException("Simulated receipt interruption.")
            : new IOException("Simulated receipt interruption."));
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        Assert.Equal(1, f.Provider.Memory.Effects);
        f.Reopen();
        Assert.False(f.Service.ChangesMerge(f.Merge).Ok);
        f.Provider.AfterEffect = null;
        Assert.True(f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId)).Ok);
        Assert.Equal(1, f.Provider.Memory.Effects);
    }

    [Fact]
    public void ObservingAnUncertainMergeRecordsTheLandingWithoutANewIntent()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Uncertain = true;
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        f.Reopen();

        var observe = new ChangesObserveRequest(first.Operation!.Id, f.Estate.OperatorId);
        ChangeResponse pending = f.Service.ChangesObserve(observe);
        Assert.False(pending.Ok);
        Assert.Equal("uncertain", pending.Status);

        f.Provider.Memory.Merge("Example/widget", f.Merge.PullRequest, Head);
        f.Provider.HeadCheckReadFails = true;
        ChangeResponse settled = f.Service.ChangesObserve(observe);
        Assert.True(settled.Ok, settled.Message);
        Assert.Equal((first.Identity, "observed-success", "passed", Merged),
            (settled.Identity, settled.Status, settled.CheckStatus, settled.MergeCommit));
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope intent = Assert.Single(model.OfType("operation"), o => o.Supersedes is null && EstateModel.BodyString(o, "action") == "change-merge");
        Assert.Contains(first.Operation.Id, model.Chain(model.ById[settled.Operation!.Id]));
        Assert.Equal(settled.Operation.Id, model.Latest(intent).Id);
        Assert.Equal(1, f.Provider.Calls);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void ObservingAnUncertainMergeKeepsItsPinWhenTheProviderReturnsAnotherPullRequest()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.AfterEffect = () => throw new IOException("The receipt was interrupted.");
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        f.Provider.ObservedPullNumber = "2";

        ChangeResponse observed = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));

        Assert.False(observed.Ok);
        Assert.Equal(("uncertain", f.Merge.PullRequest), (observed.Status, observed.PullRequest));
        Assert.Null(observed.MergeCommit);
        Assert.Equal(first.Operation.Id, f.Current("change-merge").Id);
        Assert.Null(f.Provider.ObservedTarget);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObservingAnUncertainMergeRejectsALandingOnAnotherTarget(bool queued)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = queued;
        f.Provider.AfterEffect = () => throw new IOException("The receipt was interrupted.");
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);

        const string destination = "Example/widget";
        string number = f.Merge.PullRequest;
        if (queued) f.Provider.Memory.SettleQueue(destination, number, "merged");
        PullRequestObservation landing = Assert.IsType<PullRequestObservation>(f.Provider.Memory.Observe(destination, number));
        Assert.Equal((number, Head, "main", "merged", Merged),
            (landing.Number, landing.Head, landing.Target, landing.State, landing.MergeCommit));
        f.Provider.Memory.Set(destination, landing with { Target = "release" });

        ChangeResponse observed = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));

        Assert.Equal("uncertain", observed.Status);
        Assert.False(observed.Ok);
        Assert.Null(observed.MergeCommit);
        Assert.Equal(first.Operation.Id, f.Current("change-merge").Id);
        Assert.Null(f.Provider.ObservedTarget);
        JsonElement evidence = f.Service.Session.Load().ById[observed.Observation!.Id].Body.GetProperty("target");
        Assert.Equal("release", evidence.GetProperty("observedTarget").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompletedQueuedMergeIsRecoveredWhenItsQueuePositionCannotBeRead(bool queueReadFails)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        f.Provider.AfterEffect = () => throw new IOException("The receipt was interrupted.");
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        f.Provider.AfterEffect = null;
        f.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
        f.Provider.QueueUnavailable = true;
        f.Provider.QueueReadFails = queueReadFails;

        ChangeResponse found = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));
        Assert.True(found.Ok, found.Message);
        Assert.Equal(("observed-success", "passed", Merged), (found.Status, found.CheckStatus, found.MergeCommit));
        Assert.Equal(Merged, f.Provider.ObservedQueuedTarget);
        EstateModel model = f.Service.Session.Load();
        Assert.Contains(first.Operation.Id, model.Chain(model.ById[found.Operation!.Id]));
        Assert.Single(model.OfType("operation"), operation =>
            operation.Supersedes is null && EstateModel.BodyString(operation, "action") == "change-merge");
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueueEvidenceForAnotherPullRequestCannotSettleTheOriginalMerge(bool wrongRemoval)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse enqueued = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("dispatched", enqueued.Status);
        string removedAt = DateTimeOffset.UtcNow.AddSeconds(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        f.Provider.QueueHost = new GitHubPullRequestProvider(info =>
        {
            string query = info.ArgumentList.Single(a => a.StartsWith("query=", StringComparison.Ordinal));
            object pull = query.Contains("timelineItems", StringComparison.Ordinal)
                ? new { number = 2, timelineItems = new { nodes = new[] { new { createdAt = removedAt, reason = "FAILED_CHECKS" } } } }
                : new { number = wrongRemoval ? 1 : 2, headRefOid = Head, isMergeQueueEnabled = true,
                    mergeQueueEntry = wrongRemoval ? null : new { state = "UNMERGEABLE", headCommit = (object?)null } };
            return new(ProcessOutcome.Exited, true, 0,
                JsonSerializer.Serialize(new { data = new { repository = new { pullRequest = pull } } }), string.Empty);
        });
        var observe = new ChangesObserveRequest(enqueued.Operation!.Id, f.Estate.OperatorId);

        ChangeResponse pending = f.Service.ChangesObserve(observe);

        Assert.Equal(("uncertain", "uncertain", false), (pending.Status, pending.CheckStatus, pending.Ok));
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, Checks(Head)));
        Assert.True(f.Service.ChangesObserve(observe).Ok);
        Assert.Equal(1, f.Provider.Memory.Effects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObservingAfterARefusedQueueRetryRecoversTheLanding(bool queueReadFails)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse queued = f.Service.ChangesMerge(f.Merge);
        f.Provider.Memory.SettleQueue("Example/widget", "1", "removed", "MANUAL");
        ChangeResponse failed = f.Service.ChangesObserve(new(queued.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal("known-failure", failed.Status);
        // The merge is confirmed, but the retry cannot rely on a complete inventory of the earlier head's checks.
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, []));
        f.Provider.QueueReadFails = queueReadFails;

        ChangeResponse retry = f.Service.ChangesMerge(f.Merge with { Reconciliation = "The removal was resolved." });
        Assert.False(retry.Ok);
        ChangeResponse found = f.Service.ChangesObserve(new(failed.Operation!.Id, f.Estate.OperatorId));
        Assert.True(found.Ok, found.Message);
        Assert.Equal(Merged, found.MergeCommit);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void OnlyAnExplicitOperatorReconciliationAllowsRetryOfAnUnconfirmedEffect()
    {
        using var f = new Fixture();
        f.Grant();
        f.SeedPull();
        f.Provider.Uncertain = true;
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        const string reason = "The operator established that the request had no effect at the host.";
        Assert.False(f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.BuilderId, reason)).Ok);
        Assert.Equal("uncertain", EstateModel.BodyString(f.Current("change-merge"), "status"));
        f.Provider.BeforeRead = () => Assert.Fail("An operator reconciliation calls no provider.");
        ChangeResponse canceled = f.Service.ChangesObserve(new(first.Operation.Id, f.Estate.OperatorId, reason));
        Assert.True(canceled.Ok, canceled.Message);
        Assert.Equal("canceled", canceled.Status);
        Assert.Equal(first.Identity, canceled.Identity);
        Assert.Equal(reason, EstateModel.BodyString(f.Current("change-merge"), "reconciliation"));
        Assert.False(f.Service.ChangesMerge(f.Merge).Ok);
        f.Provider.BeforeRead = null;
        f.Provider.Uncertain = false;
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "open", null, []));
        Assert.Equal("known-failure", f.Service.ChangesMerge(f.Merge with { Reconciliation = reason }).Status);
        Assert.Equal(0, f.Provider.Memory.Effects);
        f.SeedPull();
        Assert.True(f.Service.ChangesMerge(f.Merge with { Reconciliation = reason }).Ok);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.False(f.Service.ChangesObserve(new(first.Operation.Id, f.Estate.OperatorId, reason)).Ok);
        Assert.Equal("observed-success", EstateModel.BodyString(f.Current("change-merge"), "status"));
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    internal static IReadOnlyList<ChangeCheck> Checks(string head) => Required.Select(n => new ChangeCheck(n, head, "completed", "success")).ToArray();

    [Theory]
    [InlineData("merged")]
    [InlineData("failed")]
    [InlineData("removed")]
    [InlineData("unmergeable")]
    public void ARequiredMergeQueueReceivesThePinnedHeadAndTheQueuedMergeAndItsOutcomeAreRecorded(string outcome)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse queued = f.Service.ChangesMerge(f.Merge);
        Assert.False(queued.Ok);
        Assert.Equal(("dispatched", "queued"), (queued.Status, queued.CheckStatus));
        Assert.Equal(Head, f.Provider.EnqueuedHead);
        Assert.Null(f.Provider.MergedHead);
        Assert.Equal(1, f.Provider.Memory.Effects);
        // The merge records the queue as its route, keeps the checks it relied on, and an observation records its place in the queue.
        RecordEnvelope merge = f.Current("change-merge");
        Assert.Equal(("dispatched", "required"), (EstateModel.BodyString(merge, "status"), merge.Body.GetProperty("target").GetProperty("mergeQueue").GetString()));
        Assert.Equal(Required.Length, merge.Body.GetProperty("checks").GetArrayLength());
        // Its place is the pull request's own at the pinned head; the queue's group commit is recorded beside it and confirms nothing.
        JsonElement place = f.Service.Session.Load().ById[queued.Observation!.Id].Body.GetProperty("target");
        Assert.Equal(("required", "queued", Head, Merged), (place.GetProperty("mergeQueue").GetString(), place.GetProperty("queue").GetString(),
            place.GetProperty("queueHead").GetString(), place.GetProperty("queueGroup").GetString()));
        Assert.Equal(0, f.Service.Validate().Errors);

        // While it waits, an observation records its place again and changes nothing about the merge.
        ChangeResponse waiting = f.Service.ChangesObserve(new(queued.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal(("dispatched", "queued", false), (waiting.Status, waiting.CheckStatus, waiting.Ok));
        Assert.Equal(merge.Id, f.Current("change-merge").Id);

        f.Provider.Memory.SettleQueue("Example/widget", "1", outcome, outcome == "failed" ? "CI_FAILURE" : null);
        // The push run of the queue's commit skips what the queue's own run of that commit passed.
        f.Provider.Memory.SetQueuedTarget("Example/widget", new("main", Merged,
            [.. Checks(Merged).Select(c => c with { Conclusion = "skipped" }), .. Checks(Merged)]));
        ChangeResponse settled = f.Service.ChangesObserve(new(queued.Operation.Id, f.Estate.OperatorId));
        RecordEnvelope latest = f.Current("change-merge");
        if (outcome == "merged")
        {
            Assert.True(settled.Ok, settled.Message);
            Assert.Equal(("observed-success", "passed", Merged), (settled.Status, settled.CheckStatus, settled.MergeCommit));
            Assert.Equal(Merged, f.Provider.ObservedQueuedTarget);
            JsonElement run = f.Service.Session.Load().ById[settled.Observation!.Id].Body.GetProperty("target");
            Assert.Equal(("target-run", "required", Merged), (run.GetProperty("observation").GetString(), run.GetProperty("mergeQueue").GetString(), run.GetProperty("observedHead").GetString()));
            Assert.Empty(f.Service.Session.Load().OfType("ask"));
        }
        else
        {
            Assert.False(settled.Ok);
            Assert.Equal("known-failure", settled.Status);
            string expected = outcome switch
            {
                "removed" => "The change was removed from the merge queue unmerged.",
                "failed" => "The merge queue took the change out unmerged for a failure (CI_FAILURE).",
                _ => "The merge queue found the change could not merge.",
            };
            Assert.StartsWith(expected, settled.Message, StringComparison.Ordinal);
            Assert.Contains("observe this operation first", settled.Message, StringComparison.Ordinal);
            Assert.Equal(expected, latest.Body.GetProperty("observed").GetProperty("summary").GetString());
            // A known failure is retried only with a reconciliation, which enqueues the same pinned head again.
            Assert.False(f.Service.ChangesMerge(f.Merge).Ok);
            if (outcome == "unmergeable") f.Provider.Memory.SettleQueue("Example/widget", "1", "removed");
            ChangeResponse again = f.Service.ChangesMerge(f.Merge with { Reconciliation = "The queue's failure was corrected; nothing was merged." });
            Assert.Equal(("dispatched", "queued"), (again.Status, again.CheckStatus));
            Assert.Equal(2, f.Provider.Memory.Effects);
        }
        Assert.Null(f.Provider.MergedHead);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AnEnqueueWhoseReceiptWasLostIsConfirmedByItsPlaceInTheQueueAndNeverSentAgain()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        f.Provider.AfterEffect = () => throw new IOException("The receipt was interrupted.");
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        f.Provider.AfterEffect = null;
        f.Reopen();
        Assert.False(f.Service.ChangesMerge(f.Merge).Ok);
        Assert.Equal(1, f.Provider.Memory.Effects);
        ChangeResponse found = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal(("dispatched", "queued"), (found.Status, found.CheckStatus));
        Assert.Equal("The change was observed in the merge queue at its pinned head under its original identity.", EstateModel.BodyString(f.Current("change-merge"), "reconciliation"));
        f.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
        ChangeResponse merged = f.Service.ChangesObserve(new(first.Operation.Id, f.Estate.OperatorId));
        Assert.True(merged.Ok, merged.Message);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AnUnconfirmedEnqueueOutOfTheQueueWithNoRemovalStaysUncertainUntilTheOperatorReconcilesIt()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        f.Provider.AfterEffect = () => throw new IOException("The receipt was interrupted.");
        ChangeResponse first = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", first.Status);
        f.Provider.AfterEffect = null;
        f.Provider.Memory.SettleQueue("Example/widget", "1", "absent");
        // Its place in the queue was never confirmed and the host reports no removal, so nothing shows what became of this request.
        ChangeResponse observed = f.Service.ChangesObserve(new(first.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal(("uncertain", "uncertain"), (observed.Status, observed.CheckStatus));
        Assert.False(f.Service.ChangesMerge(f.Merge with { Reconciliation = "Retry." }).Ok);
        Assert.Equal(1, f.Provider.Memory.Effects);
        const string reason = "The operator found the change out of the queue and unmerged at the host.";
        Assert.Equal("canceled", f.Service.ChangesObserve(new(first.Operation.Id, f.Estate.OperatorId, reason)).Status);
        ChangeResponse again = f.Service.ChangesMerge(f.Merge with { Reconciliation = reason });
        Assert.Equal(("dispatched", "queued"), (again.Status, again.CheckStatus));
        Assert.Equal(2, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AConfirmedChangeOutOfTheQueueWhosePullRequestStillReadsOpenStaysUncertainAndItsMergeIsRecordedLater()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse queued = f.Service.ChangesMerge(f.Merge);
        Assert.Equal(("dispatched", "queued"), (queued.Status, queued.CheckStatus));
        // As a host shows a change it has just merged: out of the queue, no removal reported, the pull request not yet merged.
        f.Provider.Memory.SettleQueue("Example/widget", "1", "absent");
        ChangeResponse between = f.Service.ChangesObserve(new(queued.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal(("uncertain", "uncertain", false), (between.Status, between.CheckStatus, between.Ok));
        Assert.Equal("uncertain", EstateModel.BodyString(f.Current("change-merge"), "status"));
        Assert.DoesNotContain("nothing was merged", f.Current("change-merge").Body.GetProperty("observed").GetProperty("summary").GetString()!, StringComparison.Ordinal);
        Assert.False(f.Service.ChangesMerge(f.Merge with { Reconciliation = "Retry." }).Ok);
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, Checks(Head)));
        ChangeResponse merged = f.Service.ChangesObserve(new(queued.Operation.Id, f.Estate.OperatorId));
        Assert.True(merged.Ok, merged.Message);
        Assert.Equal(("observed-success", Merged), (merged.Status, merged.MergeCommit));
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    // FIX-173: changes merge reads the merge queue's removal as GitHub sends it, the GitHub provider reading gh answers that carry the
    // reasons GitHub's timeline recorded on real pull requests. A removal for failed checks or a conflict settles the merge as the queue's
    // failure, where failed_checks read as a plain removal; the removal GitHub records beside the merge it makes takes nothing out
    // unmerged, so the merge stays uncertain until its pull request reads merged, where it was settled as a known failure.
    [Theory]
    [InlineData("failed_checks")]
    [InlineData("merge_conflict")]
    [InlineData("merged")]
    public void AMergeQueueRemovalIsReadAsGitHubSendsIt(string reason)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        bool queued = false;
        string? removedAt = null;
        f.Provider.BeforeEffect = action => queued |= action == "change-merge";
        f.Provider.QueueHost = new GitHubPullRequestProvider(info =>
        {
            string query = info.ArgumentList.Single(a => a.StartsWith("query=", StringComparison.Ordinal));
            object answer = query.Contains("timelineItems", StringComparison.Ordinal)
                ? new { data = new { repository = new { pullRequest = new { number = 1, timelineItems = new { nodes = removedAt is null ? [] : new[] { new { createdAt = removedAt, reason } } } } } } }
                : new { data = new { repository = new { pullRequest = new { id = "PR_kwDOexample", number = 1, headRefOid = Head, isMergeQueueEnabled = true,
                    mergeQueueEntry = queued ? new { state = "AWAITING_CHECKS", headCommit = new { oid = Merged } } : null } } } };
            return new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(answer), string.Empty);
        });
        ChangeResponse enqueued = f.Service.ChangesMerge(f.Merge);
        Assert.Equal(("dispatched", "queued"), (enqueued.Status, enqueued.CheckStatus));

        // The queue takes the change out, a second after this attempt was dispatched, while its pull request still reads open.
        queued = false;
        removedAt = DateTimeOffset.UtcNow.AddSeconds(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        ChangeResponse observed = f.Service.ChangesObserve(new(enqueued.Operation!.Id, f.Estate.OperatorId));
        JsonElement place = f.Service.Session.Load().ById[observed.Observation!.Id].Body.GetProperty("target");
        Assert.Equal(reason.ToUpperInvariant(), place.GetProperty("queueReason").GetString());
        if (reason != "merged")
        {
            Assert.Equal(("known-failure", false), (observed.Status, observed.Ok));
            Assert.StartsWith($"The merge queue took the change out unmerged for a failure ({reason.ToUpperInvariant()}).", observed.Message, StringComparison.Ordinal);
            Assert.Equal("failed", place.GetProperty("queue").GetString());
        }
        else
        {
            Assert.Equal(("uncertain", "uncertain", false), (observed.Status, observed.CheckStatus, observed.Ok));
            Assert.Equal("absent", place.GetProperty("queue").GetString());
            f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, Checks(Head)));
            ChangeResponse merged = f.Service.ChangesObserve(new(enqueued.Operation.Id, f.Estate.OperatorId));
            Assert.True(merged.Ok, merged.Message);
            Assert.Equal(("observed-success", Merged), (merged.Status, merged.MergeCommit));
        }

        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AStaleRemovalFromBeforeThisAttemptIsNotItsOutcome()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse queued = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("dispatched", queued.Status);
        // The host's latest removal is an earlier one, dated before this attempt was dispatched.
        f.Provider.Memory.SettleQueue("Example/widget", "1", "removed", "MANUAL", DateTimeOffset.UtcNow.AddHours(-1));
        ChangeResponse observed = f.Service.ChangesObserve(new(queued.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal(("uncertain", "uncertain"), (observed.Status, observed.CheckStatus));
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("head-moved")]
    public void AClosedPullRequestOrAMovedHeadNeedsACompleteQueueReadToSettleUnmerged(string kind)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse queued = f.Service.ChangesMerge(f.Merge);
        f.Provider.Memory.SettleQueue("Example/widget", "1", "absent");
        f.Provider.Memory.Set("Example/widget", kind == "closed"
            ? new("1", "work/change", "main", Head, "closed", null, Checks(Head))
            : new("1", "work/change", "main", Basis, "open", null, Checks(Basis)));
        var observe = new ChangesObserveRequest(queued.Operation!.Id, f.Estate.OperatorId);
        f.Provider.QueueReadFails = true;
        ChangeResponse pending = f.Service.ChangesObserve(observe);
        Assert.Equal(("uncertain", "uncertain", false), (pending.Status, pending.CheckStatus, pending.Ok));
        Assert.Equal(queued.Identity, pending.Identity);
        Assert.Null(pending.MergeCommit);
        JsonElement evidence = f.Service.Session.Load().ById[pending.Observation!.Id].Body.GetProperty("target");
        Assert.Equal(kind == "closed" ? "closed" : "open", evidence.GetProperty("state").GetString());
        Assert.Equal("false", evidence.GetProperty("complete").GetString());

        f.Provider.QueueReadFails = false;
        ChangeResponse observed = f.Service.ChangesObserve(observe);
        Assert.Equal("known-failure", observed.Status);
        Assert.Contains(kind == "closed" ? "closed without its merge" : "head moved", observed.Message, StringComparison.Ordinal);
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void ARetryOfAQueuedMergeTheQueueHasSinceMergedRecordsThatMergeWithoutAnotherEffect()
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse queued = f.Service.ChangesMerge(f.Merge);
        f.Provider.Memory.SettleQueue("Example/widget", "1", "removed", "MANUAL");
        Assert.Equal("known-failure", f.Service.ChangesObserve(new(queued.Operation!.Id, f.Estate.OperatorId)).Status);
        // Someone enqueued it again at the host and the queue merged it there.
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "merged", Merged, Checks(Head)));
        ChangeResponse retried = f.Service.ChangesMerge(f.Merge with { Reconciliation = "The removal was resolved." });
        Assert.True(retried.Ok, retried.Message);
        Assert.Equal(("observed-success", Merged), (retried.Status, retried.MergeCommit));
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACommitTheQueueLandedInsideAGroupIsJudgedByTheGroupThatLandedItOrStaysPending(bool landed)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        ChangeResponse queued = f.Service.ChangesMerge(f.Merge);
        f.Provider.Memory.SettleQueue("Example/widget", "1", "merged");
        string group = new('e', 40);
        // The merge commit has no run of its own; the group's head the queue moved main to has the queue's run and main's push run.
        f.Provider.Memory.SetQueuedTarget("Example/widget", landed
            ? new("main", Merged, [.. Checks(group).Select(c => c with { Conclusion = "skipped" }), .. Checks(group)]) { Group = group }
            : new("main", Merged, []));
        ChangeResponse settled = f.Service.ChangesObserve(new(queued.Operation!.Id, f.Estate.OperatorId));
        Assert.Equal(("observed-success", landed ? "passed" : "pending"), (settled.Status, settled.CheckStatus));
        JsonElement run = f.Service.Session.Load().ById[settled.Observation!.Id].Body.GetProperty("target");
        Assert.Equal(Merged, run.GetProperty("observedHead").GetString());
        Assert.Equal(landed ? group : null, run.TryGetProperty("queueGroup", out JsonElement named) ? named.GetString() : null);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Theory]
    [InlineData("checks")]
    [InlineData("queue-unreadable")]
    [InlineData("already-queued")]
    [InlineData("queue-dropped")]
    public void AQueuedMergeIsAdmittedOnlyAsADirectMergeWouldBe(string refusal)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = true;
        if (refusal == "checks") f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "open", null, Checks(Head).Take(2).ToArray()));
        if (refusal == "queue-unreadable") f.Provider.QueueUnavailable = true;
        if (refusal == "already-queued") Assert.Equal("1", f.Provider.Memory.Enqueue("Example/widget", "1", Head).PullRequest);
        int effects = f.Provider.Memory.Effects;
        if (refusal == "queue-dropped")
        {
            // A merge whose earlier attempt went through the queue keeps that route; a branch that stopped requiring it refuses the retry.
            Assert.Equal("dispatched", f.Service.ChangesMerge(f.Merge).Status);
            f.Provider.Memory.SettleQueue("Example/widget", "1", "removed");
            Assert.Equal("known-failure", f.Service.ChangesObserve(new(f.Current("change-merge").Id, f.Estate.OperatorId)).Status);
            f.Provider.Memory.QueueRequired = false;
            effects = f.Provider.Memory.Effects;
        }
        ChangeResponse result = f.Service.ChangesMerge(f.Merge with { Reconciliation = refusal == "queue-dropped" ? "Retry after the removal." : null });
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Status);
        Assert.Equal(effects, f.Provider.Memory.Effects);
        Assert.Null(f.Provider.MergedHead);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AQueuedTargetRunCountsOnlyWhatTheQueuesRunOfTheSameCommitPassed()
    {
        IReadOnlyList<ChangeCheck> queue = Checks(Merged);
        IReadOnlyList<ChangeCheck> skipped = [.. Checks(Merged).Select(c => c with { Conclusion = "skipped" })];
        Assert.Empty(Vericairn.Runtime.Changes.ChangeGate.QueuedRefusals(Merged, Required, [.. skipped, .. queue], true));
        Assert.NotEmpty(Vericairn.Runtime.Changes.ChangeGate.Refusals(Merged, Required, [.. skipped, .. queue], true));
        // A skipped check without a passed one of its name, a failure beside a pass, another commit's pass or an incomplete read refuses.
        Assert.NotEmpty(Vericairn.Runtime.Changes.ChangeGate.QueuedRefusals(Merged, Required, skipped, true));
        Assert.NotEmpty(Vericairn.Runtime.Changes.ChangeGate.QueuedRefusals(Merged, Required, [.. queue, queue[0] with { Conclusion = "failure" }], true));
        Assert.NotEmpty(Vericairn.Runtime.Changes.ChangeGate.QueuedRefusals(Merged, Required, [.. skipped, .. Checks(Head)], true));
        Assert.NotEmpty(Vericairn.Runtime.Changes.ChangeGate.QueuedRefusals(Merged, Required, queue, false));
    }

    // FIX-154: a push refused after its dispatch has recorded its basis. Its retry keeps that basis, as a reader before 0.9.4 requires of
    // every target fact of a retry but its base and heads: it offers the adapter only that basis, and is refused where it no longer applies.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARetryAfterARefusalAtThePushKeepsTheBasisItRecorded(bool stillHeld)
    {
        using var f = new Fixture();
        string earlier = new('d', 40);
        ChangeResponse first = f.Service.ExerciseCheckedPush(f.Push with { Head = earlier });
        Assert.True(first.Ok, first.Message);
        f.Adapter.ChooseBase = recorded => recorded.Count > 0 ? recorded[0] : Basis;
        int pushes = 0;
        f.Adapter.BeforePush = () => { if (pushes++ == 0) throw new ProviderRefusedException("The remote branch moved."); };
        ChangeResponse refused = f.Service.ExerciseCheckedPush(f.Push);
        Assert.Equal("known-failure", refused.Status);
        Assert.Equal(first.Operation!.Id, f.Current("change-push").Body.GetProperty("target").GetProperty("basis").GetString());
        if (!stillHeld) f.Adapter.ChooseBase = _ => Basis;
        ChangeResponse retried = f.Service.ExerciseCheckedPush(f.Push with { Reconciliation = "The remote branch was observed; nothing was pushed." });
        Assert.Equal(stillHeld, retried.Ok);
        Assert.Equal([earlier], f.Adapter.Recorded[^1]);
        if (!stillHeld) Assert.Contains("no longer applies", retried.Message, StringComparison.Ordinal);
        EstateModel model = f.Service.Session.Load();
        IReadOnlyList<string> chain = model.Chain(model.ById[retried.Operation!.Id]);
        Assert.All(chain.Select(id => model.ById[id]).Where(r => r.Body.GetProperty("target").TryGetProperty("basis", out _)),
            r => Assert.Equal(first.Operation.Id, r.Body.GetProperty("target").GetProperty("basis").GetString()));
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void AMergeOfAHeadNoScannedPushRecordsIsRefusedBeforeTheMerge()
    {
        using var f = new Fixture();
        f.SeedPull(pushed: false);
        ChangeResponse result = f.Service.ChangesMerge(f.Merge);
        Assert.False(result.Ok);
        Assert.Contains("No complete checked push of this exact head", result.Message, StringComparison.Ordinal);
        Assert.Contains("recorded scan coverage for every incoming commit", result.Message, StringComparison.Ordinal);
        Assert.Contains("original operator record command", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("vericairn changes push", result.Message, StringComparison.Ordinal);
        Assert.Null(f.Provider.MergedHead);
    }

    internal sealed class Fixture : IDisposable
    {
        internal TestEstate Estate { get; }
        internal ControlledProvider Provider { get; }
        internal TestPushAdapter Adapter { get; } = new();
        internal TestScanner Scanner { get; } = new();
        internal EstateService Service { get; private set; }
        internal string Product { get; }
        internal ChangesPushRequest Push => new(Product, "work/change", Head, Estate.OperatorId);
        internal ChangesOpenRequest Open => new(Product, "work/change", Head, "A checked change", "Review this change.", Estate.OperatorId);
        internal ChangesMergeRequest Merge => new(Product, "1", Head, Estate.OperatorId);

        // A clone, when given, is registered for the declared repository in place of the estate's own folder.
        private readonly bool rangeEvidence;
        private readonly bool renderAndHold;
        private readonly bool checkedCompatibility;
        private readonly (IPushAdapter Adapter, PushReviewInspector Inspect)? pushReview;

        internal Fixture(IReadOnlyList<string>? required = null, string visibility = "private", string? clone = null, bool rangeEvidence = true,
            bool renderAndHold = false, long recordFormat = 3, bool checkedCompatibility = true,
            (IPushAdapter Adapter, PushReviewInspector Inspect)? pushReview = null, ControlledProvider? provider = null,
            (string Key, string Value)? repositoryLocation = null)
        {
            Provider = provider ?? new();
            Estate = new(recordFormat);
            this.rangeEvidence = rangeEvidence;
            this.renderAndHold = renderAndHold;
            this.checkedCompatibility = checkedCompatibility;
            this.pushReview = pushReview;
            (string locationKey, string destination) = repositoryLocation ?? ("github", "Example/widget");
            Provider.Locations = [locationKey];
            var location = new JsonObject { [locationKey] = destination };
            string repositoryBody = $$"""{"kind":"repository","name":"Widget","role":"Source","location":{{location.ToJsonString()}},"visibility":"{{visibility}}"}""";
            RecordEnvelope repository = visibility == "public"
                ? RegisterPublicRepository(repositoryBody, destination)
                : Estate.Add("resource", Estate.OperatorId, repositoryBody);
            JsonObject product = JsonNode.Parse($$"""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
                 "changes":{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":{{JsonSerializer.Serialize(required ?? Required)}} } }
                """)!.AsObject();
            if (recordFormat < 3) product.Remove("changes");
            Product = Estate.Add("product", Estate.OperatorId, product.ToJsonString()).Id;
            RepositoryClones.Register(Estate.Estate.Id, repository.Id, clone ?? Estate.Root);
            Service = OpenService();
            Provider.Memory.Checks = Checks(Head);
            Provider.Memory.SetTarget(destination, new("main", Merged, Checks(Merged)));
        }

        private RecordEnvelope RegisterPublicRepository(string body, string destination)
        {
            using EstateService registration = OpenService();
            RepositoryPublicationPolicyTests.RegisterGitHubHost(registration.Providers, destination, "PUBLIC");
            using JsonDocument document = JsonDocument.Parse(body);
            WriteOutcome written = registration.NewRecord(new("resource", Estate.OperatorId, document.RootElement));
            Assert.True(written.Ok, written.Problem?.Message);
            return Estate.Load().ById[written.Written!.Id];
        }

        internal JsonObject Entry(string key)
        {
            JsonObject entry = JsonNode.Parse(Estate.Load().ById[Product].Body.GetProperty("changes").GetRawText())!.AsObject();
            entry["key"] = key;
            entry["role"] = "code";
            return entry;
        }

        internal JsonObject OtherEntry()
        {
            string repository = Estate.Add("resource", Estate.OperatorId,
                """{"kind":"repository","name":"Tools","role":"Source","location":{"github":"Example/tools"},"visibility":"private"}""").Id;
            RepositoryClones.Register(Estate.Estate.Id, repository, Estate.Root);
            JsonObject entry = Entry("tools");
            entry["repository"] = repository;
            entry["role"] = "tools";
            return entry;
        }

        internal string Declare(string predecessor, params JsonObject[] entries) => Declare(predecessor, null, entries);

        internal string Declare(string predecessor, IRecordSigner? signer, params JsonObject[] entries)
        {
            JsonObject product = JsonNode.Parse(Estate.Load().ById[predecessor].Body.GetRawText())!.AsObject();
            product["changes"] = new JsonObject { ["repositories"] = new JsonArray(entries.Select(entry => entry.DeepClone()).ToArray()) };
            Estate.SetClock(DateTimeOffset.UtcNow);
            return Estate.Add("product", Estate.OperatorId, product.ToJsonString(), supersedes: predecessor, signer: signer).Id;
        }

        internal string HumanEngineer() => Estate.Add("principal", Estate.OperatorId,
            """{"kind":"human","name":"Test Engineer","roles":["builder"]}""").Id;

        internal RecordEnvelope Grant(string? grantee = null)
        {
            RecordEnvelope decision = Estate.Add("decision", Estate.OperatorId, $$"""{"title":"Repository access","statement":"Grant repository writes.","summary":"Test grant.","synthesis":"A bounded grant.","effects":["Grant checked repository writes."],"affects":[],"decidedBy":"{{Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}""");
            return Estate.Add("authority", Estate.OperatorId, $$"""{"grantee":"{{grantee ?? Estate.BuilderId}}","scope":["repository-write"],"reserved":["publication"],"conditions":[],"basis":"{{decision.Id}}"}""");
        }
        // A merge rests on a recorded scanned push of its exact head, so the seeded pull request's head is pushed first unless a test says not.
        internal void SeedPull(bool pushed = true)
        {
            if (pushed && !ScannedPush()) Assert.True(Service.ExerciseCheckedPush(Push).Ok);
            Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "open", null, Checks(Head)));
        }
        private bool ScannedPush() => Service.Session.Load().Current("operation").Any(o => EstateModel.BodyString(o, "action") == "change-push" && EstateModel.BodyString(o, "status") == "observed-success");
        internal RecordEnvelope Current(string action) => Service.Session.Load().Current("operation").Last(o => EstateModel.BodyString(o, "action") == action);
        internal void IntentExists(string action) => Assert.Contains(Service.Session.Load().OfType("operation"), o => o.Supersedes is null && EstateModel.BodyString(o, "action") == action && EstateModel.BodyString(o, "status") == "not-started");
        internal void Reopen(bool bareRegistry = false) { Service.Dispose(); Service = OpenService(bareRegistry); }
        // A second process on the same records and host. The caller disposes it.
        internal EstateService OpenAnother() => OpenService();
        private EstateService OpenService(bool bareRegistry = false)
        {
            var service = EstateService.Open(Estate.Root);
            if (bareRegistry)
            {
                service.Providers = new();
                return service;
            }
            service.Providers = new() { PushAdapter = pushReview?.Adapter ?? Adapter, SecretScanner = Scanner };
            service.Providers.Register(Provider);
            if (renderAndHold) SoftwareEffectReviews.Register(service.Providers,
                pushReview is { } review ? review.Inspect : Adapter.InspectOutgoing,
                pushReview?.Adapter is GitPushAdapter git ? git.ResolveReviewCheckout : pushReview is null ? Adapter.ResolveReviewCheckout : null);
            else if (checkedCompatibility) SoftwareEffectReviews.RegisterCheckedCompatibility(service.Providers);
            Provider.ObserveAlreadyCoveredTarget = rangeEvidence;
            return service;
        }
        public void Dispose() { Service.Dispose(); Estate.Dispose(); }
    }

    internal sealed class TestScanner : ISecretScanner
    {
        internal Action? BeforeScan { get; set; }
        internal SecretScan? Result { get; set; }
        public SecretScan Scan(string directory, PushPlan plan) { BeforeScan?.Invoke(); return Result ?? new("scanner", "1.2.3", plan.Range, "passed", 0); }
    }

    internal sealed class TestPushAdapter : IPushGuardAdapter, IPushPolicySource, IRepositoryHistoryAdapter
    {
        internal RepositoryHistoryScan? HistorySnapshot { get; set; }
        internal string? ObservedHistory { get; set; }
        internal Action? BeforeHistoryObservation { get; set; }
        internal List<string> HistoryScans { get; } = [];
        internal List<string> HistoryObservations { get; } = [];

        public RepositoryHistoryScan ScanHistory(string directory, string remote, ISecretScanner scanner)
        {
            HistoryScans.Add(remote);
            return HistorySnapshot ?? throw new ProviderRefusedException("No advertised-history snapshot is available.");
        }

        public string ObserveHistory(string remote)
        {
            HistoryObservations.Add(remote);
            BeforeHistoryObservation?.Invoke();
            return ObservedHistory ?? throw new ProviderRefusedException("The remote advertisement is unavailable.");
        }

        internal Action? BeforePrepare { get; set; }
        internal Action? BeforePush { get; set; }
        internal Action? AfterObserve { get; set; }
        internal bool Uncertain { get; set; }
        internal int Preparations { get; private set; }
        internal int Pushes { get; private set; }
        internal string? RemoteHead { get; set; }
        internal string? PreparedRemoteHead { get; set; }
        internal string ReceiverIdentity { get; set; } = "fixture-provider/widget/original";
        internal string TargetHead { get; set; } = Basis;
        // The records' heads each preparation and push was given (FIX-154), and the base a test chooses from them.
        internal List<IReadOnlyList<string>> Recorded { get; } = [];
        internal string? Worktree { get; private set; }
        internal string GuardDefaultBranch { get; set; } = "main";
        internal int GuardDefaultReads { get; private set; }

        public void RequireWorktreeGuard(string directory, string registeredDirectory, string? registeredIdentity, string estateRoot, string repository) =>
            Assert.Equal(Worktree, directory);

        public string ObserveDefaultTarget(string directory, string remote)
        {
            GuardDefaultReads++;
            return GuardDefaultBranch;
        }

        internal bool GuardNonFastForward { get; set; }

        public void RequireTargetUntouched(IReadOnlyList<GuardUpdate> updates, string target)
        {
            if (updates.Any(update => update is not GitGuardUpdate { IsTag: true } && update.Destination == target))
                throw new GuardRefusedException("guard.target", "The push would update the target.");
        }

        public GuardPreparation PrepareGuard(string directory, string remote, GuardUpdate update,
            string target, Func<IReadOnlyList<string>> recorded, GuardRules rules)
        {
            GitGuardUpdate? tag = update is GitGuardUpdate { IsTag: true } reference ? reference : null;
            RequireTargetUntouched([update], target);
            var applied = new List<string>();
            bool off = rules.OptionalChecksExemption is not null;
            if (tag is not null)
                applied.Add(rules.AllowUpdateKind?.Invoke(GitPrePushUpdates.TagPrefix)
                    ?? throw new GuardRefusedException("guard.tag", "Tag updates are refused by the push guard."));
            if (update.Head is null) return new(null, applied);
            if (tag is null && GuardNonFastForward && !off)
                applied.Add(rules.ExemptDestination?.Invoke(update.Destination, target)
                    ?? throw new GuardRefusedException("guard.non-fast-forward", "The update is not a fast-forward."));
            PushPlan plan = Prepare(directory, remote, update.Destination, target, update.Head, tag is null ? recorded() : [])
                with { RemoteHead = update.RemoteHead };
            return new(plan, applied, tag?.Reference);
        }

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

        internal Func<IReadOnlyList<string>, string>? ChooseBase { get; set; }
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head) =>
            throw new InvalidOperationException("The runtime prepares a push with the records' heads.");
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded)
        {
            BeforePrepare?.Invoke(); Preparations++; Recorded.Add(recorded);
            return new(branch, target, head, ChooseBase?.Invoke(recorded) ?? Basis, PreparedRemoteHead, TargetHead);
        }
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) =>
            throw new InvalidOperationException("The runtime pushes with the records' heads.");
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded)
        {
            BeforePush?.Invoke(); Pushes++; Recorded.Add(recorded);
            Assert.True(scan.Passed(plan));
            if (Uncertain) throw new ProviderUncertainException("Unconfirmed request.");
            RemoteHead = plan.Head;
        }
        public string? Observe(string directory, string remote, string branch)
        {
            string? head = RemoteHead;
            AfterObserve?.Invoke();
            return head;
        }
        // The fixture's registered clone holds each requested branch and head unless a test moves it. It has no linked worktrees.
        internal bool CheckoutMoved { get; set; }
        public string? ResolveReviewCheckout(string directory, string branch, string head, string? selected) =>
            selected == directory && !CheckoutMoved ? selected : null;
        internal string? Outgoing { get; set; } = $"commit {Head}\nExact test push payload.\n";
        internal int Inspections { get; private set; }
        internal Action? BeforeInspect { get; set; }
        public (PushPlan Plan, string? ReceiverIdentity, string Text)? InspectOutgoing(string directory, string destination, string branch, string target,
            string head, IReadOnlyList<string> recorded, string? worktree)
        {
            BeforeInspect?.Invoke();
            Inspections++;
            return Outgoing is null ? null : (new PushPlan(branch, target, head, ChooseBase?.Invoke(recorded) ?? Basis,
                PreparedRemoteHead, TargetHead), ReceiverIdentity, Outgoing);
        }
        internal string? Text { get; set; } = "";
        public string? PublishedText(string directory, PushPlan plan) => Text;
        internal IReadOnlyList<PushedCommit>? Commits { get; set; } = [];
        internal int MessageReads { get; private set; }
        internal Action? BeforeMessages { get; set; }

        public IReadOnlyList<PushedCommit>? CommitMessages(string directory, PushPlan plan)
        {
            MessageReads++;
            BeforeMessages?.Invoke();
            return Commits;
        }
        internal IReadOnlyDictionary<string, IReadOnlyList<string>>? Paths { get; set; }
        internal int PathReads { get; private set; }
        public IReadOnlyDictionary<string, IReadOnlyList<string>>? ChangedPaths(string directory, PushPlan plan) { PathReads++; return Paths; }
        internal Dictionary<(string Commit, string Path), string> Files { get; } = [];
        internal int FileReads { get; private set; }
        public string? ChangedFileText(string directory, PushPlan plan, string commit, string path) =>
            Files.TryGetValue((commit, path), out string? text) ? text : null;
        public string? FileText(string directory, PushPlan plan, string commit, string path)
        {
            FileReads++;
            Assert.True(commit == plan.Head || commit == plan.TargetHead);
            return Files.TryGetValue((commit, path), out string? text) ? text : null;
        }
        internal Func<string?>? WorkflowCheck { get; set; }
        internal string CheckedPolicyCode { get; set; } = "change.workflow-policy";
        internal string GuardPolicyCode { get; set; } = "guard.workflow";
        internal List<(string Directory, PushPlan Plan, string AllowList)> WorkflowChecks { get; } = [];
        public PushPolicyCheck? PolicyForPush(string destination, ProductChangeDeclaration? declaration, out string? appliedRelaxation) =>
            WorkflowPolicy.AllowList(declaration, out appliedRelaxation) is string allowList
                ? new("checking the push's workflow policy", CheckedPolicyCode, GuardPolicyCode,
                    "The workflow policy did not pass. Nothing was pushed.",
                    "The push policy could not read the exact push range and committed head.",
                    (directory, plan) =>
                    {
                        WorkflowChecks.Add((directory, plan, allowList));
                        return WorkflowCheck?.Invoke();
                    })
                : null;
    }

    internal sealed class PushWithoutWorkflowSource(TestPushAdapter adapter) : IPushGuardAdapter
    {
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head) =>
            adapter.Prepare(directory, remote, branch, target, head);
        public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded) =>
            adapter.Prepare(directory, remote, branch, target, head, recorded);
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan) => adapter.Push(directory, remote, plan, scan);
        public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded) =>
            adapter.Push(directory, remote, plan, scan, recorded);
        public string? Observe(string directory, string remote, string branch) => adapter.Observe(directory, remote, branch);
        public IReadOnlyList<PushedCommit>? CommitMessages(string directory, PushPlan plan) => adapter.CommitMessages(directory, plan);
        public string ObserveDefaultTarget(string directory, string remote) => adapter.ObserveDefaultTarget(directory, remote);
        public void RequireTargetUntouched(IReadOnlyList<GuardUpdate> updates, string target) => adapter.RequireTargetUntouched(updates, target);
        public GuardPreparation PrepareGuard(string directory, string remote, GuardUpdate update, string target,
            Func<IReadOnlyList<string>> recorded, GuardRules rules) =>
            adapter.PrepareGuard(directory, remote, update, target, recorded, rules);
        public void RequireWorktreeGuard(string directory, string registeredDirectory, string? registeredIdentity, string estateRoot, string repository) =>
            adapter.RequireWorktreeGuard(directory, registeredDirectory, registeredIdentity, estateRoot, repository);
        public void PushWithGuardHandoff(string directory, string remote, PushPlan plan, SecretScan scan,
            IReadOnlyList<string> recorded, string worktree, Action handoff) =>
            adapter.PushWithGuardHandoff(directory, remote, plan, scan, recorded, worktree, handoff);
    }

    internal class ControlledProvider : ICheckedPushProvider
    {
        internal bool? QueueWorkflowChanged { get; set; }
        public bool? ObserveQueueWorkflowChange(string destination, string number, string head, string target, string? targetHead) =>
            targetHead is null ? null : QueueWorkflowChanged;

        internal MemoryPullRequestProvider Memory { get; } = new();
        internal Action<string>? BeforeEffect { get; set; }
        internal Action? AfterEffect { get; set; }
        internal Action? BeforeRead { get; set; }
        internal bool Uncertain { get; set; }
        internal bool ReadUnavailable { get; set; }
        internal bool QueueUnavailable { get; set; }
        internal bool QueueReadFails { get; set; }
        internal bool ObserveAlreadyCoveredTarget { get; set; }
        internal bool UseLegacyMergeReceipt { get; set; }
        internal string? ObservedPullNumber { get; set; }
        internal IPullRequestProvider? PullHost { get; set; }
        internal bool HeadCheckReadFails { get; set; }
        internal int Calls { get; private set; }
        internal string? MergedHead { get; private set; }
        internal string? ObservedTarget { get; private set; }
        public string Provider => Memory.Provider;
        internal Action? BeforeDescriptor { get; set; }
        internal IReadOnlyList<string>? Locations { get; set; }
        public ProviderDescriptor Descriptor
        {
            get
            {
                BeforeDescriptor?.Invoke();
                return Memory.Descriptor with { Locations = Locations ?? Memory.Descriptor.Locations };
            }
        }
        // A remote, when set, takes the place of the memory provider's address, such as a bare repository on this machine.
        internal string? Remote { get; set; }
        internal Action? BeforeEndpoint { get; set; }
        public string PushRemote(string destination)
        {
            BeforeEndpoint?.Invoke();
            return Remote ?? Memory.PushRemote(destination);
        }
        internal Action<string, string>? BeforeCheckedPushStatus { get; set; }
        internal List<(string Destination, string Head)> CheckedPushRequests { get; } = [];
        internal bool CheckedPushStatusUnavailable { get; set; }
        internal CheckedPushRulesObservation? CheckedPushRules { get; set; }
        public void SetCheckedPushStatus(string destination, string head)
        {
            BeforeCheckedPushStatus?.Invoke(destination, head);
            CheckedPushRequests.Add((destination, head));
            if (CheckedPushStatusUnavailable) throw new ProviderUncertainException("Status unconfirmed.");
        }
        public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch) =>
            CheckedPushRules ?? new(false, [], false);
        internal List<string> VisibilityReads { get; } = [];
        internal bool VisibilityReadFails { get; set; }
        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default)
        {
            VisibilityReads.Add(destination);
            if (VisibilityReadFails) throw new ProviderRefusedException("Visibility observation unavailable.");
            return Memory.ObserveRepositoryVisibility(destination, cancellationToken);
        }
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body)
        { Effect("change-open"); return Memory.Open(destination, branch, target, head, title, body); }
        public PullRequestObservation? Observe(string destination, string numberOrBranch)
        {
            Read();
            if (HeadCheckReadFails) throw new ProviderRefusedException("Head checks unavailable.");
            return ApplyPullFixture((PullHost ?? Memory).Observe(destination, numberOrBranch));
        }
        public PullRequestObservation? ObserveOutcome(string destination, string numberOrBranch)
        {
            Read();
            return ApplyPullFixture((PullHost ?? Memory).ObserveOutcome(destination, numberOrBranch));
        }
        private PullRequestObservation? ApplyPullFixture(PullRequestObservation? pull)
        {
            if (pull is not null && ObservedPullNumber is { } number) pull = pull with { Number = number };
            return ObserveAlreadyCoveredTarget && pull is { TargetHead: null } ? pull with { TargetHead = pull.Head } : pull;
        }
        public ChangeReceipt Merge(string destination, string number, string head) => MergeChange(destination, number, head, message: null);
        public ChangeReceipt Merge(string destination, string number, string head, string message) => MergeChange(destination, number, head, message);
        private ChangeReceipt MergeChange(string destination, string number, string head, string? message)
        {
            Effect("change-merge");
            MergedHead = head;
            IPullRequestProvider provider = PullHost ?? Memory;
            ChangeReceipt result = message is null ? provider.Merge(destination, number, head) : provider.Merge(destination, number, head, message);
            AfterEffect?.Invoke();
            return UseLegacyMergeReceipt ? new(result.PullRequest, result.MergeCommit) : result;
        }
        public TargetObservation ObserveTarget(string destination, string branch, string commit)
        { Read(); ObservedTarget = commit; return Memory.ObserveTarget(destination, branch, commit); }
        internal string? EnqueuedHead { get; private set; }
        internal string? ObservedQueuedTarget { get; private set; }
        // A host, when set, answers the pull request's place in the queue in place of the memory provider, such as the GitHub provider over
        // recorded gh answers.
        internal IPullRequestProvider? QueueHost { get; set; }
        public MergeQueueObservation ObserveQueue(string destination, string number)
        {
            Read();
            if (QueueReadFails) throw new ProviderRefusedException("Queue observation unavailable.");
            MergeQueueObservation place = (QueueHost ?? Memory).ObserveQueue(destination, number);
            return QueueUnavailable ? place with { Complete = false } : place;
        }
        public ChangeReceipt Enqueue(string destination, string number, string head)
        { Effect("change-merge"); EnqueuedHead = head; ChangeReceipt result = Memory.Enqueue(destination, number, head); AfterEffect?.Invoke(); return result; }
        public TargetObservation ObserveQueuedTarget(string destination, string branch, string commit)
        { Read(); ObservedTarget = commit; ObservedQueuedTarget = commit; return Memory.ObserveQueuedTarget(destination, branch, commit); }

        public CheckedPushQueueObservation ObserveCheckedPushQueueTarget(string destination, string branch, string commit)
        {
            TargetObservation target = ObserveQueuedTarget(destination, branch, commit);
            return new(target, [.. target.Checks.Where(check => check.Name == CheckedPushStatus.QueueCheck)]);
        }
        private void Effect(string action) { BeforeEffect?.Invoke(action); Calls++; if (Uncertain) throw new ProviderUncertainException("Unconfirmed request."); }
        private void Read() { BeforeRead?.Invoke(); if (ReadUnavailable) throw new ProviderRefusedException("Observation unavailable."); }
    }
}
