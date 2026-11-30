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
    [Theory]
    [InlineData(620, false)]
    [InlineData(235, true)]
    public async Task OneTouchAfterTheExactPauseEvidenceEntersViewSignsAndRecordsOnce(int height, bool needsScroll)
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
                EstateName = string.Concat(Enumerable.Repeat("Long estate\n", 15)) + "Name",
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
                window.Height = height;
                TabControl home = view.FindControl<TabControl>("Home")!;
                home.SelectedItem = Assert.Single(home.Items.OfType<TabItem>(), tab => Equals(tab.Header, "Work"));
                Expander section = Assert.Single(view.GetVisualDescendants().OfType<Expander>(), expander => Equals(expander.Header, "Intervene on a run"));
                section.IsExpanded = true;
                window.UpdateLayout();
                view.FindControl<ScrollViewer>("WorkScroll")!.ScrollToEnd();

                await model.ReviewPauseCommand.ExecuteAsync();
                window.UpdateLayout();
                RemoteIntervention review = Assert.IsType<RemoteIntervention>(model.Intervention);
                Assert.Contains(active.ComputedHash, review.Review, StringComparison.Ordinal);
                TextBlock evidence = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == review.Review);
                var scroll = Assert.IsType<ScrollViewer>(evidence.FindAncestorOfType<ScrollViewer>());
                var estateName = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Estate: " + model.Selected!.Name);

                Button action = Assert.Single(view.GetVisualDescendants().OfType<Button>(), candidate => Equals(candidate.Content, "Request reviewed action"));
                Assert.True(action.IsEffectivelyVisible);
                Assert.Equal(needsScroll, !action.IsEffectivelyEnabled);
                double evidenceTop = evidence.TranslatePoint(default, scroll)!.Value.Y;
                Assert.True(evidenceTop < estateName.TranslatePoint(default, scroll)!.Value.Y);
                Assert.Equal(needsScroll, evidenceTop + evidence.Bounds.Height > scroll.Viewport.Height);
                if (needsScroll)
                {
                    Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(),
                        block => block.IsEffectivelyVisible && block.Text?.StartsWith("Scroll through the operation", StringComparison.Ordinal) == true);
                    Point disabledPoint = await RequestPointAsync();
                    TapRequest(disabledPoint);
                    Assert.Equal(0, Volatile.Read(ref signingAttempts));
                    Assert.Equal(0, Volatile.Read(ref submittedRequests));
                    Assert.Single(estate.Load().About(goal.Id, "goal-status"));

                    // Jump past the evidence first. Material skipped during a jump cannot enable the request.
                    scroll.ScrollToEnd();
                    window.UpdateLayout();
                    Assert.False(action.IsEffectivelyEnabled);

                    // Walk through the evidence a partial screen at a time so even material taller than the viewport can be seen.
                    double step = scroll.Viewport.Height / 2;
                    Assert.True(step > 0);
                    for (double offset = 0; offset <= evidenceTop + evidence.Bounds.Height && !action.IsEffectivelyEnabled; offset += step)
                    {
                        scroll.Offset = new Vector(0, offset);
                        window.UpdateLayout();
                    }
                }

                Assert.True(action.IsEffectivelyEnabled);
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
                Assert.Equal("completed", receipt.State);
                RecordEnvelope[] history = estate.Load().About(goal.Id, "goal-status").ToArray();
                Assert.Equal(2, history.Length);
                Assert.Contains(history, status => status.Id == active.Id);
                RecordEnvelope paused = Assert.Single(history, status => status.Body.GetProperty("status").GetString() == "paused");
                Assert.Equal(receipt.Record, paused.Id);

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
                window.Close();
            }
            return true;
        });
    }
}
