// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Threading.Channels;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Identity;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteNotificationRouteTests(HeadlessFixture fixture)
{
    private const string At = "2026-11-23T00:00:00Z";
    private static readonly string EventKey = "sha256:" + new string('a', 64);

    public static TheoryData<string, string, string?, bool> PhoneRoutes()
    {
        var routes = new TheoryData<string, string, string?, bool>();
        foreach (bool other in new[] { false, true })
        {
            string[] checkedKinds = EventVocabulary.Kinds.Where(kind => kind != "due").ToArray();
            for (int i = 0; i < checkedKinds.Length; i++)
                routes.Add(checkedKinds[i], EventVocabulary.Categories[i % EventVocabulary.Categories.Length], null, other);
            routes.Add("due", "information", "reminder-opening", other);
            routes.Add("due", "blocked", "reminder-missed", other);
        }
        return routes;
    }

    [Theory]
    [MemberData(nameof(PhoneRoutes))]
    public Task PhoneTapOpensCheckedRecipientAtAttentionTop(string kind, string category, string? reminder, bool other) =>
        OpenFromDecisionAsync(category, reminder, other, "current", kind);

    [Theory]
    [InlineData("stale", false)]
    [InlineData("stale", true)]
    [InlineData("missing", false)]
    [InlineData("wrong-recipient", true)]
    [InlineData("refused", false)]
    public Task UnavailablePhoneTapShowsTheRecipientCurrentnessExplanation(string outcome, bool other) =>
        OpenFromDecisionAsync("decision-needed", null, other, outcome);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NativeTapReplacesAnExactApprovalWaitingForConfirmation(bool other, bool stale)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = RemoteCutReviewSeed.Render,
        };
        var clock = new InspectionClock();
        connections.Service.WorkerOptions = connections.Service.WorkerOptions with { Clock = clock };
        RuntimeConnection first = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        RuntimeConnection recipient = other ? first with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId } : first;
        if (other) connections.Kept.Add(recipient);
        connections.SaveNotificationPreferences(recipient, new("Private", ["decision-needed"]));
        var tap = new RemoteNotificationTap(EventKey, Guid.NewGuid().ToString("N"));
        connections.RememberPhoneNotification(recipient, tap, []);
        connections.EventToRetrieve = new(EventVocabulary.Format, EventKey, "cursor", "ask", "raised", At,
            new(ask.Type, ask.Id, stale ? "sha256:" + new string('b', 64) : ask.ComputedHash), [], recipient.Principal, "decision-needed");
        int presenceRequests = 0;
        connections.BeforePresenceSignature = () => Interlocked.Increment(ref presenceRequests);

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, clock);
            await model.RefreshCommand.ExecuteAsync();
            RemoteApp.TrackPhoneModel(model);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action<Control>? previousFocus = RemoteApp.FocusAccessibilityElement;
            Control? focus = null;
            RemoteApp.FocusAccessibilityElement = control => focus = control;
            try
            {
                window.Width = 393;
                window.Height = 300;
                model.SelectedArea = RemoteViewModel.AttentionArea;
                await RemoteDecisionSeed.Open(model, ask);
                const string draft = "Keep the draft behind the exact approval.";
                RemoteDecisionSeed.Ready(model, draft);
                var sign = view.GetControl<Button>("SignDecision");
                sign.BringIntoView();
                Settle(window);
                Assert.True(sign.IsEffectivelyEnabled, model.DecisionEligibility);
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(sign)).Invoke();
                Settle(window);
                await ReachedAsync(model, () => model.HasCutReview || !model.Busy);
                Assert.True(model.HasCutReview, model.DecisionMessage);
                Settle(window);
                var cut = view.GetControl<ScrollViewer>("CutReviewScroll");
                Assert.True(cut.IsEffectivelyVisible);
                Assert.True(model.Busy);

                RemoteApp.OpenNotification(tap with { Id = Guid.NewGuid().ToString("N") });
                Settle(window);
                Assert.True(cut.IsEffectivelyVisible);
                Assert.Same(view.GetControl<TextBlock>("CutReviewHeading"), focus);
                Assert.Empty(connections.NotificationReads);

                RemoteApp.OpenNotification(tap);
                Settle(window);
                Assert.False(model.HasCutReview);
                await ReachedAsync(model, () => model.NotificationOpenMessage.Length > 0 && !model.Busy);
                Settle(window);

                Assert.Equal(recipient.Id, Assert.Single(connections.NotificationReads));
                Assert.Equal(recipient.Id, model.Selected!.Connection.Id);
                Assert.False(cut.IsEffectivelyVisible);
                var attention = view.GetControl<ScrollViewer>("AttentionScroll");
                Assert.True(attention.IsEffectivelyVisible);
                Assert.Equal(0, attention.Offset.Y);
                Assert.Same(attention.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Attention"), focus);
                Assert.Contains(stale ? "earlier or unavailable" : "retrieved under current access", model.NotificationOpenMessage);
                Assert.Contains(connections.LoadDecisions(first), decision => decision.Statement == draft);
                Assert.Equal(0, Volatile.Read(ref presenceRequests));
                Assert.Equal(0, connections.SignedWrites);
                Assert.True(Back(window));
                Settle(window);
                Assert.True(view.GetControl<ScrollViewer>("HomeScroll").IsEffectivelyVisible);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previousFocus;
                model.CancelCutReview();
                model.Selected = null;
                window.Close();
            }
        });
    }

    private async Task OpenFromDecisionAsync(string category, string? reminder, bool other, string outcome, string kind = "ask")
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection first = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        RuntimeConnection recipient = other ? first with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId } : first;
        if (other) connections.Kept.Add(recipient);
        connections.SaveNotificationPreferences(recipient, new("Private", [category]));
        var tap = new RemoteNotificationTap(EventKey, Guid.NewGuid().ToString("N"));
        connections.RememberPhoneNotification(recipient, tap, []);

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new InspectionClock());
            await model.RefreshCommand.ExecuteAsync();
            model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Control? focus = null;
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = control => focus = control;
            try
            {
                window.Height = 280;
                Settle(window);
                view.GetControl<ScrollViewer>("AttentionScroll").Offset = new(0, 100);
                await RemoteDecisionSeed.Open(model, ask);
                model.DecisionStatement = "Keep the earlier draft.";
                Assert.True(view.GetControl<ScrollViewer>("DecisionScroll").IsEffectivelyVisible);
                var currentNotice = new AttentionNotice(category, "Current recipient's item", "Current reason", "open", At,
                    "Check current state", "ask", ask.Id, ask.ComputedHash);
                if (reminder is not null)
                    currentNotice = currentNotice with { Reminder = new("window", reminder, At, At, "Etc/UTC", At, EventKey, true, []) };
                connections.NotificationAttention = new(recipient.Principal, At, [currentNotice]);
                var notice = new EventEnvelope(EventVocabulary.Format, EventKey, "cursor", kind, "raised", At,
                    new(ask.Type, ask.Id, ask.ComputedHash), [], recipient.Principal, category);
                connections.EventToRetrieve = outcome switch
                {
                    "stale" => notice with { Subject = notice.Subject with { Hash = "sha256:" + new string('b', 64) } },
                    "missing" => null,
                    "wrong-recipient" => notice with { To = first.Principal },
                    _ => notice,
                };
                if (outcome == "refused") connections.BeforeApiCall = call =>
                {
                    if (call == nameof(IEstateApi.EventGetAsync)) throw new HttpRequestException("Test event read failed.");
                };

                await model.OpenPhoneNotificationAsync(tap);
                Settle(window);
                if (outcome == "refused") Assert.Empty(connections.NotificationReads);
                else Assert.Equal(recipient.Id, Assert.Single(connections.NotificationReads));
                Assert.Equal(recipient.Id, model.Selected!.Connection.Id);
                Assert.False(view.GetControl<ScrollViewer>("DecisionScroll").IsEffectivelyVisible);
                var attention = view.GetControl<ScrollViewer>("AttentionScroll");
                Assert.True(attention.IsEffectivelyVisible);
                Assert.Equal(0, attention.Offset.Y);
                Assert.Same(attention.GetVisualDescendants().OfType<TextBlock>().First(item => item.Text == "Attention"), focus);
                string expected = outcome switch
                {
                    "current" => "Event retrieved under current access.",
                    "stale" => "This notice refers to an earlier or unavailable observation. Refresh Attention for current state.",
                    "refused" => "The notice could not be checked. Refresh this estate before relying on it.",
                    _ => "This notice is no longer available. Refresh Attention for current state.",
                };
                Assert.Equal(expected, model.NotificationOpenMessage);
                Assert.Contains(attention.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == expected);
                if (outcome == "current") Assert.Contains(model.Attention, item => item.Notice?.Why == currentNotice.Why);
                Assert.Contains(connections.LoadDecisions(first), draft => draft.Statement == "Keep the earlier draft.");
                Assert.True(Back(window));
                Settle(window);
                Assert.True(view.GetControl<ScrollViewer>("HomeScroll").IsEffectivelyVisible);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ATapForAnAccountWithNoCategoriesNeverClosesAnExactApproval()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = RemoteCutReviewSeed.Render,
        };
        var clock = new InspectionClock();
        connections.Service.WorkerOptions = connections.Service.WorkerOptions with { Clock = clock };
        RuntimeConnection first = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        RuntimeConnection legacy = first with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId };
        connections.Kept.Add(legacy);
        connections.SaveNotificationPreferences(legacy, new("Private", []));
        var tap = new RemoteNotificationTap(EventKey, Guid.NewGuid().ToString("N"));
        connections.RememberPhoneNotification(legacy, tap, []);
        connections.EventToRetrieve = new(EventVocabulary.Format, EventKey, "cursor", "ask", "raised", At,
            new(ask.Type, ask.Id, ask.ComputedHash), [], legacy.Principal, "decision-needed");

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, clock);
            await model.RefreshCommand.ExecuteAsync();
            RemoteApp.TrackPhoneModel(model);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = RemoteViewModel.AttentionArea;
                await RemoteDecisionSeed.Open(model, ask);
                RemoteDecisionSeed.Ready(model, "Keep the exact approval open.");
                Task signing = model.SubmitDecisionCommand.ExecuteAsync();
                await ReachedAsync(model, () => model.HasCutReview || !model.Busy);
                Assert.True(model.HasCutReview, model.DecisionMessage);

                RemoteApp.OpenNotification(tap);
                Settle(window);
                Assert.True(model.HasCutReview);
                Assert.True(view.GetControl<ScrollViewer>("CutReviewScroll").IsEffectivelyVisible);
                Assert.Equal(first.Id, model.Selected!.Connection.Id);

                await model.CancelCutReviewCommand.ExecuteAsync();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(window);
                Assert.Empty(connections.NotificationReads);
                Assert.Equal(first.Id, model.Selected!.Connection.Id);
                Assert.True(view.GetControl<ScrollViewer>("DecisionScroll").IsEffectivelyVisible);
                return true;
            }
            finally
            {
                model.CancelCutReview();
                model.Selected = null;
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("invalid-id")]
    [InlineData("unrecognized")]
    [InlineData("other-account-off")]
    [InlineData("other-account-no-categories")]
    [InlineData("selected-account-no-categories")]
    public async Task IgnoredPhoneTapKeepsTheExistingScreenAndFocus(string ignored)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        RuntimeConnection other = account with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId };
        connections.Kept.Add(other);
        // An earlier client could save Private with no categories, which delivers nothing.
        connections.SaveNotificationPreferences(account, new("Private", ignored == "selected-account-no-categories" ? [] : ["decision-needed"]));
        if (ignored == "other-account-no-categories") connections.SaveNotificationPreferences(other, new("Private", []));
        var tap = new RemoteNotificationTap(EventKey, Guid.NewGuid().ToString("N"));
        if (ignored is "other-account-off" or "other-account-no-categories") connections.RememberPhoneNotification(other, tap, []);
        if (ignored == "selected-account-no-categories") connections.RememberPhoneNotification(account, tap, []);
        if (ignored == "invalid-id")
        {
            tap = tap with { Id = "invalid" };
            connections.RememberPhoneNotification(account, tap, []);
        }
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new InspectionClock());
            await model.RefreshCommand.ExecuteAsync();
            model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await RemoteDecisionSeed.Open(model, ask);
                Settle(window);
                var decision = view.GetControl<ScrollViewer>("DecisionScroll");
                decision.Offset = new(0, 200);
                double offset = decision.Offset.Y;
                Assert.True(offset > 0);
                var focus = window.FocusManager!.GetFocusedElement();
                await model.OpenPhoneNotificationAsync(tap);
                Settle(window);
                Assert.Empty(connections.NotificationReads);
                Assert.Equal(account.Id, model.Selected!.Connection.Id);
                Assert.True(decision.IsEffectivelyVisible);
                Assert.Same(focus, window.FocusManager.GetFocusedElement());
                Assert.Equal(offset, decision.Offset.Y);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(RemoteViewModel.HomeArea, null)]
    [InlineData(RemoteViewModel.AttentionArea, null)]
    [InlineData(RemoteViewModel.HomeArea, "Open subject")]
    [InlineData(RemoteViewModel.AttentionArea, "Open retained draft or submission")]
    public async Task OpenNoticeFromPreferencesReturnsToTheActionAndItsScroll(int origin, string? reviewAction)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope? ask = reviewAction is null ? null : RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["information"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        var notice = new EventEnvelope(EventVocabulary.Format, EventKey, "cursor", "attention", "raised", At,
            new("observation", "subject"), [], account.Principal, "information");
        connections.EventToRetrieve = notice;

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new InspectionClock(), presenter: new TestPresenter());
            await model.RefreshCommand.ExecuteAsync();
            if (reviewAction == "Open retained draft or submission")
            {
                await RemoteDecisionSeed.Open(model, ask!);
                model.DecisionStatement = "Keep the retained checked-Attention draft.";
                await model.CloseDecisionCommand.ExecuteAsync();
                model.SelectedDraft = Assert.Single(model.DecisionDrafts);
            }
            await arrivals.Writer.WriteAsync(new(notice.Cursor, notice));
            await ReachedAsync(model, () => model.Notifications.Count == 1);
            model.SelectedArea = origin;
            model.SelectedArea = RemoteViewModel.PreferencesArea;
            model.SelectedNotification = Assert.Single(model.Notifications);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Control? focus = null;
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            RemoteApp.FocusAccessibilityElement = control => focus = control;
            try
            {
                window.Height = 280;
                Settle(window);
                var preferences = view.GetControl<ScrollViewer>("PreferencesScroll");
                Button open = Assert.Single(preferences.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Open notice"));
                open.BringIntoView();
                Settle(window);
                double offset = preferences.Offset.Y;
                Assert.True(offset > 0);
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(open)).Invoke();
                await ReachedAsync(model, () => model.IsAttentionArea && !model.Busy);
                Settle(window);
                var attention = view.GetControl<ScrollViewer>("AttentionScroll");
                Assert.True(attention.IsEffectivelyVisible);
                Assert.Equal(0, attention.Offset.Y);
                Assert.Same(attention.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Attention"), focus);
                var back = view.GetControl<Button>("BackButton");
                if (reviewAction is not null)
                {
                    Button SubjectAction() => Assert.Single(attention.GetVisualDescendants().OfType<Button>(), button =>
                        button.IsEffectivelyVisible && Equals(button.Content, reviewAction) &&
                        (reviewAction != "Open subject" || button.CommandParameter is Vericairn.Presentation.AttentionItem item && item.SubjectId == ask!.Id));
                    Button review = SubjectAction();
                    review.BringIntoView();
                    Settle(window);
                    double attentionOffset = attention.Offset.Y;
                    Assert.True(attentionOffset > 0);
                    Assert.IsAssignableFrom<IInvokeProvider>(Peer(review)).Invoke();
                    await ReachedAsync(model, () => model.HasDecisionReview && !model.Busy);
                    Settle(window);
                    Assert.Equal(ask!.Id, model.Decision!.Review.Subject.Id);
                    Assert.Equal("Back to Attention", Peer(back).GetName());
                    Assert.True(Back(window));
                    Settle(window);
                    Assert.True(attention.IsEffectivelyVisible);
                    Assert.Same(SubjectAction(), focus);
                    Assert.InRange(attention.Offset.Y, attentionOffset - 1, attentionOffset + 1);
                }
                Assert.Equal("Back to Preferences", Peer(back).GetName());
                await RemoteDrawerTests.Tap(window, back);
                Settle(window);
                Assert.True(preferences.IsEffectivelyVisible);
                Assert.Same(open, focus);
                Assert.Same(open, window.FocusManager!.GetFocusedElement());
                Assert.InRange(preferences.Offset.Y, offset - 1, offset + 1);
                Assert.True(Back(window));
                Assert.Equal(origin, model.SelectedArea);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                model.Selected = null;
                window.Close();
            }
        });
    }

    private static bool Back(Window window)
    {
        var request = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        window.RaiseEvent(request);
        return request.Handled;
    }

    private static async Task ReachedAsync(RemoteViewModel model, Func<bool> reached)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (reached()) completion.TrySetResult();
        }
        model.PropertyChanged += Observe;
        try
        {
            if (!reached()) await completion.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        }
        finally { model.PropertyChanged -= Observe; }
    }

    private sealed class TestPresenter : IRemoteNotificationPresenter
    {
        public void RequestPermission() { }
        public void Show(RemoteNotificationTap tap) { }
        public void Clear() { }
    }
}
