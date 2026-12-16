// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
{
    [Fact]
    public void ThePublicBookPackSelectsItsPolicyAndAuthorsItsOperatorRequest()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var pack = new BookEffectReview { HoldPublication = true };
        var providers = new ProviderRegistry();
        providers.RegisterEffectHold(pack);
        service.Providers = providers;

        var edition = new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood at the end of the road.");
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, estate.OperatorId, pack.Action, edition).Operation);

        Assert.Same(pack, providers.EffectReview(operation));
        RecordEnvelope request = Assert.Single(service.Session.Load().Current("operator-request"), item => item.Subject == operation.Reference);
        Assert.Equal("Review the paperback manuscript", request.Body.GetProperty("action").GetString());
        Assert.Equal("Examine the exact manuscript and charter before signing.", request.Body.GetProperty("recommendation").GetString());
        Assert.Equal("Publication remains held.", request.Body.GetProperty("consequence").GetString());
        Assert.Contains(operation.Body.GetProperty("exposure").GetProperty("facts").EnumerateArray(),
            fact => Matches(fact, "reads", "charter review evidence", "Paperback edition", "absent"));
    }

    [Fact]
    public void ConflictingBookRegistrationsCannotSelectAProducer()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var providers = new ProviderRegistry();
        var first = new BookEffectReview { BeforePrepare = () => throw new InvalidOperationException("Ambiguous producer was selected.") };
        Assert.True(providers.RegisterIfAbsent(first));
        Assert.False(providers.RegisterIfAbsent(new BookEffectReview()));
        service.Providers = providers;

        var edition = new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood at the end of the road.");
        (RecordEnvelope? operation, Problem problem) = BookEffectReview.Hold(service, estate.OperatorId, first.Action, edition);

        Assert.Null(operation);
        Assert.Equal("refused", problem.Code);
        Assert.Empty(service.Session.Load().OfType("operation"));
        Assert.Empty(service.Session.Load().OfType("operator-request"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThePublicBookProducerChargesVerifiedPreparationExposure(bool exactRecord)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var providers = new ProviderRegistry();
        var pack = new BookEffectReview();
        Assert.True(providers.RegisterIfAbsent(pack));
        service.Providers = providers;

        RecordReference candidate = exactRecord ? estate.Estate.Reference
            : estate.Estate.Reference with { Hash = ContentHash.Sha256("A different charter."u8) };
        var evidence = new EffectReviewExposure([candidate],
            [new(EffectReviewExposureKind.Reads, "outside source quoted in manuscript", "Paperback edition",
                EffectReviewExposureState.Present)]);
        var edition = new PaperbackEdition(estate.Estate.Reference, "The lighthouse stood at the end of the road.", evidence);

        (RecordEnvelope? operation, Problem problem) = BookEffectReview.Hold(service, estate.OperatorId, pack.Action, edition);
        Assert.StartsWith("operation.exposure", problem.Code, StringComparison.Ordinal);
        var facts = Assert.IsType<RecordEnvelope>(operation).Body.GetProperty("exposure").GetProperty("facts").EnumerateArray().ToArray();
        Assert.Contains(facts, fact => Matches(fact, "holds", "manuscript", "Paperback edition", "present"));
        Assert.Contains(facts, fact => Matches(fact, "reads", "outside source quoted in manuscript", "Paperback edition", "present"));
        Assert.Contains(facts, fact => exactRecord
            ? Matches(fact, "holds", "carried record", candidate.ToString(), "present")
            : Matches(fact, "holds", "unavailable carried record", candidate.ToString(), "unknown"));
    }

    private static bool Matches(JsonElement fact, string kind, string name, string source, string state) =>
        fact.GetProperty("kind").ValueEquals(kind) && fact.GetProperty("name").ValueEquals(name)
        && fact.GetProperty("source").ValueEquals(source) && fact.GetProperty("state").ValueEquals(state);
}
