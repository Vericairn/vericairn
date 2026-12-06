// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteInterventionViewTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task TheRunPickerShowsAndAnnouncesOnlyTheRunLabel()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate));
        using var connections = new FakeConnections(estate.Root);

        await fixture.UiAsync(async () =>
        {
            var model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            RemoteInterventionTarget target = Assert.Single(model.InterventionTargets);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                window.Height = 250;
                Expander section = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, "Intervene on a run"));
                section.IsExpanded = true;
                RemotePhoneLayoutTests.Settle(window);
                RemoteComboBox picker = Assert.Single(section.GetVisualDescendants().OfType<RemoteComboBox>());
                Assert.Equal("Run to review", picker.CreateBridgePeer(voiceOver: false).GetName());
                var scroll = view.GetControl<ScrollViewer>("WorkDetailScroll");
                picker.BringIntoView();
                Assert.True(picker.Focus());
                RemotePhoneLayoutTests.Settle(window);
                Vector offset = scroll.Offset;
                Assert.True(offset.Y > 0);
                RemoteInterventionTarget? original = model.InterventionTarget;
                picker.IsDropDownOpen = true;
                RemotePhoneLayoutTests.Settle(window);
                picker.IsDropDownOpen = false;
                RemotePhoneLayoutTests.Settle(window);
                Assert.Same(picker, window.FocusManager!.GetFocusedElement());
                Assert.Equal(offset, scroll.Offset);
                Assert.Same(original, model.InterventionTarget);
                picker.IsDropDownOpen = true;
                RemotePhoneLayoutTests.Settle(window);

                var option = Assert.IsAssignableFrom<ComboBoxItem>(picker.ContainerFromIndex(0));
                Assert.True(option.IsEffectivelyVisible);
                Assert.Equal(target.Label, Assert.Single(option.GetVisualDescendants().OfType<TextBlock>()).Text);
                AutomationPeer optionPeer = ControlAutomationPeer.CreatePeerForElement(option);
                Assert.Equal(target.Label, optionPeer.GetName());
                Assert.IsAssignableFrom<ISelectionItemProvider>(optionPeer.GetProvider<ISelectionItemProvider>()).Select();
                picker.IsDropDownOpen = false;
                RemotePhoneLayoutTests.Settle(window);

                Assert.Equal(target, model.InterventionTarget);
                Assert.Equal(target.Label, Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)).Text);
                AutomationPeer androidPeer = picker.CreateBridgePeer(voiceOver: false);
                var selection = Assert.IsAssignableFrom<ISelectionProvider>(androidPeer.GetProvider<ISelectionProvider>());
                Assert.Equal(target.Label, Assert.Single(selection.GetSelection()).GetName());
                Assert.Equal(target.Label, Assert.IsAssignableFrom<IValueProvider>(androidPeer.GetProvider<IValueProvider>()).Value);
                Assert.Equal("Run to review", androidPeer.GetName());
                Assert.Equal("Run to review", picker.CreateBridgePeer(voiceOver: true).GetName());
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(915, false, false)]
    [InlineData(235, true, false)]
    [InlineData(620, true, true)]
    [InlineData(235, true, true)]
    public async Task OneTouchAfterReviewShowsAndAnnouncesTheObservedPauseOutcome(int height, bool longNames, bool refused)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope goal = RemoteInspectionSeed.Goal(estate);
        RecordEnvelope active = estate.Add("goal-status", estate.OperatorId, """{"status":"active","note":"Activated before the review."}""", goal.Reference);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate), goal);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            await RemoteInspectionSeed.Pair(connections, clock);
            connections.Kept[0] = connections.Kept[0] with
            {
                EstateName = longNames ? string.Concat(Enumerable.Repeat("Long estate\n", 15)) + "Name" : "Test estate",
                PrincipalName = longNames ? string.Concat(Enumerable.Repeat("Long account\n", 8)).TrimEnd() : "Test operator",
            };
            var model = new RemoteViewModel(connections, clock);
            await model.RefreshCommand.ExecuteAsync();
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            model.InterventionTarget = Assert.Single(model.InterventionTargets);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var enteringPresence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishPresence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var announcements = new List<string>();
            Action<string>? previousAnnouncer = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            int signingAttempts = 0;
            int submittedRequests = 0;
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            connections.BeforeInterventionSignature = () =>
            {
                Interlocked.Increment(ref signingAttempts);
                enteringPresence.TrySetResult();
                finishPresence.Task.WaitAsync(TestTiming.HangTimeout, cancellation).GetAwaiter().GetResult();
            };
            connections.DispatchSignedIntervention = submit =>
            {
                Interlocked.Increment(ref submittedRequests);
                return refused
                    ? WriteOutcome.Fail(new("refused",
                        "The runtime refused the reviewed request.\nThe goal remains active.", [
                            new("error", "current-status", "goal-status", "The runtime checked the active goal status against the signed request."),
                            new("error", "review-basis", "goal-status", "The signed request no longer matches the live review basis."),
                            new("error", "fresh-review", "goal-status", "Inspect the active goal and review its current operation before requesting another pause."),
                        ]))
                    : submit();
            };
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.Busy) && !model.Busy && model.Interventions.Count != 0)
                    completed.TrySetResult();
            };
            try
            {
                window.Height = height;
                Expander section = Assert.Single(view.GetVisualDescendants().OfType<Expander>(), expander => Equals(expander.Header, "Intervene on a run"));
                section.IsExpanded = true;
                window.UpdateLayout();

                await model.ReviewPauseCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                RemoteIntervention review = Assert.IsType<RemoteIntervention>(model.Intervention);
                Assert.Contains(active.ComputedHash, review.Review, StringComparison.Ordinal);
                var evidence = view.GetControl<StackPanel>("InterventionEvidence");
                var scroll = view.GetControl<ScrollViewer>("InterventionScroll");
                var estateName = Assert.Single(scroll.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.Text == model.Selected!.Name);
                var runtimeAddress = Assert.Single(scroll.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.Text == model.Selected!.Connection.Address);
                Button action = view.GetControl<Button>("InterventionAction");
                Assert.True(action.IsEffectivelyVisible);
                double evidenceTop = evidence.TranslatePoint(default, scroll)!.Value.Y;
                Assert.True(evidenceTop < estateName.TranslatePoint(default, scroll)!.Value.Y);
                bool needsScroll = evidenceTop + evidence.Bounds.Height > scroll.Viewport.Height;
                Assert.Equal(!needsScroll, action.IsEffectivelyEnabled);
                if (height == 235)
                {
                    Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(),
                        block => block.IsEffectivelyVisible && block.Text?.StartsWith("Scroll through the operation", StringComparison.Ordinal) == true);
                    action.BringIntoView();
                    RemotePhoneLayoutTests.Settle(window);
                    Point disabledPoint = await RequestPointAsync();
                    TapRequest(disabledPoint);
                    var activation = Assert.IsAssignableFrom<IInvokeProvider>(
                        ControlAutomationPeer.CreatePeerForElement(action).GetProvider<IInvokeProvider>());
                    activation.Invoke();
                    Assert.Equal(0, Volatile.Read(ref signingAttempts));
                    Assert.Equal(0, Volatile.Read(ref submittedRequests));
                    Assert.Single(estate.Load().About(goal.Id, "goal-status"));

                    // Jump past the evidence first. Material skipped during a jump cannot enable the request.
                    scroll.ScrollToEnd();
                    window.UpdateLayout();
                    Assert.False(action.IsEffectivelyEnabled);

                    Assert.Equal("Back to Work details", RemotePhoneLayoutTests.Peer(view.GetControl<Button>("BackButton")).GetName());
                    Assert.True(model.NavigateBack());
                    Assert.True(view.GetControl<ScrollViewer>("WorkDetailScroll").IsEffectivelyVisible);
                    await model.ReviewPauseCommand.ExecuteAsync();
                    RemotePhoneLayoutTests.Settle(window);
                    Assert.False(action.IsEffectivelyEnabled);
                    runtimeAddress = Assert.Single(scroll.GetVisualDescendants().OfType<SelectableTextBlock>(),
                        block => block.Text == model.Selected!.Connection.Address);
                }

                if (needsScroll)
                {
                    // Walk through the evidence a partial screen at a time so even material taller than the viewport can be seen.
                    double step = scroll.Viewport.Height / 2;
                    Assert.True(step > 0);
                    bool sawRuntimeAddress = false;
                    for (double offset = 0; offset <= evidenceTop + evidence.Bounds.Height && !action.IsEffectivelyEnabled; offset += step)
                    {
                        scroll.Offset = new Vector(0, offset);
                        window.UpdateLayout();
                        double addressTop = runtimeAddress.TranslatePoint(default, scroll)!.Value.Y;
                        sawRuntimeAddress |= addressTop >= 0 && addressTop + runtimeAddress.Bounds.Height <= scroll.Viewport.Height;
                        if (!refused && !sawRuntimeAddress)
                            Assert.False(action.IsEffectivelyEnabled, "The request became enabled before the acting runtime was visible.");
                    }
                }

                Assert.True(action.IsEffectivelyEnabled);
                action.BringIntoView();
                RemotePhoneLayoutTests.Settle(window);
                Point point = await RequestPointAsync();
                var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
                Assert.Contains(action, hit.GetSelfAndVisualAncestors());
                TapRequest(point);
                await enteringPresence.Task.WaitAsync(TestTiming.HangTimeout, cancellation);
                Assert.Equal(1, Volatile.Read(ref signingAttempts));
                Assert.Equal("Waiting for your presence…", action.Content);
                Assert.False(action.IsEffectivelyEnabled);
                TapRequest(point);

                finishPresence.TrySetResult();
                await completed.Task.WaitAsync(TestTiming.HangTimeout, cancellation);
                Assert.Equal(1, Volatile.Read(ref signingAttempts));
                Assert.Equal(1, Volatile.Read(ref submittedRequests));
                RemoteInterventionReceipt receipt = Assert.Single(model.Interventions);
                Assert.Equal(refused ? "rejected" : "completed", receipt.State);
                RecordEnvelope[] history = estate.Load().About(goal.Id, "goal-status").ToArray();
                Assert.Equal(refused ? 1 : 2, history.Length);
                Assert.Contains(history, status => status.Id == active.Id);
                if (!refused)
                {
                    RecordEnvelope paused = Assert.Single(history, status => status.Body.GetProperty("status").GetString() == "paused");
                    Assert.Equal(receipt.Record, paused.Id);
                }

                RemotePhoneLayoutTests.Settle(window);
                var outcome = view.GetControl<TextBlock>("InterventionOutcome");
                Assert.True(action.IsEffectivelyVisible);
                Assert.False(action.IsEffectivelyEnabled);
                Assert.Equal("Request reviewed action", action.Content);
                var actionRow = Assert.IsAssignableFrom<Panel>(action.GetVisualParent());
                Assert.Same(outcome, actionRow.Children[actionRow.Children.IndexOf(action) + 1]);
                Assert.Equal(receipt.Observation, outcome.Text);
                // The request action stays in view with as much of its outcome as fits below it, even for a long refusal.
                RemotePhoneLayoutTests.AssertInViewport(action, scroll);
                Assert.InRange(outcome.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Viewport.Height - 1);
                if (outcome.TranslatePoint(default, action)!.Value.Y + outcome.Bounds.Height <= scroll.Viewport.Height)
                    RemotePhoneLayoutTests.AssertInViewport(outcome, scroll);
                Assert.Single(announcements, message => message == receipt.Observation);

                async Task<Point> RequestPointAsync()
                {
                    Point center = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), window)!.Value;
                    Assert.True(new Rect(window.ClientSize).Contains(center), $"The request center {center} is outside {window.ClientSize}.");
                    var visual = Assert.IsAssignableFrom<CompositionVisual>(ElementComposition.GetElementVisual(action));
                    await visual.Compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TestTiming.HangTimeout, cancellation);
                    return center;
                }

                void TapRequest(Point point)
                {
                    using IHeadlessTouchPointer contact = window.TouchBegin(point);
                    window.TouchEnd(contact, point);
                }
            }
            finally
            {
                finishPresence.TrySetResult();
                RemoteApp.AnnounceSigningStatus = previousAnnouncer;
                window.Close();
            }
            return true;
        });
    }
}
