// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Presentation;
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

    [Fact]
    public async Task CanonicallyEquivalentWorkTitlesKeepDistinctActionNames()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        // The same key and state, with composed and decomposed spellings of one title.
        foreach (string title in new[] { "Caf\u00e9 check", "Cafe\u0301 check" })
            estate.Add("work-order", estate.OperatorId, $$"""{"key":"REMOTE-CAFE","kind":"ordinary","title":"{{title}}","intent":"Check the cafe.","scope":["tests"],"exitQuestion":"Checked?","inputs":[],"deliverables":["evidence"]}""");
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.WorkArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                RemotePhoneLayoutTests.Settle(window);
                Assert.Equal(2, model.Work.Count(work => work.Key == "REMOTE-CAFE"));
                var peers = view.GetControl<ListBox>("WorkList").GetVisualDescendants().OfType<Button>()
                    .Where(button => Equals(button.Content, "Open work") && button.CommandParameter is WorkOrderRow { Key: "REMOTE-CAFE" })
                    .Select(RemotePhoneLayoutTests.Peer).ToArray();
                Assert.Equal(2, peers.Select(peer => peer.GetAutomationId()).Distinct(StringComparer.Ordinal).Count());
                string[] names = peers.Select(peer => peer.GetName()).ToArray();
                Assert.EndsWith(", matching row 1 of 2", names[0], StringComparison.Ordinal);
                Assert.EndsWith(", matching row 2 of 2", names[1], StringComparison.Ordinal);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CanonicallyEquivalentAssignmentDescriptionsKeepDistinctActionNames()
    {
        AssignmentItem composed = new("REMOTE-CAFE", "Zo\u00eb", "assigned") { Id = "first" };
        AssignmentItem decomposed = new("REMOTE-CAFE", "Zoe\u0308", "assigned") { Id = "second" };
        AssignmentItem[] rows = [composed, decomposed];
        string?[] names = rows.Select(row => (string?)RemoteWorkActionNames.Name.Convert([row, rows], typeof(string), null,
            System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.EndsWith(", matching row 1 of 2", names[0], StringComparison.Ordinal);
        Assert.EndsWith(", matching row 2 of 2", names[1], StringComparison.Ordinal);
    }
}
