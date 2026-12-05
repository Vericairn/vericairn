// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteWorkAccessibilityTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task WorkAndAssignmentSelectorsSpeakTheRenderedRows()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 1;
                window.UpdateLayout();

                var work = Assert.Single(model.Work);
                var assignment = Assert.Single(model.Assignments);
                Assert.Equal($"{work.Key}\n{work.Title}\n{work.StatusLabel}", Name("WorkList"));
                Assert.Equal($"Assignment of {assignment.Key}\n{assignment.Contributor}\n{assignment.State}", Name("AssignmentList"));

                string Name(string listName)
                {
                    ListBox list = view.FindControl<ListBox>(listName)!;
                    var row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>());
                    AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(row)!;
                    Assert.Equal(AutomationControlType.ListItem, peer.GetAutomationControlType());
                    return peer.GetName();
                }
            }
            finally { window.Close(); }

            return true;
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChildActionsDistinguishWorkStatesAndAssignmentContributors(bool workOrders)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var original = Assert.Single(estate.Load().Current("work-order"));
        var assignment = RemoteInspectionSeed.Assign(estate);
        var duplicate = estate.Add("work-order", estate.OperatorId, original.Body.GetRawText());
        estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready for acceptance."}""", duplicate.Reference);
        var secondBrief = JsonNode.Parse(assignment.Body.GetRawText())!.AsObject();
        secondBrief["contributor"] = estate.OperatorId;
        estate.Add("assignment", estate.OperatorId, secondBrief.ToJsonString(), original.Reference);

        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 1;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemotePhoneLayoutTests.Settle(window);
                Assert.Equal(2, model.Work.Count);
                Assert.Equal(2, model.Assignments.Count);
                if (workOrders)
                    Assert.Equal(model.Work.Select(work => $"Open work {work.Key}: {work.Title}, {work.StatusLabel}"),
                        DistinctActionNames("WorkList", "Open work"));
                else
                    Assert.Equal(model.Assignments.Select(item => $"Open assignment of {item.Key}: {item.Contributor}, {item.State}"),
                        DistinctActionNames("AssignmentList", "Open assignment"));
                return true;
            }
            finally { window.Close(); }

            string[] DistinctActionNames(string listName, string action)
            {
                var list = view.GetControl<ListBox>(listName);
                string[] names = list.GetVisualDescendants().OfType<Button>()
                    .Where(button => Equals(button.Content, action))
                    .Select(button => RemotePhoneLayoutTests.Peer(button).GetName()).ToArray();
                Assert.Equal(2, names.Distinct(StringComparer.Ordinal).Count());
                return names;
            }
        });
    }
}
