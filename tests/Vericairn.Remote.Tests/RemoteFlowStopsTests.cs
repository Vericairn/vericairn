// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

/// <summary>
/// Remote shows a run's stops (the estate's design/flow.md § 8; design/release-procedure.md § 8): the operator's next reserved step, from
/// the same canonical status every surface reads, as of its newest record and without the command a live read shows, in the state
/// language; Remote carries none of them out.
/// </summary>
public sealed class RemoteFlowStopsTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task RemoteShowsTheOperatorsNextReservedStepAsCanonicalStatusDoes()
    {
        using FlowFixture run = FlowFixture.AtAcceptance();
        using var connections = new FakeConnections(run.Estate.Root);
        IReadOnlyList<StopRow> expected = EstateView.From(connections.Service.Status(), "now").Stops;
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Assert.True(model.HasStops);
            Assert.Equal(expected, model.Stops);
            StopRow stop = Assert.Single(model.Stops);
            Assert.Equal(("reserved", "accept", null), (stop.Kind, stop.Name, stop.Command));
            Assert.Equal(StateLanguage.Label("flow-stop", "reserved"), stop.KindLabel);
            Assert.DoesNotContain(run.AcceptCommandNow, stop.Detail, StringComparison.Ordinal);
            Assert.StartsWith("As of ", model.StopsAsOf, StringComparison.Ordinal);

            // The list is shown on the phone's home, and nothing there acts on a stop.
            ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(), l => Avalonia.Automation.AutomationProperties.GetName(l)?.StartsWith("Stops of runs", StringComparison.Ordinal) == true);
            Assert.True(list.IsVisible);
            Assert.Same(model.Stops, list.ItemsSource);
            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task RuntimeExposureStopReachesRemoteWithoutOfferingACut()
    {
        using var estate = new FlowFixture();
        string by = estate.Estate.OperatorId;
        RecordEnvelope operation = estate.Estate.Add("operation", by, """
            {"action":"push","provider":"git","intent":"Push the test changes.","target":{"branch":"main"},
             "status":"not-started","exposure":{"verdict":"stop","facts":[
               {"kind":"reads","name":"uncovered workspace commits","state":"present","source":"fixture repository"}]},
             "evidence":[{"summary":"Test intent."}]}
            """);
        var requestBody = new JsonObject
        {
            ["to"] = by, ["askedBy"] = by, ["action"] = "Review the push.", ["kind"] = "action",
            ["why"] = "The push carries outside text and private material.", ["recommendation"] = "Review the exact changes.",
            ["consequence"] = "The push waits.", ["destination"] = "fixture repository",
            ["content"] = new JsonArray(new JsonObject { ["kind"] = "file", ["name"] = "review.md", ["hash"] = operation.ComputedHash }),
        };
        RecordEnvelope request = estate.Estate.Add("operator-request", by, requestBody.ToJsonString(), operation.Reference);
        using var connections = new FakeConnections(estate.Estate.Root);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(),
                    control => Avalonia.Automation.AutomationProperties.GetName(control) == "Exposure stops");
                Assert.True(list.IsVisible);
                ExposureStopView stop = Assert.IsType<ExposureStopView>(Assert.Single(list.Items));
                Assert.Contains("operation.exposure", stop.Heading, StringComparison.Ordinal);
                Assert.Contains($"operation {operation.Id} at {operation.ComputedHash}", stop.Detail, StringComparison.Ordinal);
                Assert.Contains($"operator-request {request.Id} at {request.ComputedHash}", stop.Detail, StringComparison.Ordinal);
                Assert.Contains("uncovered workspace commits (present) from fixture repository", stop.Detail, StringComparison.Ordinal);
                Assert.Empty(list.GetLogicalDescendantsOfType<Button>());
                Assert.Equal(0, connections.SignedWrites);
            }
            finally
            {
                window.Close();
            }
            return true;
        });
    }

    [Fact]
    public async Task RemoteReportsAnExposureStopItCannotRender()
    {
        using var estate = new FlowFixture();
        using var connections = new FakeConnections(estate.Estate.Root)
        {
            RewriteStatus = status =>
            {
                JsonObject json = JsonNode.Parse(status.Json.GetRawText())!.AsObject();
                json["exposureStops"] = new JsonArray(new JsonObject { ["action"] = "push", ["code"] = "operation.exposure" });
                return status with { Json = JsonSerializer.SerializeToElement(json, ProtocolJson.Options) };
            },
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(),
                    control => Avalonia.Automation.AutomationProperties.GetName(control) == "Exposure stops");
                Assert.True(list.IsVisible);
                ExposureStopView stop = Assert.IsType<ExposureStopView>(Assert.Single(list.Items));
                Assert.Contains("could not render", stop.Heading + " " + stop.Detail, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(list.GetLogicalDescendantsOfType<Button>());

                connections.RewriteStatus = null;
                await model.RefreshCommand.ExecuteAsync();
                Assert.False(list.IsVisible);
                Assert.Equal(0, connections.SignedWrites);
            }
            finally
            {
                window.Close();
            }
            return true;
        });
    }

}

internal static class LogicalTree
{
    public static IEnumerable<T> GetLogicalDescendantsOfType<T>(this Avalonia.LogicalTree.ILogical root) where T : class =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<T>();
}
