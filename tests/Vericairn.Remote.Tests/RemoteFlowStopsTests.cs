// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Vericairn.BookFixture;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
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
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Assert.True(model.HasStops);
            Assert.Equal(expected, model.Stops);
            StopRow stop = Assert.Single(model.Stops);
            Assert.Equal(("reserved", "accept", null), (stop.Kind, stop.Name, stop.Command));
            Assert.Equal(StateLanguage.Label("flow-stop", "reserved"), stop.KindLabel);
            Assert.DoesNotContain(run.AcceptCommandNow, stop.Detail, StringComparison.Ordinal);
            Assert.StartsWith("As of ", model.StopsAsOf, StringComparison.Ordinal);

            // The list is shown in Attention, and nothing there acts on a stop.
            ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(), l => Avalonia.Automation.AutomationProperties.GetName(l)?.StartsWith("Stops of runs", StringComparison.Ordinal) == true);
            Assert.True(list.IsEffectivelyVisible);
            Assert.Same(model.Stops, list.ItemsSource);
            RemoteVoiceOverCardTests.AssertInformationCard(window, list, stop.Heading, stop.Detail);
            window.Close();
            return true;
        });
    }

    [Theory]
    [InlineData("request")]
    [InlineData("operation")]
    public async Task RuntimeExposureStopReachesRemoteWithoutOfferingACut(string supersession)
    {
        using var estate = new FlowFixture();
        (RecordEnvelope operation, RecordEnvelope request) = ExposureStopFixture.Record(estate.Policies);
        using var connections = new FakeConnections(estate.Estate.Root);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(),
                    control => Avalonia.Automation.AutomationProperties.GetName(control) == "Exposure stops");
                Assert.True(list.IsEffectivelyVisible);
                ExposureStopView stop = Assert.IsType<ExposureStopView>(Assert.Single(list.Items));
                Assert.Contains("operation.exposure", stop.Heading, StringComparison.Ordinal);
                Assert.Contains($"operation {operation.Id} at {operation.ComputedHash}", stop.Detail, StringComparison.Ordinal);
                Assert.Contains($"operator-request {request.Id} at {request.ComputedHash}", stop.Detail, StringComparison.Ordinal);
                Assert.Contains("uncovered workspace commits (present) from fixture repository", stop.Detail, StringComparison.Ordinal);
                RemoteVoiceOverCardTests.AssertInformationCard(window, list, stop.Heading, stop.Detail);
                Assert.Empty(list.GetLogicalDescendantsOfType<Button>());
                RecordEnvelope predecessor = supersession == "request" ? request : operation;
                JsonObject body = PolicyFixture.Body(predecessor);
                if (supersession == "operation") body["status"] = "canceled";
                estate.Estate.Add(predecessor.Type, estate.Estate.BuilderId, body.ToJsonString(), supersedes: predecessor.Id);

                await model.RefreshCommand.ExecuteAsync();
                Assert.True(list.IsEffectivelyVisible);
                stop = Assert.IsType<ExposureStopView>(Assert.Single(list.Items));
                Assert.Contains($"operator-request {request.Id} at {request.ComputedHash}", stop.Detail, StringComparison.Ordinal);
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
    public async Task ABuilderReplacementUpdatesTheOnlyExposureCardOnRemote()
    {
        using var estate = new TestEstate(3);
        StoreSigner authority = estate.AdmitFileSigner();
        estate.AdmitFileSigner(estate.BuilderId, authority);
        RecordEnvelope decision = estate.Add("decision", estate.OperatorId, $$"""
            {"title":"Book pack access","statement":"Grant local engineering.","summary":"Test grant.","synthesis":"A bounded grant.",
             "effects":["Prepare the edition."],"affects":[],"decidedBy":"{{estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """, signer: authority);
        estate.Add("authority", estate.OperatorId, $$"""
            {"grantee":"{{estate.BuilderId}}","scope":["local-engineering"],"reserved":["publication"],"conditions":[],"basis":"{{decision.Id}}"}
            """, signer: authority);
        using var connections = new FakeConnections(estate.Root);
        var service = connections.Service;
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        service.Providers = new();
        var pack = new BookEffectReview
        {
            Disposition = new("Paperback edition", null, null, "The paperback stays held.", PreviewWhileHeld: true),
        };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        RecordEnvelope original = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.BuilderId, pack.Action,
            new(estate.Estate.Reference, "The first manuscript.")).Operation);
        RecordEnvelope opened = Assert.Single(service.Session.Load().Current("operator-request"), request => request.Subject == original.Reference);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            Assert.Contains(opened.Id, Assert.Single(model.ExposureStops).Detail, StringComparison.Ordinal);

            RecordEnvelope replacement = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.BuilderId, pack.Action,
                new(estate.Estate.Reference, "The replacement manuscript."), original).Operation);
            RecordEnvelope current = Assert.Single(service.Session.Load().Current("operator-request"), request => request.Subject == replacement.Reference);
            Assert.Equal(estate.BuilderId, replacement.By);
            Assert.NotEqual(original.Id, replacement.Id);
            await model.RefreshCommand.ExecuteAsync();

            ExposureStopView stop = Assert.Single(model.ExposureStops);
            Assert.Contains(current.Id, stop.Detail, StringComparison.Ordinal);
            Assert.Contains(replacement.Id, stop.Detail, StringComparison.Ordinal);
            Assert.Contains("The paperback stays held.", stop.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(opened.Id, stop.Detail, StringComparison.Ordinal);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Fact]
    public async Task ARuntimeOperationWithoutARequestKeepsItsReconciliationInRemoteStatus()
    {
        using var estate = new TestEstate(3);
        StoreSigner signer = estate.AdmitFileSigner();
        using var connections = new FakeConnections(estate.Root);
        var service = connections.Service;
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        service.Providers = new();
        var pack = new BookEffectReview { Disposition = new("Paperback edition", null, null, "The paperback stays held.") };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operator-request"))
                throw new IOException("The request write was refused.");
        };
        RecordEnvelope operation;
        try
        {
            operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, pack.Action,
                new(estate.Estate.Reference, "The first manuscript.")).Operation);
        }
        finally { service.BeforeValidatingRecords = null; }
        estate.SetClock(operation.AtTime.AddSeconds(1));
        ExposureStopFixture.ImportCancellation(estate, operation, signer);
        Assert.Empty(service.Session.Load().OfType("operator-request"));

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            ExposureStopView card = Assert.Single(model.ExposureStops);
            Assert.Contains($"operation {operation.Id} at {operation.ComputedHash}", card.Detail, StringComparison.Ordinal);
            Assert.Contains("cancellation could not be verified", card.Reason, StringComparison.Ordinal);
            Assert.Contains(card.Reason!, card.Detail, StringComparison.Ordinal);
            Assert.Equal("held", card.State);
            Assert.Equal("guidance", card.NextStepKind);
            Assert.StartsWith("Reconcile the original operation before preparing another effect.", card.NextStep, StringComparison.Ordinal);
            Assert.Contains(OperatorHeldItem.CommandLineGuidance, card.NextStep, StringComparison.Ordinal);
            Assert.Contains(card.NextStep!, card.Detail, StringComparison.Ordinal);
            Assert.Equal(0, connections.SignedWrites);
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
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(),
                    control => Avalonia.Automation.AutomationProperties.GetName(control) == "Exposure stops");
                Assert.True(list.IsEffectivelyVisible);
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

    [Theory]
    [InlineData("verified-non-dispatch", "review", true)]
    [InlineData("possible-dispatch", "reconcile", false)]
    public async Task HeldReleaseShowsTheRuntimeRouteAndHandsOffItsExactPins(string evidence, string next, bool canReview)
    {
        using var estate = new FlowFixture();
        estate.Estate.AdmitFileSigner(issuer: estate.Policies.OperatorSigner);
        (RecordEnvelope operation, RecordEnvelope request) = ExposureStopFixture.Record(estate.Policies);
        using var connections = new FakeConnections(estate.Estate.Root)
        {
            RewriteStatus = status =>
            {
                JsonObject json = JsonNode.Parse(status.Json.GetRawText())!.AsObject();
                JsonObject stop = Assert.IsType<JsonObject>(Assert.Single(json["exposureStops"]!.AsArray()));
                stop["action"] = "dispatch-release-workflow";
                stop["recovery"] = JsonSerializer.SerializeToNode(new ReleaseRecovery(operation.Id, request.Id, evidence, next), ProtocolJson.Options);
                return status with { Json = JsonSerializer.SerializeToElement(json, ProtocolJson.Options) };
            },
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = 0;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                ListBox list = Assert.Single(view.GetLogicalDescendantsOfType<ListBox>().Distinct(),
                    control => Avalonia.Automation.AutomationProperties.GetName(control) == "Held releases");
                Assert.True(list.IsEffectivelyVisible);
                var row = Assert.IsType<ExposureStopView>(Assert.Single(list.Items));
                Assert.Contains(evidence, row.Heading, StringComparison.Ordinal);
                Assert.Contains(operation.ComputedHash, row.Detail, StringComparison.Ordinal);
                Assert.Contains(request.ComputedHash, row.Detail, StringComparison.Ordinal);
                Assert.Equal(canReview, row.ReleaseReviewAvailable);

                if (canReview)
                {
                    await model.ReadActCommand.ExecuteAsync();
                    RemoteActChoice choice = Assert.Single(model.ActChoices, item => item.Item.Subject.Id == request.Id);
                    Assert.Equal("wait", choice.Choice);
                }

                model.ComposeReleaseRecoveryHandoff(row);
                Assert.True(model.HasHandoffForm);
                Assert.Contains(operation.ComputedHash, model.HandoffSubject, StringComparison.Ordinal);
                await model.PrepareHandoffCommand.ExecuteAsync();
                DesktopHandoff handoff = Assert.Single(connections.Service.DesktopHandoffs(estate.Estate.OperatorId).Handoffs);
                Assert.Equal(new AttentionReference("operation", operation.Id, operation.ComputedHash), handoff.Subject);
                Assert.Equal(new AttentionReference("operator-request", request.Id, request.ComputedHash), Assert.Single(handoff.Evidence));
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
