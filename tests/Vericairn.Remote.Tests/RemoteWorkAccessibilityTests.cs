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
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ChildActionsDistinguishRowsEvenWithIdenticalDescriptions(bool workOrders, bool identical)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var original = Assert.Single(estate.Load().Current("work-order"));
        var assignment = RemoteInspectionSeed.Assign(estate);
        var duplicate = estate.Add("work-order", estate.OperatorId, original.Body.GetRawText());
        var secondBrief = JsonNode.Parse(assignment.Body.GetRawText())!.AsObject();
        if (!identical)
        {
            estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready for acceptance."}""", duplicate.Reference);
            secondBrief["contributor"] = estate.OperatorId;
        }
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
                IEnumerable<string> descriptions = workOrders
                    ? model.Work.Select(work => $"Open work {work.Key}: {work.Title}, {work.StatusLabel}")
                    : model.Assignments.Select(item => $"Open assignment of {item.Key}: {item.Contributor}, {item.State}");
                string[] names = DistinctActionNames(workOrders ? "WorkList" : "AssignmentList",
                    workOrders ? "Open work" : "Open assignment");
                if (identical)
                {
                    string description = Assert.Single(descriptions.Distinct(StringComparer.Ordinal));
                    Assert.Equal([$"{description}, matching row 1 of 2", $"{description}, matching row 2 of 2"], names);
                }
                else Assert.Equal(descriptions, names);
                return true;
            }
            finally { window.Close(); }

            string[] DistinctActionNames(string listName, string action)
            {
                var list = view.GetControl<ListBox>(listName);
                var peers = list.GetVisualDescendants().OfType<Button>()
                    .Where(button => Equals(button.Content, action)).Select(RemotePhoneLayoutTests.Peer).ToArray();
                Assert.Equal(2, peers.Select(peer => peer.GetAutomationId()).Distinct(StringComparer.Ordinal).Count());
                return peers.Select(peer => peer.GetName()).ToArray();
            }
        });
    }
}
