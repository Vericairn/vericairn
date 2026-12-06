// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteNotificationsTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task EnabledCategoriesPostForegroundAlertsAndResumeAtTheSavedCheckpoint()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        var presenter = new TestPresenter();
        var subscriptions = Channel.CreateUnbounded<(string? After, CancellationToken Token)>();
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, after, categories, token) =>
        {
            Assert.Equal(["decision-needed", "incident"], categories);
            subscriptions.Writer.TryWrite((after, token));
            return arrivals.Reader.ReadAllAsync(token);
        };
        TimeSpan timeout = TimeSpan.FromSeconds(5);

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, presenter: presenter);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                await OpenNotificationPreferencesAsync(window, view);
                CheckBox enable = NotificationCheckbox(view, "Enable notifications");
                Button save = SavePreferencesButton(view);
                Assert.False(enable.IsChecked);
                Assert.Equal("Notifications are off for this account.", model.NotificationMessage);
                Assert.Contains((false, EventVocabulary.Categories.Length), presenter.PreferenceDiagnostics);
                Assert.False(subscriptions.Reader.TryRead(out _));
                Assert.False(presenter.StreamDiagnostics.Reader.TryRead(out _));

                foreach (string category in EventVocabulary.Categories.Except(["decision-needed", "incident"], StringComparer.Ordinal))
                    await TapControlAsync(window, NotificationCheckbox(view, category));
                await TapControlAsync(window, save);
                Assert.False(enable.IsChecked);
                Assert.Equal("Off", connections.NotificationPreferences[phone.Id].Privacy);
                Assert.Equal(["decision-needed", "incident"], connections.NotificationPreferences[phone.Id].Categories);
                Assert.False(subscriptions.Reader.TryRead(out _));
                Assert.Equal(0, presenter.Requests);

                await TapControlAsync(window, enable);
                Assert.True(enable.IsChecked);
                await TapControlAsync(window, save);
                var first = await subscriptions.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                Assert.Equal((true, 2), presenter.PreferenceDiagnostics[^1]);
                Assert.Equal((RemoteNotificationStreamState.Connecting, null), await NextDiagnostic());
                await arrivals.Writer.WriteAsync(new("opening-checkpoint"));
                Assert.Equal((RemoteNotificationStreamState.Connected, null), await NextDiagnostic());

                await arrivals.Writer.WriteAsync(new("opening-checkpoint", Notice("attention", "incident") with { To = estate.BuilderId }));
                await arrivals.Writer.WriteAsync(new("ask-checkpoint", Notice("ask", "decision-needed")));
                Assert.Equal((RemoteNotificationStreamState.EventReceived, "decision-needed"), await NextDiagnostic());
                Assert.Equal("ask", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(timeout));

                model.SetNotificationForeground(false);
                Assert.True(first.Token.IsCancellationRequested);
                Assert.Equal((RemoteNotificationStreamState.Stopped, null), await NextDiagnostic());
                Assert.Equal("ask", presenter.Latest);
                model.SetNotificationForeground(true);
                var reopened = await subscriptions.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                Assert.Equal("ask-checkpoint", reopened.After);
                Assert.False(reopened.Token.IsCancellationRequested);
                Assert.Equal((RemoteNotificationStreamState.Connecting, null), await NextDiagnostic());

                await arrivals.Writer.WriteAsync(new("incident-checkpoint", Notice("attention", "incident")));
                Assert.Equal((RemoteNotificationStreamState.Connected, null), await NextDiagnostic());
                Assert.Equal((RemoteNotificationStreamState.EventReceived, "incident"), await NextDiagnostic());
                Assert.Equal("attention", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                Assert.All(model.Notifications, item => Assert.Equal("Vericairn has an update.", item.Text));
                return true;
            }
            finally
            {
                model.Selected = null;
                window.Close();
            }
        });

        Task<(RemoteNotificationStreamState State, string? EventCategory)> NextDiagnostic() =>
            presenter.StreamDiagnostics.Reader.ReadAsync().AsTask().WaitAsync(timeout);

        EventEnvelope Notice(string kind, string category) => new(EventVocabulary.Format, kind, "before", kind, "raised",
            "2026-11-30T00:00:00Z", new(kind, "private-subject"), [], phone.Principal, category);
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Enable")]
    [InlineData("Launch")]
    public async Task PendingPhonePermissionWaitsForTheAnswerBeforeGivingSettingsAdvice(string entry)
    {
        bool optedInOnLaunch = entry == "Launch";
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        if (optedInOnLaunch) connections.SaveNotificationPreferences(phone, new("Private", ["decision-needed"]));
        var presenter = new TestPresenter { CanShow = false, DeferPermissionResult = true };
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var subscribed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        connections.NotificationStream = (_, _, _, token) =>
        {
            subscribed.TrySetResult(token);
            return arrivals.Reader.ReadAllAsync(token);
        };
        TimeSpan timeout = TimeSpan.FromSeconds(5);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, presenter: presenter);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announcements = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announcements.Add;
            try
            {
                model.SetNotificationForeground(true);
                await model.RefreshCommand.ExecuteAsync();
                await OpenNotificationPreferencesAsync(window, view);
                CheckBox enable = NotificationCheckbox(view, "Enable notifications");
                Assert.Equal(optedInOnLaunch, enable.IsChecked);
                const string saveConfirmation = "Notification preferences saved.";
                if (entry == "Save")
                {
                    Assert.Equal(0, presenter.LaunchRequests);
                    await TapControlAsync(window, enable);
                    Assert.True(enable.IsChecked);
                    Assert.Equal(0, presenter.Requests);
                    Button save = SavePreferencesButton(view);
                    await TapControlAsync(window, save);
                    Assert.Equal(saveConfirmation, model.NotificationSaveMessage);
                    var form = Assert.IsType<StackPanel>(save.Parent);
                    var feedback = Assert.IsType<TextBlock>(form.Children[form.Children.IndexOf(save) + 1]);
                    Assert.True(feedback.IsEffectivelyVisible);
                    Assert.Equal(saveConfirmation, feedback.Text);
                    Assert.DoesNotContain(saveConfirmation, announcements);
                }
                else if (entry == "Enable")
                {
                    var enablePhone = view.GetVisualDescendants().OfType<Button>().Single(button => button is not CheckBox &&
                        Equals(button.Content, "Enable notifications"));
                    await TapControlAsync(window, enablePhone);
                    Assert.True(enable.IsChecked);
                }
                Assert.Equal("Private", connections.NotificationPreferences[phone.Id].Privacy);

                Assert.Equal(optedInOnLaunch ? 1 : 0, presenter.LaunchRequests);
                Assert.Equal(optedInOnLaunch ? 0 : 1, presenter.Requests);
                Assert.True(presenter.PermissionRequestPending);
                Assert.Empty(model.NotificationPermissionMessage);
                Assert.DoesNotContain(presenter.PermissionBlockedMessage, announcements);
                Assert.False(subscribed.Task.IsCompleted);
                Assert.Null(connections.LoadNotificationCheckpoint(phone));

                presenter.PermissionRequestPending = false;
                model.NotificationPermissionChanged();
                model.NotificationPermissionChanged();
                Assert.Single(announcements, message => message == presenter.PermissionBlockedMessage);
                Assert.Contains("Notifications are off.", model.NotificationPermissionMessage, StringComparison.Ordinal);
                Assert.Contains("Android Settings", model.NotificationPermissionMessage, StringComparison.Ordinal);
                Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.IsEffectivelyVisible && text.Text == model.NotificationPermissionMessage);
                Assert.False(subscribed.Task.IsCompleted);
                Assert.Null(connections.LoadNotificationCheckpoint(phone));

                presenter.CanShow = true;
                model.NotificationPermissionChanged();
                CancellationToken watch = await subscribed.Task.WaitAsync(timeout);
                var envelope = new EventEnvelope(EventVocabulary.Format, "ask", "cursor", "ask", "raised",
                    "2026-11-30T00:00:00Z", new("ask", "private-subject"), [], phone.Principal, "decision-needed");
                await arrivals.Writer.WriteAsync(new("cursor", envelope));
                Assert.Equal("ask", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                Assert.Empty(model.NotificationPermissionMessage);
                Assert.Equal(entry == "Save" ? saveConfirmation : string.Empty, model.NotificationSaveMessage);

                presenter.CanShow = false;
                model.NotificationPermissionChanged();
                Assert.True(watch.IsCancellationRequested);
                Assert.Equal("cursor", connections.LoadNotificationCheckpoint(phone));
                Assert.Contains("Notifications are off.", model.NotificationPermissionMessage, StringComparison.Ordinal);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                model.Selected = null;
                window.Close();
            }
        });
    }

    private static async Task OpenNotificationPreferencesAsync(Window window, RemoteView view)
    {
        await RemoteDrawerTests.Tap(window, view.GetControl<Button>("MenuButton"));
        var areas = view.GetControl<ListBox>("DrawerAreas");
        var preferences = Assert.Single(areas.GetVisualDescendants().OfType<ListBoxItem>(), row =>
            RemotePhoneLayoutTests.Peer(row).GetName() == "Preferences");
        await RemoteDrawerTests.Tap(window, preferences);
        Assert.True(view.GetControl<ScrollViewer>("PreferencesScroll").IsEffectivelyVisible);
    }

    [Fact]
    public async Task PhonePermissionRequiresAtLeastOneSelectedCategory()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Off", EventVocabulary.Categories));
        var presenter = new TestPresenter { CanShow = false };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, presenter: presenter);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                await OpenNotificationPreferencesAsync(window, view);
                Button enablePhone = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, "Enable notifications") && button is not CheckBox);
                foreach (string category in EventVocabulary.Categories)
                    await TapControlAsync(window, NotificationCheckbox(view, category));

                Assert.False(enablePhone.IsEffectivelyEnabled);
                Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                    text.Text == "Select at least one notification category to enable delivery.");
                Assert.False(NotificationCheckbox(view, "Enable notifications").IsChecked);
                Assert.Equal(0, presenter.Requests);
                Assert.Equal("Off", connections.NotificationPreferences[phone.Id].Privacy);
                Assert.Equal(EventVocabulary.Categories, connections.NotificationPreferences[phone.Id].Categories);

                CheckBox optIn = NotificationCheckbox(view, "Enable notifications");
                await TapControlAsync(window, optIn);
                Assert.False(SavePreferencesButton(view).IsEffectivelyEnabled);
                await TapControlAsync(window, optIn);
                Assert.True(SavePreferencesButton(view).IsEffectivelyEnabled);

                await TapControlAsync(window, NotificationCheckbox(view, "decision-needed"));
                await TapControlAsync(window, enablePhone);
                Assert.True(NotificationCheckbox(view, "Enable notifications").IsChecked);
                Assert.Equal(1, presenter.Requests);
                Assert.Equal("Private", connections.NotificationPreferences[phone.Id].Privacy);
                Assert.Equal(["decision-needed"], connections.NotificationPreferences[phone.Id].Categories);
                return true;
            }
            finally
            {
                model.Selected = null;
                window.Close();
            }
        });
    }

    private static CheckBox NotificationCheckbox(RemoteView view, string label) =>
        Assert.Single(view.GetVisualDescendants().OfType<CheckBox>(), candidate => Equals(candidate.Content, label));

    private static Button SavePreferencesButton(RemoteView view) =>
        Assert.Single(view.GetVisualDescendants().OfType<Button>(), candidate => Equals(candidate.Content, "Save notification preferences"));

    private static async Task TapControlAsync(Window window, Control control)
    {
        control.BringIntoView();
        window.UpdateLayout();
        Assert.True(control.IsEffectivelyVisible);
        Assert.True(control.IsEffectivelyEnabled);
        var visual = Assert.IsAssignableFrom<CompositionVisual>(ElementComposition.GetElementVisual(control));
        await visual.Compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(
            TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
        Assert.Contains(control, hit.GetSelfAndVisualAncestors());
        using IHeadlessTouchPointer contact = window.TouchBegin(point);
        window.TouchEnd(contact, point);
    }

    [Theory]
    [InlineData(ConnectionStates.Unavailable)]
    [InlineData(ConnectionStates.Denied)]
    [InlineData(ConnectionStates.Current)]
    public async Task AnUnusablePolicyReadPausesNotificationsUntilARefreshSucceeds(string probeState)
    {
        using var policy = new PolicyFixture();
        var seed = new RemotePolicySeed(policy);
        using var connections = new FakeConnections(policy.Estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var subscriptions = Channel.CreateUnbounded<CancellationToken>();
        connections.NotificationStream = (_, _, _, token) =>
        {
            subscriptions.Writer.TryWrite(token);
            return arrivals.Reader.ReadAllAsync(token);
        };
        var presenter = new TestPresenter();
        var notice = new EventEnvelope(EventVocabulary.Format, "before", "first", "attention", "raised",
            "2026-11-23T00:00:00Z", new("subject", "incident"), [], account.Principal, "incident");
        TimeSpan timeout = TimeSpan.FromSeconds(5);

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new InspectionClock(), presenter);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                CancellationToken oldWatch = await subscriptions.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                FakeConnections.CountingApi oldClient = connections.ActiveClient!;
                await arrivals.Writer.WriteAsync(new("first", notice));
                Assert.Equal("before", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                model.SelectedNotification = Assert.Single(model.Notifications);

                if (probeState == ConnectionStates.Current)
                    connections.ConnectOverride = () => throw new InvalidOperationException("The device key is missing.");
                else
                    connections.Checks.Enqueue((probeState, "Current access is unavailable."));
                model.SelectedAttention = Assert.Single(model.Attention, item => item.Notice?.Policy?.Finding.Policy.Id == seed.Due.Id);
                await model.OpenAttentionCommand.ExecuteAsync();

                Assert.True(oldWatch.IsCancellationRequested);
                Assert.Null(model.Selected!.Client);
                Assert.False(model.Selected.Current);
                Assert.Equal("Notifications pause until this account has a current connection.", model.NotificationMessage);
                Assert.Empty(model.Notifications);
                Assert.Null(model.SelectedNotification);
                Assert.Null(presenter.Latest);

                connections.ConnectOverride = null;
                await model.RefreshCommand.ExecuteAsync();
                CancellationToken currentWatch = await subscriptions.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                Assert.False(currentWatch.IsCancellationRequested);
                Assert.True(model.Selected.Current);
                Assert.NotSame(oldClient, connections.NotificationClient);
                Assert.Same(model.Selected.Client, connections.NotificationClient);
                Assert.Equal(1, oldClient.Disposals);
                Assert.Equal(0, connections.ActiveClient!.Disposals);
                await arrivals.Writer.WriteAsync(new("second", notice with { Key = "after", Cursor = "second" }));
                Assert.Equal("after", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(timeout));
                Assert.Equal("after", Assert.Single(model.Notifications).Key);
                return true;
            }
            finally { model.Selected = null; }
        });
    }

    [Fact]
    public async Task CheckedNotificationsArePrivateAndAccountSwitchClearsViewsAndCancelsTheOldSubscription()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection first = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        RuntimeConnection second = first with { Id = Ulid.NewUlid().Value, Principal = estate.BuilderId };
        connections.Kept.Add(second);
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var subscribed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presenter = new TestPresenter();
        connections.NotificationStream = (connection, _, categories, token) =>
        {
            Assert.Equal(first.Id, connection.Id);
            Assert.Equal(EventVocabulary.Categories, categories);
            subscribed.SetResult(token);
            return arrivals.Reader.ReadAllAsync(token);
        };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, presenter: presenter);
            await model.RefreshCommand.ExecuteAsync();
            Assert.False(subscribed.Task.IsCompleted);
            model.NotificationPrivacy = "Private";
            await model.SaveNotificationPreferencesCommand.ExecuteAsync();
            CancellationToken old = await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, presenter.Requests);

            EventEnvelope owned = new(EventVocabulary.Format, "owned", "cursor", "attention", "raised",
                "2026-11-23T00:00:00Z", new("subject", "sensitive-subject"), [], first.Principal, "information");
            await arrivals.Writer.WriteAsync(new("cursor", owned with { To = second.Principal, Key = "wrong-person" }));
            await arrivals.Writer.WriteAsync(new("cursor", owned));
            await arrivals.Writer.WriteAsync(new("cursor", owned));
            Assert.Equal("owned", await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            RemoteNotification notice = Assert.Single(model.Notifications);
            Assert.Equal("Vericairn has an update.", notice.Text);

            var calls = new List<string>();
            connections.BeforeApiCall = calls.Add;
            model.SelectedNotification = notice;
            await model.OpenNotificationCommand.ExecuteAsync();
            Assert.Contains(nameof(IEstateApi.EventGetAsync), calls);
            Assert.Contains("no longer available", model.NotificationMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(IEstateApi.AttentionAcknowledgeAsync), calls);

            model.Selected = model.Estates[1];
            Assert.True(old.IsCancellationRequested);
            Assert.Empty(model.Notifications);
            Assert.Null(model.SelectedNotification);
            Assert.Equal("Off", model.NotificationPrivacy);
            Assert.Null(presenter.Latest);
            Assert.Equal("Private", connections.NotificationPreferences[first.Id].Privacy);
            return true;
        });
    }

    [Fact]
    public async Task ReminderCatchUpReadsCurrentStateAcrossResetAndDeduplicatesAttempts()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection phone = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        connections.SaveNotificationPreferences(phone, new("Private", EventVocabulary.Categories));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var presenter = new TestPresenter();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        string missed = "sha256:" + new string('f', 64);
        string expired = "sha256:" + new string('e', 64);
        string opening = "sha256:" + new string('d', 64);
        AttentionNotice old = Reminder(expired, "reminder-advance", deliverable: false);
        AttentionNotice missedWindow = Reminder(missed, "reminder-missed", deliverable: true);
        connections.NotificationAttention = new(phone.Principal, "2026-11-23T19:00:00Z", [old, missedWindow]) { EventsCursor = "first" };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, presenter: presenter);
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(missed, await Next());
            Assert.Equal("Vericairn has an update.", Assert.Single(model.Notifications).Text);

            connections.NotificationAttention = connections.NotificationAttention with
            {
                EventsCursor = "reset-current",
                Items = [old, missedWindow, Reminder(opening, "reminder-start", deliverable: true)],
            };
            await arrivals.Writer.WriteAsync(new("reset", Reset: true));
            Assert.Equal(opening, await Next());

            await arrivals.Writer.WriteAsync(new("one", Due(missed, "reminder-missed", "blocked")));
            await arrivals.Writer.WriteAsync(new("two", Due(expired, "reminder-advance", "information")));
            await arrivals.Writer.WriteAsync(new("three", Due(opening, "reminder-start", "information")));
            await arrivals.Writer.WriteAsync(new("four", Due("after", "subject", "information") with { Kind = "attention" }));
            Assert.Equal("after", await Next());
            Assert.Equal(["after", opening], model.Notifications.Select(notice => notice.Key));

            // A tap can still resolve the reminder through its checked attention view after the journal entry expires.
            model.SelectedNotification = model.Notifications.Single(notice => notice.Key == opening);
            await model.OpenNotificationCommand.ExecuteAsync();
            Assert.Equal("Event retrieved under current access.", model.NotificationMessage);
            Assert.Equal(0, connections.SignedWrites);
            model.Selected = null;
            return true;
        });

        Task<string> Next() => presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        EventEnvelope Due(string key, string type, string category) => new(EventVocabulary.Format, key, "cursor", "due", "raised",
            "2026-11-23T19:00:00Z", new(type, "occurrence"), [], phone.Principal, category);

        static AttentionNotice Reminder(string key, string kind, bool deliverable) => new("information", "Supervised step", "Exact UTC window",
            "reminder", "2026-11-23T18:00:00Z", "Inspect", "reminder", key, key)
        {
            Reminder = new("occurrence", kind, "2026-11-23T18:00:00Z", "2026-11-23T19:00:00Z", "UTC", "2026-11-23T18:00:00Z",
                key, deliverable, ["2026-11-23T18:00:00Z"]),
        };
    }

    [Fact]
    public async Task ARelayedWatchKeepsItsClientUntilItEndsAfterRefreshReplacesIt()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { ConnectionPath = ConnectionPaths.Relayed };
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        var subscribed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        connections.NotificationStream = (_, _, _, token) =>
        {
            subscribed.TrySetResult(token);
            return arrivals.Reader.ReadAllAsync(token);
        };

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.NotificationMessage) &&
                    model.NotificationMessage.StartsWith("Notification delivery ended", StringComparison.Ordinal))
                    ended.TrySetResult();
            };
            await model.RefreshCommand.ExecuteAsync();
            CancellationToken watch = await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            FakeConnections.CountingApi original = connections.ActiveClient!;
            Assert.Same(original, connections.NotificationClient);
            Assert.Contains("current · relayed", model.StatusLine, StringComparison.Ordinal);

            await model.RefreshCommand.ExecuteAsync();
            Assert.NotSame(original, model.Selected!.Client);
            Assert.False(watch.IsCancellationRequested);
            Assert.Equal(0, original.Disposals);

            EventEnvelope notice = new(EventVocabulary.Format, "notice", "held", "attention", "raised",
                "2026-11-23T00:00:00Z", new("subject", "incident"), [], account.Principal, "incident");
            await arrivals.Writer.WriteAsync(new("held", notice));
            arrivals.Writer.Complete();
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("notice", Assert.Single(model.Notifications).Key);
            Assert.Equal(1, original.Disposals);
            Assert.Equal(0, connections.ActiveClient!.Disposals);
            return true;
        });
    }

    [Fact]
    public async Task DeliverySummaryShowsTheWaitingCountWithoutPostingASystemAlert()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["incident", "information"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, presenter: presenter);
            var report = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.NotificationMessage) &&
                    (model.NotificationMessage.Contains("more notification", StringComparison.Ordinal) ||
                    model.NotificationMessage.StartsWith("Notification delivery ended", StringComparison.Ordinal)))
                    report.TrySetResult(model.NotificationMessage);
            };
            await model.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held-checkpoint") { NotificationBacklog = new(600, 31) });
            arrivals.Writer.Complete();
            Assert.Contains("631 more notifications", await report.Task.WaitAsync(TimeSpan.FromSeconds(5)), StringComparison.Ordinal);
            Assert.Empty(model.Notifications);
            Assert.Null(presenter.Latest);
            model.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task DeliverySummaryClearsWhenTheBacklogDrains()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection account = await connections.PairAsync("192.168.1.20:7443", "code", "Phone", CancellationToken.None);
        connections.SaveNotificationPreferences(account, new("Private", ["information"]));
        var arrivals = Channel.CreateUnbounded<EventStreamItem>();
        connections.NotificationStream = (_, _, _, token) => arrivals.Reader.ReadAllAsync(token);
        await fixture.UiAsync(async () =>
        {
            var presenter = new TestPresenter();
            var model = new RemoteViewModel(connections, presenter: presenter);
            await model.RefreshCommand.ExecuteAsync();
            await arrivals.Writer.WriteAsync(new("held") { NotificationBacklog = new(5, 0) });
            for (int index = 0; index < 6; index++)
            {
                if (index == 5)
                {
                    Assert.Equal("5 more notifications were held at the delivery limit.", model.NotificationMessage);
                    await arrivals.Writer.WriteAsync(new("drained") { NotificationBacklog = new(0, 0) });
                }

                string key = $"sha256:{index:x64}";
                string cursor = index < 5 ? "held" : "drained";
                var notice = new EventEnvelope(EventVocabulary.Format, key, cursor, "attention", "raised",
                    "2026-11-23T00:00:00Z", new("subject", "subject"), [], account.Principal, "information");
                await arrivals.Writer.WriteAsync(new(cursor, notice));
                Assert.Equal(key, await presenter.Deliveries.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            }

            Assert.Equal("Following notifications.", model.NotificationMessage);
            model.Selected = null;
            return true;
        });
    }

    [Fact]
    public async Task SignOutReviewsOutstandingWorkAndRequiresFreshPairing()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        _ = await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            model.ConfirmSignOut = true;
            Assert.False(model.SignOutCommand.CanExecute(null));
            await model.ReviewSignOutCommand.ExecuteAsync();
            Assert.Contains("0 decision submission", model.AccessMessage, StringComparison.Ordinal);
            Assert.Contains("Remote work continues", model.AccessMessage, StringComparison.Ordinal);
            model.ConfirmSignOut = true;
            await model.SignOutCommand.ExecuteAsync();
            Assert.Empty(model.Estates);
            Assert.Null(model.Selected);
            Assert.True(model.Pairing);
            Assert.Contains("new code", model.PairingMessage!, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public async Task PreferencesBindToTheExactPairedDeviceAndSignOutForgetsItsAppData()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var fake = new FakeConnections(estate.Root);
        RuntimeConnection connection = await fake.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-notifications-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            _ = keys.Create(connection.Device);
            DirectoryInfo saved = home.CreateSubdirectory("connections");
            File.WriteAllText(Path.Combine(saved.FullName, connection.Id + ".json"), JsonSerializer.Serialize(connection, ProtocolJson.Options));
            var storage = new LocalNetworkConnections(home.FullName, keys);
            storage.SaveNotificationPreferences(connection, new("Show category", ["incident"]));
            string reminderKey = "sha256:" + new string('b', 64);
            Assert.True(storage.RememberReminder(connection, reminderKey));
            var restarted = new LocalNetworkConnections(home.FullName, keys);
            Assert.False(restarted.RememberReminder(connection, reminderKey));
            Assert.True(restarted.RememberReminder(connection with { Principal = estate.BuilderId }, reminderKey));
            Assert.Equal("Show category", restarted.LoadNotificationPreferences(connection).Privacy);
            Assert.Equal(["incident"], restarted.LoadNotificationPreferences(connection).Categories);
            Assert.Equal("Off", restarted.LoadNotificationPreferences(connection with { Principal = estate.BuilderId }).Privacy);
            Assert.Equal("Off", restarted.LoadNotificationPreferences(connection with { Device = Ulid.NewUlid().Value }).Privacy);
            restarted.SignOut();
            Assert.False(keys.Has(connection.Device));
            Assert.Empty(restarted.List());
            Assert.Equal("Off", restarted.LoadNotificationPreferences(connection).Privacy);
        }
        finally { home.Delete(recursive: true); }
    }

    private sealed class TestPresenter : IRemoteNotificationPresenter
    {
        public Channel<string> Deliveries { get; } = Channel.CreateUnbounded<string>();
        public List<(bool OptedIn, int CategoryCount)> PreferenceDiagnostics { get; } = [];
        public Channel<(RemoteNotificationStreamState State, string? EventCategory)> StreamDiagnostics { get; } =
            Channel.CreateUnbounded<(RemoteNotificationStreamState, string?)>();
        public bool CanShow { get; set; } = true;
        public string PermissionBlockedMessage => "Notifications are off. Allow notifications for Remote in Android Settings to receive alerts.";
        public bool DeferPermissionResult { get; init; }
        public bool PermissionRequestPending { get; set; }
        public int Requests { get; private set; }
        public int LaunchRequests { get; private set; }
        public string? Latest { get; private set; }
        public void RequestPermission()
        {
            Requests++;
            PermissionRequestPending = DeferPermissionResult;
        }

        public void RequestPermissionOnLaunch()
        {
            LaunchRequests++;
            PermissionRequestPending = DeferPermissionResult;
        }

        public void ObserveNotificationPreferences(bool optedIn, int categoryCount) => PreferenceDiagnostics.Add((optedIn, categoryCount));
        public void ObserveNotificationStream(RemoteNotificationStreamState state, string? eventCategory) =>
            StreamDiagnostics.Writer.TryWrite((state, eventCategory));
        public void Show(RemoteNotificationTap tap)
        {
            Latest = tap.Key;
            Deliveries.Writer.TryWrite(tap.Key);
        }
        public void Clear() => Latest = null;
    }
}
