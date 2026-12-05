// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed partial class RemoteReviewFeedbackTests
{
    [Theory]
    [InlineData("Home", "failed", "The runtime did not answer this detail read.")]
    [InlineData("Home", "missing", "The runtime did not return this work detail.")]
    [InlineData("Home", "unsupported", "Open this subject in Workbench or the command line.")]
    [InlineData("Attention", "failed", "The runtime did not answer this detail read.")]
    [InlineData("Attention", "missing", "The runtime did not return this work detail.")]
    [InlineData("Attention", "unsupported", "Open this subject in Workbench or the command line.")]
    public async Task UnavailableWorkSubjectShowsFeedbackAtItsExactOpener(string origin, string read, string expected)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope order = estate.Load().Current("work-order").Single();
        estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready for acceptance."}""", order.Reference);
        using var connections = new FakeConnections(estate.Root);
        AttentionResponse attention = connections.Service.AttentionGet(estate.OperatorId);
        AttentionNotice notice = Assert.Single(attention.Items, item => item.SubjectId == order.Id) with { Target = null };
        if (read == "missing") notice = notice with { SubjectId = "MISSING-WORK" };
        if (read == "unsupported") notice = notice with { SubjectType = "record" };
        connections.NotificationAttention = attention with
        {
            Items = origin == "Home" ? [notice] :
                [.. Enumerable.Range(1, 4).Select(index => notice with { SubjectId = $"earlier-notice-{index}" }), notice],
        };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            if (origin == "Attention") model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcement = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = message =>
            {
                if (message.StartsWith(expected, StringComparison.Ordinal)) announcement.TrySetResult(message);
            };
            try
            {
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                window.Width = 393;
                window.Height = 420;
                Settle(window);
                var scroll = view.GetControl<ScrollViewer>(origin + "Scroll");
                Button Opener() => Assert.Single(scroll.GetVisualDescendants().OfType<Button>(), button =>
                    Equals(button.Content, "Open subject") && button.CommandParameter is AttentionItem item && item.Notice?.Key == notice.Key);
                Button opener = Opener();
                Assert.True(opener.Focus());
                opener.BringIntoView();
                Settle(window);
                Assert.True(scroll.Offset.Y > 0);
                AssertInViewport(opener, scroll);
                if (read == "failed")
                    connections.BeforeApiCall = operation =>
                    {
                        if (operation == nameof(IEstateApi.ObserveAsync)) throw new HttpRequestException("Work detail read failed.");
                    };

                opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string message = await announcement.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(window);

                Assert.True(scroll.IsEffectivelyVisible);
                Assert.False(model.HasWorkDetail);
                Assert.Null(model.Decision);
                Assert.Equal(0, connections.SignedWrites);
                var outcome = Assert.Single(scroll.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == message);
                Assert.Equal(origin + "SubjectOpenActionOutcome", outcome.Name);
                Assert.Equal(notice.Key, model.AttentionOpenFailure?.NoticeKey);
                Assert.Equal(notice.Revision, model.AttentionOpenFailure?.Revision);
                Button restored = Opener();
                Assert.Same(restored, window.FocusManager!.GetFocusedElement());
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(outcome));
                AssertInViewport(restored, scroll);
                double top = outcome.TranslatePoint(default, scroll)!.Value.Y;
                Assert.InRange(top, 0, scroll.Viewport.Height - 1);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                window.Close();
            }
        });
    }
}
