// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Reflection;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Service;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class RemoteCategoryStreamTests
{
    [Fact]
    public async Task IncidentBreaksThroughAndInformationOnItsSubjectWaitsForTheEndOfQuietHours()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        string person = harness.Estate.OperatorId;
        DateTimeOffset now = harness.Time.GetUtcNow();
        DateTimeOffset end = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddMinutes(2);
        var quiet = new QuietHoursSetting("UTC", [new([now.ToString("ddd", CultureInfo.InvariantCulture).ToLowerInvariant()],
            now.ToString("HH:mm", CultureInfo.InvariantCulture), end.ToString("HH:mm", CultureInfo.InvariantCulture))]);
        Assert.True(harness.Socket.CommunicationSet(new(person, "person", new() { QuietHours = quiet }, Recipient: person)).Ok);

        RuntimeConnection pairing = harness.Pair(person);
        using VericairnClient phone = VericairnClient.LocalNetwork(pairing, harness.Signer(pairing));
        string? cursor = phone.AttentionGet(person).EventsCursor;
        await using var follower = new EventFollower(token => phone.WatchRemoteNotificationsAsync(cursor, person, ["incident", "information"], token));
        Assert.Null((await follower.NextAsync()).Event);

        PendingEvent incident = Notice(harness, "incident", 'a');
        PendingEvent information = Notice(harness, "information", 'b');
        Append(harness, incident, information);
        Assert.Equal(incident.Key, (await follower.NextEventAsync(e => e.Subject == incident.Subject)).Key);

        harness.Time.Advance(end - harness.Time.GetUtcNow() + TimeSpan.FromSeconds(1));
        Assert.Equal(information.Key, (await follower.NextEventAsync(e => e.Subject == incident.Subject)).Key);
    }

    [Fact]
    public async Task AnIncidentReachesThePhoneThirtySecondsAfterInformationOnItsSubject()
    {
        await using LocalNetworkHarness harness = await LocalNetworkHarness.StartAsync(recordFormat: 3);
        string person = harness.Estate.OperatorId;
        RuntimeConnection pairing = harness.Pair(person);
        using VericairnClient phone = VericairnClient.LocalNetwork(pairing, harness.Signer(pairing));
        string? cursor = phone.AttentionGet(person).EventsCursor;
        await using var follower = new EventFollower(token => phone.WatchRemoteNotificationsAsync(cursor, person, ["incident", "information"], token));
        Assert.Null((await follower.NextAsync()).Event);

        PendingEvent information = Notice(harness, "information", 'b');
        Append(harness, information);
        Assert.Equal(information.Key, (await follower.NextEventAsync(e => e.Subject == information.Subject)).Key);

        harness.Time.Advance(TimeSpan.FromSeconds(30));
        PendingEvent incident = Notice(harness, "incident", 'a');
        Append(harness, incident);
        Assert.Equal(incident.Key, (await follower.NextEventAsync(e => e.Subject == information.Subject)).Key);
    }

    private static PendingEvent Notice(LocalNetworkHarness harness, string category, char key) =>
        new("sha256:" + new string(key, 64), "attention", "raised",
            new("estate", harness.Estate.Estate.Id, harness.Estate.Estate.ComputedHash), [], harness.Estate.OperatorId, category, true, []);

    // Feed a real stream two categories in a single journal transaction, independent of any particular attention producer.
    private static void Append(LocalNetworkHarness harness, params PendingEvent[] entries)
    {
        var journal = Assert.IsType<EventJournal>(typeof(EstateService).GetField("journal", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(harness.Host.Service));
        journal.Commit(RecordParser.FormatTimestamp(harness.Time.GetUtcNow()), entries, [], [], [], []);
    }
}
