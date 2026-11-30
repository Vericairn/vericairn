// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.Interactivity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

public sealed class RemoteBackNavigationTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PhoneBackClosesAReviewToItsOriginAndRetainsTheDraft(bool openResult)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = openResult
            ? RemoteDecisionSeed.Result(estate)
            : RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, _) = RemoteFixtures.Show(model);
            try
            {
                await RemoteDecisionSeed.Open(model, subject);
                model.DecisionStatement = "Keep this draft.";
                Assert.True(model.HasDecisionReview);
                int calls = connections.ApiCalls;

                Assert.True(Back(window));
                Assert.False(model.HasDecisionReview);
                Assert.True(model.ShowAreas);
                Assert.Contains(model.DecisionDrafts, d => d.Statement == "Keep this draft.");
                Assert.Equal(openResult ? 1 : 0, model.SelectedArea);
                Assert.Equal(openResult, model.HasWorkDetail);
                if (openResult)
                {
                    Assert.True(Back(window));
                    Assert.False(model.HasWorkDetail);
                    Assert.Equal(0, model.SelectedArea);
                }

                Assert.True(Back(window));
                Assert.Equal(-1, model.SelectedArea);
                Assert.False(Back(window));
                Assert.Equal(calls, connections.ApiCalls);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task PhoneBackKeepsFirstUseOnPairing()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);

        await fixture.UiAsync(() =>
        {
            var model = new RemoteViewModel(connections);
            (Window window, _) = RemoteFixtures.Show(model);
            try
            {
                Assert.True(model.Pairing);
                Assert.True(Back(window));
                Assert.True(model.Pairing);
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task PhoneBackReturnsFromAddEstateAndAnAreaBeforeLeavingHome()
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, _) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 1;
                await model.AddEstateCommand.ExecuteAsync();
                Assert.True(model.Pairing);
                Assert.True(Back(window));
                Assert.False(model.Pairing);
                Assert.Equal(1, model.SelectedArea);
                Assert.True(Back(window));
                Assert.Equal(-1, model.SelectedArea);
                Assert.False(Back(window));
                return true;
            }
            finally { window.Close(); }
        });
    }

    private static bool Back(Window window)
    {
        var request = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        window.RaiseEvent(request);
        return request.Handled;
    }
}
