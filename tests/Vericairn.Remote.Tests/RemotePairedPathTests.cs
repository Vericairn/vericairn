// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemotePairedPathTests(HeadlessFixture fixture) : IDisposable
{
    private readonly TestEstate estate = RemoteFixtures.Seeded();

    [Fact]
    public async Task ScreenFollowsTheActiveClientAcrossPathsBetweenChecks()
    {
        using var connections = new FakeConnections(estate.Root) { ConnectionPath = ConnectionPaths.Direct };
        await connections.PairAsync("192.168.1.20:7443", "ABCD-EFGH", "Phone", TestContext.Current.CancellationToken);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                await model.RefreshCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                TextBlock status = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "StatusText" && text.IsEffectivelyVisible);
                TextBlock details = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "StatusDetails" && text.IsEffectivelyVisible);
                Assert.Equal("Connection current", status.Text);
                Assert.Equal(FontWeight.SemiBold, status.FontWeight);
                Assert.Equal(FontWeight.Normal, details.FontWeight);
                Assert.True(Application.Current!.TryGetResource("BrandTextMuted", details.ActualThemeVariant, out object? muted));
                Assert.Equal(muted, details.Foreground);
                Assert.StartsWith("direct · ", details.Text, StringComparison.Ordinal);
                FakeConnections.CountingApi client = Assert.IsType<FakeConnections.CountingApi>(connections.ActiveClient, exactMatch: false);

                await Task.Run(() => client.ChangeConnectionPath(ConnectionPaths.Relayed), TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Connection current", status.Text);
                Assert.StartsWith("relayed · ", details.Text, StringComparison.Ordinal);
                Assert.Equal("current · relayed", model.Node!.State);

                client.ChangeConnectionPath(ConnectionPaths.Direct);
                Assert.StartsWith("direct · ", details.Text, StringComparison.Ordinal);
                Assert.Equal(1, connections.ConnectionsMade);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task AReusedClientSurvivesPolicyReadsAndHandoffUntilAnUnusableCheck()
    {
        using var policy = new PolicyFixture();
        var seed = new RemotePolicySeed(policy);
        using var connections = new FakeConnections(policy.Estate.Root) { ConnectionPath = ConnectionPaths.Direct };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.RefreshCommand.ExecuteAsync();
            FakeConnections.CountingApi client = connections.ActiveClient!;
            connections.ConnectOverride = () => (IEstateApi)client;

            model.SelectedAttention = Assert.Single(model.Attention, a => a.Notice?.Policy?.Finding.Policy.Id == seed.Due.Id);
            await model.OpenAttentionCommand.ExecuteAsync();
            await model.PolicyHandoffCommand.ExecuteAsync();
            Assert.NotNull(model.PolicyDetail!.Handoff?.Package);
            Assert.Same(client, model.Selected!.Client);
            Assert.Equal(0, client.Disposals);

            connections.Checks.Enqueue((ConnectionStates.Unavailable, "The runtime did not answer."));
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(1, client.Disposals);
            Assert.Null(model.Selected.Client);

            // This connector breaks its ownership contract. The stale client must still leave a usable retry state.
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(ConnectionStates.Unavailable, model.ConnectionState);
            Assert.False(model.Selected.Current);
            Assert.False(model.Busy);
            Assert.True(model.RefreshCommand.CanExecute(null));
            return true;
        });
    }

    [Fact]
    public async Task EachReplacedClientIsDisposedExactlyOnce()
    {
        using var policy = new PolicyFixture();
        var seed = new RemotePolicySeed(policy);
        using var connections = new FakeConnections(policy.Estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            FakeConnections.CountingApi paired = connections.ActiveClient!;
            await model.RefreshCommand.ExecuteAsync();
            FakeConnections.CountingApi refreshed = connections.ActiveClient!;

            model.SelectedAttention = Assert.Single(model.Attention, a => a.Notice?.Policy?.Finding.Policy.Id == seed.Due.Id);
            await model.OpenAttentionCommand.ExecuteAsync();
            FakeConnections.CountingApi policyRead = connections.ActiveClient!;
            await model.PolicyHandoffCommand.ExecuteAsync();
            FakeConnections.CountingApi handoff = connections.ActiveClient!;
            Assert.NotNull(model.PolicyDetail!.Handoff?.Package);
            Assert.Same(handoff, model.Selected!.Client);
            Assert.Equal(0, handoff.Disposals);

            connections.Checks.Enqueue((ConnectionStates.Unavailable, "The runtime did not answer."));
            await model.RefreshCommand.ExecuteAsync();
            Assert.Null(model.Selected.Client);
            Assert.All(new[] { paired, refreshed, policyRead, handoff }, client => Assert.Equal(1, client.Disposals));
            return true;
        });
    }

    [Fact]
    public async Task AConnectorThatThrowsLeavesTheHomeUnavailableAndCanBeRetried()
    {
        using var connections = new FakeConnections(estate.Root) { ConnectionPath = ConnectionPaths.Direct };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            FakeConnections.CountingApi previous = connections.ActiveClient!;
            int calls = connections.ApiCalls;
            connections.ConnectOverride = () => throw new InvalidOperationException("The device key is missing.");

            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(ConnectionStates.Unavailable, model.ConnectionState);
            Assert.False(model.Selected!.Current);
            Assert.Null(model.Selected.Client);
            Assert.Equal(1, previous.Disposals);
            Assert.Equal(calls, connections.ApiCalls);
            Assert.StartsWith("cached from ", model.Freshness, StringComparison.Ordinal);
            Assert.True(model.RefreshCommand.CanExecute(null));

            connections.ConnectOverride = null;
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(ConnectionStates.Current, model.ConnectionState);
            Assert.True(model.Selected.Current);
            return true;
        });
    }

    public void Dispose() => estate.Dispose();
}
