// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class ReleasePublicationReservationTests
{
    private const string Version = "0.9.5";
    private const string Repository = "Example/widget";
    private const string OtherRepository = "Example/store";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEncodedProducerBindingReservesThePublication(bool legacyPublication)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var (product, candidate, observe, live) = ObservePublishedProvider(run);
        const string binding = "{input.product.id}";
        const string escapedBinding = @"\u007binput.product.id\u007d";
        JsonObject flow = FlowFixture.Gate();
        JsonObject prepare = FlowFixture.Step("prepare", "operation", "writer",
            done: new JsonArray(new JsonObject { ["type"] = "product", ["fields"] = new JsonObject { ["slug"] = "example" } }),
            outputs: new JsonArray(new JsonObject { ["name"] = "product", ["kind"] = "record", ["recordType"] = "product", ["required"] = true }));
        JsonObject publish = Publish(binding);
        publish["inputs"] = new JsonArray(FlowFixture.Input("product", "prepare", "product"));
        flow["steps"] = new JsonArray(prepare, publish);
        string goal = Start(run, flow, () => run.Estate.WriteFile(TemplateFixture.TemplatePath("example/gate", "1.0.0"),
            flow.ToJsonString().Replace(binding, escapedBinding, StringComparison.Ordinal)));
        FlowPosition.StepInstance publisher = Step(run, goal, "publish");
        Assert.Contains(escapedBinding, Assert.Single(publisher.Step.Done).GetRawText(), StringComparison.Ordinal);
        Assert.Equal(product.Id, Assert.Single(publisher.Inputs).Carrier?.Id);
        Assert.Equal(product.Id, Assert.Single(publisher.Done).Predicate.GetProperty("subject").GetString());

        RecordWritten? legacy = null;
        if (legacyPublication)
            legacy = RecordEarlierPublication(run, candidate, live);

        AssertReserved(run, observe);
        EstateModel before = run.Service.Session.Load();
        Assert.Equal(legacy?.Id ?? candidate.Id, Assert.Single(before.Current("release")).Id);
        Assert.Empty(before.About(legacy?.Id ?? candidate.Id, "observation"));

        ReleaseResponse held = run.Service.ReleaseObserve(observe);
        Assert.True(held.Ok, held.Message);
        Assert.Equal("published", held.Status);
        EstateModel after = run.Service.Session.Load();
        RecordEnvelope published = Assert.Single(after.Current("release"));
        if (legacy is null)
        {
            Assert.Equal((observe.By, candidate.Id), (published.By, published.Supersedes));
        }
        else
        {
            Assert.Equal(legacy.Id, published.Id);
            RecordEnvelope evidence = Assert.Single(after.About(legacy.Id, "observation"));
            Assert.Equal((observe.By, published.Reference), (evidence.By, evidence.Subject));
        }
        Assert.Equal("done", Step(run, goal, "publish").State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("provider")]
    [InlineData("storage")]
    public void AHolderRecoversOnlyTheSelectedDestinationsPublication(string? refusal)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var (product, candidate, observe, live) = ObservePublishedProvider(run, includeSecondDestination: true);
        RecordWritten earlier = RecordEarlierPublication(run, candidate, live);
        JsonObject flow = FlowFixture.Gate();
        flow["subject"]!["fields"]!.AsArray().Add(new JsonObject { ["name"] = "repository", ["type"] = "text" });
        flow["steps"] = new JsonArray(Publish(product.Id));
        string goal = Start(run, flow, repository: Repository);
        JsonObject otherBody = PolicyFixture.Body(run.Service.Session.Load().ById[goal]);
        otherBody["title"] = "Release at the store";
        otherBody["plan"]!["flow"]!["subject"]!["repository"] = OtherRepository;
        string otherGoal = RunEstate.Ok(run.Service.GoalPropose(new(observe.By, PolicyFixture.Element(otherBody)))).Id;
        RunEstate.Ok(run.Service.GoalActivate(otherGoal, new(observe.By)));
        Assert.Equal("stopped", Step(run, goal, "publish").State);
        Assert.NotEqual("done", Step(run, otherGoal, "publish").State);

        ReleaseObserveRequest other = observe with { Repository = OtherRepository };
        string[] objects = [.. run.Service.Session.Objects.List().Order(StringComparer.Ordinal)];
        ReleaseObserveRequest printed = AssertReserved(run, observe);
        ReleaseObserveRequest otherPrinted = AssertReserved(run, other);
        Assert.Empty(run.Service.Session.Load().About(earlier.Id, "observation"));
        Assert.Equal(objects, run.Service.Session.Objects.List().Order(StringComparer.Ordinal));

        RecordReference[] records = [.. run.Service.Session.Load().Records.OrderBy(record => record.Id, StringComparer.Ordinal).Select(record => record.Reference)];
        bool signing = false;
        string staging = Path.Combine(run.Estate.Root, ".vericairn", "record-staging");
        if (refusal is not null)
        {
            run.Service.BeforeSigningRecord = () =>
            {
                signing = true;
                if (refusal == "provider")
                {
                    var provider = Assert.IsType<FakeReleaseProvider>(run.Service.Providers.Release(observe.Provider!));
                    provider.Now = () => DateTimeOffset.Parse(live.PublishedAt!, System.Globalization.CultureInfo.InvariantCulture).AddMinutes(1);
                    provider.Publish(Repository, "v" + Version);
                }
                else
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                    File.WriteAllText(staging, "not a directory");
                }
                run.Service.BeforeSigningRecord = null;
            };
        }
        ReleaseResponse recovered = run.Service.ReleaseObserve(printed);
        if (refusal is not null)
        {
            Assert.True(signing);
            Assert.False(recovered.Ok, recovered.Message);
            if (refusal == "provider")
                Assert.Contains("provider's publication changed", recovered.Message, StringComparison.OrdinalIgnoreCase);
            else
            {
                Assert.Equal("refused", recovered.Problem?.Code);
                File.Delete(staging);
            }
            Assert.Equal(records, run.Service.Session.Load().Records.OrderBy(record => record.Id, StringComparer.Ordinal).Select(record => record.Reference));
            Assert.Equal(objects, run.Service.Session.Objects.List().Order(StringComparer.Ordinal));
            return;
        }
        Assert.True(recovered.Ok, recovered.Message);
        Assert.Equal(("published", earlier.Id), (recovered.Status, recovered.ReleaseId));
        EstateModel model = run.Service.Session.Load();
        RecordEnvelope published = Assert.Single(model.Current("release"));
        RecordEnvelope act = Assert.Single(model.About(published.Id, "observation"));
        Assert.Equal((observe.By, published.Reference), (act.By, act.Subject));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(ReleaseDestinationBinding.Resolve(model,
            Assert.Single(ReleaseDestinationBinding.BuildEvidence(published))));
        var binding = Assert.IsType<ReleaseDestinationBinding>(ReleaseDestinationBinding.FromOperation(operation));
        Assert.Equal(Repository, binding.Destination);
        Assert.True(binding.Matches(model, published));
        Assert.True(ReleaseType.IsPublicationOf(model, model.ById[candidate.Id], published));
        JsonElement pin = Assert.Single(ReleaseDestinationBinding.PublicationEvidence(published));
        byte[] retained = Assert.IsType<byte[]>(model.ObjectReader!(pin.GetProperty("hash").GetString()!));
        Assert.Equal(ReleaseDestinationBinding.PublicationObservation(operation.Id, operation.ComputedHash, live.Url!, live.PublishedAt!), retained);

        FlowPosition.StepInstance done = Step(run, goal, "publish");
        Assert.Equal("done", done.State);
        Assert.Contains(act.Reference, Assert.Single(done.Done).Verdict.Read);
        Assert.NotEqual("done", Step(run, otherGoal, "publish").State);
        ReleaseDestinationStatus[] rows = [.. run.Service.Records("operation").Select(row => row.ReleaseDestination).OfType<ReleaseDestinationStatus>()];
        Assert.Equal(earlier.Id, Assert.Single(rows, row => row.Destination == Repository).ReleaseId);
        ReleaseDestinationStatus otherRow = Assert.Single(rows, row => row.Destination == OtherRepository);
        Assert.Null(otherRow.ReleaseId);
        Assert.Null(otherRow.ReleaseStatus);

        ReleaseResponse unbound = run.Service.ReleaseObserve(otherPrinted);
        Assert.True(unbound.Ok, unbound.Message);
        Assert.Equal("observed-success", unbound.Status);
        Assert.Contains("no matching release record", unbound.Message, StringComparison.Ordinal);
        Assert.Null(unbound.ReleaseId);
        Assert.Null(unbound.Release);
        Assert.Null(unbound.Publish);
        Assert.Equal(act.Reference, Assert.Single(run.Service.Session.Load().About(published.Id, "observation")).Reference);
        Assert.Equal(objects, run.Service.Session.Objects.List().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("bound", "release")]
    [InlineData("unbound", null)]
    [InlineData("unbound-build", "operation")]
    [InlineData("recovery", "observation")]
    public void ThePresenceAnnouncementMatchesTheSelectedObservation(string path, string? recordType)
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        bool unbound = path is "unbound" or "unbound-build";
        var (product, candidate, observe, live) = ObservePublishedProvider(run, includeSecondDestination: unbound,
            observeSecondBuild: path != "unbound-build");
        if (unbound) observe = observe with { Repository = OtherRepository };
        if (path == "recovery") RecordEarlierPublication(run, candidate, live);
        JsonObject flow = FlowFixture.Gate();
        flow["steps"] = new JsonArray(Publish(product.Id));
        Start(run, flow);

        string deviceId = Ulid.NewUlid().Value;
        var custody = new RecordingCustody(VericairnHome.Path());
        var store = new FileKeyStore(VericairnHome.Path());
        string publicKey = RecordSigning.EncodePublicKey(store.Create(deviceId));
        try
        {
            run.Estate.SetClock(DateTimeOffset.UtcNow.AddMinutes(-5));
            run.Estate.Add("device", observe.By, $$"""
                {"principal":"{{observe.By}}","name":"Presence fixture","platform":"macos","custody":"macos-secure-enclave","algorithm":"ecdsa-p256-sha256","publicKey":"{{publicKey}}","profiles":["embedded"],"presence":"required","purpose":"signing"}
                """, id: deviceId, signer: new StoreSigner(store, deviceId));
            RunEstate.Ok(run.Service.DeviceAdmit(new(deviceId, observe.By, "Admit the fixture signer.")));
            run.Service.KeyStores = [custody];
            var helpers = new List<PresenceHelperStandIn>();
            run.Service.HostsEmbedded = true;
            run.Service.PresenceHost = StandInSessions.Host(helpers);
            long cursor = run.Service.PresencePrompts(new()).Cursor;
            HashSet<string> before = run.Service.Session.Load().Records.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);

            ReleaseResponse response = RunEstate.WithFixtureKeysOffWorker(() => run.Service.ReleaseObserve(observe), run.OperatorDevice);

            Assert.True(response.Ok, response.Message);
            IReadOnlyList<PresenceNotice> notices = run.Service.PresencePrompts(new(cursor)).Notices;
            RecordEnvelope[] added = [.. run.Service.Session.Load().Records.Where(record => !before.Contains(record.Id))];
            Assert.Empty(helpers);
            if (recordType is null)
            {
                Assert.Empty(notices);
                Assert.Empty(custody.Reasons);
                Assert.Empty(added);
                return;
            }
            Assert.Equal(["announced", "prompt", "finished"], notices.Select(notice => notice.Kind));
            PresenceSignature planned = recordType switch
            {
                "operation" => EstateService.OperationSignature(ReleaseFlow.DispatchAction, "observed-success", "release " + Version),
                "release" => new("release", Version, "records the release's observed publication"),
                _ => EstateService.PublicationObservationSignature(Version),
            };
            Assert.Equal(planned, Assert.Single(notices[0].Signatures));
            Assert.Equal(1, notices[0].Count);
            Assert.Equal(1, notices[^1].Made);
            Assert.Single(custody.Reasons);
            Assert.Equal(recordType, Assert.Single(added).Type);
        }
        finally
        {
            store.Remove(deviceId);
        }
    }

    internal static RecordWritten RecordEarlierPublication(RunEstate run, RecordWritten candidate, ReleaseObservation live)
    {
        EstateModel model = run.Service.Session.Load();
        RecordEnvelope accepted = model.ById[candidate.Id];
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(ReleaseDestinationBinding.Resolve(model,
            Assert.Single(ReleaseDestinationBinding.BuildEvidence(accepted))));
        JsonObject body = ReleaseFlow.PublishedBody(model, accepted, operation, live, out byte[]? observation);
        run.Service.Session.Objects.Put(Assert.IsType<byte[]>(observation));
        RecordReference subject = Assert.IsType<RecordReference>(accepted.Subject);
        string target = subject.Hash is null ? $"product:{subject.Id}" : $"product:{subject.Id}:{subject.Hash}";
        return RunEstate.Ok(run.Service.NewRecord(new("release", run.Estate.BuilderId,
            PolicyFixture.Element(body), target, candidate.Id, Expected: candidate.Hash)));
    }

    [Fact]
    public void ADecisionThatTurnsOffAnOptionalPublishStepReleasesItsReservation()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var (product, candidate, observe, _) = ObservePublishedProvider(run);
        JsonObject flow = FlowFixture.Gate();
        JsonObject decision = flow["steps"]![1]!.DeepClone().AsObject();
        decision["transition"]!["paths"] = new JsonArray(
            new JsonObject { ["name"] = "publish", ["step"] = "publish" },
            new JsonObject { ["name"] = "retain", ["step"] = "retain" });
        JsonObject retain = FlowFixture.Step("retain", "operation", "writer", done: new JsonArray(FlowFixture.Marker("RETAINED")));
        retain["after"] = new JsonArray("gate");
        flow["steps"] = new JsonArray(decision, Publish(product.Id, optional: "on"), retain);
        string goal = Start(run, flow);

        Assert.Equal("blocked", Step(run, goal, "publish").State);
        AssertReserved(run, observe);
        Assert.Equal(candidate.Id, Assert.Single(run.Service.Session.Load().Current("release")).Id);

        GoalStepResponse asked = run.Service.GoalStep(goal, new GoalStepRequest(observe.By, run.Resource));
        Assert.True(asked.Ok, asked.Message);
        Assert.Equal("gate", asked.Step);
        RunEstate.Ok(run.Service.GoalDecide(goal, new GoalDecideRequest(observe.By, "gate", ["retain"], "Keep the release out of this run.")));
        Assert.Equal("off", Step(run, goal, "publish").State);
        Assert.Equal("next", Step(run, goal, "retain").State);

        // Without a reservation the refusal names no step. The current operator still records the publication (CODE-179).
        ReleaseResponse refused = run.Service.ReleaseObserve(observe with { By = run.Estate.BuilderId });
        Assert.Equal("release.operator", refused.Problem?.Code);
        Assert.DoesNotContain("reserves publish", refused.Message, StringComparison.Ordinal);
        ReleaseResponse recorded = run.Service.ReleaseObserve(observe);
        Assert.True(recorded.Ok, recorded.Message);
        Assert.Equal("published", recorded.Status);
        RecordEnvelope release = Assert.Single(run.Service.Session.Load().Current("release"));
        Assert.Equal((observe.By, candidate.Id), (release.By, release.Supersedes));
    }

    [Fact]
    public void AnotherPersonWhoHoldsTheActIsReferredToTheCurrentOperator()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        var (product, candidate, observe, _) = ObservePublishedProvider(run);
        string delegated = RunEstate.Ok(run.Service.NewRecord(new("principal", observe.By,
            RunEstate.Json("""{"kind":"human","name":"Delegated operator","roles":["operator"]}""")))).Id;
        JsonObject flow = FlowFixture.Gate();
        flow["steps"] = new JsonArray(Publish(product.Id));
        string goal = Start(run, flow, approver: delegated);
        EstateModel model = run.Service.Session.Load();
        Assert.True(FlowPosition.HoldsReservedAct(model, delegated));
        Assert.Equal(delegated, FlowStops.RequestTo(model, model.ById[goal], Step(run, goal, "publish").Step));

        // Only the current operator observes a live release, so the command names that person and not the one the step is put to.
        ReleaseObserveRequest printed = AssertReserved(run, observe, by: delegated);
        ReleaseResponse published = run.Service.ReleaseObserve(printed);

        Assert.True(published.Ok, published.Message);
        Assert.Equal(("published", candidate.Id), (published.Status, published.ReleaseId));
        Assert.Equal("done", Step(run, goal, "publish").State);
    }

    internal static JsonObject Publish(string subject, string? optional = null, string version = Version) =>
        FlowFixture.Step("publish", "operation", "approver", optional: optional, reserved: "publish",
            done: new JsonArray(new JsonObject
            {
                ["type"] = "release", ["subject"] = subject,
                ["fields"] = new JsonObject { ["version"] = version, ["status"] = "published" },
            }), action: FlowFixture.PublishCommand);

    internal static string Start(RunEstate run, JsonObject flow, Action? installSpelling = null, string? repository = null, string? approver = null) =>
        FlowStepRoutingTests.Run(run, flow, body =>
        {
            JsonObject subject = body["plan"]!["flow"]!["subject"]!.AsObject();
            subject.Remove("tracks");
            if (repository is not null)
                subject["repository"] = repository;
            body["roles"] = new JsonArray(FlowFixture.Role("writer", run.Estate.BuilderId), FlowFixture.Role("approver", approver ?? run.Estate.OperatorId));
            installSpelling?.Invoke();
        });

    private static FlowPosition.StepInstance Step(RunEstate run, string goal, string key)
    {
        EstateModel model = run.Service.Session.Load();
        FlowPosition.Position position = FlowPosition.Derive(model, model.ById[goal], DateTimeOffset.UtcNow);
        return Assert.Single(position.Steps, step => step.Step.Key == key);
    }

    private static ReleaseObserveRequest AssertReserved(RunEstate run, ReleaseObserveRequest observe, string? by = null)
    {
        ReleaseResponse refused = run.Service.ReleaseObserve(observe with { By = by ?? run.Estate.BuilderId });
        Assert.False(refused.Ok, refused.Message);
        Assert.Equal("refused", refused.Problem?.Code);
        Assert.Contains($"Test Operator ({observe.By})", refused.Message, StringComparison.Ordinal);
        string printed = Assert.Single(refused.Message.Split('`'), part => part.StartsWith("vericairn release observe ", StringComparison.Ordinal));
        Assert.Equal($"vericairn release observe --version {Version} --provider {observe.Provider} --repository {observe.Repository} --by {observe.By}", printed);
        string[] arguments = printed.Split(' ');
        return new(arguments[4], arguments[8], arguments[10], Provider: arguments[6]);
    }

    private static (RecordWritten Product, RecordWritten Candidate, ReleaseObserveRequest Observe, ReleaseObservation Live) ObservePublishedProvider(
        RunEstate run, bool includeSecondDestination = false, bool observeSecondBuild = true)
    {
        string op = run.Estate.OperatorId;
        string builder = run.Estate.BuilderId;
        string basis = RunEstate.Ok(run.Service.NewRecord(new("decision", op, PolicyFixture.Element(TemplateFixture.Decision(run.Estate, "Delegate engineering."))))).Id;
        RunEstate.Ok(run.Service.NewRecord(new("authority", op, RunEstate.Json($$"""
            {"grantee":"{{builder}}","scope":["local-engineering"],"reserved":["publication"],"conditions":[],"basis":"{{basis}}"}
            """))));
        RecordWritten product = RunEstate.Ok(run.Service.NewRecord(new("product", op, PolicyFixture.Element(ReleaseLineFixture.ProductBody()))));
        var provider = new FakeReleaseProvider();
        run.Service.Providers.Register(provider);
        ReleaseGateSource.Prepare(run.Service, Repository, provider.HeadSha);
        ReleaseResponse submitted = run.Service.ReleaseSubmit(new(product.Id, Version, Repository, op,
            Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.Hash) { ClientBuild = EstateService.Version });
        Assert.True(submitted.Ok, submitted.Message);
        provider.CompleteRun(Repository, submitted.Run!, true, Version);
        var observe = new ReleaseObserveRequest(Version, Repository, op, Provider: provider.Provider);
        ReleaseResponse draft = run.Service.ReleaseObserve(observe);
        Assert.True(draft.Ok, draft.Message);
        RecordWritten candidate = Assert.IsType<RecordWritten>(draft.Candidate);
        RunEstate.Ok(run.Service.NewRecord(new("acceptance", op,
            RunEstate.Json("""{"statement":"Accept the exact candidate.","basis":[],"self":true}"""), $"release:{candidate.Id}:{candidate.Hash}")));
        provider.Publish(Repository, "v" + Version);
        ReleaseObservation live = provider.ObserveRelease(Repository, "v" + Version, Assert.Single(provider.Dispatches).Settings)!;
        if (includeSecondDestination)
        {
            ReleaseGateSource.Prepare(run.Service, OtherRepository, provider.HeadSha);
            ReleaseResponse other = run.Service.ReleaseSubmit(new(product.Id, Version, OtherRepository, op,
                Ref: provider.HeadSha, Provider: provider.Provider, Commit: provider.HeadSha, Expected: product.Hash) { ClientBuild = EstateService.Version });
            Assert.True(other.Ok, other.Message);
            provider.CompleteRun(OtherRepository, other.Run!, true, Version, ["store.zip"]);
            if (observeSecondBuild)
            {
                ReleaseResponse observed = run.Service.ReleaseObserve(observe with { Repository = OtherRepository });
                Assert.Equal("observed-success", observed.Status);
            }
            provider.Publish(OtherRepository, "v" + Version);
        }
        return (product, candidate, observe, live);
    }
}
