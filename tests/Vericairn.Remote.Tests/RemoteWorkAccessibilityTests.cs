// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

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
                TabControl home = view.FindControl<TabControl>("Home")!;
                home.SelectedItem = Assert.Single(home.Items.OfType<TabItem>(), tab => Equals(tab.Header, "Work"));
                window.UpdateLayout();

                var work = Assert.Single(model.Work);
                var assignment = Assert.Single(model.Assignments);
                Assert.Equal($"{work.Key}\n{work.Title}\n{work.StatusLabel}", Name("WorkList"));
                Assert.Equal($"Assignment of {assignment.Key}\n{assignment.Contributor}\n{assignment.State}", Name("AssignmentList"));

                string Name(string listName)
                {
                    ListBox list = view.FindControl<ListBox>(listName)!;
                    var row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>());
                    return ControlAutomationPeer.CreatePeerForElement(row)!.GetName();
                }
            }
            finally { window.Close(); }

            return true;
        });
    }
}
