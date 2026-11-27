// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Vericairn.Presentation;
using Vericairn.Protocol;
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
    public async Task RemoteShowsTheExposureStopFromStatusWithoutOfferingACut()
    {
        using var estate = new FlowFixture();
        string operation = estate.Work.Id;
        string request = estate.Goal.Id;
        string hash = estate.Work.ComputedHash;
        using var connections = new FakeConnections(estate.Estate.Root)
        {
            RewriteStatus = status =>
            {
                JsonObject json = JsonNode.Parse(status.Json.GetRawText())!.AsObject();
                json["exposureStops"] = JsonSerializer.SerializeToNode(new[]
                {
                    new
                    {
                        operation = new { type = "operation", id = operation, hash },
                        request = new { type = "operator-request", id = request, hash },
                        action = "push",
                        code = "operation.exposure",
                        reason = "This effect waits for a person's review.",
                        exposure = new
                        {
                            verdict = "stop",
                            facts = new[] { new { kind = "reads", name = "uncovered workspace commits", state = "present", source = $"record {hash}" } },
                        },
                    },
                }, ProtocolJson.Options);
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
                string stop = Assert.Single(list.Items.Cast<object>()).ToString()!;
                Assert.Contains("operation.exposure", stop, StringComparison.Ordinal);
                Assert.Contains($"operation {operation} at {hash}", stop, StringComparison.Ordinal);
                Assert.Contains($"operator-request {request} at {hash}", stop, StringComparison.Ordinal);
                Assert.Contains($"uncovered workspace commits (present) from record {hash}", stop, StringComparison.Ordinal);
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
