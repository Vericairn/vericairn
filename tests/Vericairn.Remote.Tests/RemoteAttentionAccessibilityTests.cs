// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAttentionAccessibilityTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("failed check", "failed check", null, "unacknowledged")]
    [InlineData("incident", "incident or continuity concern", "2026-11-01T12:00:00Z", "acknowledged at 2026-11-01T12:00:00Z")]
    public async Task TheCardNameReadsOrdinaryNoticesInVisualOrder(string kind, string kindLabel, string? acknowledgedAt, string acknowledgment)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            RemoteObservation observation = model.Selected!.Observation!;
            var notice = new AttentionNotice(kind, "Configuration", "The check found a problem.", "open",
                "2026-10-31T12:00:00Z", "Review the finding.", "finding", "configuration", "revision", acknowledgedAt);
            connections.SaveObservation(model.Selected.Connection, observation with
            {
                Attention = observation.Attention with { Items = [notice] },
            });

            var restored = new RemoteViewModel(connections, clock);
            var card = Assert.Single(restored.Attention);
            Assert.Equal(
                $"Configuration\nThe check found a problem.\n{kindLabel}\nState: open\n{acknowledgment}\nNext: Review the finding.\n" +
                $"As of cached {observation.AsOf}; source 2026-10-31T12:00:00Z",
                card.AccessibleName);
            return true;
        });
    }
}
