// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteInterventionViewTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task OneTouchOfTheVisiblePauseRequestStartsSigningAndRecordsOnce()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope goal = RemoteInspectionSeed.Goal(estate);
        RecordEnvelope active = estate.Add("goal-status", estate.OperatorId, """{"status":"active","note":"Activated before the review."}""", goal.Reference);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate), goal);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            model.InterventionTarget = Assert.Single(model.InterventionTargets);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var enteringPresence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishPresence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
                return submit();
            };
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.Busy) && !model.Busy && model.Interventions.Count != 0)
                    completed.TrySetResult();
            };
            try
            {
                window.Height = 620;
                TabControl home = view.FindControl<TabControl>("Home")!;
                home.SelectedItem = Assert.Single(home.Items.OfType<TabItem>(), tab => Equals(tab.Header, "Work"));
                Expander section = Assert.Single(view.GetVisualDescendants().OfType<Expander>(), expander => Equals(expander.Header, "Intervene on a run"));
                section.IsExpanded = true;
                window.UpdateLayout();
                view.FindControl<ScrollViewer>("WorkScroll")!.ScrollToEnd();

                await model.ReviewPauseCommand.ExecuteAsync();
                window.UpdateLayout();
                Assert.Contains(active.ComputedHash, model.Intervention!.Review, StringComparison.Ordinal);

                Button action = Assert.Single(view.GetVisualDescendants().OfType<Button>(), candidate => Equals(candidate.Content, "Request reviewed action"));
                Assert.True(action.IsEffectivelyEnabled);
                Assert.True(action.IsEffectivelyVisible);
                Point point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), window)!.Value;
                Assert.True(new Rect(window.ClientSize).Contains(point), $"The request center {point} is outside {window.ClientSize}.");
                var visual = Assert.IsAssignableFrom<CompositionVisual>(ElementComposition.GetElementVisual(action));
                await visual.Compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TestTiming.HangTimeout, cancellation);
                var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
                Assert.Contains(action, hit.GetSelfAndVisualAncestors());
                TapRequest();
                await enteringPresence.Task.WaitAsync(TestTiming.HangTimeout, cancellation);
                Assert.Equal(1, Volatile.Read(ref signingAttempts));
                Assert.Equal("Waiting for your presence…", action.Content);
                Assert.False(action.IsEffectivelyEnabled);
                TapRequest();

                finishPresence.TrySetResult();
                await completed.Task.WaitAsync(TestTiming.HangTimeout, cancellation);
                Assert.Equal(1, Volatile.Read(ref signingAttempts));
                Assert.Equal(1, Volatile.Read(ref submittedRequests));
                RemoteInterventionReceipt receipt = Assert.Single(model.Interventions);
                Assert.Equal("completed", receipt.State);
                RecordEnvelope[] history = estate.Load().About(goal.Id, "goal-status").ToArray();
                Assert.Equal(2, history.Length);
                Assert.Contains(history, status => status.Id == active.Id);
                RecordEnvelope paused = Assert.Single(history, status => status.Body.GetProperty("status").GetString() == "paused");
                Assert.Equal(receipt.Record, paused.Id);

                void TapRequest()
                {
                    using IHeadlessTouchPointer contact = window.TouchBegin(point);
                    window.TouchEnd(contact, point);
                }
            }
            finally
            {
                finishPresence.TrySetResult();
                window.Close();
            }
            return true;
        });
    }
}
