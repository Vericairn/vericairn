// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

/// <summary>
/// From 0.9.6 (FIX-205), what the operator's own Workbench run on macOS could not read there: which flow revision a run of the starter
/// flow ran, and what settled each of its steps. The Goals workspace now names the flow's id, version and hash, and each done step the
/// result or review that settled it by id and hash, as the run's position gives them; a revised draft leaves the approval unsettled.
/// </summary>
[Collection("workbench")]
public class FlowRevisionSurfaceTests(HeadlessFixture fixture)
{
    [Fact]
    public void GoalsNamesTheFlowRevisionAndTheResultOrReviewThatSettledEachStep()
    {
        using FlowFixture run = Starter();
        string revision = $"Flow {run.Flow.Id}, version {run.Flow.Version}, hash {run.Flow.Hash}";
        Assert.Equal(("vericairn.starter/service-appointment", "1.0.0"), (run.Flow.Id, run.Flow.Version));
        Assert.StartsWith("sha256:", run.Flow.Hash, StringComparison.Ordinal);

        // Before any step is done, the run names its flow revision and no step is settled.
        GoalPresentation view = Read(run);
        Assert.Equal(revision, view.Flow);
        Assert.Equal(["draft", "approve"], view.Steps.Select(s => s.Key));
        Assert.All(view.Steps, s => Assert.Null(s.Settled));

        // The draft is settled by its exact result; the approval is not settled yet.
        RecordEnvelope draft = run.Result(run.Assign("draft", run.Estate.BuilderId), "completed", ("appointment", FlowFixture.Hash('a'), "application/json"));
        view = Read(run);
        Assert.Equal($"Settled by result {draft.Id} at {draft.ComputedHash}.", Step(view, "draft").Settled);
        Assert.Null(Step(view, "approve").Settled);

        // The approval is settled by the review that passed the exact result, and the run is complete.
        run.Assign("approve", run.Estate.OperatorId, inputs: new JsonArray(FlowFixture.PinOf(draft, "appointment")));
        RecordEnvelope review = run.Review(draft);
        view = Read(run);
        Assert.Equal($"Settled by result {draft.Id} at {draft.ComputedHash}.", Step(view, "draft").Settled);
        Assert.Equal($"Settled by review {review.Id} at {review.ComputedHash}.", Step(view, "approve").Settled);
        Assert.Equal(revision + "; the run is complete", view.Flow);

        // A revised draft: the draft is settled by the revision, and the earlier approval settles nothing any more.
        JsonObject body = JsonNode.Parse(draft.Body.GetRawText())!.AsObject();
        body["outputs"] = new JsonArray(new JsonObject { ["name"] = "appointment", ["hash"] = FlowFixture.Hash('b'), ["mediaType"] = "application/json" });
        RecordEnvelope revised = run.Add("result", body, builder: true, subject: draft.Subject, supersedes: draft.Id);
        view = Read(run);
        Assert.Equal($"Settled by result {revised.Id} at {revised.ComputedHash}.", Step(view, "draft").Settled);
        Assert.Null(Step(view, "approve").Settled);
        Assert.Equal(revision, view.Flow);
    }

    [Fact]
    public void AGoalThatIsNotARunNamesNoFlowAndARunNotRunHereSaysWhy()
    {
        using var plain = System.Text.Json.JsonDocument.Parse("""{"status":"active","goal":{"id":"G1","body":{"title":"Write the guide"}}}""");
        using var next = System.Text.Json.JsonDocument.Parse("""{"format":"vericairn.next/1","next":null,"steps":[{"key":"W-1","title":"Order W-1","status":"done"}]}""");
        GoalPresentation view = GoalPresentation.From(plain.RootElement, next.RootElement);
        Assert.Equal(string.Empty, view.Flow);
        Assert.Null(Assert.Single(view.Steps).Settled);

        using var elsewhere = System.Text.Json.JsonDocument.Parse("""
            {"status":"active","goal":{"id":"G2","body":{"title":"Run the flow"}},
             "flow":{"pin":{"id":"example/flow","version":"2.0.0","hash":"sha256:0123"},"available":false,"unavailable":"the flow is not installed here"}}
            """);
        Assert.Equal("Flow example/flow, version 2.0.0, hash sha256:0123; not run here: the flow is not installed here", GoalPresentation.From(elsewhere.RootElement, next.RootElement).Flow);
    }

    [Fact]
    public void EachKindOfDoneStepNamesTheRecordThatSettledIt()
    {
        using var goal = System.Text.Json.JsonDocument.Parse("""
            {"status":"active","goal":{"id":"G3","body":{"title":"Decide and ship"}},
             "flow":{"pin":{"id":"example/flow","version":"1.0.0","hash":"sha256:0123"},"available":true,"complete":false,"steps":[
               {"key":"gate","kind":"decision","state":"done","reasons":["decided: path ship (publish), by Operator, a person at 2026-12-11T10:00:00Z"],
                "result":{"type":"result","id":"R1","hash":"sha256:aaaa"},
                "decision":{"state":"decided","decider":"person","record":{"type":"result","id":"R1","hash":"sha256:aaaa"},"review":{"type":"review","id":"V1","hash":"sha256:bbbb"}}},
               {"key":"publish","kind":"operation","state":"done","reasons":["done"],"result":{"type":"result","id":"R2","hash":"sha256:cccc"}},
               {"key":"watch","kind":"effect","state":"done","reasons":["its done predicates hold"]},
               {"key":"tidy","kind":"effect","state":"done","reasons":["done"]},
               {"key":"later","kind":"work","state":"blocked","reasons":["it waits on publish"],"result":{"type":"result","id":"R3","hash":"sha256:dddd"}}]}}
            """);
        using var next = System.Text.Json.JsonDocument.Parse("""
            {"format":"vericairn.next/1","next":null,"steps":[
              {"key":"gate","title":"Decide","status":"done"},{"key":"publish","title":"Publish","status":"done"},{"key":"watch","title":"Watch","status":"done"},
              {"key":"tidy","title":"Tidy","status":"done"},{"key":"later","title":"Later","status":"blocked"}]}
            """);
        GoalPresentation view = GoalPresentation.From(goal.RootElement, next.RootElement);
        Assert.Equal(
            ["Settled by decision result R1 at sha256:aaaa and review V1 at sha256:bbbb.", "Settled by result R2 at sha256:cccc.", "Settled: its done predicates hold.", null, null],
            view.Steps.Select(s => s.Settled));
    }

    [Fact]
    public async Task TheGoalsPageShowsTheFlowRevisionAndTheRecordsThatSettledTheSteps()
    {
        using FlowFixture run = Starter();
        RecordEnvelope draft = run.Result(run.Assign("draft", run.Estate.BuilderId), "completed", ("appointment", FlowFixture.Hash('a'), "application/json"));
        run.Assign("approve", run.Estate.OperatorId, inputs: new JsonArray(FlowFixture.PinOf(draft, "appointment")));
        RecordEnvelope review = run.Review(draft);

        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-flow-revision-prefs")));
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(run.Estate.Root, cancellationToken: TestContext.Current.CancellationToken));

            // Cmd+Shift+G, as on macOS, opens the Goals workspace on the run, beside Home's summary, which keeps the top third of the center.
            await fixture.UiAsync(async () =>
            {
                window.Focus();
                window.KeyPress(Key.G, RawInputModifiers.Meta | RawInputModifiers.Shift, PhysicalKey.G, null);
                await shell.PendingOperation;
            });
            GoalsWorkspace page = Assert.IsType<GoalsWorkspace>(shell.SelectedDocument);
            Assert.Equal(run.Goal.Id, page.Selected!.Id);
            Assert.True(shell.HomeSelected);
            Assert.True(page.HasFlow);
            Assert.Equal($"Flow {run.Flow.Id}, version {run.Flow.Version}, hash {run.Flow.Hash}; the run is complete", page.Flow);
            Assert.Equal([$"Settled by result {draft.Id} at {draft.ComputedHash}.", $"Settled by review {review.Id} at {review.ComputedHash}."], page.Steps.Select(s => s.Settled));

            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                SelectableTextBlock flow = Assert.Single(Texts(window, page), t => AutomationProperties.GetName(t) == "Flow revision of the run");
                Assert.True(flow.IsEffectivelyVisible);
                Assert.Equal(page.Flow, flow.Text);
                Rect bounds = new Rect(flow.Bounds.Size).TransformToAABB(flow.TransformToVisual(window)!.Value);
                Assert.True(new Rect(window.ClientSize).Inflate(0.5).Contains(bounds), $"the flow revision at {bounds} is outside the window of {window.ClientSize}");

                // Each step, scrolled into view as a reader would, shows what settled it.
                ListBox steps = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<ListBox>(), l => AutomationProperties.GetName(l) == "Steps");
                for (int index = 0; index < page.Steps.Count; index++)
                {
                    steps.ScrollIntoView(index);
                    window.UpdateLayout();
                    Control row = Assert.IsAssignableFrom<Control>(steps.ContainerFromIndex(index));
                    SelectableTextBlock settled = Assert.Single(row.GetVisualDescendants().OfType<SelectableTextBlock>(), t => AutomationProperties.GetName(t) == "What settled this step");
                    Assert.True(settled.IsEffectivelyVisible, page.Steps[index].Key);
                    Assert.Equal(page.Steps[index].Settled, settled.Text);
                }
            });
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    private static FlowFixture Starter() =>
        new(JsonNode.Parse(Assert.Single(StarterFlows.Definitions).Content.GetRawText())!.AsObject(),
            subject: _ => new JsonObject { ["request"] = "SR-0001: Sample Customer asks for a pool cleaning visit at 1 Sample Lane, Exampletown." },
            rolesOf: f => new JsonArray(FlowFixture.Role("scheduler", f.Estate.BuilderId), FlowFixture.Role("approver", f.Estate.OperatorId)));

    private static GoalPresentation Read(FlowFixture run)
    {
        using EstateService service = EstateService.Open(run.Estate.Root);
        return GoalPresentation.From(service.Goal(run.Goal.Id)!.Json, service.GoalNext(run.Goal.Id)!.Json);
    }

    private static StepRow Step(GoalPresentation view, string key) => Assert.Single(view.Steps, s => s.Key == key);

    private static IEnumerable<SelectableTextBlock> Texts(MainWindow window, GoalsWorkspace page) =>
        window.DocumentTabs.GetVisualDescendants().OfType<SelectableTextBlock>().Where(t => ReferenceEquals(t.DataContext, page));
}
