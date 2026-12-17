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

    [Theory]
    [InlineData("timeout")]
    [InlineData("http")]
    [InlineData("canceled")]
    public void AnUnavailableAuthoritativeReaderLeavesTheHeldEffectVisibleForReconciliation(string failure)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        BookEffectReview pack = Install(service);
        bool unavailable = false;
        service.Providers.RegisterEffectAttemptEvidence(pack.Action, Distributor, context => unavailable
            ? throw failure switch
            {
                "timeout" => new TimeoutException("The distributor did not answer in time."),
                "http" => new HttpRequestException("The distributor could not be reached."),
                _ => new TaskCanceledException("The distributor request was canceled."),
            }
            : new(context.Attempt.Reference, EffectAttemptState.NeverDispatched));
        string by = estate.OperatorId;
        RecordEnvelope stop = Hold(service, by, pack, Distributor, "paperback-distributed", "The first manuscript.");
        Assert.True(EffectReviewPolicy.RequiresAuthoritativeEvidence(stop));
        unavailable = true;

        // Every projection keeps the operation and its reason without claiming non-dispatch.
        OperatorHeldItem held = Assert.Single(Rows(service, by, stop));
        Assert.Equal(OperatorHeldItem.EffectReconcile, held.Hold);
        Assert.Contains("Non-dispatch could not be verified", held.Reason, StringComparison.Ordinal);
        Assert.Single(service.OperatorActItems(by).Held!);
        Assert.Contains(service.Runs().ExposureStops!, row => row.Operation.Id == stop.Id && row.Availability == "reconciliation");
        Assert.Contains(stop.Id, service.Status().Text, StringComparison.Ordinal);
        Assert.Contains(stop.Id, service.OperatorRequests().Json.GetRawText(), StringComparison.Ordinal);

        // The locked writers refuse a replacement and a cancellation while the provider's evidence is unavailable.
        (RecordEnvelope? replacement, Problem refused) = Prepare(service, by, pack, Distributor, "paperback-distributed",
            "The second manuscript.", stop);
        Assert.Null(replacement);
        Assert.Contains("Non-dispatch could not be verified", refused.Message, StringComparison.Ordinal);
        Assert.Equal(stop.Reference, service.Session.Load().Latest(stop).Reference);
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
        (RecordEnvelope? operation, Problem problem) = Prepare(service, by, pack, provider, identity, manuscript);
        Assert.True(operation is not null, problem.Message);
        return operation;
    }

    private static (RecordEnvelope? Operation, Problem Problem) Prepare(EstateService service, string by, BookEffectReview pack,
        string provider, string identity, string manuscript, RecordEnvelope? replacing = null)
    {
        JsonObject intent = BookEffectReview.BookIntent(pack.Action);
        intent["provider"] = provider;
        intent["identity"] = identity;
        return service.RecordHeldEffect(by, null, intent, "Book distribution", new PaperbackEdition(Charter(service), manuscript), replacing);
    }

    private static RecordReference Charter(EstateService service)
    {
        Records.Estate.EstateModel model = service.Session.Load();
        return model.Latest(model.OfType("estate").Single(record => record.Supersedes is null)).Reference;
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
