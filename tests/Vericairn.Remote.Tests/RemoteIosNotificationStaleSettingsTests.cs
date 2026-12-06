// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Threading;
using Vericairn.Remote.iOS;

namespace Vericairn.Remote.Tests;

public sealed class RemoteIosNotificationStaleSettingsTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFinalPermissionSettingsWinOverAnEarlierDelayedRead(bool allowed)
    {
        await fixture.UiAsync(() =>
        {
            var observations = new List<bool>();
            var presenter = new IosNotifications();
            presenter.PermissionChanged = () => observations.Add(presenter.CanShow);
            presenter.RequestPermission();

            // iOS begins a settings read on becoming active, then begins a fresh one on authorization completion.
            presenter.RefreshPermission();
            Action<bool, bool> delayedRead = presenter.TakeSettingsRead();
            Assert.NotNull(presenter.FinishAuthorization);
            presenter.FinishAuthorization();
            Dispatcher.UIThread.RunJobs();
            Assert.True(presenter.PermissionRequestPending);

            presenter.ReplyToSettingsRead(determined: true, canShow: allowed);
            Dispatcher.UIThread.RunJobs();
            Assert.False(presenter.PermissionRequestPending);
            Assert.Equal(allowed, presenter.CanShow);
            string message = presenter.PermissionBlockedMessage;

            delayedRead(!allowed, !allowed);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(allowed, presenter.CanShow);
            Assert.False(presenter.PermissionRequestPending);
            Assert.Equal(message, presenter.PermissionBlockedMessage);
            Assert.Equal(allowed, Assert.Single(observations));
            return Task.FromResult(true);
        });
    }
}
