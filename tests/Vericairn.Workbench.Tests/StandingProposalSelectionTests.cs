// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class StandingProposalSelectionTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [Trait("Journey", "D07-A")]
    public async Task GoalsLoadsTheLatestSelectionAfterAnEarlierPreviewRead(bool opening, bool returnToFirst, bool refused)
    {
        TemplateDefinition researcher = StandingRoleFlows.Definitions.Single(definition => definition.Id == StandingRoleFlows.Researcher);
        using var standing = new StandingFixture(activate: false, flow: researcher);
        JsonObject order = PolicyFixture.Body(standing.Work);
        order["key"] = "RES-2";
        RecordEnvelope otherWork = standing.Add("work-order", order);
        JsonObject other = standing.GoalBody(subject: "the release notes");
        other["plan"]!["workOrders"] = new JsonArray(otherWork.Id);
        other["title"] = "Research the release notes";
        other["objective"] = "Check what changed in the release notes.";
        RecordEnvelope latest = standing.Add("goal", other);
        int records = standing.Estate.Load().ById.Count;

        using var connection = new DelayedPreviewConnection(standing.Estate.Root, standing.Goal.Id);
        DelayPreview delay = connection.Delay;
        delay.RefuseFirst = refused;
        var shell = new ShellViewModel(_ => connection, new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-standing-selection")));
        MainWindow window = await fixture.Ui(() => { var view = new MainWindow(shell); view.Show(); return view; });

        try
        {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await fixture.UiAsync(async () =>
            {
                await shell.OpenEstateAsync(standing.Estate.Root, cancellationToken: cancellationToken);
                GoalsWorkspace page = Assert.IsType<GoalsWorkspace>(await shell.OpenGoalsAsync(latest.Id, cancellationToken));
                window.UpdateLayout();
                ListBox goals = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<ListBox>(),
                    list => AutomationProperties.GetName(list) == "Goals");
                Task first;
                if (opening)
                {
                    first = shell.OpenGoalsAsync(standing.Goal.Id, cancellationToken);
                }
                else
                {
                    goals.SelectedItem = page.Goals.Single(goal => goal.Id == standing.Goal.Id);
                    first = page.SelectionTask;
                }

                await delay.Entered.Task.WaitAsync(TestTiming.HangTimeout, cancellationToken);
                Assert.False(first.IsCompleted);
                Assert.Equal(standing.Goal.Id, page.Selected?.Id);
                Assert.True(goals.IsEffectivelyEnabled);

                goals.SelectedItem = page.Goals.Single(goal => goal.Id == latest.Id);
                if (returnToFirst)
                {
                    goals.SelectedItem = page.Goals.Single(goal => goal.Id == standing.Goal.Id);
                }

                RecordEnvelope expected = returnToFirst ? standing.Goal : latest;
                Assert.Equal(expected.Id, page.Selected?.Id);
                string pendingHeading = page.Heading;
                delay.Release.TrySetResult();
                await first.WaitAsync(TestTiming.HangTimeout, cancellationToken);
                await page.SelectionTask.WaitAsync(TestTiming.HangTimeout, cancellationToken);

                string expectedTitle = expected.Body.GetProperty("title").GetString()!;
                Assert.StartsWith(expectedTitle, page.Heading, StringComparison.Ordinal);
                Assert.Equal(expected.Body.GetProperty("objective").GetString(), page.Objective);
                Assert.NotNull(page.StandingProposalPreview);
                Assert.StartsWith($"Standing agent {expectedTitle} [goal {expected.Id}]", page.StandingProposalPreview, StringComparison.Ordinal);
                Assert.Empty(pendingHeading);
                Assert.Equal(returnToFirst ? 2 : 1, delay.Reads);
            });
            Assert.Equal(records, standing.Estate.Load().ById.Count);
        }
        finally
        {
            delay.Release.TrySetResult();
            await fixture.Ui(window.Close);
        }
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public async Task GoalsDoesNotShowAReplacementRevisionsNeedsBesideTheEarlierDetails()
    {
        TemplateDefinition researcher = StandingRoleFlows.Definitions.Single(definition => definition.Id == StandingRoleFlows.Researcher);
        using var standing = new StandingFixture(activate: false, flow: researcher);
        const string replacementRequest = "Ask the operator to review the revised findings.";
        JsonObject replacementFlow = StandingFixture.Researcher();
        replacementFlow["id"] = "example/revised-researcher";
        replacementFlow["needs"] = new JsonArray(new JsonObject
        {
            ["effect"] = "Review revised findings", ["operatorRequest"] = replacementRequest,
        });
        TemplateDefinition replacementTemplate = FlowFixture.Install(standing.Estate, replacementFlow);
        using var connection = new DelayedPreviewConnection(standing.Estate.Root, standing.Goal.Id);
        DelayPreview delay = connection.Delay;
        var shell = new ShellViewModel(_ => connection, new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-standing-revision")));
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(standing.Estate.Root, cancellationToken: cancellationToken);
            Task<GoalsWorkspace?> opening = shell.OpenGoalsAsync(standing.Goal.Id, cancellationToken);
            RecordEnvelope replacement;
            try
            {
                await delay.Entered.Task.WaitAsync(TestTiming.HangTimeout, cancellationToken);
                JsonObject body = standing.GoalBody();
                body["title"] = "Research the revised topic";
                body["plan"]!["standing"]!["pin"] = FlowFixture.Pin(replacementTemplate);
                replacement = standing.Add("goal", body, supersedes: standing.Goal.Id);
            }
            finally
            {
                delay.Release.TrySetResult();
            }

            var page = Assert.IsType<GoalsWorkspace>(await opening.WaitAsync(TestTiming.HangTimeout, cancellationToken));
            var due = Assert.IsType<GoalDueResponse>(connection.Api.GoalDue(standing.Goal.Id));
            Assert.Equal(replacement.Id, due.Json.GetProperty("goal").GetProperty("id").GetString());
            Assert.Contains(replacementRequest, due.Text, StringComparison.Ordinal);
            Assert.StartsWith("Research the widget", page.Heading, StringComparison.Ordinal);
            Assert.DoesNotContain(replacementRequest, page.StandingProposalPreview ?? string.Empty, StringComparison.Ordinal);
        });
    }

    private sealed class DelayedPreviewConnection : IEstateConnection
    {
        private readonly EstateService service;

        public DelayedPreviewConnection(string root, string goal)
        {
            Root = root;
            service = EstateService.Open(root);
            Api = DispatchProxy.Create<IEstateApi, DelayPreview>();
            Delay.Target = service;
            Delay.Goal = goal;
        }

        public string Root { get; }
        public IEstateApi Api { get; }
        public DelayPreview Delay => (DelayPreview)Api;
        public string Mode => "daemon";
        public string Where => "test service";
        public void Refresh() { }
        public void Dispose() => service.Dispose();
    }

    public class DelayPreview : FirstLaunchTests.ApiMeter
    {
        public string Goal { get; set; } = string.Empty;
        public bool RefuseFirst { get; set; }
        public int Reads { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IEstateApi.GoalDueAsync) && args![0] is string goal && goal == Goal)
            {
                return ReadAsync(goal, (string?)args[1], (CancellationToken)args[2]!);
            }

            return base.Invoke(targetMethod, args);
        }

        private async Task<GoalDueResponse?> ReadAsync(string goal, string? asOf, CancellationToken cancellationToken)
        {
            bool first = ++Reads == 1;
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            if (first && RefuseFirst) throw new ClientRefusedException("The runtime refused the earlier goal preview.");
            return await Target.GoalDueAsync(goal, asOf, cancellationToken);
        }
    }
}
