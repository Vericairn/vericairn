// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteReviewActivationTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task AccessibleActivationOfAnIneligibleDecisionDoesNothing()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            var model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Settle(window);
                var button = view.GetControl<Button>("SignDecision");
                Assert.True(button.IsEffectivelyVisible);
                Assert.False(button.IsEffectivelyEnabled);
                int clicks = 0;
                button.Click += (_, _) => clicks++;
                var provider = Assert.IsAssignableFrom<IInvokeProvider>(Peer(button).GetProvider<IInvokeProvider>());

                provider.Invoke();
                Assert.Equal(0, clicks);
                Assert.False(model.DecisionSigningInProgress);

                // An enabled action still raises a click through the same provider.
                button.Command = null;
                Settle(window);
                Assert.True(button.IsEffectivelyEnabled);
                provider.Invoke();
                Assert.Equal(1, clicks);
                return true;
            }
            finally { window.Close(); }
        });
    }
}
