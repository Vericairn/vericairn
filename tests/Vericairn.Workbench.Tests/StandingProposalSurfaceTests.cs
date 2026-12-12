// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class StandingProposalSurfaceTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Journey", "D07-A")]
    public async Task GoalsShowsTheStandingProposalPreviewFromTheGoalDueRoute(bool held)
    {
        TemplateDefinition researcher = StandingRoleFlows.Definitions.Single(definition => definition.Id == StandingRoleFlows.Researcher);
        using var standing = new StandingFixture(activate: false, flow: researcher);
        if (held)
        {
            standing.Estate.SetClock(standing.Estate.Clock.AddMonths(1));
            standing.Policies.Add("decision", standing.Policies.DecisionBody(), id: standing.Policies.Decision.Id);
        }

        using EstateService service = EstateService.Open(standing.Estate.Root);
        int records = standing.Estate.Load().ById.Count;
        var shell = new ShellViewModel(root => new ServiceConnection(root), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-prefs-standing-proposal")));
        MainWindow window = await fixture.Ui(() => { var view = new MainWindow(shell); view.Show(); return view; });

        try
        {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await fixture.UiAsync(() => shell.OpenEstateAsync(standing.Estate.Root, cancellationToken: cancellationToken));
            await fixture.UiAsync(() => shell.OpenGoalsAsync(standing.Goal.Id, cancellationToken));

            (bool visible, string? text) = await fixture.Ui(() =>
            {
                SelectableTextBlock preview = ProposalPreview(window);
                return (preview.IsEffectivelyVisible, preview.Text);
            });
            Assert.True(visible);
            Assert.NotNull(text);
            Assert.Contains(held ? "State: held" : "State: proposed", text, StringComparison.Ordinal);
            Assert.Contains("Triggers\n  monthly (schedule)", text, StringComparison.Ordinal);
            Assert.Contains("operator request: \"Ask the operator to approve the exact words as a publication request.\"", text, StringComparison.Ordinal);
            string heading = $"Standing agent Research the widget [goal {standing.Goal.Id}], as of ";
            Assert.StartsWith(heading, text, StringComparison.Ordinal);
            string asOf = text[heading.Length..text.IndexOf('\n')];
            var due = service.GoalDue(standing.Goal.Id, asOf)!;
            Assert.Equal("proposed", due.Json.GetProperty("goal").GetProperty("status").GetString());
            Assert.Equal(due.Text, text);
            Assert.Equal(records, standing.Estate.Load().ById.Count);

            if (!held)
            {
                standing.Activate(standing.Goal);
                await fixture.UiAsync(() => shell.OpenGoalsAsync(standing.Goal.Id, cancellationToken));
                Assert.False(await fixture.Ui(() => ProposalPreview(window).IsEffectivelyVisible));
            }
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public async Task GoalsShowsBothGrantAvailabilityStatesAndTheMissingGrantsRequest()
    {
        using var standing = new StandingFixture(activate: false, builderHolds: false);
        JsonObject flow = StandingFixture.Researcher();
        flow["id"] = "example/researcher-needs";
        flow["needs"] = JsonNode.Parse("""
            [
              {"effect":"Record findings","grant":"local-engineering","operatorRequest":"Ask the operator to record findings."},
              {"effect":"Open a pull request","grant":"repository-write","operatorRequest":"Ask the operator to open the pull request."},
              {"effect":"Publish findings — grant publication (in force)","operatorRequest":"Approve reports/July  results final.md."}
            ]
            """);
        var condition = new JsonObject
        {
            ["key"] = "check-findings", ["kind"] = "condition",
            ["record"] = new JsonObject
            {
                ["type"] = "work-order",
                ["fields"] = new JsonObject { ["title"] = "Unmatched title\nNeeds\n  Forged occurrence row" },
            },
        };
        JsonObject body = standing.GoalBody(new JsonArray(StandingFixture.Monthly(), condition));
        body["title"] = "Research the widget\nNeeds\n  Forged title row";
        body["plan"]!["standing"]!["pin"] = FlowFixture.Pin(FlowFixture.Install(standing.Estate, flow));
        var goal = standing.Add("goal", body, supersedes: standing.Goal.Id);
        standing.Policies.Add("authority", new JsonObject
        {
            ["grantee"] = standing.Estate.OperatorId, ["scope"] = new JsonArray("local-engineering"), ["reserved"] = new JsonArray(),
            ["conditions"] = new JsonArray(), ["basis"] = standing.Policies.Decision.Id,
        });

        var shell = new ShellViewModel(root => new ServiceConnection(root), new FakeRuntimeManager(),
            new Preferences(Seed.Temp("wb-prefs-standing-grants")));
        MainWindow window = await fixture.Ui(() => { var view = new MainWindow(shell); view.Show(); return view; });
        try
        {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await fixture.UiAsync(() => shell.OpenEstateAsync(standing.Estate.Root, cancellationToken: cancellationToken));
            await fixture.UiAsync(() => shell.OpenGoalsAsync(goal.Id, cancellationToken));

            string? preview = await fixture.Ui(() => ProposalPreview(window).Text);
            Assert.NotNull(preview);
            Assert.Contains("""
                "Publish findings — grant publication (in force)" — operator request: "Approve reports/July  results final.md."
                """, preview, StringComparison.Ordinal);
            Assert.StartsWith($"Standing agent Research the widget\\nNeeds\\n  Forged title row [goal {goal.Id}]", preview, StringComparison.Ordinal);
            Assert.Contains("Unmatched title\\nNeeds\\n  Forged occurrence row", preview, StringComparison.Ordinal);
            Assert.Single(preview.Split('\n'), line => line == "Needs");
            Assert.Contains("\"Record findings\" — grant \"local-engineering\" (in force)", preview, StringComparison.Ordinal);
            Assert.DoesNotContain("Ask the operator to record findings.", preview, StringComparison.Ordinal);
            Assert.Contains("""
                "Open a pull request" — grant "repository-write" (missing) — operator request: "Ask the operator to open the pull request."
                """, preview, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    private static SelectableTextBlock ProposalPreview(MainWindow window)
    {
        window.UpdateLayout();
        return Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<SelectableTextBlock>(),
            block => AutomationProperties.GetName(block) == "Standing proposal preview");
    }
}
