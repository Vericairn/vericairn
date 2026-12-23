// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class ReleasePublicationReservationTests
{
    private const string Version = "0.9.5";
    private const string Repository = "Example/widget";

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
        {
            JsonObject body = ReleaseFlow.PublishedBody(run.Service.Session.Load().ById[candidate.Id].Body, live);
            legacy = RunEstate.Ok(run.Service.NewRecord(new("release", run.Estate.BuilderId,
                PolicyFixture.Element(body), $"product:{product.Id}", candidate.Id, Expected: candidate.Hash)));
        }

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

        ReleaseResponse recorded = run.Service.ReleaseObserve(observe with { By = run.Estate.BuilderId });
        Assert.True(recorded.Ok, recorded.Message);
        Assert.Equal("published", recorded.Status);
        RecordEnvelope release = Assert.Single(run.Service.Session.Load().Current("release"));
        Assert.Equal((run.Estate.BuilderId, candidate.Id), (release.By, release.Supersedes));
    }

    private static JsonObject Publish(string subject, string? optional = null) =>
        FlowFixture.Step("publish", "operation", "approver", optional: optional, reserved: "publish",
            done: new JsonArray(new JsonObject
            {
                ["type"] = "release", ["subject"] = subject,
                ["fields"] = new JsonObject { ["version"] = Version, ["status"] = "published" },
            }), action: FlowFixture.PublishCommand);

    private static string Start(RunEstate run, JsonObject flow, Action? installSpelling = null) =>
        FlowStepRoutingTests.Run(run, flow, body =>
        {
            body["plan"]!["flow"]!["subject"]!.AsObject().Remove("tracks");
            body["roles"] = new JsonArray(FlowFixture.Role("writer", run.Estate.BuilderId), FlowFixture.Role("approver", run.Estate.OperatorId));
            installSpelling?.Invoke();
        });

    private static FlowPosition.StepInstance Step(RunEstate run, string goal, string key)
    {
        EstateModel model = run.Service.Session.Load();
        FlowPosition.Position position = FlowPosition.Derive(model, model.ById[goal], DateTimeOffset.UtcNow);
        return Assert.Single(position.Steps, step => step.Step.Key == key);
    }

    private static void AssertReserved(RunEstate run, ReleaseObserveRequest observe)
    {
        ReleaseResponse refused = run.Service.ReleaseObserve(observe with { By = run.Estate.BuilderId });
        Assert.False(refused.Ok, refused.Message);
        Assert.Contains($"Test Operator ({observe.By})", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"vericairn release observe --version {Version} --provider {observe.Provider} --repository {Repository} --by {observe.By}",
            refused.Message, StringComparison.Ordinal);
    }

    private static (RecordWritten Product, RecordWritten Candidate, ReleaseObserveRequest Observe, ReleaseObservation Live) ObservePublishedProvider(RunEstate run)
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
        ReleaseResponse draft = run.Service.ReleaseObserve(observe with { By = builder });
        Assert.True(draft.Ok, draft.Message);
        RecordWritten candidate = Assert.IsType<RecordWritten>(draft.Candidate);
        RunEstate.Ok(run.Service.NewRecord(new("acceptance", op,
            RunEstate.Json("""{"statement":"Accept the exact candidate.","basis":[],"self":false}"""), $"release:{candidate.Id}:{candidate.Hash}")));
        provider.Publish(Repository, "v" + Version);
        ReleaseObservation live = provider.ObserveRelease(Repository, "v" + Version, Assert.Single(provider.Dispatches).Settings)!;
        return (product, candidate, observe, live);
    }
}
