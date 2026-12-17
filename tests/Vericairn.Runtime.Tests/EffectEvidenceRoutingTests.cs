// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>Attempt evidence and its authority route by the exact action and provider.</summary>
public sealed class EffectEvidenceRoutingTests
{
    private const string Distributor = "book-distribution";
    private const string Press = "book-press";

    [Fact]
    public void OneProvidersAuthoritativeReaderLeavesAnotherProviderOnTheOrdinaryFence()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = Install(service);
        service.Providers.RegisterEffectAttemptEvidence(pack.Action, Distributor,
            context => new(context.Attempt.Reference, EffectAttemptState.NeverDispatched));
        string by = estate.OperatorId;

        RecordEnvelope distributed = Hold(service, by, pack, Distributor, "paperback-distributed", "The first manuscript.");
        RecordEnvelope pressed = Hold(service, by, pack, Press, "paperback-pressed", "The second manuscript.");

        // Admission records the authority the exact route requires and fences the other provider's intent.
        Assert.True(EffectReviewPolicy.RequiresAuthoritativeEvidence(distributed));
        Assert.False(EffectReviewPolicy.RequiresAuthoritativeEvidence(pressed));
        Assert.False(File.Exists(InitialFencePath(service, distributed)));
        Assert.True(File.Exists(InitialFencePath(service, pressed)));
        Assert.All(Rows(service, by, distributed, pressed), row => Assert.NotEqual(OperatorHeldItem.EffectReconcile, row.Hold));

        // Without the distributor's reader, its pinned authority stays in reconciliation. The fenced provider is unaffected.
        service.Providers = new();
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        OperatorHeldItem[] rows = Rows(service, by, distributed, pressed);
        Assert.Equal(OperatorHeldItem.EffectReconcile, rows[0].Hold);
        Assert.Contains("Non-dispatch could not be verified", rows[0].Reason, StringComparison.Ordinal);
        Assert.NotEqual(OperatorHeldItem.EffectReconcile, rows[1].Hold);
    }

    [Fact]
    public void AServiceReaderKeepsItsExactRouteBesideAnotherProvidersRegisteredReader()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = Install(service);
        service.RegisterEffectAttemptEvidence(pack.Action, Press, context => new(context.Attempt.Reference, EffectAttemptState.NeverDispatched));
        string by = estate.OperatorId;
        RecordEnvelope pressed = Hold(service, by, pack, Press, "paperback-pressed", "The second manuscript.");
        Assert.True(EffectReviewPolicy.RequiresAuthoritativeEvidence(pressed));

        // A pack reader registered for a different provider of the same action does not displace the service's exact reader.
        service.Providers.RegisterEffectAttemptEvidence(pack.Action, Distributor,
            context => new(context.Attempt.Reference, EffectAttemptState.PossibleDispatch));
        Assert.NotEqual(OperatorHeldItem.EffectReconcile, Rows(service, by, pressed)[0].Hold);

        // Two readers for one exact route leave its evidence unavailable.
        service.Providers.RegisterEffectAttemptEvidence(pack.Action, Press, context => new(context.Attempt.Reference, EffectAttemptState.NeverDispatched));
        Assert.Equal(OperatorHeldItem.EffectReconcile, Rows(service, by, pressed)[0].Hold);
    }

    private static BookEffectReview Install(EstateService service)
    {
        service.Providers = new();
        var pack = new BookEffectReview { Disposition = new("Paperback edition", "Publish the edition.", "Cancel the edition.") };
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        return pack;
    }

    private static RecordEnvelope Hold(EstateService service, string by, BookEffectReview pack, string provider, string identity, string manuscript)
    {
        JsonObject intent = BookEffectReview.BookIntent(pack.Action);
        intent["provider"] = provider;
        intent["identity"] = identity;
        RecordReference charter = service.Session.Load().Latest(service.Session.Load().OfType("estate").Single(record => record.Supersedes is null)).Reference;
        (RecordEnvelope? operation, Problem problem) = service.RecordHeldEffect(by, null, intent, "Book distribution",
            new PaperbackEdition(charter, manuscript));
        return Assert.IsType<RecordEnvelope>(operation);
    }

    private static OperatorHeldItem[] Rows(EstateService service, string by, params RecordEnvelope[] operations)
    {
        IReadOnlyList<OperatorHeldItem> held = service.OperatorActItems(by, heldCommands: true).Held!;
        EstateModelReader model = new(service);
        return [.. operations.Select(operation => Assert.Single(held, row => model.Pins(row, operation)))];
    }

    private sealed class EstateModelReader(EstateService service)
    {
        private readonly Records.Estate.EstateModel model = service.Session.Load();

        internal bool Pins(OperatorHeldItem row, RecordEnvelope operation) =>
            row.Subject.Id == operation.Id
            || model.ById.TryGetValue(row.Subject.Id, out RecordEnvelope? request) && request.Subject == operation.Reference;
    }

    private static string InitialFencePath(EstateService service, RecordEnvelope stop) =>
        Path.Combine(Path.GetDirectoryName(service.Session.Live.Path)!, "effect-dispatch", "held-" + stop.Id);
}
