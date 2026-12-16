// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
{
    private const string PaperbackText = "The lighthouse stood at the end of the road.";

    private delegate (RecordEnvelope? Operation, Problem Problem) HoldPublicBook(EstateService service, string by,
        IEffectReviewProvider pack, RecordReference charter, string manuscript, EffectReviewExposure? exposure);

    private static (Func<bool, Action?, IEffectReviewProvider> Create, HoldPublicBook Hold) LoadPublicBookFixture()
    {
        const string name = "Vericairn.BookFixture";
        Assembly fixture = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name + ".dll"));
        Assert.Equal(name, fixture.GetName().Name);
        foreach (Assembly contract in new[] { typeof(EstateService).Assembly, typeof(RecordEnvelope).Assembly, typeof(Problem).Assembly })
            Assert.DoesNotContain(contract.GetCustomAttributes<InternalsVisibleToAttribute>(),
                friend => string.Equals(new AssemblyName(friend.AssemblyName).Name, name, StringComparison.OrdinalIgnoreCase));
        Type entry = fixture.GetType(name + ".BookFixtureEntry", throwOnError: true)!;
        return (entry.GetMethod("Create")!.CreateDelegate<Func<bool, Action?, IEffectReviewProvider>>(),
            entry.GetMethod("Hold")!.CreateDelegate<HoldPublicBook>());
    }

    [Fact]
    public void ThePublicBookPackSelectsItsPolicyAndAuthorsItsOperatorRequest()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = fixture.Create(true, null);
        var providers = new ProviderRegistry();
        providers.RegisterEffectHold(pack);
        service.Providers = providers;

        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(fixture.Hold(service, estate.OperatorId, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);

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
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider first = fixture.Create(false, () => throw new InvalidOperationException("Ambiguous producer was selected."));
        Assert.True(providers.RegisterIfAbsent(first));
        Assert.False(providers.RegisterIfAbsent(fixture.Create(false, null)));
        service.Providers = providers;

        (RecordEnvelope? operation, Problem problem) = fixture.Hold(service, estate.OperatorId, first, estate.Estate.Reference, PaperbackText, null);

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
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = fixture.Create(false, null);
        Assert.True(providers.RegisterIfAbsent(pack));
        service.Providers = providers;

        RecordReference candidate = exactRecord ? estate.Estate.Reference
            : estate.Estate.Reference with { Hash = ContentHash.Sha256("A different charter."u8) };
        var evidence = new EffectReviewExposure([candidate],
            [new(EffectReviewExposureKind.Reads, "outside source quoted in manuscript", "Paperback edition",
                EffectReviewExposureState.Present)]);
        (RecordEnvelope? operation, Problem problem) = fixture.Hold(service, estate.OperatorId, pack, estate.Estate.Reference, PaperbackText, evidence);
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
