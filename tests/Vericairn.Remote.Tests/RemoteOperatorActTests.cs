// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Remote;

namespace Vericairn.Remote.Tests;

/// <summary>
/// OPS-24 (0.9.4): Remote offers the same reviewed list as vericairn operator act --ready: each ready item with what its signature records;
/// the person leaves items waiting or dismisses a request, and the phone's presence key signs exactly the chosen records.
/// </summary>
public sealed class RemoteOperatorActTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task AStandalonePushShowsItsHoldAndDesktopRouteWithoutAChoiceToSign(bool reviewAvailable, bool localPreviewAvailable)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string request = Ulid.NewUlid().Value;
        string operation = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        string reason = reviewAvailable
            ? localPreviewAvailable ? " is ready to review." : " exceeds Workbench's preview limit."
            : " has exact material missing from custody.";
        var held = new OperatorHeldItem("request:" + request, "effect-stop", null, "Push to Example/widget (work/topic)", "operator-request",
            new(request, hash), reviewAvailable ? "effect-review" : "effect-unavailable",
            "Operation " + operation + reason,
            reviewAvailable ? "vericairn --embedded operator done " + request : "vericairn changes observe --cancel <reason>", [])
        { LocalPreviewAvailable = localPreviewAvailable };
        using var connections = new FakeConnections(estate.Root) { RewriteActListing = list => list with { Held = [held] } };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                view.GetControl<RemoteExpander>("ReadyDisclosure").IsExpanded = true;
                await model.ReadActCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);

                ItemsControl stops = Assert.Single(view.GetVisualDescendants().OfType<ItemsControl>(),
                    control => AutomationProperties.GetName(control) == "Held effects");
                SelectableTextBlock card = Assert.Single(stops.GetVisualDescendants().OfType<SelectableTextBlock>());
                Assert.True(card.IsEffectivelyVisible);
                Assert.Contains(operation, card.Text, StringComparison.Ordinal);
                Assert.Contains(held.Title, card.Text, StringComparison.Ordinal);
                if (localPreviewAvailable)
                    Assert.Contains("open the exact effect review in Workbench's Operator act", card.Text, StringComparison.Ordinal);
                else
                {
                    Assert.Contains(reviewAvailable ? "exceeds Workbench's preview limit" : "missing from custody", card.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("open the exact effect review", card.Text, StringComparison.Ordinal);
                }
                Assert.Contains(held.Clears, card.Text, StringComparison.Ordinal);
                Assert.Empty(model.ActChoices);
                Assert.False(model.SignActCommand.CanExecute(null));
                Assert.Equal(0, connections.PreparedCalls);
                Assert.Equal(0, connections.SignedWrites);
            }
            finally { window.Close(); }
            return true;
        });
    }

    [Fact]
    public async Task ReadyItemErrorsLeaveVerifiedHeldEffectsVisibleAfterClearingTheReviewedAct()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        Ask(estate, "Read the draft?", "Read it.");
        const string guidance = "Resolve the estate's record errors and refresh the held items.";
        OperatorHeldItem held = Reconciliation("The original effect needs reconciliation.", guidance) with { NextStepKind = "guidance" };
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();
            Assert.Single(model.ActChoices);
            model.ActReviewed = true;
            connections.RewriteActListing = list => list with
            {
                Problem = new("rejected", "The estate has record errors.", []), Held = [held],
            };

            await model.ReadActCommand.ExecuteAsync();

            Assert.Contains("The estate has record errors.", model.ReadActMessage, StringComparison.Ordinal);
            string status = Assert.Single(model.ActEffectStops);
            Assert.Contains(held.Reason, status, StringComparison.Ordinal);
            Assert.Contains(guidance, status, StringComparison.Ordinal);
            Assert.DoesNotContain("On the runtime's Mac, run", status, StringComparison.Ordinal);
            Assert.Empty(model.ActChoices);
            Assert.False(model.ActReviewed);
            Assert.False(model.SignActCommand.CanExecute(null));
            Assert.Equal(0, connections.PreparedCalls);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Fact]
    public async Task ContestedRuntimeSuccessorsKeepTheirOperationCardWithoutReadyChoices()
    {
        using var estate = new TestEstate(3);
        StoreSigner signer = estate.AdmitFileSigner();
        using var connections = new FakeConnections(estate.Root);
        var service = connections.Service;
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        service.Providers = new();
        var pack = new BookEffectReview { Disposition = new("Paperback edition", null, null, "The paperback stays held.", PreviewWhileHeld: true) };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, pack.Action,
            new(estate.Estate.Reference, "The first manuscript.")).Operation);
        estate.SetClock(operation.AtTime.AddSeconds(1));
        ExposureStopFixture.ImportCancellation(estate, operation, signer);
        ExposureStopFixture.ImportCancellation(estate, operation, signer);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();
            string card = Assert.Single(model.ActEffectStops);
            Assert.Contains(operation.ComputedHash, card, StringComparison.Ordinal);
            Assert.Contains("Reconcile the original operation's record lineage", card, StringComparison.Ordinal);
            Assert.DoesNotContain("open the exact effect review", card, StringComparison.Ordinal);
            Assert.Empty(model.ActChoices);
            Assert.False(model.SignActCommand.CanExecute(null));
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Fact]
    public async Task ARenderedHoldOffersTheDesktopPreviewWithoutAnApprovalCommand()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string request = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        var held = new OperatorHeldItem("request:" + request, OperatorHeldItem.EffectStop, null, "Push to Example/widget", "operator-request",
            new(request, hash), OperatorHeldItem.EffectUnavailable, "The exact rendering is available. The push stays held.", "", [])
            { LocalPreviewAvailable = true };
        using var connections = new FakeConnections(estate.Root) { RewriteActListing = list => list with { Held = [held] } };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();

            string status = Assert.Single(model.ActEffectStops);
            Assert.Contains(held.Reason, status, StringComparison.Ordinal);
            Assert.Contains("open the exact effect review in Workbench's Operator act", status, StringComparison.Ordinal);
            Assert.DoesNotContain("operator done", status, StringComparison.Ordinal);
            Assert.Empty(model.ActChoices);
            Assert.False(model.SignActCommand.CanExecute(null));
            return true;
        });
    }

    [Theory]
    [InlineData("Use the addressed operator's admitted signing session to cancel the held effect, or leave it waiting.")]
    [InlineData("Reconcile the open reading run before canceling the held effect from this signing session.")]
    public async Task HeldEffectGuidanceIsDisplayedAsText(string guidance)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        OperatorHeldItem held = Reconciliation("The exact effect remains held.", guidance) with { NextStepKind = "guidance" };
        using var connections = new FakeConnections(estate.Root) { RewriteActListing = list => list with { Held = [held] } };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();

            string status = Assert.Single(model.ActEffectStops);
            Assert.Contains(guidance, status, StringComparison.Ordinal);
            Assert.DoesNotContain("run\n" + guidance, status, StringComparison.Ordinal);
            Assert.Empty(model.ActChoices);
            return true;
        });
    }

    [Fact]
    public async Task AReconciliationWithoutAnApplicableCommandShowsOnlyItsReason()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        OperatorHeldItem held = Reconciliation("The original receiver identity is unavailable.", string.Empty);
        using var connections = new FakeConnections(estate.Root) { RewriteActListing = list => list with { Held = [held] } };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();

            string status = Assert.Single(model.ActEffectStops);
            Assert.Contains(held.Reason, status, StringComparison.Ordinal);
            Assert.DoesNotContain("On the runtime's Mac", status, StringComparison.Ordinal);
            Assert.DoesNotContain("On the runtime's desktop", status, StringComparison.Ordinal);
            Assert.Empty(model.ActChoices);
            return true;
        });
    }

    [Fact]
    public async Task AChangedReadyListingPublishesItsCurrentHeldStatusBeforeNotifyingEitherHasChanged()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope first = Ask(estate, "First?", "Take the first.");
        OperatorHeldItem previous = Reconciliation("The original receiver can be observed.", "vericairn changes observe");
        OperatorHeldItem current = previous with { Reason = "The original receiver identity is unavailable.", Clears = string.Empty };
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RewriteActListing = list => list with { Held = [previous] },
        };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();
            Assert.Single(model.ActChoices);
            Assert.Contains(previous.Reason, Assert.Single(model.ActEffectStops), StringComparison.Ordinal);
            model.ActReviewed = true;
            RecordEnvelope second = Ask(estate, "Second?", "Take the second.");
            connections.RewriteActListing = list => list with { Held = [current] };

            var observed = new List<(string[] Ready, string[] Held)>();
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName is nameof(RemoteViewModel.ActChoices) or nameof(RemoteViewModel.ActEffectStops))
                    observed.Add(([.. model.ActChoices.Select(choice => choice.Item.Id)], [.. model.ActEffectStops]));
            };

            await model.SignActCommand.ExecuteAsync();

            Assert.NotEmpty(observed);
            Assert.All(observed, listing =>
            {
                Assert.Equal(["answer:" + first.Id, "answer:" + second.Id], listing.Ready);
                string status = Assert.Single(listing.Held);
                Assert.Contains(current.Reason, status, StringComparison.Ordinal);
                Assert.DoesNotContain(previous.Clears, status, StringComparison.Ordinal);
            });
            Assert.Equal(0, connections.PreparedCalls);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Fact]
    public async Task ReadingReadyItemsShowsTheRuntimesUnfinishedOperatorActionThenClearsIt()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        string id = Ulid.NewUlid().Value;
        const string active = "operator-record:active";
        const string identity = "operator-record:prepared-test";
        string hash = "sha256:" + new string('a', 64);
        var live = connections.Service.Session.Live;
        // Seed the local checkpoint of an action stopped before the runtime published its record.
        live.SetMeta(identity, JsonSerializer.Serialize(new
        {
            id, hash, at = "2026-12-13T00:00:00Z", type = "decision", by = estate.OperatorId,
            product = id, productHash = hash, repositoryHash = hash, branch = "operator/" + id,
            basis = new { branch = "main", head = new string('a', 40) },
        }));
        live.SetMeta(active, identity);
        OperatorUnfinishedAction unfinished = Assert.IsType<OperatorUnfinishedAction>(connections.Service.OperatorUnfinished().Action);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                view.GetControl<RemoteExpander>("ReadyDisclosure").IsExpanded = true;
                await model.ReadActCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                SelectableTextBlock status = view.GetControl<SelectableTextBlock>("UnfinishedActionStatusText");
                Assert.True(status.IsEffectivelyVisible);
                Assert.Contains(unfinished.Summary, status.Text, StringComparison.Ordinal);
                Assert.Contains(unfinished.NextStep, status.Text, StringComparison.Ordinal);

                live.SetMeta(active, string.Empty);
                await model.ReadActCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                Assert.False(status.IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
            }
            return true;
        });
    }

    [Fact]
    public async Task TheReviewedListSignsTheChosenRecordsWithThePresenceKeyAndNothingElse()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope first = Ask(estate, "First?", "Take the first.");
        RecordEnvelope second = Ask(estate, "Second?", "Take the second.");
        RecordEnvelope request = Request(estate);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();
            Assert.Equal(["answer:" + first.Id, "answer:" + second.Id, "request:" + request.Id], model.ActChoices.Select(c => c.Item.Id));
            Assert.Equal(["sign", "wait", "dismiss"], model.ActChoices[2].Choices);
            Assert.Equal(["sign", "wait"], model.ActChoices[0].Choices);
            model.ActChoices[1].Choice = "wait";
            model.ActChoices[2].Choice = "dismiss";
            model.ActReviewed = true;
            Assert.False(model.SignActCommand.CanExecute(null));
            model.ActChoices[2].Reason = "No longer needed.";
            model.ActReviewed = true;
            Assert.True(model.SignActCommand.CanExecute(null));
            Assert.Contains("signs 1 and dismisses 1 of 3 ready items", model.ActReview, StringComparison.Ordinal);

            await model.SignActCommand.ExecuteAsync();

            EstateModel after = estate.Load();
            Assert.Equal(0, after.Findings.Errors);
            Assert.Equal(2, connections.SignedWrites);
            RecordEnvelope decision = Assert.Single(after.Current("decision"));
            Assert.Equal(first.Id, OperatorAnswers.Of(decision)!.Ask);
            RecordEnvelope close = Assert.Single(after.OfType("operator-request-close"));
            Assert.Equal(("dismissed", "No longer needed."), (EstateModel.BodyString(close, "outcome"), EstateModel.BodyString(close, "reason")));
            Assert.All(new[] { decision, close }, r => Assert.Equal(model.Selected!.Connection.PresenceDevice, Assert.Single(r.Signatures).Device));
            Assert.Equal("open", Asks.State(after, second).State);
            Assert.Equal(["answer:" + second.Id], model.ActChoices.Select(c => c.Item.Id));
            Assert.StartsWith("Act ", model.ActMessage, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public async Task AnItemChangedSinceItWasShownRefusesTheActBeforeAnySignature()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        Ask(estate, "First?", "Take the first.");
        RecordEnvelope second = Ask(estate, "Second?", "Take the second.");
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();
            model.ActChoices[1].Choice = "wait";
            model.ActReviewed = true;
            estate.Add("ask", estate.BuilderId, second.Body.GetRawText().Replace("\"open\"", "\"notified\"", StringComparison.Ordinal), supersedes: second.Id);

            await model.SignActCommand.ExecuteAsync();

            Assert.Equal(0, connections.PreparedCalls);
            Assert.Empty(estate.Load().Current("decision"));
            Assert.Contains("changed since the act showed it", model.ActMessage, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public void AnAcceptanceStartsWaitingUntilThePersonSelectsItAndShowsItsReviews()
    {
        var review = new Protocol.OperatorActReview("01M7ZZZZZZZZZZZZZZZZZZZZZ1", "sha256:" + new string('b', 64), "01M7ZZZZZZZZZZZZZZZZZZZZZ2", "pass", "independent-agent", "sha256:" + new string('a', 64));
        var acceptance = new Protocol.OperatorActItem("close:STEP-1", "close", "op", "STEP-1 result", "an acceptance", "acceptance", "result",
            new("01M7ZZZZZZZZZZZZZZZZZZZZZ3", "sha256:" + new string('a', 64)), [new(review.Id, review.Hash)], false, false, Reviews: [review]);
        var choice = new RemoteActChoice(acceptance);

        Assert.Equal("wait", choice.Choice);
        Assert.Equal("sign", new RemoteActChoice(acceptance with { Id = "answer:x", Kind = "answer", RecordType = "decision" }).Choice);
        Assert.Contains($"Review {review.Id} at {review.Hash} by {review.By}: pass, independent-agent, of {review.SubjectHash}", choice.Label, StringComparison.Ordinal);
    }

    private static OperatorHeldItem Reconciliation(string reason, string command)
    {
        string request = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        return new("request:" + request, OperatorHeldItem.EffectStop, null, "Push to Example/widget (work/topic)",
            "operator-request", new(request, hash), OperatorHeldItem.EffectReconcile, reason, command, []);
    }

    private static RecordEnvelope Ask(TestEstate estate, string question, string recommendation) => estate.Add("ask", estate.BuilderId,
        JsonSerializer.Serialize(new { to = estate.OperatorId, question, recommendation, consequence = "The work waits.", state = "open" }));

    private static RecordEnvelope Request(TestEstate estate) =>
        estate.Add("operator-request", estate.BuilderId, RequestBody(estate, 1).ToJsonString(), estate.Load().Current("work-order").Single().Reference);

    /// <summary>An action request put to the operator, as the record library's request fixtures write it.</summary>
    internal static System.Text.Json.Nodes.JsonObject RequestBody(TestEstate estate, int number) => new()
    {
        ["to"] = estate.OperatorId, ["askedBy"] = estate.BuilderId, ["action"] = "Perform action " + number,
        ["why"] = "Finish the requested work.", ["recommendation"] = "Recommended action " + number,
        ["consequence"] = "The work waits.", ["kind"] = "action", ["destination"] = "The work's destination",
        ["content"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
        {
            ["kind"] = "text", ["text"] = "Exact draft.", ["hash"] = Vericairn.Records.Hashing.ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes("Exact draft.")),
        }),
    };
}
