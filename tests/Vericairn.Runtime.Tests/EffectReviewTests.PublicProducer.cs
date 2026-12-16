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
