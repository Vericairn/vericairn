// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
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
    [Fact]
    public void TheAskShowsItsPinnedEvidenceAlongsideTheQuestion()
    {
        const string question = "Which findings need review?";
        const string final = "The final finding from the pinned observation.";
        string actor = Ulid.NewUlid().Value;
        string ask = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        var item = new OperatorActItem("answer:" + ask, "answer", actor, question, "Answers the ask", "decision", "ask",
            new(ask, hash), [], false, false, question, "Review the observation.", hash)
        { SubjectEvidence = ["The first finding.", final] };

        string label = new RemoteActChoice(item).Label;

        Assert.Contains(question, label, StringComparison.Ordinal);
        Assert.Contains(final, label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARepositoryPublicationNamesItsSeparateCloseCommandWithoutAnActChoice()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope publication = estate.AddRepositoryPublicationRequest();
        using var connections = new FakeConnections(estate.Root);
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
                Assert.Empty(model.ActChoices);
                Assert.False(model.SignActCommand.CanExecute(null));
                var guidance = view.GetControl<SelectableTextBlock>("RepositoryPublicationGuidanceText");
                Assert.True(guidance.IsEffectivelyVisible);
                Assert.Contains($"operator done {publication.Id}", guidance.Text, StringComparison.Ordinal);
                Assert.Equal(0, connections.SignedWrites);
                return true;
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ReadyItemErrorsClearTheReviewedAct()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        Ask(estate, "Read the draft?", "Read it.");
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();
            Assert.Single(model.ActChoices);
            model.ActReviewed = true;
            connections.RewriteActListing = list => list with
            {
                Problem = new("rejected", "The estate has record errors.", []),
            };

            await model.ReadActCommand.ExecuteAsync();

            Assert.Contains("The estate has record errors.", model.ReadActMessage, StringComparison.Ordinal);
            Assert.Empty(model.ActChoices);
            Assert.False(model.ActReviewed);
            Assert.False(model.SignActCommand.CanExecute(null));
            Assert.Equal(0, connections.PreparedCalls);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableSignedHoldRemainsVisibleWithReconciliationGuidance(bool requestPending)
    {
        using var estate = new TestEstate(3);
        estate.AdmitFileSigner();
        using var connections = new FakeConnections(estate.Root);
        var service = connections.Service;
        service.KeyStores = [new FileKeyStore(service.Session.Home)];
        service.Providers = new();
        var pack = new BookEffectReview();
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        if (requestPending)
            service.BeforeValidatingRecords = records =>
            {
                if (records.Any(record => record.Envelope.Type == "operator-request"))
                    throw new IOException("The request write was interrupted.");
            };

        RecordEnvelope operation;
        try
        {
            operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, pack.Action,
                new(estate.Estate.Reference, "The first manuscript.")).Operation);
        }
        finally { service.BeforeValidatingRecords = null; }
        Assert.Equal(requestPending ? 0 : 1, service.Session.Load().OfType("operator-request").Count());
        ExposureStopFixture.ImportDuplicate(estate, operation);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();

            var card = Assert.Single(model.ExposureStops);
            Assert.Contains(operation.ComputedHash, card.Detail, StringComparison.Ordinal);
            Assert.Contains("holds manuscript is present", card.Detail, StringComparison.Ordinal);
            Assert.Contains("Reconcile", card.Detail, StringComparison.Ordinal);
            Assert.Contains(OperatorHeldItem.CommandLineGuidance, card.Detail, StringComparison.Ordinal);
            Assert.Equal("guidance", card.NextStepKind);
            Assert.Empty(model.ActChoices);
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
            var card = Assert.Single(model.ExposureStops);
            Assert.Contains(operation.ComputedHash, card.Detail, StringComparison.Ordinal);
            Assert.Contains("lineage", card.Detail, StringComparison.Ordinal);
            Assert.Contains(OperatorHeldItem.CommandLineGuidance, card.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("open the exact effect review", card.Detail, StringComparison.Ordinal);
            Assert.Empty(model.ActChoices);
            Assert.False(model.SignActCommand.CanExecute(null));
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryRefreshShowsOnlyCurrentHeldStatusAfterCancellationOrReplacement(bool replaced)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        var previous = new AttentionReference("operation", Ulid.NewUlid().Value, "sha256:" + new string('a', 64));
        var replacement = new AttentionReference("operation", Ulid.NewUlid().Value, "sha256:" + new string('b', 64));
        var request = new AttentionReference("operator-request", Ulid.NewUlid().Value, "sha256:" + new string('c', 64));
        const string previousReason = "The original outgoing material is held.";
        const string replacementReason = "The replacement's material needs a new review.";
        const string previousCommand = "vericairn changes observe --cancel earlier";
        const string replacementCommand = "vericairn changes observe --cancel replacement";
        var oldActItem = new OperatorHeldItem("request:" + request.Id, OperatorHeldItem.EffectStop, null, "Held change",
            request.Type, new(request.Id, request.Hash!), OperatorHeldItem.EffectUnavailable, previousReason, previousCommand, [])
            { NextStepKind = "command", LocalPreviewAvailable = true };

        using var connections = new FakeConnections(estate.Root) { RewriteActListing = list => list with { Held = [oldActItem] } };
        bool refreshed = false;
        connections.RewriteStatus = status =>
        {
            JsonObject document = JsonNode.Parse(status.Json.GetRawText())!.AsObject();
            ExposureStopRow? stop = !refreshed ? Row(previous, previousReason, previousCommand, request)
                : replaced ? Row(replacement, replacementReason, replacementCommand, null) : null;
            document["exposureStops"] = JsonSerializer.SerializeToNode(stop is null ? [] : new[] { stop }, ProtocolJson.Options);
            return status with { Json = JsonSerializer.SerializeToElement(document, ProtocolJson.Options) };
        };
        const string at = "2026-12-16T15:00:00Z";
        connections.NotificationAttention = new(estate.OperatorId, at, [
            new("operator-request", "Held change", previousReason, "held", at, previousCommand,
                request.Type, request.Id, "first") { NextActionKind = "command" },
        ]);

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                view.GetControl<RemoteExpander>("ReadyDisclosure").IsExpanded = true;
                await model.ReadActCommand.ExecuteAsync();
                Assert.Contains(previousReason, Assert.Single(model.ExposureStops).Detail, StringComparison.Ordinal);

                refreshed = true;
                connections.NotificationAttention = new(estate.OperatorId, at, replaced ? [
                    new("operator-request", "Replacement held", replacementReason, "held", at, replacementCommand,
                        replacement.Type, replacement.Id, "second") { NextActionKind = "command" },
                ] : []);
                await model.RefreshCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);

                if (replaced)
                {
                    var stop = Assert.Single(model.ExposureStops);
                    Assert.Contains(replacement.Id, stop.Detail, StringComparison.Ordinal);
                    Assert.Contains(replacementReason, stop.Detail, StringComparison.Ordinal);
                    Assert.Contains("command line", stop.Detail, StringComparison.Ordinal);
                    Assert.DoesNotContain(replacementCommand, stop.Detail, StringComparison.Ordinal);
                    // Remote defers held commands: neither the exact recovery nor the complete review command appears.
                    Assert.DoesNotContain("--recover", stop.Detail, StringComparison.Ordinal);
                    Assert.DoesNotContain("--complete", stop.Detail, StringComparison.Ordinal);
                    Assert.Null(stop.RecoveryCommand);
                    Assert.Null(stop.CompleteReviewCommand);
                    Assert.DoesNotContain(previous.Id, stop.Detail, StringComparison.Ordinal);
                    Assert.Equal(OperatorHeldItem.CommandLineGuidance, Assert.Single(model.Attention).NextAction);
                }
                else
                {
                    Assert.Empty(model.ExposureStops);
                    Assert.Empty(model.Attention);
                }

                Assert.DoesNotContain(view.GetVisualDescendants().OfType<ItemsControl>(),
                    control => AutomationProperties.GetName(control) == "Held effects");
                Assert.Empty(model.ActChoices);
                Assert.Equal(0, connections.SignedWrites);
            }
            finally { window.Close(); }
            return true;
        });

        static ExposureStopRow Row(AttentionReference operation, string reason, string command, AttentionReference? currentRequest) =>
            new(operation, currentRequest, "Outward effect", "operation.exposure", reason, JsonSerializer.SerializeToElement(new { }))
            {
                State = "held", NextStep = command, NextStepKind = "command",
                RecoveryCommand = $"vericairn changes push --recover {operation.Id} --by operator",
                CompleteReviewCommand = $"vericairn operator review {operation.Id} --complete",
            };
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
        const string question = "How should the target findings be resolved?";
        const string recommendation = "Review the target history.";
        const string finding = "A target commit has no recorded checked merge.";
        RecordEnvelope audit = estate.Add("operation", estate.OperatorId, JsonSerializer.Serialize(new
        {
            provider = "fixture", action = "inspect-items", identity = "fixture:target-audit", intent = "Inspect the target.",
            status = "not-started", target = new { showEvidenceInAsk = "true" }, evidence = new[] { new { summary = finding } },
        }));
        RecordEnvelope first = Ask(estate, question, recommendation, audit.Reference);
        RecordEnvelope second = Ask(estate, "Second?", "Take the second.");
        RecordEnvelope request = Request(estate);
        JsonObject publicationBody = RequestBody(estate, 2);
        publicationBody["kind"] = "publication";
        publicationBody["destination"] = "Book catalog\nDigital editions";
        RecordEnvelope publication = estate.Add("operator-request", estate.BuilderId, publicationBody.ToJsonString(),
            request.Subject);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await model.ReadActCommand.ExecuteAsync();
            Assert.Equal(["answer:" + first.Id, "answer:" + second.Id, "request:" + request.Id, "request:" + publication.Id],
                model.ActChoices.Select(c => c.Item.Id));
            RemoteActChoice answer = model.ActChoices[0];
            Assert.Equal(["sign", "wait"], answer.Choices);
            Assert.Contains(question, answer.Label, StringComparison.Ordinal);
            Assert.Contains($"Subject: ask {first.Id} at {first.ComputedHash}", answer.Label, StringComparison.Ordinal);
            Assert.Contains($"Recommendation {OperatorAnswers.RecommendationHash(first)}: {recommendation}", answer.Label,
                StringComparison.Ordinal);
            Assert.Contains("Pinned evidence: " + finding, answer.Label, StringComparison.Ordinal);

            RemoteActChoice publicationChoice = model.ActChoices[3];
            Assert.Contains($"Subject: operator-request {publication.Id} at {publication.ComputedHash}", publicationChoice.Label,
                StringComparison.Ordinal);
            Assert.Contains("operator act --link", publicationChoice.Label, StringComparison.Ordinal);
            Assert.Contains(@"Intended destination: Book catalog\nDigital editions", publicationChoice.Label, StringComparison.Ordinal);
            Assert.Equal(["wait", "dismiss"], publicationChoice.Choices);
            Assert.Equal("wait", publicationChoice.Choice);
            publicationChoice.Choice = "sign";
            Assert.Equal("wait", publicationChoice.Choice);

            model.ActReviewed = true;
            publicationBody["why"] = "The publication request now has a different reason.";
            RecordEnvelope revisedPublication = estate.Add("operator-request", estate.BuilderId, publicationBody.ToJsonString(),
                publication.Subject, publication.Id);
            await model.SignActCommand.ExecuteAsync();
            Assert.Contains("changed since the act showed it", model.ActMessage, StringComparison.Ordinal);
            Assert.Equal(0, connections.PreparedCalls);
            Assert.Equal(0, connections.SignedWrites);
            Assert.False(model.ActReviewed);

            RemoteActChoice action = model.ActChoices[2];
            Assert.Equal(["sign", "wait", "dismiss"], action.Choices);
            Assert.Equal("sign", action.Choice);
            Assert.Equal(revisedPublication.ComputedHash, model.ActChoices[3].Item.Subject.Hash);
            Assert.Equal("wait", model.ActChoices[3].Choice);
            model.ActChoices[1].Choice = "wait";
            action.Choice = "dismiss";
            model.ActReviewed = true;
            Assert.False(model.SignActCommand.CanExecute(null));
            action.Reason = "No longer needed.";
            model.ActReviewed = true;
            Assert.True(model.SignActCommand.CanExecute(null));
            Assert.Contains("signs 1 and dismisses 1 of 4 ready items", model.ActReview, StringComparison.Ordinal);

            await model.SignActCommand.ExecuteAsync();

            EstateModel after = estate.Load();
            Assert.Equal(0, after.Findings.Errors);
            Assert.Equal(2, connections.SignedWrites);
            RecordEnvelope decision = Assert.Single(after.Current("decision"));
            Assert.Equal(first.Id, OperatorAnswers.Of(decision)!.Ask);
            RecordEnvelope close = Assert.Single(after.OfType("operator-request-close"));
            Assert.Equal(request.Reference, close.Subject);
            Assert.Equal(("dismissed", "No longer needed."), (EstateModel.BodyString(close, "outcome"), EstateModel.BodyString(close, "reason")));
            Assert.All(new[] { decision, close }, r => Assert.Equal(model.Selected!.Connection.PresenceDevice, Assert.Single(r.Signatures).Device));
            Assert.Equal("open", Asks.State(after, second).State);
            Assert.Equal(["answer:" + second.Id, "request:" + revisedPublication.Id], model.ActChoices.Select(c => c.Item.Id));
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

    [Theory]
    [InlineData("acceptance", null, false, "wait")]
    [InlineData("operator-request-close", "Book catalog", false, "wait")]
    [InlineData("operator-request-close", null, true, "wait")]
    [InlineData("operator-request-close", null, false, "sign")]
    public void AnAcceptanceAPublicationRequestAndAReleaseApprovalEachStartWaiting(string recordType, string? destination,
        bool releaseApproval, string starts)
    {
        var item = new OperatorActItem("item:1", "request", "op", "An item", "its record", recordType, "operator-request",
            new("01M7ZZZZZZZZZZZZZZZZZZZZZ4", "sha256:" + new string('a', 64)), [], false, true) { PublicationDestination = destination };

        Assert.Equal(starts, new RemoteActChoice(item, waitForReview: releaseApproval).Choice);
    }

    private static RecordEnvelope Ask(TestEstate estate, string question, string recommendation, RecordReference? subject = null) =>
        estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId, question, recommendation, consequence = "The work waits.", state = "open",
        }), subject);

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
