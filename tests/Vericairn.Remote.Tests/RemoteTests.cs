// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

/// <summary>First use explains the companion role and pairs only with an address and a code; a failed pairing says why.</summary>
public sealed class RemotePairingFormTests(HeadlessFixture fixture) : IDisposable
{
    private readonly TestEstate estate = RemoteFixtures.Seeded();

    [Fact]
    public async Task FirstUseExplainsTheCompanionAndPairsOnlyWithAnAddressAndACode()
    {
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Assert.True(view.FindControl<Button>("PairButton")!.IsEffectivelyVisible);
            Assert.False(view.FindControl<Grid>("Home")!.IsVisible);
            Assert.Contains(view.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == RemoteViewModel.Companion);
            Assert.False(model.PairCommand.CanExecute(null));

            model.Address = "not an address";
            model.Code = "ABCD-EFGH";
            Assert.False(model.PairCommand.CanExecute(null));
            model.Address = "192.168.1.20:7443";
            Assert.True(model.PairCommand.CanExecute(null));
            window.Close();
            await Task.CompletedTask;
            return true;
        });
    }

    [Fact]
    public async Task AFailedPairingKeepsTheFormAndSaysWhy()
    {
        using var connections = new FakeConnections(estate.Root) { PairFailure = new PairingException("denied", "The code was not accepted.") };
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections);
            model.Address = "192.168.1.20:7443";
            model.Code = "ABCD-EFGH";
            await model.PairCommand.ExecuteAsync();

            Assert.True(model.Pairing);
            Assert.Empty(model.Estates);
            Assert.Equal("Not paired (denied): The code was not accepted.", model.PairingMessage);
            return true;
        });
    }

    public void Dispose() => estate.Dispose();
}

/// <summary>The home shows the estate current after a check the runtime answered, cached with its time after one it did not, and denied when refused.</summary>
public sealed class RemoteConnectionStateTests(HeadlessFixture fixture) : IDisposable
{
    private readonly TestEstate estate = RemoteFixtures.Seeded();

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task NodesShowsTheDevelopmentBuildMarkerOnlyWhenTheEnrollmentRecordedIt(bool? developmentBuild)
    {
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection kept = await connections.PairAsync("192.168.1.20:7443", "fixture code", "Test phone", TestContext.Current.CancellationToken);
        connections.Kept[0] = kept with { PresenceDevice = "test-presence-key", PresenceDevelopmentBuild = developmentBuild };
        await fixture.UiAsync(() =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                TextBlock label = view.FindControl<TextBlock>("PresenceDevelopmentBuild")!;
                Assert.Equal(developmentBuild == true, label.IsVisible);
                Assert.Equal("Presence key enrolled with the Android development signing key", label.Text);
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NodesUsesTheObservedSignerForItsOwnEarlierPresenceEnrollment(bool matching)
    {
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection kept = await connections.PairAsync("192.168.1.20:7443", "fixture code", "Test phone", TestContext.Current.CancellationToken);
        kept = kept with { PresenceDevice = "earlier-presence-key" };
        connections.Kept[0] = kept;
        var status = connections.Service.Status();
        JsonObject json = JsonNode.Parse(status.Json.GetRawText())!.AsObject();
        json["developmentBuildDevices"] = JsonSerializer.SerializeToNode(new[] { new { id = matching ? kept.PresenceDevice : "other-presence-key", name = "Test phone" } });
        connections.SaveObservation(kept, new(status with { Json = JsonSerializer.SerializeToElement(json) }, "2026-11-01 12:00:00 UTC", [],
            new(kept.Principal, "2026-11-01T12:00:00Z", []), connections.Service.Communication(kept.Principal), new Dictionary<string, RemoteWorkDetail>()));

        await fixture.UiAsync(() =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                Assert.Equal(matching, view.FindControl<TextBlock>("PresenceDevelopmentBuild")!.IsVisible);
                return Task.FromResult(true);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task PairingShowsTheHomeWithTheEstatesWorkAndProductsCurrent()
    {
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            model.Address = "192.168.1.20:7443";
            model.Code = "ABCD-EFGH";
            await model.PairCommand.ExecuteAsync();

            Assert.False(model.Pairing, model.PairingMessage);
            Assert.True(view.FindControl<Grid>("Home")!.IsVisible);
            Assert.Equal("Test Estate", model.Selected!.Name);
            Assert.Equal(ConnectionStates.Current, model.ConnectionState);
            Assert.Equal("Connection current · current as of 2026-11-01 12:00:00 UTC", model.StatusLine);
            Assert.Contains(model.Work, w => w.Key == "REMOTE-TEST" && w.StatusLabel == "planned");
            Assert.Contains(model.Products, p => p.Name == "Example");
            Assert.Equal("Test Estate", model.Node!.Estate);
            Assert.Equal("current", model.Node.State);
            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task ALaterCheckThatCannotReachTheRuntimeShowsTheLastObservationAsCachedAndDeniedShowsDenied()
    {
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            model.Address = "192.168.1.20:7443";
            model.Code = "ABCD-EFGH";
            await model.PairCommand.ExecuteAsync();
            int work = model.Work.Count;

            connections.Checks.Enqueue((ConnectionStates.Cached, "No answer; last current at 2026-11-01T12:00:00Z."));
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal("cached; freshness shown", model.ConnectionLabel);
            Assert.Equal("cached from 2026-11-01 12:00:00 UTC; refresh before relying on it", model.Freshness);
            Assert.Equal(work, model.Work.Count);

            connections.Checks.Enqueue((ConnectionStates.Denied, "The runtime refused this device."));
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal("denied", model.ConnectionLabel);
            Assert.Equal("The runtime refused this device.", model.ConnectionMessage);
            Assert.StartsWith("cached from ", model.Freshness, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public async Task RelayedPathAppearsBesideTheStateAndLosingTheRuntimeKeepsOnlyCachedData()
    {
        using var connections = new FakeConnections(estate.Root) { ConnectionPath = "relayed" };
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            model.Address = "192.168.1.20:7443";
            model.Code = "ABCD-EFGH";
            await model.PairCommand.ExecuteAsync();

            Assert.Equal("Connection current · relayed · current as of 2026-11-01 12:00:00 UTC", model.StatusLine);
            Assert.Equal("current · relayed", model.Node!.State);
            int work = model.Work.Count;

            connections.Checks.Enqueue((ConnectionStates.Unavailable, "The relay cannot reach the runtime."));
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(ConnectionStates.Unavailable, model.ConnectionState);
            Assert.Contains("relayed", model.StatusLine, StringComparison.Ordinal);
            Assert.StartsWith("cached from ", model.Freshness, StringComparison.Ordinal);
            Assert.Equal(work, model.Work.Count);
            return true;
        });
    }

    public void Dispose() => estate.Dispose();
}

/// <summary>Every area, input and command has a screen-reader name, and what is not built is said plainly.</summary>
public sealed class RemoteScreenReaderTests(HeadlessFixture fixture) : IDisposable
{
    private readonly TestEstate estate = RemoteFixtures.Seeded();

    [Fact]
    public async Task EveryAreaInputAndCommandHasAScreenReaderNameAndUnreadHandoffsAreUnavailable()
    {
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections, new RemoteFixtures.FixedTime());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                AssertNamedInputsAndActions();

                model.Address = "192.168.1.20:7443";
                model.Code = "ABCD-EFGH";
                await model.PairCommand.ExecuteAsync();
                AssertNamedInputsAndActions();
                for (int area = 0; area < 6; area++)
                {
                    model.SelectedArea = area;
                    AssertNamedInputsAndActions();
                }

                Assert.Contains("have not been observed", model.HandoffFreshness, StringComparison.Ordinal);
                Assert.Contains("Developer build", RemoteViewModel.BuildLabel, StringComparison.Ordinal);
                return true;
            }
            finally { window.Close(); }

            void AssertNamedInputsAndActions()
            {
                RemotePhoneLayoutTests.Settle(window);
                var controls = view.GetVisualDescendants().OfType<Control>().Where(control =>
                    control.IsEffectivelyVisible && control is TextBox or Button or ComboBox or CheckBox &&
                    !control.GetVisualAncestors().Any(ancestor => ancestor is TextBox or ComboBox or Avalonia.Controls.Primitives.ScrollBar));
                foreach (Control control in controls)
                {
                    Assert.False(string.IsNullOrWhiteSpace(RemotePhoneLayoutTests.Peer(control).GetName()),
                        $"{control.GetType().Name} {control.Name} has no screen-reader name in area {model.SelectedArea}.");
                }
            }
        });
    }

    public void Dispose() => estate.Dispose();
}

/// <summary>The seeded estate, the shown view and the fixed clock the Remote tests share.</summary>
internal static class RemoteFixtures
{
    public static (Window Window, RemoteView View) Show(RemoteViewModel model)
    {
        var view = new RemoteView { DataContext = model };
        var window = new Window { Content = view, Width = 390, Height = 844 };
        window.Show();
        return (window, view);
    }

    public static TestEstate Seeded(long recordFormat = 2)
    {
        var estate = new TestEstate(recordFormat);
        estate.Add("product", estate.OperatorId, """{"name":"Example","slug":"example","summary":"A product.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""");
        estate.Add("work-order", estate.OperatorId, """{"key":"REMOTE-TEST","kind":"ordinary","title":"Shown on the phone","intent":"Exercise Remote's home.","scope":["tests"],"exitQuestion":"Shown?","inputs":[],"deliverables":["evidence"]}""");
        return estate;
    }

    public sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    }
}

/// <summary>The phone's text-size setting scales Remote's text, within the range its layouts were checked at.</summary>
public sealed class RemoteTextScaleTests(HeadlessFixture fixture) : IDisposable
{
    private readonly TestEstate estate = RemoteFixtures.Seeded();

    [Fact]
    public async Task ThePhonesTextSizeScalesEveryTextAndStaysWithinItsRange()
    {
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            IResourceDictionary resources = Application.Current!.Resources;
            try
            {
                RemoteApp.ApplyTextScale(resources, 1.5);
                Assert.Equal(24d, resources["ControlContentThemeFontSize"]);
                Assert.Equal(21d, resources["RemoteSmallFontSize"]);
                Assert.Equal(30d, resources["RemoteHeadingFontSize"]);
                Assert.Equal(41.25d, resources["RemoteTitleFontSize"]);
                (Window window, RemoteView view) = RemoteFixtures.Show(new RemoteViewModel(connections));
                try
                {
                    Assert.Equal(24d, view.FindControl<TextBlock>("PairingResult")!.FontSize);
                    RemoteApp.ApplyTextScale(resources, 2);
                    Assert.Equal(32d, view.FindControl<TextBlock>("PairingResult")!.FontSize);
                    Assert.Equal(46.4d, view.FindControl<TextBlock>("PairingResult")!.LineHeight);
                }
                finally { window.Close(); }

                RemoteApp.ApplyTextScale(resources, 10);
                Assert.Equal(48d, resources["ControlContentThemeFontSize"]);
                RemoteApp.ApplyTextScale(resources, double.NaN);
                Assert.Equal(16d, resources["ControlContentThemeFontSize"]);
            }
            finally
            {
                RemoteApp.ApplyTextScale(resources, 1);
            }

            await Task.CompletedTask;
            return true;
        });
    }

    public void Dispose() => estate.Dispose();
}
