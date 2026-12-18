// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
{
    private const string PaperbackText = "The lighthouse stood at the end of the road.";

    private delegate IEffectReviewProvider CreatePublicBook(bool holdPublication, Action? beforePrepare, bool renderOnly = false);

    private delegate (RecordEnvelope? Operation, Problem Problem) HoldPublicBook(EstateService service, string by,
        IEffectReviewProvider pack, RecordReference charter, string manuscript, EffectReviewExposure? exposure, RecordEnvelope? replacing = null);

    private delegate WriteOutcome RevisePublicBook(EstateService service, string by, RecordEnvelope previous, string status,
        RecordEnvelope? approval = null, string? receipt = null);

    private delegate void RegisterPublicBookEvidence(ProviderRegistry providers, IEffectReviewProvider pack,
        Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?> read);

    private static (CreatePublicBook Create, HoldPublicBook Hold, RevisePublicBook Revise,
        Func<string, string, RecordEnvelope, string> Observe, RegisterPublicBookEvidence RegisterEvidence) LoadPublicBookFixture()
    {
        const string name = "Vericairn.BookFixture";
        Assembly fixture = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name + ".dll"));
        Assert.Equal(name, fixture.GetName().Name);
        foreach (Assembly contract in new[] { typeof(EstateService).Assembly, typeof(RecordEnvelope).Assembly, typeof(Problem).Assembly })
            Assert.DoesNotContain(contract.GetCustomAttributes<InternalsVisibleToAttribute>(),
                friend => string.Equals(new AssemblyName(friend.AssemblyName).Name, name, StringComparison.OrdinalIgnoreCase));
        Type entry = fixture.GetType(name + ".BookFixtureEntry", throwOnError: true)!;
        return (entry.GetMethod("Create")!.CreateDelegate<CreatePublicBook>(),
            entry.GetMethod("Hold")!.CreateDelegate<HoldPublicBook>(), entry.GetMethod("Revise")!.CreateDelegate<RevisePublicBook>(),
            entry.GetMethod("Observe")!.CreateDelegate<Func<string, string, RecordEnvelope, string>>(),
            entry.GetMethod("RegisterDistributorEvidence")!.CreateDelegate<RegisterPublicBookEvidence>());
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

    [Fact]
    public void AThrowingPublicBookProducerStillRecordsItsHoldAndRequest()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        const string localDiagnostic = "Publisher adapter diagnostic that stays local.";
        IEffectReviewProvider pack = fixture.Create(true, () => throw new InvalidOperationException(localDiagnostic));
        service.Providers.RegisterEffectHold(pack);

        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(fixture.Hold(service, estate.OperatorId, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);

        Assert.Equal("The Domain Pack could not prepare the exact effect material.", EffectReviewPolicy.PreparationRefusal(operation));
        RecordEnvelope request = Assert.Single(service.Session.Load().Current("operator-request"), item => item.Subject == operation.Reference);
        Assert.DoesNotContain(localDiagnostic, operation.Body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(localDiagnostic, request.Body.GetRawText(), StringComparison.Ordinal);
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

    [Fact]
    public void ThePublicBookPackCanSettleItsReviewedEffectWithVerifiedDistributionEvidence()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = fixture.Create(true, null);
        service.Providers = new();
        service.Providers.RegisterEffectHold(pack);
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);
        JsonElement target = stop.Body.GetProperty("target");
        Assert.Equal("true", target.GetProperty("effectReviewInitialHold").GetString());
        Assert.Equal("publish-paperback-edition", target.GetProperty("effectReviewExit").GetString());
        Assert.False(target.TryGetProperty("effectReviewRenderOnly", out _));
        RecordEnvelope judgment = ApprovePublicBook(service, signer, by, stop);
        RecordEnvelope dispatch = WrittenPublicBook(service, fixture.Revise(service, by, stop, "dispatched", judgment));

        string receipt = fixture.Observe(service.Session.Home, estate.Estate.Id, dispatch);
        RecordEnvelope settled = WrittenPublicBook(service, fixture.Revise(service, by, dispatch, "observed-success", receipt: receipt));

        Assert.Equal("observed-success", EstateModel.BodyString(settled, "status"));
        Assert.Empty(service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Empty(service.OperatorActItems(by, heldCommands: true).Held);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePublicBookWriterRefusesUnapprovedClaimsAndUnverifiedSettlement(bool approved)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = InstallPublicBook(service, fixture.Create(false, null));
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);
        if (!approved)
        {
            WriteOutcome claim = fixture.Revise(service, by, stop, "dispatched");
            Assert.Null(claim.Written);
            Assert.Contains("verified exact approval", claim.Problem?.Message, StringComparison.Ordinal);
            return;
        }
        RecordEnvelope judgment = ApprovePublicBook(service, signer, by, stop);
        RecordEnvelope dispatch = WrittenPublicBook(service, fixture.Revise(service, by, stop, "dispatched", judgment));

        string receipt = fixture.Observe(service.Session.Home, estate.Estate.Id, stop);
        WriteOutcome refusal = fixture.Revise(service, by, dispatch, "observed-success", receipt: receipt);

        Assert.Null(refusal.Written);
        Assert.Contains("original provider", refusal.Problem?.Message, StringComparison.Ordinal);
        Assert.Equal(dispatch.Reference, service.Session.Load().Latest(stop).Reference);
        Assert.Equal(OperatorHeldItem.EffectReconcile, Assert.Single(service.OperatorActItems(by, heldCommands: true).Held).Hold);
    }

    [Fact]
    public void AVerifiedBookCancellationClearsTheHoldThroughThePublicWriter()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = InstallPublicBook(service, fixture.Create(false, null));
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);

        RecordEnvelope canceled = WrittenPublicBook(service, fixture.Revise(service, by, stop, "canceled"));

        Assert.Equal("canceled", EstateModel.BodyString(canceled, "status"));
        Assert.Empty(service.Status().Json.GetProperty("exposureStops").EnumerateArray());
        Assert.Empty(service.OperatorActItems(by, heldCommands: true).Held);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("positive")]
    [InlineData("possible")]
    [InlineData("different-receiver")]
    public void ThePublicBookReplacementUsesEvidenceFromItsOriginalDistributor(string evidence)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = InstallPublicBook(service, fixture.Create(false, null));
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);
        EffectAttemptEvidence? proof = evidence switch
        {
            "positive" => new(stop.Reference, EffectAttemptState.NeverDispatched),
            "possible" => new(stop.Reference, EffectAttemptState.PossibleDispatch),
            "different-receiver" => new(stop.Reference with { Hash = ContentHash.Sha256("A different receiver."u8) },
                EffectAttemptState.NeverDispatched),
            _ => null,
        };
        if (evidence == "positive") File.Delete(InitialFencePath(service, stop));
        fixture.RegisterEvidence(service.Providers, pack, _ => proof);

        using var reader = EstateService.Open(estate.Root);
        reader.Providers = service.Providers;
        OperatorHeldItem held = Assert.Single(reader.OperatorActItems(by, heldCommands: true).Held);
        var replacement = fixture.Hold(service, by, pack, estate.Estate.Reference, "The tide came in.", null, stop);

        if (evidence == "positive")
        {
            Assert.Equal(OperatorHeldItem.EffectReview, held.Hold);
            Assert.NotNull(replacement.Operation);
            Assert.Equal("known-failure", EstateModel.BodyString(reader.Session.Load().Latest(stop), "status"));
        }
        else
        {
            Assert.Equal(OperatorHeldItem.EffectReconcile, held.Hold);
            Assert.Contains(evidence == "possible" ? "may have been handed off" : "Non-dispatch could not be verified",
                held.Reason, StringComparison.Ordinal);
            Assert.Null(replacement.Operation);
            Assert.Equal(stop.Reference, reader.Session.Load().Latest(stop).Reference);
            Assert.Null(fixture.Revise(service, by, stop, "canceled").Written);
        }
    }

    [Fact]
    public void AnAuthoritativeBookHoldStaysReservedAfterItsReaderDisappears()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = InstallPublicBook(service, fixture.Create(false, null));
        string by = estate.OperatorId;
        EffectAttemptEvidence? proof = null;
        fixture.RegisterEvidence(service.Providers, pack, _ => proof);

        var recorded = fixture.Hold(service, by, pack, estate.Estate.Reference, PaperbackText, null);
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(recorded.Operation);
        Assert.Contains("Non-dispatch could not be verified", recorded.Problem.Message, StringComparison.Ordinal);
        Assert.Equal("true", stop.Body.GetProperty("target").GetProperty("effectReviewAuthoritativeEvidence").GetString());
        Assert.False(File.Exists(InitialFencePath(service, stop)));
        proof = new(stop.Reference, EffectAttemptState.NeverDispatched);
        var repaired = fixture.Hold(service, by, pack, estate.Estate.Reference, PaperbackText, null);
        Assert.Equal(stop.Reference, repaired.Operation?.Reference);
        RecordEnvelope request = RequestFor(service, stop);

        // Even an exact-looking general fence cannot satisfy an intent pinned to the original distributor.
        using (service.Session.HoldWriteLock())
            Assert.True(new EffectDispatchJournal(service.Session).RecordNeverDispatched(stop));
        using var reopened = EstateService.Open(estate.Root);
        reopened.KeyStores = service.KeyStores;
        IEffectReviewProvider withoutEvidence = InstallPublicBook(reopened, fixture.Create(false, null));

        OperatorHeldItem held = Assert.Single(reopened.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(request.Id, held.Subject.Id);
        Assert.Equal(OperatorHeldItem.EffectReconcile, held.Hold);
        Assert.Contains("Non-dispatch could not be verified", held.Reason, StringComparison.Ordinal);
        Assert.Null(fixture.Hold(reopened, by, withoutEvidence, estate.Estate.Reference,
            "The tide came in.", null, stop).Operation);
        Assert.Null(fixture.Revise(reopened, by, stop, "canceled").Written);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("positive")]
    [InlineData("possible")]
    public void AReleaseStyleJournalControlsBothPredecessorProjectionAndWriting(string evidence)
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = InstallPublicBook(service, fixture.Create(false, null));
        string by = estate.OperatorId;
        RecordEnvelope first = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);
        RecordEnvelope second = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, "The tide came in.", null, first).Operation);
        RecordEnvelope request = RequestFor(service, second);
        string journal = Path.Combine(service.Session.Home, "publication-evidence", first.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        if (evidence != "missing") File.WriteAllText(journal, first.ComputedHash + "\n" + evidence);
        if (evidence == "positive") File.Delete(InitialFencePath(service, first));
        service.RegisterEffectAttemptEvidence(pack.Action, "book-distribution", ReadJournal);

        OperatorHeldItem held = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held,
            row => row.Subject.Id == request.Id || row.Subject.Id == second.Id);
        var next = fixture.Hold(service, by, pack, estate.Estate.Reference, "The lights came on.", null, second);

        Assert.Equal(evidence == "positive" ? OperatorHeldItem.EffectReview : OperatorHeldItem.EffectReconcile, held.Hold);
        Assert.Equal(evidence == "positive", next.Operation is not null);
        if (evidence != "positive")
            Assert.Contains(evidence == "possible" ? "may have been handed off" : "outcome could not be verified",
                held.Reason, StringComparison.Ordinal);

        EffectAttemptEvidence? ReadJournal(EffectAttemptEvidenceContext input)
        {
            if (input.Attempt.Reference == second.Reference)
                return new(second.Reference, EffectAttemptState.NeverDispatched);
            if (input.Attempt.Reference != first.Reference || !File.Exists(journal)) return null;
            string[] entry = File.ReadAllLines(journal);
            if (entry.Length != 2 || entry[0] != input.Attempt.ComputedHash) return null;
            return entry[1] switch
            {
                "positive" => new(input.Attempt.Reference, EffectAttemptState.NeverDispatched),
                "possible" => new(input.Attempt.Reference, EffectAttemptState.PossibleDispatch),
                _ => null,
            };
        }
    }

    private static string InitialFencePath(EstateService service, RecordEnvelope stop) =>
        Path.Combine(Path.GetDirectoryName(service.Session.Live.Path)!, "effect-dispatch", "held-" + stop.Id);

    [Fact]
    public void ABookPackCancellationHookWithholdsTheCommandAndRefusesTheWrite()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        const string required = "Confirm the distributor's inventory before canceling the edition.";
        var book = new BookEffectReview
        {
            HoldPublication = true,
            Disposition = new("Paperback edition", null, "vericairn books cancel <edition>"),
            CancellationRefusal = required,
        };
        InstallPublicBook(service, book);
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(BookEffectReview.Hold(service, by, book.Action,
            new(estate.Estate.Reference, PaperbackText)).Operation);
        using var local = service.ForLocalSocketRequest();
        using var device = service.ForDeviceRequest(signer.Device, signer.PublicKey);

        OperatorHeldItem held = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal("guidance", held.NextStepKind);
        Assert.Equal(required, held.Clears);
        WriteOutcome refusal = LoadPublicBookFixture().Revise(service, by, stop, "canceled");
        Assert.Null(refusal.Written);
        Assert.Contains(required, refusal.Problem?.Message, StringComparison.Ordinal);
        Assert.Equal(stop.Reference, service.Session.Load().Latest(stop).Reference);
    }

    [Fact]
    public void ThePublicBookWriterRechecksApprovalAfterAnotherRuntimeInvalidatesIt()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        using var replacing = EstateService.Open(estate.Root);
        var fixture = LoadPublicBookFixture();
        bool interrupted = false;
        IEffectReviewProvider pack = InstallPublicBook(service, fixture.Create(false, null));
        replacing.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operation" && record.Envelope.Supersedes is null))
            {
                interrupted = true;
                throw new IOException("The book replacement write was interrupted after invalidation.");
            }
        };
        replacing.Providers = service.Providers;
        replacing.KeyStores = service.KeyStores;
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);
        RecordEnvelope judgment = ApprovePublicBook(service, signer, by, stop);
        service.BeforeSigningRecord = () =>
        {
            var replacement = fixture.Hold(replacing, by, pack, estate.Estate.Reference,
                "The lighthouse stood at the edge of the cliff.", null, stop);
            Assert.Null(replacement.Operation);
            Assert.Equal("refused", replacement.Problem.Code);
        };

        WriteOutcome stale = fixture.Revise(service, by, stop, "dispatched", judgment);

        Assert.True(interrupted);
        Assert.Null(stale.Written);
        Assert.Contains("changed before its outcome could be stored", stale.Problem?.Message, StringComparison.Ordinal);
        Assert.True(EffectReviewPolicy.ApprovalInvalidated(service.Session.Load().Latest(stop)));
        Assert.Contains("invalidated", Assert.Single(service.OperatorActItems(by, heldCommands: true).Held).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePublicBookWriterRefusesASettlementWhoseEvidenceDisappearsDuringSigning()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider pack = InstallPublicBook(service, fixture.Create(false, null));
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, pack,
            estate.Estate.Reference, PaperbackText, null).Operation);
        RecordEnvelope judgment = ApprovePublicBook(service, signer, by, stop);
        RecordEnvelope dispatch = WrittenPublicBook(service, fixture.Revise(service, by, stop, "dispatched", judgment));
        string receipt = fixture.Observe(service.Session.Home, estate.Estate.Id, dispatch);
        string path = Path.Combine(service.Session.Home, "estates", estate.Estate.Id, "book-distributor-receipts", receipt["sha256:".Length..]);
        Assert.True(File.Exists(path));
        service.BeforeSigningRecord = () => File.Delete(path);

        WriteOutcome stale = fixture.Revise(service, by, dispatch, "observed-success", receipt: receipt);

        Assert.Null(stale.Written);
        Assert.Contains("original provider", stale.Problem?.Message, StringComparison.Ordinal);
        Assert.Equal(dispatch.Reference, service.Session.Load().Latest(stop).Reference);
    }

    [Fact]
    public void ABookRenderOnlyPolicySurvivesReplacingTheInstalledProvider()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var fixture = LoadPublicBookFixture();
        IEffectReviewProvider renderOnly = fixture.Create(true, null, renderOnly: true);
        service.Providers = new();
        service.Providers.RegisterEffectHold(renderOnly);
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(fixture.Hold(service, by, renderOnly,
            estate.Estate.Reference, PaperbackText, null).Operation);
        RecordEnvelope request = RequestFor(service, stop);

        InstallPublicBook(service, fixture.Create(false, null));
        service.RenderedCutReview = (device, _) => device == signer.Device;
        WriteOutcome judgment = service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash));

        Assert.Null(judgment.Written);
        Assert.Contains("rendering only", judgment.Problem?.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Revise(service, by, stop, "dispatched").Written);
    }

    private static IEffectReviewProvider InstallPublicBook(EstateService service, IEffectReviewProvider pack)
    {
        service.Providers = new();
        Assert.True(service.Providers.RegisterIfAbsent(pack));
        return pack;
    }

    private static RecordEnvelope ApprovePublicBook(EstateService service, WritePresenceSigner signer, string by, RecordEnvelope stop)
    {
        RecordEnvelope request = RequestFor(service, stop);
        service.RenderedCutReview = (device, _) => device == signer.Device;
        return WrittenPublicBook(service, service.OperatorRequestDone(request.Id, new(by, Expected: request.ComputedHash)));
    }

    private static RecordEnvelope WrittenPublicBook(EstateService service, WriteOutcome write)
    {
        Assert.True(write.Ok, write.Problem?.Message);
        return service.Session.Load().ById[write.Written!.Id];
    }

    private static bool Matches(JsonElement fact, string kind, string name, string source, string state) =>
        fact.GetProperty("kind").ValueEquals(kind) && fact.GetProperty("name").ValueEquals(name)
        && fact.GetProperty("source").ValueEquals(source) && fact.GetProperty("state").ValueEquals(state);
}
