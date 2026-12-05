// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteActionButtonAccessibilityTests(HeadlessFixture fixture)
{
    private static readonly string[] DecisionActionsWithHelp = ["SignDecision", "RefreshDecisionAction", "ReconcileDecisionAction"];

    [Fact]
    public async Task ActionsExposeTalkBacksNativeButtonAndKeepTheInvocationProvider()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        var subject = RemoteDecisionSeed.Ask(estate);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, subject);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                Button[] actions = view.GetVisualDescendants().OfType<Button>()
                    .Where(button => button is RemoteActionButton || button.GetType() == typeof(Button))
                    .ToArray();
                Assert.NotEmpty(actions);
                Assert.All(actions, button =>
                {
                    var peer = Peer(button);
                    Assert.Equal("android.widget.Button", peer.GetClassName());
                    Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
                    Assert.IsAssignableFrom<IInvokeProvider>(peer.GetProvider<IInvokeProvider>());
                });

                foreach (string controlName in DecisionActionsWithHelp)
                {
                    var action = view.GetControl<RemoteActionButton>(controlName);
                    string? hint = AutomationProperties.GetHelpText(action);
                    Assert.False(string.IsNullOrWhiteSpace(hint));
                    var talkBack = Peer(action);
                    Assert.Equal($"{talkBack.GetName()}. {hint}", talkBack.GetHelpText());
                }
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheHandoffActionNotifiesTheBridgeWhenItsVisibleLabelChanges()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root) { LoseDesktopHandoffResponse = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            await model.ComposeWorkHandoffCommand.ExecuteAsync();
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                var form = view.GetControl<ScrollViewer>("HandoffFormScroll");
                var action = Assert.Single(form.GetVisualDescendants().OfType<RemoteActionButton>(),
                    button => Equals(button.Content, "Prepare for Workbench"));
                var peer = Peer(action);
                Assert.Equal("Prepare for Workbench", peer.GetName());
                List<(object? Old, object? New)> names = [];
                peer.PropertyChanged += (_, change) =>
                {
                    if (change.Property == AutomationElementIdentifiers.NameProperty)
                        names.Add((change.OldValue, change.NewValue));
                };

                await model.PrepareHandoffCommand.ExecuteAsync();
                Settle(window);
                Assert.Equal("Check original preparation", action.Content);
                Assert.Equal(action.Content, peer.GetName());
                Assert.Equal(("Prepare for Workbench", "Check original preparation"), Assert.Single(names));
                return true;
            }
            finally { window.Close(); }
        });
    }
}
