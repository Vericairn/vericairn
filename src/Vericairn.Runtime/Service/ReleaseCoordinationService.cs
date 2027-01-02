// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;
using PublicationEvidenceKey = (string Goal, string Matcher, string Hash, string Criteria);

namespace Vericairn.Runtime.Service;

/// <summary>Confirms live publication evidence before locking and rechecks the signed observation at storage.</summary>
internal sealed record PublicationObservationChecks(Func<Problem?> Confirm, Func<EstateModel, RecordEnvelope, Problem?> Check);

/// <summary>Owns release admission, in-flight identities, dispatch receipts and reconciliation under each original identity.</summary>
internal sealed partial class ReleaseCoordinationService(
    EstateRecordAccess recordAccess,
    Func<ProviderRegistry> providers,
    Func<string, RecordResponse?> readRecord,
    Func<NewRecordRequest, ImmutableArray<byte[]>, bool, WriteOutcome> writeRecord,
    Func<RecordDraft, EstateModel, PublicationObservationChecks, WriteOutcome> writePublicationObservation,
    Func<EstateModel, string, string, string?, IReadOnlySet<string>, string?, ReleasePolicyAssessment> assessPolicies,
    Func<ReleasePolicyAssessment, IReadOnlyList<string>, IReadOnlyList<RecordReference>, byte[]> serializeBasis,
    Func<ReleasePolicyAssessment, IReadOnlyList<string>, IReadOnlyList<RecordReference>, string> retainBasis,
    Func<DateTimeOffset> now,
    Action<string> boundary,
    Action<string> journalBoundary,
    Func<string?, bool, bool, EstateModel?, IReadOnlyList<FindingDto>> securityReports,
    Func<long> basisBound,
    Func<EstateModel, string, JsonObject, RecordReference, RecordEnvelope?, OutwardEffectInputs?, EffectReviewExposure?, Problem?> setPreparedOutwardExposure,
    Func<RecordEnvelope, string, Problem> ensureOutwardExposureRequest,
    Func<EstateModel, string, bool, bool> isRecoveryOperator,
    Func<EstateModel, RecordEnvelope, string?, RecordEnvelope?> stopRequest,
    Func<EstateModel, RecordEnvelope, string?, RecordEnvelope?> stopApproval,
    Func<EstateModel, RecordEnvelope, string, (JsonElement? Rendering, Problem? Problem)> renderRecovery,
    Func<string, ReleaseBasisResponse?> readReleaseBasis)
{
    private const string LiveOperatorRequired = "Only the current human operator can submit or observe a live release.";
    private readonly object gate = recordAccess.Gate;
    private readonly EstateSession session = recordAccess.Session;
    private readonly HashSet<string> releaseDispatches = new(StringComparer.Ordinal);
    private readonly ReleaseDispatchJournal dispatchJournal = new(recordAccess.Session, journalBoundary);
    private ProviderRegistry Providers => providers();

    private PresenceCounter Presence => recordAccess.Presence;

    /// <summary>
    /// Writes release evidence through the record boundary, which announces its prompt and signs the record itself, once (FIX-124). In
    /// record format 3 it is written only when the acting principal's admitted device held here would sign it, which is found without
    /// signing: the stored record's own signature proves the device could sign it, so no trial signature precedes it (FIX-130). The
    /// observation a publication pins is judged with the record and stored with it, so a refused publication retains nothing (FIX-201).
    /// </summary>
    private WriteOutcome WriteRecord(NewRecordRequest request, byte[]? publicationObservation = null, bool submitted = false)
    {
        lock (gate)
        {
            using WorkingTreeLock.Hold? authority = session.WriteLock is null ? null : session.HoldWriteLock();
            EstateModel model = session.Load();
            if (!isRecoveryOperator(model, request.By, false))
                return WriteOutcome.Fail(new("release.operator", LiveOperatorRequired, []));
            if (model.Manifest?.RecordFormat >= 3 && recordAccess.HeldSigner(new RecordDraft(request.Type, request.By, request.Body), model) is { Device: null } held)
                return WriteOutcome.Fail(new("refused", held.Refusal ?? "The acting principal has no admitted held signing device for the release evidence; retain and reconcile the original identity.", []));
            return writeRecord(request, publicationObservation is null ? [] : [publicationObservation], submitted);
        }
    }

    private static PresenceSignature ReleaseOperation(string version, string status) =>
        EstateService.OperationSignature(ReleaseFlow.DispatchAction, status, "release " + version);

    private static PresenceSignature Candidate(string version) => new("release", version, "records the release candidate for your acceptance");

    /// <summary>
    /// What a submission asks presence for, in order (FIX-124): the release gate's history checkpoint in an estate that has adopted, the
    /// intent and the dispatch's receipt; a dispatch that fails records its failure in the receipt's place, and its prompt says so. Every
    /// one is stored: the intent signed before the dispatch proves the device can sign, so no trial signature is made (FIX-130).
    /// </summary>
    private static List<PresenceSignature> SubmitPresence(EstateModel model, string version)
    {
        List<PresenceSignature> plan = [];
        if (global::Vericairn.Records.History.SignedHistory.Adopted(model))
            plan.Add(EstateService.CheckpointSignature("release"));
        plan.Add(ReleaseOperation(version, "not-started"));
        plan.Add(ReleaseOperation(version, "dispatched"));
        return plan;
    }

    /// <summary>
    /// A submission's presence session (design/presence-sessions.md § 5): the release gate's history checkpoint in an estate that has
    /// adopted, and the release build's intent, dispatch and outcome under its provider, destination, version, product, commit and the
    /// workflow its settings name; the current operation of its identity, which a retry supersedes, as a reference.
    /// </summary>
    private PresenceSessionAction SubmitSession(ReleaseSubmitRequest request, string provider, string destination, string identity, string? commit,
        IReadOnlyDictionary<string, string> settings) => new(_ =>
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            var kinds = new List<PresencePlannedKind>();
            if (global::Vericairn.Records.History.SignedHistory.Adopted(model)) kinds.Add(EstateService.ReleaseCheckpointEntry());
            if (EstateService.ReleaseBuildEntry(provider, destination, request.Version, request.Product, commit, settings, 3) is { } build) kinds.Add(build);
            RecordEnvelope? current = model.Current("operation").FirstOrDefault(r => EstateModel.BodyString(r, "identity") == identity);
            if (IsForeignOperation(model, current, request.Product)) return null;
            return new PresenceSessionPlan
            {
                Action = "release submit", Identity = $"release submit:{request.Product}:{request.Version}:{commit}", Kinds = kinds, References = current is null ? [] : [current.Id],
            };
        }
    });

    /// <summary>
    /// An observation's presence session: the release build's revisions under the identity it observes, and the release record, a candidate
    /// or the publication of the candidate it supersedes; the operation and the release recorded for the version as references.
    /// </summary>
    private PresenceSessionAction ObserveSession(ReleaseObserveRequest request) => new(context =>
    {
        lock (gate)
        {
            RecordEnvelope? current = FindReleaseOperation(request).Operation;
            if (current is null || !current.Body.TryGetProperty("target", out JsonElement target)) return null;
            EstateModel model = session.Load();
            bool bound = model.Manifest?.RecordFormat >= 3;
            ReleaseDestinationBinding? selection = bound ? ReleaseDestinationBinding.FromOperation(current) : null;
            string? provider = EstateModel.BodyString(current, "provider"), destination = selection?.Destination ?? Text(target, "repository") ?? Text(target, "destination"),
                product = Text(target, "product"), commit = Text(target, "releaseCommit") ?? Text(target, "commit") ?? Text(target, "ref");
            if (provider is null || destination is null || product is null) return null;
            if (bound && (selection is null || Retirement(model, product, request.Version) is not null)) return null;
            var settings = new Dictionary<string, string>(StringComparer.Ordinal);
            if (Text(target, "ref") is string stated) settings["ref"] = stated;
            if (Text(target, "commit") is string named) settings["commit"] = named;
            // The workflow the observed build's dispatch names, which its revisions keep (decision 01M7J7J6MRZPDMYDRGK0MDEZR7).
            if (Text(target, "workflow") is string workflow) settings["workflow"] = workflow;
            // From where the observation stands: the build's revisions while its outcome is unconfirmed, then the candidate, or the
            // publication of the candidate recorded; a path of one signature keeps its own check.
            RecordEnvelope? recorded = RecordedRelease(model, product, request.Version);
            string? status = EstateModel.BodyString(current, "status");
            // A build without a receipt, and a failed or canceled one its own run now proves, first records the uncertainty it settles.
            int buildRevisions = status switch
            {
                "not-started" or "known-failure" or "canceled" => 2,
                "dispatched" or "uncertain" => 1,
                _ => 0,
            };
            bool observesBuild = buildRevisions > 0;
            bool observesPublication = status == "observed-success" && recorded is not null
                && EstateModel.BodyString(recorded, "status") == "candidate" && (!bound || selection!.Matches(model, recorded));
            // Recovery signs a single observation with its own presence prompt, and so does a candidate recorded for a build already observed.
            if (!observesBuild && !observesPublication) return null;
            var kinds = new List<PresencePlannedKind>();
            if (observesBuild && EstateService.ReleaseBuildEntry(provider, destination, request.Version, product, commit, settings, buildRevisions) is { } build)
                kinds.Add(build);
            if (observesPublication) commit = EstateModel.BodyString(recorded!, "commit");
            if ((observesPublication || (observesBuild && recorded is null))
                && EstateService.ReleaseRecordEntry(product, request.Version, destination, commit,
                    observesPublication ? ["published"] : ["candidate"], 1) is { } release) kinds.Add(release);
            List<string> references = [current.Id];
            if (observesPublication) references.Add(recorded!.Id);
            return new PresenceSessionPlan { Action = "release observe", Identity = $"release observe:{product}:{request.Version}", Kinds = kinds, References = references };
        }

        static string? Text(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    });

    private (ReleasePolicyAssessment Assessment, List<FindingDto> Objections, List<string> Compared, long BasisBytes) Admission(EstateModel model,
        ReleaseSubmitRequest request, string? commit, ProviderDescriptor provider, string destination, JsonObject body, string? previous,
        IReleaseAdmissionCheck? releaseCheck, bool probe = true, IReadOnlyList<RecordReference>? excluded = null, bool requireSource = false)
    {
        (EffectReviewExposure? preparation, Problem? sourceProblem) = PackReleaseExposure(body, destination, commit);
        IReadOnlySet<string> repositories = releaseCheck is null && preparation is not null
            ? new HashSet<string>(StringComparer.Ordinal) : ReleaseRepositories(model, provider, destination);
        (List<string> changed, List<string> compared) = ReleaseDocumentChecks(model, request.Product, request.Version, request.By, now(), commit, repositories);
        ReleasePolicyAssessment assessment = assessPolicies(model, request.Product, request.Version, commit, repositories, request.Line ?? "current");
        List<FindingDto> objections = [.. assessment.Objections];
        objections.AddRange(CheckReleaseMetadata(model, request, commit, destination));
        if (recordAccess.RequestDeviceRefusal(model) is { } denied) objections.AddRange(denied.Findings.Count > 0 ? denied.Findings : [new("error", "release.device", "release", denied.Message)]);
        RecordEnvelope? product = model.ById.GetValueOrDefault(request.Product);
        if (product is not { Type: "product" } || !model.IsCurrent(product)) objections.Add(new("error", "release.product", "release", "The prepared product revision is no longer current."));
        if ((model.Manifest?.RecordFormat >= 3 || request.Expected is not null) && request.Expected != product?.ComputedHash)
            objections.Add(new("error", "release.expected", "release", "The expected product hash is missing or stale; prepare again from its current revision."));
        objections.AddRange(changed.Select(message => new FindingDto("warning", "document.release-hold", "release-documents", message)));
        CheckBuild(model, request, objections);
        if (releaseCheck is not null)
        {
            HashSet<string> reads = assessment.Basis.Repositories.Select(r => r.Identity).Concat(repositories).ToHashSet(StringComparer.Ordinal);
            foreach (var document in LivingDocuments.AtReleaseCommit(model, request.Product, commit, repositories))
                if (document.Repository is { } repository) reads.Add(repository);
            objections.AddRange(releaseCheck.Evaluate(model, request.Version, commit, repositories, reads, Providers));
        }
        if (sourceProblem is not null)
            objections.Add(new("error", sourceProblem.Code, "release-source", sourceProblem.Message));
        else if (requireSource && model.Manifest?.RecordFormat >= 3 && releaseCheck is null && preparation is null)
            objections.Add(new("error", "release.source-contract", "release-source",
                "The release provider has no installed Domain Pack source evidence. Install the declared pack or prepare through a provider that verifies its exact source."));
        byte[] basis = serializeBasis(assessment, compared, excluded ?? []);
        // From 0.9.4 (FIX-163) a basis past the object limit is retained as a split object, its parts named by a root: what is judged
        // is each object retention would write and the basis's bound, which its reader holds it to, and the evidence names the object
        // retention would name.
        SplitObjectPlan retention = SplitObject.Plan(basis);
        long bound = basisBound();
        if (basis.LongLength > bound)
            objections.Add(new("error", "release.basis-size", "release-basis", $"The retained basis would be {basis.LongLength} bytes; a release basis is at most {bound} bytes, the most its reader reads."));
        else if (retention.Refusal is not null)
            objections.Add(new("error", "release.basis-size", "release-basis", $"The retained basis would be {basis.LongLength} bytes. {retention.Refusal}"));
        objections.AddRange(ReleaseBasisRetention.Objections(assessment.Basis));
        if (probe)
        {
            JsonObject proposedBody = body.DeepClone().AsObject();
            // The size check measures the format-3 intent including the exposure it will carry.
            if (sourceProblem is null)
                setPreparedOutwardExposure(model, request.By, proposedBody, new("product", request.Product, null),
                    previous is null ? null : model.ById.GetValueOrDefault(previous),
                    releaseCheck?.EffectInputs(model, session, request.Version, commit, repositories, Providers), preparation);
            proposedBody["evidence"]!.AsArray().Add(BasisReference(assessment, retention.Reference));
            AddDocuments(proposedBody, compared);
            objections.AddRange(recordAccess.CheckReleaseRecord(new("operation", request.By, Element(proposedBody), new("product", request.Product, null), previous, now()) { Submitted = true }, model));
        }
        else if (!isRecoveryOperator(model, request.By, true))
            objections.Add(new("error", "release.operator", "release", LiveOperatorRequired));
        return (assessment, objections.Distinct().ToList(), compared, basis.LongLength);
    }

    // The approved release names a product revision that is no longer the current one, and nothing else stands against it.
    private static bool OnlyTheProduct(List<FindingDto> objections) =>
        objections.Count > 0 && objections.All(objection => objection.Code is "release.product" or "release.expected");

    private static Problem ProductRevised(List<FindingDto> objections) => new("release.product",
        "The product was revised after the approval, so the approved release is no longer this one. Nothing was started. Review and approve the release again with the product's current revision.", [.. objections]);

    private static JsonObject BasisReference(ReleasePolicyAssessment assessment, string hash) => new()
    {
        ["summary"] = $"{AdmissionBasis}{assessment.Basis.Digest}, at {assessment.Basis.AsOf} (submission time); exact policy, duty and source evidence.", ["hash"] = hash,
    };

    private static void AddDocuments(JsonObject body, List<string> compared)
    {
        if (compared.Count > 0) body["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = "Living documents of the product at their repository commits: " + string.Join("; ", compared) + "." });
    }

    private void Retain(ReleasePolicyAssessment assessment, IReadOnlyList<string> documents, JsonObject body, IReadOnlyList<RecordReference> excluded, List<string> hashes)
    {
        string hash = retainBasis(assessment, documents, excluded);
        hashes.Add(hash);
        body["evidence"]!.AsArray().Add(BasisReference(assessment, hash));
    }

    private static ReleaseResponse GateRefusal(string identity, string status, ReleasePolicyAssessment assessment, IReadOnlyList<FindingDto> objections,
        IReleaseAdmissionCheck? releaseCheck)
    {
        FindingDto[] findings = objections.Distinct().Select(f => f.Message.Contains(" Next: ", StringComparison.Ordinal)
            ? f : f with { Message = f.Message + " Next: " + Objection(f, releaseCheck).NextAction }).ToArray();
        return ReleaseProblem(identity, status, new Problem("refused", "Release admission refused: " + string.Join(" | ", findings.Select(o => o.Code + ": " + o.Message)) + ". No build or provider call was made.", findings)) with { Policies = assessment.View };
    }

    /// <summary>
    /// Uses the shared due states and their retained content comparisons. Only a signed, expiring grant for this document
    /// and version can except an unregistered repository's unavailable comparison; every other reason still holds.
    /// </summary>
    private static (List<string> Changed, List<string> Compared) CompareLivingDocuments(EstateModel model, IReadOnlyList<LivingDocuments.State> documents,
        string version, string? by, DateTimeOffset evaluatedAt)
    {
        var changed = new List<string>();
        var compared = new List<string>();
        foreach (LivingDocuments.State document in documents)
        {
            LivingDocuments.State admission = document;
            if (document.Content is { Unregistered: true } content && document.DeclaresRefuse &&
                UncomparedException(model, document.Declaration, version, by, evaluatedAt) is { } grant)
            {
                LivingDocuments.Reason[] reasons = document.Reasons.Where(r => r != content.Reason).ToArray();
                admission = document with { Reasons = reasons, Level = reasons.Select(r => r.Level).OrderBy(l => LivingDocumentType.Levels.IndexOf(l)).LastOrDefault() };
                RecordEnvelope? repository = model.ById.GetValueOrDefault(document.Repository!);
                string name = repository is null ? document.Repository! : EstateModel.BodyString(repository, "name") ?? document.Repository!;
                string? reviewed = document.Clearance is { } review && review.Body.TryGetProperty("content", out JsonElement pin) && pin.ValueKind == JsonValueKind.Object &&
                    pin.TryGetProperty("commit", out JsonElement reviewedCommit) && reviewedCommit.ValueKind == JsonValueKind.String ? reviewedCommit.GetString() : null;
                string where = document.ComparisonCommit is { } commit ? $"commit {commit}" : $"a commit of its own repository (latest review: {reviewed})";
                compared.Add($"{document.Path} not compared, since no clone of {name} ({document.Repository}) is registered here, under signed grant {grant.Id} {grant.ComputedHash}, which expires {EstateModel.BodyString(grant, "expires")}; the independent review reads it at {where}");
            }
            if (admission.Closes) changed.Add(admission.Describe());
            if (document.Repository is null || (!document.DeclaresRefuse && !GeneratedDocumentContract.RequiresFreshCheck(model, document.Declaration))) continue;
            if (document.Generation is { } generation)
            {
                if (generation.Current) compared.Add($"{document.Path} at {generation.Commit}: every generated member equals its verified sources");
                else changed.AddRange(generation.Problems.Select(p => $"{document.Path}: {p}"));
                continue;
            }

            if (GeneratedDocumentContract.UsesStrictRegions(model, document.Declaration))
            {
                string? regionCommit = document.ComparisonCommit;
                IReadOnlyList<string> failures = CompareRegionsAtCommit(model, document.Declaration, regionCommit);
                if (failures.Count != 0) { changed.AddRange(failures.Select(p => document.Path + ": " + p)); continue; }
                compared.Add(document.Path + " at " + regionCommit + ": every generated region equals its verified sources");
                if (!LivingDocuments.Triggers(document.Declaration).Any(t => t.Level == "refuse")) continue;
            }

            if (document.Content is { Available: true, Reason: null } comparison) compared.Add(comparison.Summary);
        }

        return (changed, compared);
    }

    /// <summary>The scope of a grant that excepts one refuse-level document's comparison for one release version.</summary>
    internal static string UncomparedScope(EstateModel model, RecordEnvelope declaration, string version) =>
        "release-document-uncompared:" + model.Chain(declaration)[0] + "@" + version;

    // The exception is the operator's current grant of exactly that scope to the submitting principal, signed and stating its expiry, in force now.
    private static RecordEnvelope? UncomparedException(EstateModel model, RecordEnvelope declaration, string version, string? by, DateTimeOffset at)
    {
        if (by is null) return null;
        string scope = UncomparedScope(model, declaration, version);
        return model.Authority.GrantLines.Select(model.Authority.Current).OfType<RecordEnvelope>().FirstOrDefault(a => EstateModel.BodyString(a, "grantee") == by && a.Signatures.Count > 0 && model.HasRole(a.By, Roles.Operator) &&
            EstateModel.BodyString(a, "expires") is not null && !EstateModel.Expired(a, at) &&
            a.Body.TryGetProperty("scope", out JsonElement scopes) && scopes.ValueKind == JsonValueKind.Array &&
            scopes.EnumerateArray().Any(s => s.ValueKind == JsonValueKind.String && s.GetString() == scope));
    }

    private static IReadOnlyList<string> CompareRegionsAtCommit(EstateModel model, RecordEnvelope declaration, string? commit)
    {
        try
        {
            IDocumentSource? source = DocumentSources.Find(EstateModel.BodyString(declaration, "source"));
            byte[]? bytes = commit is not null && source?.Resolve(model, declaration, commit) == commit ? source.Read(model, declaration, commit) : null;
            return bytes is null ? ["The exact generated-region source commit is unavailable."]
                : DocumentChecks.Generated(model, declaration, new System.Text.UTF8Encoding(false, true).GetString(bytes), commit);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { return ["The exact generated-region comparison could not complete safely."]; }
    }

    internal static (List<string> Changed, List<string> Compared) ReleaseDocumentChecks(EstateModel model, string product, string version, string? by, DateTimeOffset at, string? commit, IReadOnlySet<string> repositories)
    {
        // Recheck inside the admission boundary: a declaration may have arrived while the provider was being resolved.
        IReadOnlyList<LivingDocuments.State> documents = LivingDocuments.AtReleaseCommit(model, product, commit, repositories);
        (List<string> changed, List<string> compared) = CompareLivingDocuments(model, documents, version, by, at);
        if (commit is null && NeedsReleaseCommit(model, product, repositories))
            changed.Add("The exact release commit is unavailable for the product's living documents; prepare its exact commit and submit it explicitly");
        foreach (LivingDocuments.State document in documents.Where(d => d.Repository is null && d.Generation is null && GeneratedDocumentContract.RequiresFreshCheck(model, d.Declaration)))
        {
            try
            {
                using FileStream? file = GeneratedDocumentVerification.TryOpenFile(model.Root, document.Path, missingForDirectory: true);
                if (file is null) changed.Add(document.Path + ": required generated regions are missing");
                else
                {
                    using var reader = new StreamReader(file);
                    changed.AddRange(DocumentChecks.Generated(model, document.Declaration, reader.ReadToEnd()).Select(p => document.Path + ": " + p));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            { changed.Add(document.Path + ": required generated regions are unavailable"); }
        }
        return (changed, compared);
    }

    private static bool NeedsReleaseCommit(EstateModel model, string product, IReadOnlySet<string> repositories) =>
        model.Current("living-document").Any(d => EstateModel.BodyString(d, "repository") is string repository && repositories.Contains(repository) &&
            (GeneratedDocumentContract.RequiresFreshCheck(model, d) || (LivingDocuments.NamesProduct(model, d, product) && LivingDocuments.Triggers(d).Any(t => t.Level == "refuse"))));

    // Match the effective build destination, including request overrides, through the provider's resource location keys.
    // Every revision of a matching resource denotes the same repository, including an older declaration or clone registration.
    internal static HashSet<string> ReleaseRepositories(EstateModel model, ProviderDescriptor provider, string destination) =>
        model.Current("resource").Where(r => EstateModel.BodyString(r, "kind") == "repository" &&
            r.Body.TryGetProperty("location", out JsonElement location) && location.ValueKind == JsonValueKind.Object &&
            provider.ServedLocations.Any(key => location.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String &&
                string.Equals(value.GetString(), destination, key == "github" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            .SelectMany(model.Chain).ToHashSet(StringComparer.Ordinal);

    /// <summary>Returns the current release records.</summary>
    internal IReadOnlyList<ReleaseRow> Releases(Func<EstateModel, RecordEnvelope, bool>? canServe = null)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            return model.Current("release").Where(record => canServe?.Invoke(model, record) != false).OrderBy(r => EstateModel.BodyString(r, "version"), StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => new ReleaseRow(EstateModel.BodyString(r, "version"), EstateModel.BodyString(r, "status"), EstateModel.BodyString(r, "commit"), r.Id, r.ComputedHash, EstateModel.BodyString(r, "signing"))).ToList();
        }
    }

    /// <summary>Claims a release identity before dispatch and records the provider's receipt.</summary>
    internal ReleaseResponse ReleaseSubmit(ReleaseSubmitRequest request)
    {
        var checkpoint = new System.Runtime.CompilerServices.StrongBox<TriggeredCheckpoint?>();
        try
        {
            ReleaseResponse response = Submit(request, checkOnly: false, checkpoint);
            return checkpoint.Value is null ? response : response with { Checkpoint = checkpoint.Value };
        }
        catch (WorkingTreeLockException conflict)
        {
            return ReleaseProblem("release " + request.Version, "not-started", "conflict", conflict.Message);
        }
    }

    internal ReleaseResponse ReleaseCheck(ReleaseSubmitRequest request, Func<EstateModel, string, EstateModel>? readView = null) =>
        Submit(request, checkOnly: true, readView: readView);

    private ReleaseResponse Submit(ReleaseSubmitRequest request, bool checkOnly,
        System.Runtime.CompilerServices.StrongBox<TriggeredCheckpoint?>? checkpoint = null, Func<EstateModel, string, EstateModel>? readView = null,
        ResumeRelease? resume = null, bool includeDispatchSettings = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Product = request.Product ?? "", By = request.By ?? "", Version = request.Version ?? "" };
        bool withheld = false;
        EstateModel ReadModel()
        {
            EstateModel model = session.Read();
            EstateModel visible = readView is null ? model : readView(model, request.Product);
            withheld |= !ReferenceEquals(model, visible);
            return visible;
        }

        EstateModel prepared;
        lock (gate) prepared = ReadModel();
        if (!checkOnly && !isRecoveryOperator(prepared, request.By, true))
            return ReleaseProblem("release " + request.Version, "not-started", "release.operator", LiveOperatorRequired);
        if (!checkOnly && Retirement(prepared, request.Product, request.Version) is { } retired)
            return RetiredRelease($"release {request.Version}", request.Version, retired);
        List<FindingDto> setup = [];
        if (!Ulid.IsValid(request.By) || !Ulid.IsValid(request.Product))
            setup.Add(new("error", "release.principal", "release", "The recording principal and the product must be ULIDs."));
        RecordEnvelope? product = prepared.ById.GetValueOrDefault(request.Product);
        RecordReference effectSubject = product?.Reference ?? new("product", request.Product, null);
        ReleaseProfile profile = product is { Type: "product" } ? ReleaseProfile.FromProductBody(product.Body) : ReleaseProfile.FromProductBody(Element(new JsonObject()));
        string? selectedProvider = string.IsNullOrWhiteSpace(request.Provider) ? profile.Destination?.Provider : request.Provider.Trim();
        if (string.IsNullOrWhiteSpace(selectedProvider)) selectedProvider = null;
        string providerId = selectedProvider ?? "unavailable";
        IReleaseProvider? provider = selectedProvider is null ? null : Providers.Release(providerId);
        if (selectedProvider is null)
            setup.Add(new("error", "release.setup", "release", "No release provider is selected. Declare the product's release destination or name a provider."));
        else if (provider is null)
            setup.Add(new("error", "release.setup", "release", $"The release provider '{providerId}' has no implementation on the runtime's machine. Install that provider."));
        // A refused provider override can still report the declared product source's local objections.
        string sourceProvider = provider is null ? profile.Destination?.Provider ?? providerId : providerId;
        ProviderDescriptor descriptor = provider?.Descriptor ?? Providers.Release(sourceProvider)?.Descriptor ?? new(providerId, "unavailable", "candidate", [], []);
        IReleaseAdmissionCheck? releaseCheck = Providers.ReleaseAdmission(sourceProvider) ?? Providers.ReleaseSource?.Invoke(descriptor);
        var requested = new Dictionary<string, string>(request.Settings ?? new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);
        AddIfGiven(requested, "repository", request.Repository);
        AddIfGiven(requested, "ref", request.Ref);
        AddIfGiven(requested, "workflow", request.Workflow);
        IReadOnlyDictionary<string, string> settings = profile.Settings(descriptor, providerId, requested);
        if (settings.Keys.Any(key => ReleaseMetadataKeys.Contains(key, StringComparer.Ordinal) || RecoveryPins.Contains(key, StringComparer.Ordinal)))
            setup.Add(new("error", "release.metadata-setting", "release", "Release line metadata belongs in the release fields, not provider settings."));
        IReleaseDispatchSettings? dispatchSettings = checkOnly && !includeDispatchSettings ? provider as IReleaseDispatchSettings : null;
        foreach (string missing in descriptor.DeclaredSettings
            .Where(s => s.Required && dispatchSettings?.IsDispatchOnly(s.Name) != true &&
                (!settings.TryGetValue(s.Name, out string? value) || string.IsNullOrWhiteSpace(value))).Select(s => s.Name)
            .Concat(descriptor.Destination is { } key && (!settings.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value)) ? [key] : []).Distinct(StringComparer.Ordinal))
            setup.Add(new("error", "release.setting", "release:" + missing, $"The provider '{providerId}' needs the settings {missing}. Supply it on the request or product destination."));
        string destination = descriptor.Destination is { } destinationKey ? settings.GetValueOrDefault(destinationKey) ?? "unavailable" : providerId;
        if (string.IsNullOrWhiteSpace(destination)) destination = "unavailable";
        string identity = ReleaseFlow.Identity(providerId, destination, request.Version);
        string? selectedProof = null;
        if (provider is IReleaseDispatchProof proofProvider && destination != "unavailable")
        {
            try { selectedProof = proofProvider.ProofProfile(DispatchFor(destination, settings, request.Version, request.Commit)); }
            catch (ProviderRefusedException refusal)
            {
                setup.Add(new("error", "release.proof-profile", identity, refusal.Message));
            }
        }
        // From 0.9.4 (FIX-159): a submission acts on nothing while the estate reports an error, before any presence prompt, the release
        // gate's checkpoint, the intent or the provider. The refusal names the errors, and beside them every objection the submission's
        // check reads, which signs, records and dispatches nothing.
        if (!checkOnly && ActingRefusal.BeforeActing(prepared, "submitting release " + request.Version) is Problem invalid)
        {
            ReleaseResponse check = Submit(request, checkOnly: true, includeDispatchSettings: true);
            IReadOnlyList<FindingDto> objections = check.Problem?.Findings ?? [];
            return ReleaseProblem(identity, "not-started", new Problem(invalid.Code, check.Ok || check.Problem is null ? invalid.Message : invalid.Message + " " + check.Message,
                [.. objections, .. invalid.Findings.Where(e => !objections.Any(o => o.Code == e.Code && o.Location == e.Location))]));
        }

        string? releaseCommit = releaseCheck?.PreparedRevision(request.Commit, settings) ?? request.Commit;
        // Security reports are read before the gate is taken and only here, before any durable claim: their objections are never
        // retained or written into an intent, so no advisory identity reaches a record through a refused or canceled submission.
        IReadOnlyList<FindingDto> security = securityReports(request.By, !checkOnly, request.SecurityReportsUnread, readView is null ? null : prepared);
        // A copy this machine saw hold a newer checkpoint than it holds now may have been rewritten: no release goes from it (OPS-07).
        setup.AddRange(recordAccess.HistoryObjections(prepared));
        List<string> basisEvidence = [];
        List<RecordReference> excluded = [];
        RecordEnvelope claimRevision;
        string previousId;
        JsonElement previousBody;
        ReleasePolicyAssessment admitted;

        // Every record the submission signs with presence is announced before the first prompt (FIX-124).
        bool withPresence = !checkOnly && recordAccess.SignsWithPresence(prepared, request.By);
        // The stop goes on from the record whose proof shows that nothing was started, or from none when the version has no claim yet.
        ReleaseResponse WriteStop(EstateModel model, JsonObject intent, RecordEnvelope original, RecordEnvelope? proven,
            Problem? replacementReason = null, RecordEnvelope? retiredStop = null, RecordEnvelope? revised = null)
        {
            RecordReference subject = revised?.Reference ?? effectSubject;
            JsonObject stop = intent.DeepClone().AsObject();
            // The identity names the records that the stop comes after. It accounts for these and for no other.
            string stopIdentity = ReleaseStopIdentity(identity, model, original) + ":" + original.Id;
            if (retiredStop is not null) stopIdentity += ":" + retiredStop.Id;
            stop["identity"] = stopIdentity;
            stop["target"]!["priorReleaseIntent"] = model.Chain(original)[0];
            if (releaseCommit is not null) stop["target"]!["releaseCommit"] = releaseCommit;
            Problem? exposure = SetReleaseExposure(model, request.By, stop, subject, null, descriptor, destination, releaseCommit, releaseCheck);
            if (replacementReason is not null && exposure is null && stop["exposure"] is JsonObject facts)
            {
                facts["verdict"] = "stop";
                facts["code"] = "operation.exposure";
                exposure = replacementReason;
            }
            if (exposure is null || stop["exposure"]?["verdict"]?.GetValue<string>() != "stop")
                return ReleaseProblem(identity, "not-started", exposure ?? new("refused", "The exposure changed before its stop was recorded. Review the original release operation before retrying.", []));
            if (replacementReason is not null)
            {
                ReleaseSubmitRequest replaced = revised is null ? request : request with { Product = revised.Id, Expected = revised.ComputedHash };
                var replacementBasis = Admission(model, replaced, releaseCommit, descriptor, destination, stop, original.Id, releaseCheck, probe: false, requireSource: true);
                Retain(replacementBasis.Assessment, replacementBasis.Compared, stop, [], basisEvidence);
            }

            WriteOutcome written = recordAccess.WriteLocked(new("operation", request.By, Element(stop), subject, At: now()) { Submitted = true }, model);
            if (!written.Ok) return ReleaseProblem(identity, "not-started", written.Problem!);
            EstateModel stored = session.Load();
            RecordEnvelope operation = stored.ById[written.Written!.Id];
            _ = dispatchJournal.TakeOver(JournalIdentity(identity), proven, operation, hold: true);
            Problem stopped = ensureOutwardExposureRequest(operation, destination);
            stored = session.Load();
            return HeldRelease(stored, stored.Latest(original), operation, identity, request.By, replacementReason ?? stopped);
        }

        // The stop that replaces a retired one, after a process that ended before it, or a declined signature.
        ReleaseResponse ReplaceRetiredStop(EstateModel model, RecordEnvelope current, ResumeRelease approval, RecordEnvelope retired)
        {
            if (withPresence)
                Presence.Revise([ReleaseOperation(request.Version, "not-started")], "the approved release changed and requires a fresh release hold");
            if (dispatchJournal.CanResume(approval.Stop, JournalIdentity(identity)) && !dispatchJournal.TakeOver(JournalIdentity(identity), approval.Stop, retired))
                return ReleaseProblem(identity, "held", "release.claim", "The runtime could not retire this exact release approval. Reconcile the original identity.");
            RecordEnvelope? revised = RevisedProduct(model);
            return WriteStop(model, ReplacementIntent(JsonNode.Parse(approval.Stop.Body.GetRawText())!.AsObject(), revised), current, retired,
                replacementReason: RecordedReason(retired, revised), retiredStop: retired, revised: revised);
        }

        static Problem RecordedReason(RecordEnvelope canceled, RecordEnvelope? revised) =>
            new(revised is null ? "release.evidence" : "release.product", EstateModel.BodyString(canceled, "reconciliation") ?? "The approved release changed.", []);

        JsonObject ReplacementIntent(JsonObject source, RecordEnvelope? revised = null)
        {
            // The held settings stay as they were reviewed. A revised product can only add what they do not name.
            IReadOnlyDictionary<string, string> held = revised is null ? settings : ReleaseProfile.FromProductBody(revised.Body).Settings(descriptor, providerId, requested);
            JsonObject intent = ReleaseFlow.IntentBody(providerId, destination, held, request.Version, revised?.Id ?? request.Product);
            JsonObject target = intent["target"]!.AsObject();
            AddReleaseMetadata(target, request);
            target["releaseProductHash"] = revised?.ComputedHash ?? request.Expected;
            if (releaseCommit is not null) target["releaseCommit"] = releaseCommit;
            target["releaseDestination"] = destination;
            intent["evidence"] = source["evidence"]!.DeepClone();
            return intent;
        }

        // The product's current revision when the held release names an earlier one: another subject, which needs an approval of its own.
        RecordEnvelope? RevisedProduct(EstateModel model) => resume is not null && product is not null && model.ById.TryGetValue(product.Id, out RecordEnvelope? pinned)
            && model.Latest(pinned) is { } latest && latest.Id != pinned.Id ? latest : null;

        ReleaseResponse ReplaceRefusedResume(EstateModel model, RecordEnvelope attempt, ResumeRelease approval, Problem refusal)
        {
            // A process can end between the cancellation and the stop that replaces it. The cancellation then stands already.
            RecordEnvelope recorded = attempt;
            if (EstateModel.BodyString(attempt, "status") != "canceled")
            {
                JsonObject canceled = ReleaseFlow.Canceled(attempt.Body, refusal.Message);
                WriteOutcome disposition = recordAccess.WriteLocked(new("operation", request.By, Element(canceled),
                    attempt.Subject ?? effectSubject, attempt.Id, now()), model);
                if (!disposition.Ok)
                    return ReleaseProblem(identity, "held", disposition.Problem! with
                    {
                        Message = refusal.Message + $" The refusal was saved locally. Use release observe --resume {approval.Stop.Id} to record the refusal and prepare a fresh approval.",
                    });
                model = session.Load();
                recorded = model.ById[disposition.Written!.Id];
                if (!dispatchJournal.TakeOver(JournalIdentity(identity), attempt, recorded))
                    return ReleaseProblem(identity, "held", "release.claim", refusal.Message + " The runtime could not retire the old approval. Reconcile the original identity.");
            }
            RecordEnvelope? revised = RevisedProduct(model);
            return WriteStop(model, ReplacementIntent(JsonNode.Parse(attempt.Body.GetRawText())!.AsObject(), revised), recorded, recorded,
                replacementReason: refusal, revised: revised);
        }

        // What follows when an approved resumption is refused before its claim. This runtime then knows that nothing was started.
        ReleaseResponse RefusedBeforeClaim(ResumeRelease approval, ReleaseResponse refusal, WriteOutcome? recorded)
        {
            EstateModel model = session.Load();
            RecordEnvelope latest = model.Latest(claimRevision);
            Problem problem = refusal.Problem! with { Findings = [.. refusal.Problem!.Findings.Concat(recorded?.Problem?.Findings ?? []).Distinct()] };
            refusal = refusal with
            {
                Operation = recorded?.Written, Problem = problem,
                Message = refusal.Message + (recorded is { Ok: false } ? " The refusal could not be recorded. " + recorded.Problem!.Message : string.Empty),
            };
            return StillHeld(model, latest, approval.Stop, identity) ? StaysHeld(refusal, model, latest, approval.Stop, request.By)
                : refusal with
                {
                    Message = refusal.Message + " Another command claimed or canceled this release meanwhile. Observe the release.",
                    Recovery = Recovery(model, latest, approval.Stop, identity, request.By),
                };
        }

        // Ends an approval whose subject or evidence changed before anything was claimed, and holds the release again for a fresh one.
        ReleaseResponse RetireApproval(EstateModel model, RecordEnvelope current, ResumeRelease approval, JsonObject source, Problem reason)
        {
            if (withPresence)
                Presence.Revise([ReleaseOperation(request.Version, "canceled"), ReleaseOperation(request.Version, "not-started")],
                    "the approved release changed and requires a fresh release hold");
            // A canceled intent is settled. If it was to claim this stop, it is the disposition itself. Otherwise the stop has a line of its
            // own, which ends there and leaves the canonical disposition and its signed pins in place.
            bool settled = EstateModel.BodyString(current, "status") == "canceled";
            bool ownLine = settled && !ResumedStop(current, approval.Stop);
            RecordEnvelope disposition = current;
            if (!settled || ownLine)
            {
                RecordEnvelope abandoned = ownLine ? approval.Stop : current;
                JsonObject canceled = ReleaseFlow.Canceled(abandoned.Body, reason.Message);
                // The approval that it ends tells this cancellation from a person's, and lets the release go on from it.
                BindReleaseApproval(canceled, approval);
                WriteOutcome refusal = recordAccess.WriteLocked(new("operation", request.By, Element(canceled), abandoned.Subject, abandoned.Id, now()) { Submitted = true }, model);
                if (!refusal.Ok)
                    return ReleaseProblem(identity, "held", refusal.Problem! with { Message = reason.Message + " " + refusal.Problem!.Message });
                model = session.Load();
                disposition = model.ById[refusal.Written!.Id];
            }
            if (!dispatchJournal.TakeOver(JournalIdentity(identity), approval.Stop, disposition))
                return ReleaseProblem(identity, "held", "release.claim", "The runtime could not retire this exact release approval. Reconcile the original identity.");
            RecordEnvelope? revised = RevisedProduct(model);
            return WriteStop(model, ReplacementIntent(source, revised), ownLine ? current : disposition, disposition,
                replacementReason: reason, retiredStop: ownLine ? disposition : null, revised: revised);
        }

        // From 0.9.4 (ID-16) the same submission composes its presence session's list: the release gate's checkpoint and the release build's
        // records, by kind. A submission whose ref is no commit lists no release build, and its signatures keep one check each.
        using IDisposable? counted = checkOnly ? null : Presence.Action("release submit " + request.Version, withPresence ? SubmitPresence(prepared, request.Version) : null,
            SubmitSession(request, providerId, destination, identity, releaseCommit, settings));
        // All gates run before the durable claim. Resolving a provider ref is not part of admission.
        lock (gate)
        {
            using WorkingTreeLock.Hold? claimLock = checkOnly || session.WriteLock is null ? null : session.HoldWriteLock();
            EstateModel beforeCheckpoint = ReadModel();
            if (!checkOnly && !isRecoveryOperator(beforeCheckpoint, request.By, true))
                return ReleaseProblem(identity, "not-started", "release.operator", LiveOperatorRequired);
            if (!checkOnly && Retirement(beforeCheckpoint, request.Product, request.Version) is { } noLongerActive)
                return RetiredRelease(identity, request.Version, noLongerActive);
            RecordEnvelope[] origins = [.. ReleaseIdentity(beforeCheckpoint.Current("operation"), providerId, destination, request.Version, provider).Take(2)];
            if (origins.Length > 1)
                return ReleaseProblem(identity, "held", "release.identity", "Multiple recorded identities name the same release destination and version. Reconcile them before submission.");
            RecordEnvelope? prior = origins.FirstOrDefault();
            if (!checkOnly && IsForeignOperation(beforeCheckpoint, prior, request.Product))
                return ReleaseProblem(identity, "not-started", "release.identity", ForeignOperationMessage);
            if (prior is not null) identity = EstateModel.BodyString(prior, "identity")!;
            if (resume is null && prior is not null && StoppedRelease(beforeCheckpoint, prior, identity) is { } stoppedPrior && !checkOnly)
            {
                CompleteStop(beforeCheckpoint, prior, stoppedPrior, identity);
                if (isRecoveryOperator(beforeCheckpoint, request.By, false) && !RecordedSince(beforeCheckpoint, prior, stoppedPrior).Over
                    && !OperatorRequestType.StopRequestRoots(session.Load(), stoppedPrior).Any())
                    _ = ensureOutwardExposureRequest(stoppedPrior, destination);
                return HeldRelease(session.Load(), prior, stoppedPrior, identity, request.By);
            }
            // Another folder's claim, or a file that cannot be read, is no matter of this copy's age. A reader from whom records are withheld
            // sees no older copy either, only less of this one.
            if (resume is null && HeldElsewhere(beforeCheckpoint, request.Version, identity, request.By) is { } elsewhere)
                setup.Add(new("error", elsewhere.Code, identity, elsewhere.Message));
            else if (resume is null && !withheld && dispatchJournal.State(JournalIdentity(identity), prior) == ReleaseClaimState.LaterStep)
                setup.Add(new("error", "release.claim", identity, OlderRecords(request.Version) + " Next: " + RestoreNewest));
            else if (resume is null && dispatchJournal.IsFenced(JournalIdentity(identity)))
                setup.Add(new("error", "release.claim", identity, "The runtime has already fenced this provider destination and version for reconciliation. Recover the original intent before dispatch."));

            if (resume is not null && prior is not null && RefusedResume(beforeCheckpoint, prior, resume.Stop)
                && StoppedRelease(beforeCheckpoint, prior, identity)?.Reference == resume.Stop.Reference
                && stopApproval(beforeCheckpoint, resume.Stop, request.By)?.Reference == resume.Approval.Reference
                && !releaseDispatches.Contains(identity))
            {
                bool recorded = EstateModel.BodyString(prior, "status") == "canceled";
                if (withPresence)
                    Presence.Revise([.. recorded ? Array.Empty<PresenceSignature>() : [ReleaseOperation(request.Version, "canceled")], ReleaseOperation(request.Version, "not-started")],
                        "recording the verified refusal and preparing a fresh review");
                return ReplaceRefusedResume(beforeCheckpoint, prior, resume, recorded ? RecordedReason(prior, RevisedProduct(beforeCheckpoint))
                    : new("provider", "Nothing was dispatched. The dispatch refusal was verified by this runtime.", []));
            }
            if (resume is not null && prior is not null && RetiredStop(beforeCheckpoint, prior, resume.Stop, identity) is { } retiredStop
                && StoppedRelease(beforeCheckpoint, prior, identity)?.Reference == resume.Stop.Reference
                && stopApproval(beforeCheckpoint, resume.Stop, request.By)?.Reference == resume.Approval.Reference
                && !releaseDispatches.Contains(identity))
                return ReplaceRetiredStop(beforeCheckpoint, prior, resume, retiredStop);

            // The release gate (design/release-procedure.md § 7): in an estate that has adopted history checkpoints, a checkpoint with
            // trigger release, signed by the device then writing, is written before the submission's check, so the admitted basis is a
            // witnessed history. It is not written for a submission its setup already refuses, and one that cannot be written refuses the
            // submission, saying why.
            if (!checkOnly && setup.Count == 0 && security.Count == 0 && recordAccess.WriteCheckpointLocked("release", request.By) is { } written)
            {
                if (checkpoint is not null) checkpoint.Value = written;
                if (written.Written is null)
                {
                    var objection = new FindingDto("error", "history.checkpoint", "release",
                        $"The release gate writes a history checkpoint with trigger release before the submission check, and none could be written: {written.Skipped}");
                    return ReleaseProblem(identity, "not-started", new Problem("refused", "Release admission refused: history.checkpoint: " + objection.Message + " No build or provider call was made.",
                        [objection, .. written.Problem?.Findings ?? []]));
                }
            }

            EstateModel model = ReadModel();
            RecordEnvelope? current = model.Current("operation").FirstOrDefault(r => EstateModel.BodyString(r, "identity") == identity);
            string? status = current is null ? null : EstateModel.BodyString(current, "status");
            if (!checkOnly && IsForeignOperation(model, current, request.Product))
                return ReleaseProblem(identity, "not-started", "release.identity", ForeignOperationMessage);
            JsonObject intentBody = ReleaseFlow.IntentBody(providerId, destination, settings, request.Version, request.Product);
            JsonObject intentTarget = intentBody["target"]!.AsObject();
            AddReleaseMetadata(intentTarget, request);
            bool boundFormat = model.Manifest?.RecordFormat >= 3;
            if (releaseCommit is not null && (boundFormat || provider is IReleaseDispatchRecordFacts))
                intentTarget["releaseCommit"] = releaseCommit;
            if (boundFormat)
            {
                intentTarget["releaseProductHash"] = request.Expected;
                intentTarget["releaseDestination"] = destination;
            }

            if (resume is not null && (current is null || StoppedRelease(model, current, identity)?.Reference != resume.Stop.Reference
                || !SameReleasePins(intentBody, resume.Stop) || !StillHeld(model, current, resume.Stop, identity)))
                return ReleaseProblem(identity, "held", "release.resume", "The exact release pins or its verified pre-dispatch state changed. Reconcile the recorded intent.");
            if (resume is not null)
            {
                // A pre-dispatch replacement also keeps the canonical intent's earlier target facts.
                foreach (JsonProperty pin in current!.Body.GetProperty("target").EnumerateObject())
                    if (!intentTarget.ContainsKey(pin.Name)) intentTarget[pin.Name] = JsonNode.Parse(pin.Value.GetRawText());
                BindReleaseApproval(intentBody, resume);
            }
            string reconciliation = resume is not null ? "The operator approved the exact held release after verified non-dispatch."
                : string.IsNullOrWhiteSpace(request.Reconciliation) ? "Pending admission." : request.Reconciliation;
            JsonObject claimBody = current is null ? intentBody : ReleaseFlow.RetryIntent(current.Body, intentBody, reconciliation);
            if (current is not null) claimBody["dispatchedAt"] = RecordParser.FormatTimestamp(now());
            var first = Admission(model, request, releaseCommit, descriptor, destination, claimBody, current?.Id, releaseCheck, requireSource: resume is not null);
            first.Objections.AddRange(setup);
            first.Objections.AddRange(security);
            if (Retirement(model, request.Product, request.Version) is { } retiredEdition)
                first.Objections.Add(new("error", "release.retired", identity, RetiredMessage(request.Version, retiredEdition)));
            Problem? ended = resume is null && current is not null ? EndedVersion(model, current, request.Version, identity, providerId) : null;
            string? identityProblem = IsForeignOperation(model, current, request.Product) ? ForeignOperationMessage
                : releaseDispatches.Contains(identity) ? "A dispatch is still in progress; observe and reconcile it before any retry." : status switch
            {
                _ when ended is not null => null,
                _ when resume is null && current is not null && StartBeside(model, current) is { } beside => StartedBeside(request.Version, beside, current),
                _ when resume is null && RecordedHere(model, request.Product, request.Version, providerId, destination) is { } release && status != "observed-success" =>
                    BuiltAlready(request.Version, release),
                "observed-success" => "This release was already observed as built; a corrective release is a new version.",
                "not-started" or "dispatched" or "uncertain" when resume is null && WithoutARun(request.Version, current!) is { } unnamed =>
                    dispatchJournal.State(JournalIdentity(identity), current) == ReleaseClaimState.NothingStarted ? WithoutItsRun(request.Version, identity, current!, releaseCommit) : unnamed,
                "not-started" when resume is null => "The intent has no dispatch receipt; its effect is unknown. Observe and reconcile it before any retry.",
                "dispatched" or "uncertain" when resume is null => "The operation is unresolved; observe and reconcile it before any retry.",
                // The recorded observation says why the attempt failed, for example each file its draft's checksum file names and the
                // draft does not attach (FIX-140), so the check names what the reconciliation settles.
                "known-failure" or "canceled" when resume is null && string.IsNullOrWhiteSpace(request.Reconciliation) => "Retry only with a reconciliation stating how the earlier attempt was settled under this identity."
                    + (status == "known-failure" && current!.Body.TryGetProperty("observed", out JsonElement observed) && observed.ValueKind == JsonValueKind.Object
                        && observed.TryGetProperty("summary", out JsonElement summary) && summary.ValueKind == JsonValueKind.String ? " The attempt was observed: " + summary.GetString() : string.Empty),
                _ => null,
            };
            if (identityProblem is not null) first.Objections.Add(new("error", "release.identity", identity, identityProblem));
            else if (ended is not null) first.Objections.Add(new("error", ended.Code, identity, ended.Message));
            else if (resume is null && !setup.Any(objection => objection.Code == "release.claim") && !dispatchJournal.CanClaimOrdinary(JournalIdentity(identity), current))
                first.Objections.Add(new("error", "release.reconcile", identity, current is not null && dispatchJournal.State(JournalIdentity(identity), current) == ReleaseClaimState.Unclaimed
                    ? UnknownAttempt
                    : current is null ? "The runtime cannot prove the original release never reached the provider. Observe and reconcile before any repeat."
                    : WithoutARun(request.Version, current) ?? "The runtime cannot prove the original release never reached the provider. Observe and reconcile before any repeat."));
            if (checkOnly)
            {
                List<ReleaseObjection> objections = first.Objections.Distinct().Select(f => Objection(f, releaseCheck)).ToList();
                string message = withheld
                    ? "The visible records raised no submission objection at the requested commit."
                    : "Submission check passed at the requested commit.";
                ReleaseResponse checkedResponse = objections.Count == 0
                    ? new(identity, "checked", message + " Nothing was signed, recorded, retained or dispatched; submission will check again.", true, Policies: first.Assessment.View)
                    : GateRefusal(identity, "check-refused", first.Assessment, first.Objections, releaseCheck);
                if (selectedProof is not null) checkedResponse = checkedResponse with { Message = checkedResponse.Message + $" Release proof profile: {selectedProof}." };
                if (withheld) checkedResponse = checkedResponse with { Message = checkedResponse.Message + " Some estate records were withheld." };
                return checkedResponse with { Check = new(releaseCommit, request.Expected, request.ClientBuild, EstateService.Version, first.BasisBytes, objections) };
            }
            if (OnlyTheProduct(first.Objections) && RevisedProduct(model) is not null)
                return RetireApproval(session.Load(), current!, resume!, claimBody, ProductRevised(first.Objections));
            if (first.Objections.Count > 0) return GateRefusal(identity, status is "not-started" ? "uncertain" : status ?? "not-started", first.Assessment, first.Objections, releaseCheck);
            boundary("prepared");
            EstateModel freshModel = session.Read();
            if (Retirement(freshModel, request.Product, request.Version) is { } changedEdition)
                return RetiredRelease(identity, request.Version, changedEdition);
            var fresh = Admission(freshModel, request, releaseCommit, descriptor, destination, claimBody, current?.Id, releaseCheck, requireSource: resume is not null);
            if (OnlyTheProduct(fresh.Objections) && RevisedProduct(freshModel) is not null)
                return RetireApproval(session.Load(), current!, resume!, claimBody, ProductRevised(fresh.Objections));
            if (fresh.Objections.Count > 0) return GateRefusal(identity, "not-started", fresh.Assessment, fresh.Objections, releaseCheck);
            admitted = fresh.Assessment;
            Retain(first.Assessment, first.Compared, claimBody, excluded, basisEvidence);
            if (!first.Assessment.HasSameInputsAndFindings(admitted)) Retain(admitted, fresh.Compared, claimBody, excluded, basisEvidence);
            AddDocuments(claimBody, fresh.Compared);
            EstateModel claimModel = session.Load();
            Problem? exposure = SetReleaseExposure(claimModel, request.By, claimBody, effectSubject, current, descriptor, destination, releaseCommit, releaseCheck);
            if (resume is not null)
            {
                exposure = CheckReleaseApproval(claimModel, resume, request.By, claimBody, product!, descriptor, destination, releaseCommit, releaseCheck)
                    ?? CheckCarriedReleaseEvidence(claimModel, resume, fresh.Assessment, fresh.Compared);
                if (exposure is { Code: "release.evidence" })
                    return RetireApproval(claimModel, current!, resume, claimBody, exposure);
                if (exposure is not null) return HeldRelease(claimModel, current!, resume.Stop, identity, request.By, exposure);
            }
            bool stopped = exposure is not null && claimBody["exposure"]?["verdict"]?.GetValue<string>() == "stop";
            if (current is not null && exposure?.Code is "operation.exposure" or "operation.exposure-unknown")
            {
                if (withPresence) Presence.Revise([ReleaseOperation(request.Version, "not-started")], "the retried release workflow waits for review of its exposure");
                JsonObject stoppedIntent = intentBody.DeepClone().AsObject();
                stoppedIntent["evidence"] = claimBody["evidence"]!.DeepClone();
                return WriteStop(claimModel, stoppedIntent, current, current) with { Policies = admitted.View };
            }
            if (exposure is not null && !stopped)
                return ReleaseProblem(identity, status ?? "not-started", exposure) with { Policies = admitted.View };
            if (exposure is not null && withPresence)
                Presence.Revise([ReleaseOperation(request.Version, "not-started")], "the exposure holds the release workflow for a person before dispatch");
            // The intent is the last record signed before the dispatch, which runs within its two-minute bound: the session must outlast it.
            if (exposure is null) recordAccess.Sessions?.EffectAhead(PresenceSessionService.EffectDeadline);
            WriteOutcome claim = recordAccess.WriteLocked(new("operation", request.By, Element(claimBody), new("product", request.Product, null), current?.Id, now()) { Submitted = true }, claimModel);
            if (!claim.Ok) return ReleaseProblem(identity, status ?? "not-started", claim.Problem!) with { Policies = admitted.View, BasisEvidence = basisEvidence };
            previousId = claim.Written!.Id;
            claimRevision = session.Load().ById[previousId];
            if (exposure is not null)
            {
                _ = dispatchJournal.TakeOver(JournalIdentity(identity), current, claimRevision, hold: true);
                Problem held = ensureOutwardExposureRequest(claimRevision, destination);
                return HeldRelease(session.Load(), claimRevision, claimRevision, identity, request.By, held)
                    with { Policies = admitted.View, BasisEvidence = basisEvidence };
            }
            excluded.Add(claimRevision.Reference);
            previousBody = claimRevision.Body;
            releaseDispatches.Add(identity);
        }

        try
        {
            boundary("before-dispatch");
            WorkingTreeLock.Hold? handoffLock = null;
            bool fenceHeld = true;
            bool handedOff = false;
            Monitor.Enter(gate);
            void ReleaseHandoffFence()
            {
                if (!fenceHeld) return;
                fenceHeld = false;
                handoffLock?.Dispose();
                Monitor.Exit(gate);
            }

            JsonObject body;
            Problem? providerRefusal = null;
            string? uncertainDetail = null;
            RecordEnvelope attempt;
            try
            {
                handoffLock = session.WriteLock is null ? null : session.HoldWriteLock();
                EstateModel currentModel = session.Load();
                HashSet<string> ownPaths = excluded.Select(e => currentModel.ById[e.Id].ExpectedPath).ToHashSet(StringComparer.Ordinal);
                EstateModel basisModel = session.LoadFiles(session.Files().Where(f => !ownPaths.Contains(f.Path)).ToArray());
                var fresh = Admission(basisModel, request, releaseCommit, descriptor, destination, JsonNode.Parse(previousBody.GetRawText())!.AsObject(),
                    currentModel.ById[previousId].Supersedes, releaseCheck, probe: false, excluded: excluded, requireSource: resume is not null);
                if (Retirement(currentModel, request.Product, request.Version) is { } changedEdition)
                    fresh.Objections.Add(new("error", "release.retired", identity, RetiredMessage(request.Version, changedEdition)));
                if (recordAccess.RequestDeviceRefusal(currentModel) is { } denied) fresh.Objections.AddRange(denied.Findings.Count > 0 ? denied.Findings : [new("error", "release.device", identity, denied.Message)]);
                if (!currentModel.IsCurrent(currentModel.ById[previousId])) fresh.Objections.Add(new("error", "release.intent-changed", identity, "The admitted intent is no longer current; reconcile its identity."));
                // The intent was signed moments ago in this submission, with presence where the device asks for it: that signature proves
                // the device can sign, so no trial signature is made before the dispatch (FIX-130). Found without signing, the device that
                // signed the intent must still be the acting principal's admitted device held here, and the intent's cancellation must
                // be a valid record. A device revoked, or whose key is no longer held here, dispatches nothing, and neither does another
                // admitted device of the principal, which has signed nothing in this submission.
                var cancellation = new RecordDraft("operation", request.By, Element(ReleaseFlow.Canceled(previousBody, "Validate the current acting principal before dispatch.")),
                    new("product", request.Product, null), previousId, now());
                (string? signer, string? signerRefusal) = recordAccess.HeldSigner(cancellation, currentModel);
                IReadOnlyList<string> intentSigners = [.. currentModel.ById[previousId].Signatures.Select(s => s.Device)];
                string? signerProblem = signerRefusal
                    ?? (intentSigners.Count > 0 && (signer is null || !intentSigners.Contains(signer, StringComparer.Ordinal))
                        ? "The device that signed the intent is no longer the acting principal's admitted device held here, and another device does not dispatch what it did not sign; reconcile the intent."
                        : currentModel.Manifest?.RecordFormat >= 3 && signer is null ? "The acting principal no longer has an admitted held signing device; reconcile the intent." : null);
                bool cannotSign = signerProblem is not null;
                if (cannotSign) fresh.Objections.Add(new("error", "release.signature", identity, signerProblem!));
                fresh.Objections.AddRange(recordAccess.CheckReleaseRecord(cancellation, currentModel).Where(f => f.Code != "release.signature"));
                JsonObject checkedBody = JsonNode.Parse(previousBody.GetRawText())!.AsObject();
                Problem? exposure = resume is null
                    ? SetReleaseExposure(currentModel, request.By, checkedBody, effectSubject, currentModel.ById[previousId], descriptor, destination, releaseCommit, releaseCheck)
                    : CheckReleaseApproval(currentModel, resume, request.By, checkedBody, product!, descriptor, destination, releaseCommit, releaseCheck)
                        ?? CheckCarriedReleaseEvidence(currentModel, resume, fresh.Assessment, fresh.Compared);
                // Another objection can be corrected, and with it evidence that changed only because of it. The next resumption compares again.
                bool productRevised = OnlyTheProduct(fresh.Objections) && RevisedProduct(currentModel) is not null;
                bool needsReplacement = resume is not null && (exposure?.Code is "release.approval" or "release.exposure"
                    || (exposure is null || exposure.Code == "release.evidence") && (productRevised || exposure is not null && fresh.Objections.Count == 0));
                bool heldForExposure = needsReplacement || exposure?.Code is "operation.exposure" or "operation.exposure-unknown";
                Problem? replacementReason = productRevised ? ProductRevised(fresh.Objections) : exposure;
                if (exposure is not null) fresh.Objections.Add(new("error", exposure.Code, identity, exposure.Message));
                if (!admitted.HasSameInputsAndFindings(fresh.Assessment, [claimRevision]) && !fresh.Objections.Any(f => ReleaseBasisRetention.SizeCodes.Contains(f.Code)))
                    Retain(fresh.Assessment, fresh.Compared, checkedBody, excluded, basisEvidence);
                admitted = fresh.Assessment;
                if (fresh.Objections.Count > 0)
                {
                    // The approved stop stays when its release can be resumed again. Its intent is then a refused attempt, which the operator can
                    // still cancel. Every other intent is canceled here.
                    bool staysHeld = resume is not null && !needsReplacement;
                    string reason = NoProviderCalled + string.Join(" | ", fresh.Objections.Select(f => f.Message));
                    string outcome = staysHeld ? "known-failure" : "canceled";
                    JsonObject canceled = staysHeld ? ReleaseFlow.AfterRefusal(Element(checkedBody), reason) : ReleaseFlow.Canceled(Element(checkedBody), reason);
                    // A cancellation that no device here may sign is never announced: nothing more is asked.
                    if (withPresence)
                        Presence.Revise(cannotSign ? [] : [ReleaseOperation(request.Version, outcome), .. heldForExposure
                            ? new[] { ReleaseOperation(request.Version, "not-started") } : []], cannotSign
                            ? "the admission changed before dispatch and no device here may sign the intent's cancellation"
                            : staysHeld ? "the admission changed before dispatch, so the refusal is recorded and the release stays held"
                                : "the admission changed before dispatch, so the intent is canceled instead");
                    WriteOutcome settled = cannotSign
                        ? WriteOutcome.Fail(new("refused", signerRefusal ?? "No admitted held signer that signed the intent remains to record cancellation.", []))
                        : recordAccess.WriteLocked(new("operation", request.By, Element(canceled), new("product", request.Product, null), previousId, now()) { Submitted = true }, currentModel);
                    if (settled.Ok)
                    {
                        RecordEnvelope? prior = claimRevision.Supersedes is { } predecessor ? currentModel.ById.GetValueOrDefault(predecessor) : null;
                        EstateModel stored = session.Load();
                        RecordEnvelope rejected = stored.ById[settled.Written!.Id];
                        if (needsReplacement && dispatchJournal.TakeOver(JournalIdentity(identity), resume!.Stop, rejected))
                        {
                            RecordEnvelope? revised = RevisedProduct(stored);
                            return WriteStop(stored, ReplacementIntent(checkedBody, revised), rejected, rejected,
                                    replacementReason: replacementReason! with { Findings = fresh.Objections }, revised: revised)
                                with { Policies = admitted.View, BasisEvidence = basisEvidence };
                        }
                        if (heldForExposure && !needsReplacement)
                            return WriteStop(stored, ReplacementIntent(checkedBody), rejected, prior)
                                with { Policies = admitted.View, BasisEvidence = basisEvidence };
                        if (resume is null && !heldForExposure)
                            _ = dispatchJournal.TakeOver(JournalIdentity(identity), prior, rejected);
                    }
                    if (staysHeld)
                        return RefusedBeforeClaim(resume!, GateRefusal(identity, "held", admitted, fresh.Objections, releaseCheck), settled) with { BasisEvidence = basisEvidence };
                    ReleaseResponse refusal = GateRefusal(identity, settled.Ok ? "canceled" : "not-started", admitted, fresh.Objections, releaseCheck);
                    Problem problem = refusal.Problem!;
                    if (settled.Problem is { } settlement)
                        problem = problem with { Findings = [.. problem.Findings.Concat(settlement.Findings).Distinct()] };
                    return refusal with
                    {
                        Operation = settled.Written,
                        BasisEvidence = basisEvidence,
                        Message = refusal.Message + (settled.Ok ? " The intent was canceled before effects." : " The intent could not be canceled; reconcile it before retrying. " + settled.Problem!.Message),
                        Problem = problem,
                    };
                }
                // A changed pre-dispatch basis must survive a crash before the provider returns a receipt.
                if (checkedBody.ToJsonString() != JsonNode.Parse(previousBody.GetRawText())!.ToJsonString())
                {
                    checkedBody["status"] = "uncertain";
                    checkedBody["dispatchedAt"] = RecordParser.FormatTimestamp(now());
                    checkedBody["reconciliation"] = "Preparation re-evaluated before dispatch; this identity is reserved and no provider has yet been called.";
                    if (withPresence)
                        Presence.Revise([ReleaseOperation(request.Version, "uncertain"), ReleaseOperation(request.Version, "dispatched")],
                            "the admission basis changed before dispatch, so the reserved intent is recorded again first");
                    recordAccess.Sessions?.EffectAhead(PresenceSessionService.EffectDeadline);
                    WriteOutcome checkedClaim = recordAccess.WriteLocked(new("operation", request.By, Element(checkedBody), new("product", request.Product, null), previousId, now()), currentModel);
                    if (!checkedClaim.Ok) return ReleaseProblem(identity, "not-started", checkedClaim.Problem!) with { Policies = admitted.View, BasisEvidence = basisEvidence };
                    previousId = checkedClaim.Written!.Id;
                    excluded.Add(session.Load().ById[previousId].Reference);
                }
                previousBody = Element(checkedBody);
                attempt = session.Load().ById[previousId];
                if (resume is not null)
                {
                    if (!dispatchJournal.Claim(JournalIdentity(identity), resume.Stop))
                        return HeldElsewhere(currentModel, request.Version, identity, request.By) is { } claimed ? HeldRelease(currentModel, attempt, resume.Stop, identity, request.By, claimed)
                            : dispatchJournal.CanResume(resume.Stop, JournalIdentity(identity))
                            ? RefusedBeforeClaim(resume, ReleaseProblem(identity, "held", "release.claim", "The runtime could not store the claim of this release, so the provider was not called."), null)
                            : ReleaseProblem(identity, "held", "release.claim", "The runtime could not durably reserve this release once. Reconcile the original identity.");
                }
                else
                {
                    RecordEnvelope? prior = claimRevision.Supersedes is { } predecessor ? currentModel.ById.GetValueOrDefault(predecessor) : null;
                    if (!dispatchJournal.ClaimOrdinary(JournalIdentity(identity), prior, attempt))
                        return HeldElsewhere(currentModel, request.Version, identity, request.By) is { } claimed ? ReleaseProblem(identity, "held", claimed) : ReleaseProblem(identity, "held", "release.claim", "The runtime could not durably reserve this release. Reconcile the original identity.");
                }

                // Provider ownership ends the authority fence. Its receipt can arrive later.
                using IDisposable dispatch = ClientOperationActivity.Dispatched();
                try
                {
                    DispatchReceipt receipt = provider!.Dispatch(DispatchFor(destination, settings, request.Version, releaseCommit), () =>
                    {
                        handedOff = true;
                        ReleaseHandoffFence();
                    });
                    body = ReleaseFlow.AfterDispatch(previousBody, receipt);
                }
                catch (ProviderRefusedException exception) when (!handedOff || exception.VerifiedNonDispatch)
                {
                    string retry = resume is null
                        ? "Fix the cause, then use release submit with --reconciliation to retry."
                        : "Fix the cause and obtain a fresh approval before resuming.";
                    providerRefusal = new("provider", $"Nothing was dispatched. {exception.Message} {retry}", []);
                    lock (gate)
                    {
                        using WorkingTreeLock.Hold? releaseProof = fenceHeld || session.WriteLock is null ? null : session.HoldWriteLock();
                        // The approved stop entered the claim of a resumption; a submission's own attempt entered its claim.
                        if (!dispatchJournal.SettleClaim(JournalIdentity(identity), resume?.Stop ?? attempt, attempt))
                            return ReleaseProblem(identity, "held", "release.claim", providerRefusal.Message + " The runtime could not save proof of non-dispatch. Reconcile the original identity.");
                        if (resume is not null)
                        {
                            if (withPresence)
                                Presence.Revise([ReleaseOperation(request.Version, "canceled"), ReleaseOperation(request.Version, "not-started")],
                                    "the provider refused and a fresh review is required");
                            return ReplaceRefusedResume(session.Load(), attempt, resume, providerRefusal)
                                with { Policies = admitted.View, BasisEvidence = basisEvidence };
                        }
                    }
                    body = ReleaseFlow.AfterRefusal(previousBody, exception.Message);
                }
                catch (Exception exception) when (exception is ProviderUncertainException or ProviderRefusedException)
                {
                    // After handoff, even an apparent provider refusal leaves the effect unresolved.
                    uncertainDetail = exception.Message;
                    body = ReleaseFlow.AfterUncertainty(previousBody, uncertainDetail);
                }
            }
            finally
            {
                ReleaseHandoffFence();
            }

            WriteOutcome revision = WriteRecord(new NewRecordRequest("operation", request.By, Element(body), $"product:{request.Product}", previousId));
            if (!revision.Ok)
            {
                Problem problem = revision.Problem! with
                {
                    Message = providerRefusal is null
                        ? revision.Problem!.Message + " The dispatch receipt was not recorded; observe and reconcile under this identity before any retry."
                        : providerRefusal.Message + " The refusal was saved locally. Use release observe --cancel <reason> to settle the original attempt before retrying.",
                };
                return ReleaseProblem(identity, providerRefusal is null ? "uncertain" : "not-started", problem);
            }

            if (providerRefusal is not null && resume is null)
            {
                lock (gate)
                {
                    using WorkingTreeLock.Hold proof = session.HoldWriteLock();
                    RecordEnvelope recordedRefusal = session.Load().ById[revision.Written!.Id];
                    _ = dispatchJournal.TakeOver(JournalIdentity(identity), attempt, recordedRefusal);
                }
            }
            string newStatus = body["status"]!.GetValue<string>();
            string? run = body["target"]!.AsObject().TryGetPropertyValue("run", out JsonNode? runNode) ? runNode?.GetValue<string>() : null;
            string message = newStatus switch
            {
                "dispatched" => "The intent was recorded before the dispatch. Observe the run and the draft; publication stays the operator's manual step.",
                "uncertain" => "The dispatch may or may not have started a run." + (uncertainDetail is null ? string.Empty : " " + uncertainDetail) + " "
                    + (run is null && NeedsItsRun(attempt) ? $"{CountsAsStarted}. Next: {LookForTheRun(request.Version, releaseCommit)}" : "Observe and reconcile under this identity before any retry."),
                _ => "Nothing was dispatched. Fix the cause, then retry with a reconciliation.",
            };
            return new ReleaseResponse(identity, newStatus, providerRefusal?.Message ?? message, newStatus == "dispatched",
                revision.Written, Problem: providerRefusal, Run: run, Policies: admitted.View, BasisEvidence: basisEvidence);
        }
        finally
        {
            lock (gate)
            {
                releaseDispatches.Remove(identity);
            }
        }
    }

    /// <summary>Reconciles the original operation and records observed build and publication facts.</summary>
    internal ReleaseResponse ReleaseObserve(ReleaseObserveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Resume is not null ? 1 : 0) + (request.PreviewRecovery ? 1 : 0)
            + (request.Cancel is not null ? 1 : 0) + (request.Withdrawal is not null ? 1 : 0) + (request.Reconcile ? 1 : 0) > 1)
            return ReleaseProblem("release " + request.Version, "unknown", "refused", "Choose one release recovery action.");
        if ((request.Resume is not null || request.PreviewRecovery)
            && (request.Qualified is { Count: > 0 } || request.Limitations is { Count: > 0 } || request.Signing != "unsigned developer build"))
            return ReleaseProblem("release " + request.Version, "unknown", "refused", "Use recovery preview and resumption separately from candidate recording options.");
        if (request.Withdrawal is not null) return ObserveWithdrawal(request);
        if (request.Resume is not null)
        {
            try { return ResumeStoppedRelease(request); }
            catch (WorkingTreeLockException conflict)
            {
                return ReleaseProblem("release " + request.Version, "held", "conflict", conflict.Message);
            }
        }
        string tag = ReleaseFlow.Tag(request.Version);
        string pending = $"release {request.Version}";
        if (!Ulid.IsValid(request.By))
        {
            return ReleaseProblem(pending, "unknown", "refused", "The recording principal must be a ULID.");
        }

        RecordEnvelope? current;
        string identity;
        JsonElement body;
        string status;
        string providerId;
        JsonElement target;
        string product;
        ReleaseDestinationBinding? selection = null;
        RecordWritten? recovered = null;
        RecordEnvelope? releaseStop;
        ReleaseRecovery? recovery = null;
        Problem? ended = null;
        RecordEnvelope? recoveredCandidate = null;
        // Every record the observation signs with presence is announced before the first prompt, once the path is known (FIX-124). From
        // 0.9.4 (ID-16) it composes its presence session's list: the release build's revisions and the release record, by kind.
        using IDisposable counted = Presence.Action("release observe " + request.Version, null, request.Withdrawal is null && request.Cancel is null ? ObserveSession(request) : null);
        bool withPresence;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (!request.PreviewRecovery && !isRecoveryOperator(model, request.By, false))
                return ObservationRefusal(model, request, pending);
            withPresence = recordAccess.SignsWithPresence(model, request.By);
            (current, string? problem) = FindReleaseOperation(request);
            if (current is null)
            {
                return ReleaseProblem(pending, "unknown", "not-found", problem!);
            }

            identity = EstateModel.BodyString(current, "identity") ?? pending;
            body = current.Body;
            status = EstateModel.BodyString(current, "status") ?? "?";
            providerId = EstateModel.BodyString(current, "provider") ?? "?";
            target = body.GetProperty("target");
            product = target.TryGetProperty("product", out JsonElement productElement) ? productElement.GetString() ?? "?" : "?";
            if ((!request.PreviewRecovery || isRecoveryOperator(model, request.By, false))
                && Retirement(model, product, request.Version) is { } retired)
                return RetiredRelease(identity, request.Version, retired, current);
            if (model.Manifest?.RecordFormat >= 3)
            {
                selection = ReleaseDestinationBinding.FromOperation(current);
                if (selection is null)
                    return ReleaseProblem(identity, status, "refused", "The original release operation does not identify a provider and destination.");
            }

            releaseStop = StoppedRelease(model, current, identity);
            if (request.PreviewRecovery)
                return releaseStop is null ? ReleaseProblem(identity, status, "not-found", "There is no release exposure stop to preview.")
                    : HeldRelease(model, current, releaseStop, identity, request.By, preview: true);
            if (releaseDispatches.Contains(identity))
            {
                return ReleaseProblem(identity, "uncertain", "refused", $"A dispatch under {identity} is still in progress; observe and reconcile it once the dispatch returns.");
            }

            if (releaseStop is null && request.Reconcile)
                return ReleaseProblem(identity, status, "not-found", "No release exposure stop matches. Observe the original release normally.");
            if (releaseStop is not null)
            {
                if (!isRecoveryOperator(model, request.By, request.Cancel is not null || request.Reconcile))
                    return ReleaseProblem(identity, "held", "refused", "The release recovery is available to the addressed human operator.");
                // A stop of an earlier version comes first: nothing here can approve, resume, cancel or reconcile it. Only a build that somebody
                // started by hand can still be looked for, at a provider that needs no signed facts for it.
                ended = EndedVersion(model, current, request.Version, identity, providerId);
                if (ended is not null && !(request.Reconcile && Providers.Release(providerId) is { } listed and not IReleaseDispatchRecordFacts))
                    return ReleaseProblem(identity, "held", ended);
                if (ended is null && Incomplete(model, current, releaseStop, identity) && isRecoveryOperator(model, request.By, true))
                {
                    try
                    {
                        using WorkingTreeLock.Hold? completion = session.WriteLock is null ? null : session.HoldWriteLock();
                        CompleteStop(model, current, releaseStop, identity);
                        model = session.Load();
                    }
                    catch (WorkingTreeLockException conflict)
                    {
                        return ReleaseProblem(identity, "held", "conflict", conflict.Message);
                    }
                }
                recovery = ended is null ? Recovery(model, current, releaseStop, identity, request.By) : null;
                recoveredCandidate = RecordedRecoveredRelease(model, current, releaseStop);
                if (request.Reconcile && recovery?.Evidence == VerifiedNonDispatch)
                {
                    try
                    {
                        using WorkingTreeLock.Hold fence = session.HoldWriteLock();
                        EstateModel fresh = session.Load();
                        if (!fresh.IsCurrent(current) || !isRecoveryOperator(fresh, request.By, true)
                            || !dispatchJournal.FenceForReconciliation(JournalIdentity(identity), releaseStop))
                            return ReleaseProblem(identity, "held", "release.fence", "The local resumption path could not be fenced. Recheck the original release.");
                        recovery = Recovery(fresh, current, releaseStop, identity, request.By);
                    }
                    catch (WorkingTreeLockException conflict)
                    {
                        return ReleaseProblem(identity, "held", "conflict", conflict.Message);
                    }
                }
                if (request.Cancel is null && !request.Reconcile && recovery?.Evidence is VerifiedNonDispatch or "canceled")
                    return HeldRelease(model, current, releaseStop, identity, request.By);
                // A stop that replaced an earlier intent has a line of its own. While nobody resumed it, the cancellation is the stop's.
                if (request.Cancel is not null && releaseStop.Id != current.Id && model.Latest(releaseStop).Id == releaseStop.Id
                    && status is "canceled" or "known-failure" && !ResumedStop(current, releaseStop))
                {
                    current = releaseStop;
                    body = current.Body;
                    status = EstateModel.BodyString(current, "status")!;
                }
            }

            if (request.Cancel is not null)
            {
                try
                {
                    // One hold, so that no other runtime claims the version between the journal's answer and the signed cancellation.
                    using WorkingTreeLock.Hold? settlement = session.WriteLock is null ? null : session.HoldWriteLock();
                    // The intent or the stop is canceled already, and a proof still stands. It is used up without another record.
                    RecordEnvelope? already = status != "canceled" || releaseStop is null ? null
                        : ResumedStop(current, releaseStop) ? current : RetiredStop(session.Load(), current, releaseStop, identity);
                    bool before = already is not null && EndedBeforeTheCall(session.Load(), already, releaseStop!, identity);
                    if (already is not null && (before || SaysNoProviderCalled(already)) && dispatchJournal.Spend(JournalIdentity(identity), already, already, releaseStop))
                        return new ReleaseResponse(identity, "canceled", $"{identity}: canceled. " + (before ? "Its last approval had ended before the provider was called" : $"Operation {already.Id} ended it")
                            + ", and nothing can resume it now.", true, OperationPin(already));
                    if (CancellationRefusal(session.Load(), request.Version, identity, current, status, releaseStop, request.By) is { } unproven)
                        return ReleaseProblem(identity, status, unproven) with { Recovery = recovery };
                    if (status is not ("not-started" or "uncertain" or "known-failure"))
                    {
                        return ReleaseProblem(identity, status, "refused", $"An operation that is {status} is not canceled; cancellation requires an intent with verified non-dispatch.");
                    }

                    if (withPresence) Presence.Expect([ReleaseOperation(request.Version, "canceled")], "the intent is canceled");
                    // A cancellation keeps the subject of the record it follows. A stop with a line of its own pins the exact product revision.
                    string subject = current.Subject is { } kept ? $"{kept.Type}:{kept.Id}" + (kept.Hash is { } pinned ? ":" + pinned : string.Empty) : $"product:{product}";
                    WriteOutcome canceled = WriteRecord(new NewRecordRequest("operation", request.By, Element(ReleaseFlow.Canceled(body, request.Cancel)), subject, current.Id));
                    if (!canceled.Ok) return ReleaseProblem(identity, status, canceled.Problem!);
                    // A canceled submission can be submitted again. A canceled stop ends the version, in every copy of its records.
                    RecordEnvelope cancellation = session.Load().ById[canceled.Written!.Id];
                    _ = releaseStop is null ? dispatchJournal.TakeOver(JournalIdentity(identity), current, cancellation)
                        : dispatchJournal.Spend(JournalIdentity(identity), current, cancellation, releaseStop);
                    return new ReleaseResponse(identity, "canceled", releaseStop is null ? $"{identity}: canceled; {request.Cancel}"
                        : $"{identity}: canceled. That ends the release, also in a copy of its records where a later stop holds it. Next: {NextNumber(request.Version)} Your reason: {request.Cancel}",
                        true, canceled.Written);
                }
                catch (WorkingTreeLockException conflict)
                {
                    return ReleaseProblem(identity, status, "conflict", conflict.Message);
                }
            }
        }

        bool missingReceipt = status == "not-started" && releaseStop is null;
        string? runId = body.GetProperty("target").TryGetProperty("run", out JsonElement runElement) ? runElement.GetString() : null;
        JsonElement failedRun = RunExposure.Child(body, "observed");
        IReleaseProvider? provider = Providers.Release(providerId);
        string? failedRunId = status == "known-failure" && releaseStop is null && ReleasePin(failedRun, "reference") == runId
            ? runId : null;
        var failureProofProvider = provider as IReleaseDispatchProof;
        if (failedRunId is not null && (failureProofProvider is null || RecordedDispatchRun(session.Load(), current, failedRunId) is null))
            return FailedOrdinaryRun(identity, ReleasePin(failedRun, "summary"), failedRunId, ReleasePin(failedRun, "url"));

        if (provider is null)
        {
            return ReleaseProblem(identity, status, "refused", $"The operation was dispatched through '{providerId}', which has no implementation on the runtime's machine; it is observed only through that provider, never another.");
        }

        RecordResponse? productRecord = readRecord(product);
        ReleaseProfile profile = productRecord is not null && productRecord.Type == "product" ? ReleaseProfile.FromProductBody(productRecord.Envelope.GetProperty("body")) : ReleaseProfile.None;
        JsonElement effectTarget = releaseStop?.Body.GetProperty("target") ?? target;
        IReadOnlyDictionary<string, string> recordedSettings = ReleaseSettings(effectTarget);
        string? pinnedDestination = ReleasePin(effectTarget, "releaseDestination");
        // The identity carries the original destination when the provider's own settings do not name it.
        string destination = pinnedDestination
            ?? (provider.Descriptor.Destination is string key ? recordedSettings.GetValueOrDefault(key) : providerId) ?? selection?.Destination ?? "";
        if (destination.Length == 0 || identity != ReleaseFlow.Identity(providerId, destination, request.Version))
            return ReleaseProblem(identity, status, "release.reconcile", "The original provider destination cannot be verified from the recorded release intent.")
                with { Recovery = recovery };
        IReadOnlyDictionary<string, string> settings = recordedSettings;
        if (selection is not null && provider.Descriptor.Destination is string destinationKey && !settings.ContainsKey(destinationKey))
            settings = new Dictionary<string, string>(settings, StringComparer.Ordinal) { [destinationKey] = destination };
        string checksums = settings.TryGetValue("checksums", out string? checksumFile) ? checksumFile : "SHA256SUMS";
        ReleaseObservation? release;
        RunObservation? run;
        string? pinnedCommit = ReleasePin(effectTarget, "releaseCommit");
        bool useLegacyReceiptCommit = false;
        if (provider is IReleaseDispatchRecordFacts facts)
        {
            bool needsCommit = !facts.ValidCommit(pinnedCommit);
            bool needsAuthorities = string.IsNullOrWhiteSpace(recordedSettings.GetValueOrDefault(IReleaseDispatchRecordFacts.Authorities));
            if (needsCommit || needsAuthorities)
            {
                EstateModel model = session.Load();
                if (!model.IsCurrent(current) || model.ById.GetValueOrDefault(current.Id)?.ComputedHash != current.ComputedHash)
                    return ReleaseProblem(identity, "held", "conflict", "The original release changed during reconciliation. Observe it again.");
                bool legacy = Origin(model, current, identity) == DispatchOrigin.EarlierVersion
                    && (!needsCommit || PolicyRecords.Property(effectTarget, IReleaseDispatchRecordFacts.Commit).ValueKind == JsonValueKind.Undefined)
                    && (!needsAuthorities || PolicyRecords.Property(effectTarget, IReleaseDispatchRecordFacts.Authorities).ValueKind == JsonValueKind.Undefined)
                    && SignatureChecks.IsAuthentic(model, model.ById[model.Chain(current)[0]])
                    // 0.9.6 could find the finished draft of a submission whose answer was lost. Its signed candidate stands without a run.
                    && (runId is null ? status == "observed-success" && RecordedRelease(model, product, request.Version) is not null
                        : RecordedDispatchRun(model, current, runId) == runId);
                if (!legacy)
                    return ReleaseProblem(identity, "held", EndedVersion(model, current, request.Version, identity, providerId)
                        ?? new("release.dispatch-facts", needsCommit
                            ? "The submitted release commit is missing or unreadable. Reconcile the original release before continuing."
                            : "The signed release address list is missing or unreadable. Reconcile the original release before continuing.", [])) with { Recovery = recovery };
                if (needsAuthorities) settings = facts.WithLegacyAuthorities(settings);
                if (needsCommit) pinnedCommit = null;
                useLegacyReceiptCommit = needsCommit;
            }
        }
        else
        {
            pinnedCommit ??= ReleasePin(effectTarget, "commit")
                ?? (ReleasePin(effectTarget, "ref") is { } exactRef && Patterns.Commit.IsMatch(exactRef) ? exactRef : null);
        }
        // A version has one release. From record format 3 it can be another destination's, which this observation neither offers, records nor
        // refuses for: only a release that names this destination is held to this operation's own evidence.
        RecordEnvelope? recorded = recoveredCandidate;
        bool bound = true;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (releaseStop is null || selection is not null) recorded ??= RecordedRelease(model, product, request.Version);
            if (selection is not null && recorded is not null) bound = BelongsTo(model, selection, recorded);
        }
        // Before record format 3 another destination's candidate still leaves this build to be recorded, and is named without a command.
        bool elsewhere = selection is null && status != "observed-success" && recorded is not null
            && EstateModel.BodyString(recorded, "repository") is { } named
            && provider.CanonicalDestination(named) != provider.CanonicalDestination(destination);
        if (bound && !elsewhere && recorded is not null && EstateModel.BodyString(recorded, "status") == "candidate"
            && !MatchesCandidateIdentity(recorded, current, provider, destination, request.Version, pinnedCommit))
            return ReleaseProblem(identity, status, "release.publication-identity",
                "The candidate is not tied to this exact provider, destination, version and build observation.") with { Recovery = recovery };
        bool waitingForCandidate = missingReceipt || failedRunId is not null || status is "dispatched" or "uncertain"
            || status == "observed-success" && recorded is null;
        bool needExactProof = (releaseStop is not null && (status != "observed-success" || recorded is null))
            || waitingForCandidate && (failedRunId is not null || runId is null || provider.RequiresDraftProof);
        DispatchRequest original = DispatchFor(destination, settings, request.Version, pinnedCommit) with { UseLegacyReceiptCommit = useLegacyReceiptCommit };
        if (status == "observed-success" && !needExactProof)
            return ObservePublication(request, identity, product, current, selection, recorded, bound, original, runId, tag, provider, checksums);

        string? waitingForExactProof = null;
        string? waitingRunUrl = null;
        bool usedReceiptProof = false;
        (ReleaseRecordFormat Formats, string Evidence, bool Stated, IReadOnlyList<ProviderRedirect> Redirects)? candidateFormats = null;
        try
        {
            if (failedRunId is not null)
            {
                ReleaseDispatchEvidence? evidence = failureProofProvider!.ObserveReceiptProof(original, failedRunId);
                if (evidence is null || evidence.FailedRun is not null)
                    return FailedOrdinaryRun(identity, ReleasePin(failedRun, "summary"), failedRunId, ReleasePin(failedRun, "url"),
                        observeAgain: evidence is not null);
                if (evidence.Proof is { } proof && proof.Run.RunId == failedRunId && ExactRecoveredDraft(provider, original, proof)
                    && ReleaseFlow.CanObserveCandidate(proof.Run, proof.Draft, request.Version, profile, checksums))
                {
                    run = proof.Run;
                    release = proof.Draft;
                }
                else
                {
                    waitingForExactProof = evidence.Pending ?? "The original provider has not proved the exact run and draft.";
                    waitingRunUrl = evidence.RunUrl;
                    run = null;
                    release = null;
                }
            }
            else if (needExactProof)
            {
                ReleaseDispatchEvidence evidence = ReadDraftProof(provider, original, current, runId,
                    dispatched: status == "dispatched", ordinary: releaseStop is null, out usedReceiptProof);
                if (evidence.FailedRun is { } failure && status == "observed-success")
                    waitingForExactProof = FailedDraftRun(failure) + " The candidate still needs a successful attempt.";
                else
                    waitingForExactProof = evidence.Pending;
                waitingRunUrl = evidence.RunUrl;
                run = waitingForExactProof is null ? evidence.FailedRun ?? evidence.Proof?.Run : null;
                release = evidence.Proof?.Draft;
            }
            else
            {
                (run, release) = ReadRelease(provider, original, runId, tag);
            }

            // The documentation archive is also a hosted read. Judge its route before recording an outcome.
            if (recorded is null && release is not null && ReleaseFlow.CanObserveCandidate(run, release, request.Version, profile, checksums))
                candidateFormats = CandidateFormats(provider, destination, tag, request.Version, release, profile, checksums, settings);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException)
        {
            if (failedRunId is not null)
                return HeldFailedRun(exception.Message);
            return ReleaseProblem(identity, status, "provider", exception.Message) with { Recovery = recovery };
        }

        // The provider was read outside the gate. An edition retired meanwhile is neither recorded nor offered.
        lock (gate)
        {
            if (Historical(session.Load()) is { } historical) return historical;
        }

        if (missingReceipt)
        {
            // A refused hosted route writes no observation. Once the provider answers, retain the missing-receipt uncertainty.
            if (withPresence)
                Presence.Expect([ReleaseOperation(request.Version, "uncertain"), ReleaseOperation(request.Version, "observed-success"), .. CandidateSignature()], "the intent is observed");
            body = Element(ReleaseFlow.AfterUncertainty(body, "The intent has no dispatch receipt; the external effect is unknown and must be observed and reconciled."));
            WriteOutcome uncertain = WriteRecord(new NewRecordRequest("operation", request.By, body, $"product:{product}", current.Id, Expected: current.ComputedHash));
            if (!uncertain.Ok)
                return ReleaseProblem(identity, "uncertain", uncertain.Problem!);

            RecordEnvelope unreceipted = current;
            current = session.Load().ById[uncertain.Written!.Id];
            status = "uncertain";
            recovered = uncertain.Written;
            // A saved refusal still proves that this attempt started nothing, unless the provider shows a build that it did not start.
            if (run is null && release is null) _ = dispatchJournal.TakeOver(JournalIdentity(identity), unreceipted, current);
            else _ = dispatchJournal.Spend(JournalIdentity(identity), unreceipted, current);
        }

        if (waitingForExactProof is not null && ended is not null)
            return ReleaseProblem(identity, "held", ended);
        if (waitingForExactProof is not null)
            return failedRunId is not null ? HeldFailedRun(waitingForExactProof, waitingRunUrl)
                : new(identity, "held", waitingForExactProof + " Dispatch remains held."
                        + (releaseStop is not null && HeldElsewhere(session.Load(), request.Version, identity, request.By) is { } holder ? " " + holder.Message
                            : usedReceiptProof && (runId is null || RecordedDispatchRun(session.Load(), current, runId) is null) ? " " + WithoutItsRun(request.Version, identity, current, pinnedCommit)
                            : releaseStop is not null && waitingRunUrl is null && OutcomeUnknown(current, releaseStop) ? $" {CountsAsStarted}. {NoBuildFound(request.Version)}" : string.Empty), true,
                    Operation: OperationPin(releaseStop ?? current), Pending: "provider reconciliation", Run: runId, Url: waitingRunUrl) { Recovery = recovery };

        if (needExactProof)
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                if (!isRecoveryOperator(model, request.By, true))
                    return ReleaseProblem(identity, "held", "refused", "Record the reconciled outcome on the dispatching runtime as the addressed operator.");
                if (Historical(model) is { } historical) return historical;
                if (!model.IsCurrent(current))
                    return ReleaseProblem(identity, "held", "conflict", "The original release changed during reconciliation. Observe it again.");

                // A resumption that its last check refused named no run. A later one, which these records lack, started the build found here.
                if (status is "not-started" or "canceled" || status == "known-failure" && (request.Reconcile || failedRunId is not null
                    || releaseStop is not null && runId is null && ResumedStop(current, releaseStop)))
                {
                    if (withPresence)
                        Presence.Expect([ReleaseOperation(request.Version, "uncertain"), ReleaseOperation(request.Version, "observed-success"), .. CandidateSignature()], "the exact provider run and draft are reconciled");
                    const string reconciliation = "The original provider identified the exact run and draft without another dispatch.";
                    JsonObject reconciled = ReleaseFlow.AfterUncertainty(body, reconciliation);
                    // The reason of an earlier refusal or failure says that nothing was started. It ends here.
                    if (status != "not-started")
                        reconciled["reconciliation"] = reconciliation;
                    if (failedRunId is null) reconciled.Remove("observed");
                    if (releaseStop is not null)
                    {
                        reconciled["target"]!["releaseStop"] = releaseStop.Id;
                        reconciled["target"]!["releaseStopHash"] = releaseStop.ComputedHash;
                    }
                    reconciled["target"]!["run"] = run!.RunId;
                    WriteOutcome revision = WriteRecord(new NewRecordRequest("operation", request.By, Element(reconciled), $"product:{product}", current.Id), submitted: true);
                    if (!revision.Ok) return ReleaseProblem(identity, "held", revision.Problem!);
                    current = CurrentOperation(identity)!;
                    body = current.Body;
                    target = body.GetProperty("target");
                    recovered = revision.Written;
                    status = "uncertain";
                }
            }
        }

        switch (status)
        {
            case "dispatched" or "uncertain" or "observed-success":
            {
                JsonObject revisionBody;
                try
                {
                    revisionBody = ReleaseFlow.AfterObservation(body, run, release, request.Version, profile, checksums);
                }
                catch (InvalidOperationException)
                {
                    IReadOnlyList<string> unattached = release is null ? [] : ReleaseProfile.Unattached(release, checksums);
                    string waiting = run is not null && run.Status != "completed"
                        ? $"run {run.RunId} is {run.Status.Replace('_', ' ')}"
                        : release is not null
                            ? unattached.Count > 0
                                ? $"draft {tag} does not attach {ReleaseFlow.Unattached(unattached, checksums)}"
                                : $"draft {tag} lacks checksums for {string.Join(", ", profile.Missing(release, request.Version, checksums))}"
                            : run is null ? "no run is identified and no release is observed yet" : $"run {run.RunId} completed and no draft {tag} is observed yet";
                    string recordedNow = recovered is null ? "Nothing recorded" : "The missing receipt was recorded as uncertain";
                    return new ReleaseResponse(identity, status, $"{identity}: {status}, pending ({waiting}). {recordedNow}; observe again later{(status == "uncertain" ? ", or cancel once reconciliation shows no effect" : string.Empty)}.", true, Operation: recovered, Pending: waiting, Run: run?.RunId, Url: run?.Url ?? release?.Url)
                        { Recovery = recovery };
                }

                if (selection is not null && release is { Draft: false } && revisionBody["observed"]?["summary"] is JsonNode summaryNode
                    && summaryNode.GetValue<string>().StartsWith("Draft release ", StringComparison.Ordinal))
                {
                    revisionBody["observed"]!["summary"] = "Public release " + summaryNode.GetValue<string>()["Draft release ".Length..];
                }

                // A branch may move after submission. Judge the commit actually built before recording success or a candidate,
                // so a failed document check can be reviewed and observed again without losing the dispatched operation.
                ReleasePolicyAssessment? observedPolicies = null;
                List<string> observedBasis = [];
                if (revisionBody["status"]?.GetValue<string>() == "observed-success")
                {
                    string? built = run?.HeadSha ?? release?.TargetCommit;
                    if (built is null || !Patterns.Commit.IsMatch(built))
                    {
                        return ReleaseProblem(identity, status, "refused", "The release was observed but its exact commit is unknown; the candidate record needs the commit the run built.");
                    }

                    lock (gate)
                    {
                        EstateModel model = session.Load();
                        IReadOnlySet<string> repositories = ReleaseRepositories(model, provider.Descriptor, destination);
                        (List<string> changed, List<string> compared) = ReleaseDocumentChecks(model, product, request.Version, request.By, now(), built, repositories);
                        observedPolicies = assessPolicies(model, product, request.Version, built, repositories, revisionBody["target"]?["releaseLine"]?.GetValue<string>() ?? "current");
                        List<FindingDto> objections = [.. observedPolicies.Objections, .. changed.Select(message => new FindingDto("warning", "document.release-hold", "release-documents", message))];
                        if (objections.Count > 0)
                        {
                            return ReleaseProblem(identity, status, new Problem("refused", $"Release {request.Version} waits at built commit {built}: {string.Join(" | ", objections.Select(o => o.Message))}. No candidate was recorded; the observed effect remains under its original identity.", objections)) with { Policies = observedPolicies.View };
                        }
                        Retain(observedPolicies, compared, revisionBody, [], observedBasis);
                    }
                }

                WriteOutcome revision;
                EstateModel records;
                lock (gate)
                {
                    records = session.Load();
                    if (selection is not null)
                    {
                        if (Historical(records) is { } retired) return retired;
                        recorded = RecordedRelease(records, product, request.Version);
                    }

                    if (withPresence && recovered is null)
                    {
                        Presence.Expect(status == "observed-success" ? CandidateSignature()
                            : [ReleaseOperation(request.Version, revisionBody["status"]!.GetValue<string>()),
                                .. revisionBody["status"]?.GetValue<string>() == "observed-success" ? CandidateSignature() : []],
                            "the build is observed");
                    }
                    revision = status == "observed-success" ? new(OperationPin(current), null)
                        : WriteRecord(new NewRecordRequest("operation", request.By, Element(revisionBody), $"product:{product}", current.Id));
                    if (selection is not null && recorded is not null && revision.Ok) records = session.Load();
                }
                if (!revision.Ok)
                {
                    return ReleaseProblem(identity, status, revision.Problem!);
                }

                string newStatus = revisionBody["status"]!.GetValue<string>();
                if (newStatus != "observed-success")
                {
                    string? summary = revisionBody["observed"]?["summary"]?.GetValue<string>();
                    if (releaseStop is null && run is not null)
                        return FailedOrdinaryRun(identity, summary, run.RunId, run.Url, revision.Written, observeAgain: usedReceiptProof);
                    return new ReleaseResponse(identity, newStatus, $"{identity}: {newStatus}. {summary} Reconcile the observed run under this identity.", false, revision.Written, Run: run?.RunId, Url: run?.Url);
                }

                string? commit = run?.HeadSha ?? release?.TargetCommit;
                if (commit is null || commit.Length != 40)
                {
                    return ReleaseProblem(identity, newStatus, "refused", "The release was observed but its exact commit is unknown; the candidate record needs the commit the run built.");
                }

                if (recorded is not null) return AlreadyRecorded(records, recorded, revision.Written);

                string attachedEvidence = release!.ChecksumNames is null ? string.Empty : ChecksumNamesEvidence(checksums);
                var evidence = new List<string> { $"Draft release {tag} observed at {release.Url} with {release.Assets.Count} assets and checksums for every {(profile.DeclaresArtifacts ? "declared artifact" : "asset")}{attachedEvidence}." };
                if (run is not null)
                {
                    evidence.Insert(0, $"Release build run {run.RunId} on commit {run.HeadSha} succeeded: {run.Url}");
                }

                var (formats, formatEvidence, stated, formatRedirects) = candidateFormats!.Value;
                evidence.Add(formatEvidence);
                JsonObject candidateBody = ReleaseFlow.CandidateBody(request.Version, destination, commit, release, evidence, request.Qualified ?? [], request.Signing, request.Limitations ?? [], profile, checksums, formats);
                CopyReleaseMetadata(target, candidateBody);
                // A retried candidate can reuse an operation already recorded as successful. Its new reads belong to this candidate.
                if (status == "observed-success")
                    ReleaseFlow.AddRedirectEvidence(candidateBody, (run?.Redirects ?? []).Concat(release.Redirects));
                ReleaseFlow.AddRedirectEvidence(candidateBody, formatRedirects);
                if (revision.Written is { } build)
                    candidateBody["evidence"]!.AsArray().Insert(0, new JsonObject
                    {
                        ["summary"] = "Exact successful release build operation.",
                        ["location"] = ReleaseDestinationBinding.EvidenceLocation + build.Id,
                        ["hash"] = build.Hash,
                    });
                foreach (string hash in observedBasis) candidateBody["evidence"]!.AsArray().Insert(0, new JsonObject { ["summary"] = "Exact policy and duty basis at observed candidate admission.", ["hash"] = hash });
                WriteOutcome candidate;
                lock (gate)
                {
                    if (selection is not null)
                    {
                        records = session.Load();
                        if (Historical(records) is { } retired) return retired;
                        if (RecordedRelease(records, product, request.Version) is { } earlier)
                            return AlreadyRecorded(records, earlier, revision.Written);
                    }
                    candidate = WriteRecord(new NewRecordRequest("release", request.By, Element(candidateBody), $"product:{product}"));
                }
                if (!candidate.Ok)
                {
                    return ReleaseProblem(identity, newStatus, candidate.Problem!) with { Recovery = recovery };
                }

                JsonElement candidateRecord = Element(candidateBody);
                (string Code, string Detail)? draftDifference = DraftDifference(candidateRecord, release, tag, commit, checksums, provider.RequiresDraftProof);
                string draftAddress = release.Url is { } url ? $" Draft: {url}." : string.Empty;
                string formatNote = stated ? string.Empty : $" The draft states no record formats, so the candidate carries this runtime's ({formats.Describe()}); a superseding revision corrects them if the release's differ.";
                string publication = draftDifference is { } difference ? DraftRefusalMessage(difference.Detail) + " " : string.Empty;
                publication += AcceptCandidate(candidate.Written!.Id);
                return new ReleaseResponse(identity, newStatus, $"{identity}: observed-success; release {request.Version} recorded as a candidate at commit {commit[..12]}.{draftAddress}{formatNote} {publication}", true, revision.Written, candidate.Written, Run: run?.RunId, Url: release.Url);
            }

            default:
                if (HeldElsewhere(session.Load(), request.Version, identity, request.By) is { } held)
                    return ReleaseProblem(identity, status, held);
                if (dispatchJournal.State(JournalIdentity(identity), current) == ReleaseClaimState.LaterStep)
                    return ReleaseProblem(identity, status, "release.claim", OlderRecords(request.Version) + " " + RestoreNewest);
                if (EndedVersion(session.Load(), current, request.Version, identity, providerId) is { } over)
                    return ReleaseProblem(identity, status, over);
                return new ReleaseResponse(identity, status, $"{identity}: {status}. " + (dispatchJournal.State(JournalIdentity(identity), current) == ReleaseClaimState.Unclaimed
                    ? UnknownAttempt : "Retry with a reconciliation once the cause is settled."), false);
        }

        ReleaseResponse? Historical(EstateModel snapshot) =>
            Retirement(snapshot, product, request.Version) is { } retired
                ? RetiredRelease(identity, request.Version, retired,
                    snapshot.Current("operation").FirstOrDefault(operation => EstateModel.BodyString(operation, "identity") == identity) ?? current)
                : null;

        // A version that already has a release, at this destination or another, gets no second candidate and no signature for one.
        PresenceSignature[] CandidateSignature() => recorded is null ? [Candidate(request.Version)] : [];

        ReleaseResponse AlreadyRecorded(EstateModel snapshot, RecordEnvelope existing, RecordWritten? revision)
        {
            if (selection is not null && !selection.Matches(snapshot, existing))
                return UnboundObservation(identity, release, revision, run?.RunId);
            string? recordedStatus = EstateModel.BodyString(existing, "status");
            return new ReleaseResponse(identity, "observed-success", $"{identity}: observed-success; release {request.Version} is already recorded as {recordedStatus} ({existing.Id}).",
                true, revision, ReleaseId: existing.Id, Run: run?.RunId, Url: release?.Url);
        }

        ReleaseResponse HeldFailedRun(string reason, string? runUrl = null) =>
            new(identity, "held", reason + " Dispatch remains fenced for this identity. If the same run is repeated on GitHub, observe again.",
                true, Operation: OperationPin(current), Pending: "provider reconciliation", Run: failedRunId, Url: runUrl);
    }

    /// <summary>
    /// Only the current operator observes a live release. Where a flow reserves the publication of the release named, the refusal also
    /// names that person and the exact command for the selected destination (FIX-210). It is judged from the records alone, so nothing is
    /// read from the provider for anyone else.
    /// </summary>
    private ReleaseResponse ObservationRefusal(EstateModel model, ReleaseObserveRequest request, string pending)
    {
        ReleaseResponse refused = ReleaseProblem(pending, "unknown", "release.operator", LiveOperatorRequired);
        if (FindReleaseOperation(request).Operation is not { } operation || EstateModel.BodyString(operation, "status") != "observed-success"
            || EstateModel.BodyString(operation, "provider") is not { } provider || EstateModel.BodyString(operation, "identity") is not { } identity)
            return refused;

        JsonElement target = operation.Body.GetProperty("target");
        ReleaseDestinationBinding? selection = model.Manifest?.RecordFormat >= 3 ? ReleaseDestinationBinding.FromOperation(operation) : null;
        if (ReleasePin(target, "product") is not { } product || Retirement(model, product, request.Version) is not null
            || RecordedRelease(model, product, request.Version) is not { } recorded)
            return refused;

        string destination = selection?.Destination ?? ReleasePin(target, "releaseDestination") ?? ReleasePin(target, "repository") ?? provider;
        var expected = new ReleaseObservation(ReleaseFlow.Tag(request.Version), false, ReleasePin(RunExposure.Child(operation.Body, "observed"), "url"),
            ReleasePin(target, "releaseCommit") ?? ReleasePin(target, "commit"), RecordParser.FormatTimestamp(now()), [], RecordParser.FormatTimestamp(now()));
        ReservedPublication? reserved = selection is not null && !BelongsTo(model, selection, recorded)
            ? UnboundPublicationReservation(model, operation, selection, expected)
            : EstateModel.BodyString(recorded, "status") switch
            {
                "candidate" => PublicationReservation(model, AsPublished(recorded, Element(ReleaseFlow.PublishedBody(recorded.Body, expected))), now()).Reservation,
                "published" => PublicationReservation(model, recorded, now()).Reservation,
                _ => null,
            };
        if (reserved is null) return refused;
        ReleaseResponse named = PublicationRefusal(request, identity, EstateModel.BodyString(operation, "status")!, product, destination, provider, model, reserved);
        return ReleaseProblem(identity, named.Status, named.Problem!.Code, LiveOperatorRequired + " " + named.Message);
    }

    /// <summary>Whether an operation observed its build while the version's one release belongs to another destination.</summary>
    private static bool ReleasedElsewhere(EstateModel model, RecordEnvelope operation) =>
        model.Manifest?.RecordFormat >= 3 && EstateModel.BodyString(operation, "status") == "observed-success"
        && ReleaseDestinationBinding.FromOperation(operation) is { } selection
        && RecordedRelease(model, selection.Product, selection.Version) is { } release && !BelongsTo(model, selection, release);

    /// <summary>
    /// Whether the version's one release is to be judged as this destination's. A release that names this destination while its build
    /// evidence disagrees with itself is judged here, and refused, and is never passed over as another destination's.
    /// </summary>
    private static bool BelongsTo(EstateModel model, ReleaseDestinationBinding selection, RecordEnvelope release) =>
        selection.Matches(model, release) || ReleaseDestinationBinding.BuildEvidence(release).Length > 1 && selection.MatchesRelease(model, release);

    private static ReleaseResponse FailedOrdinaryRun(string identity, string? summary, string run, string? url,
        RecordWritten? operation = null, bool observeAgain = false) =>
        new(identity, "known-failure", $"{identity}: known-failure. {summary} Dispatch remains fenced for this identity. "
            + (observeAgain ? "If the same run is repeated on GitHub, observe again." : "Reconcile the observed run under this identity."),
            false, operation, Run: run, Url: url);

    /// <summary>
    /// The record formats a candidate records: those the release states in the manifest of the documentation set its draft carries,
    /// read through the provider and held to the hash its checksum file names; otherwise this runtime's own, and the evidence says
    /// which, and why.
    /// </summary>
    private static (ReleaseRecordFormat Formats, string Evidence, bool Stated, IReadOnlyList<ProviderRedirect> Redirects) CandidateFormats(
        IReleaseProvider provider, string destination, string tag, string version, ReleaseObservation release, ReleaseProfile profile,
        string checksums, IReadOnlyDictionary<string, string> settings)
    {
        ReleaseAsset? documentation = release.Assets
            .Where(a => a.Name != checksums && profile.Classify(a.Name, version).Role == "documentation")
            .OrderBy(a => a.Name, StringComparer.Ordinal).FirstOrDefault();
        string why;
        IReadOnlyList<ProviderRedirect> redirects = [];
        if (documentation is null)
        {
            why = "it carries no documentation set";
        }
        else if (documentation.Hash is null || documentation.Bytes > ReleaseFlow.DocumentationLimit)
        {
            why = documentation.Hash is null ? $"{documentation.Name} is named in no checksum" : $"{documentation.Name} is larger than an observer reads";
        }
        else
        {
            byte[]? archive;
            string? failure = null;
            try
            {
                archive = provider.ReadAsset(destination, tag, documentation.Name, settings, out redirects);
            }
            catch (Exception exception) when (exception is ProviderRefusedException { DestinationDenied: false } or ProviderUncertainException)
            {
                archive = null;
                failure = exception.Message.Length > 200 ? exception.Message[..200] + "..." : exception.Message;
            }

            if (archive is null)
            {
                why = $"{documentation.Name} could not be read through {provider.Provider}{(failure is null ? string.Empty : " (" + failure + ")")}";
            }
            else if (ContentHash.Sha256(archive) != documentation.Hash)
            {
                why = $"{documentation.Name}, as read through {provider.Provider}, is not the content its checksum file names";
            }
            else if (ReleaseFlow.DocumentedRecordFormat(archive, version, out string missing) is ReleaseRecordFormat stated)
            {
                return (stated, $"Record formats as the release states them in the manifest of its documentation set {documentation.Name} ({documentation.Hash}): {stated.Describe()}.", true, redirects);
            }
            else
            {
                why = $"{documentation.Name} {missing}";
            }
        }

        ReleaseRecordFormat own = ReleaseRecordFormat.ThisBuild;
        return (own, $"The draft states no record formats, since {why}; recorded are those of the Vericairn {EstateService.Version.Split('+')[0]} that observed it, {own.Describe()}, and a superseding revision corrects them if the release's differ.", false, redirects);
    }

    private static (RunObservation? Run, ReleaseObservation? Release) ReadRelease(IReleaseProvider provider,
        DispatchRequest original, string? runId, string tag) =>
        (ReadReleaseRun(provider, original, runId), provider.ObserveRelease(original.Destination, tag, original.Settings));

    private static RunObservation? ReadReleaseRun(IReleaseProvider provider, DispatchRequest original, string? runId) =>
        runId is null ? null : provider.ObserveRun(original.Destination, runId, original.Settings);

    private ReleaseDispatchEvidence ReadDraftProof(IReleaseProvider provider, DispatchRequest original, RecordEnvelope current,
        string? runId, bool dispatched, bool ordinary, out bool usedReceiptProof)
    {
        var proofProvider = provider as IReleaseDispatchProof;
        string? receiptRunId = proofProvider is not null && runId is not null
            ? RecordedDispatchRun(session.Load(), current, runId) : null;
        ReleaseDispatchEvidence? receiptProof = proofProvider?.ObserveReceiptProof(original, receiptRunId);
        usedReceiptProof = receiptProof is not null;

        // Keep receipt-only failure observation for providers using their original reconciliation.
        RunObservation? preliminary = receiptProof is null && dispatched && ordinary && original.ExpectedCommit is not null
            ? ReadReleaseRun(provider, original, runId) : null;
        RunObservation? possibleFailure = receiptProof is null ? preliminary : receiptProof.FailedRun;
        string? expectedFailureRun = receiptProof is null ? runId : receiptRunId;
        if (possibleFailure is { Status: "completed", Conclusion: { Length: > 0 } conclusion }
            && conclusion != "success" && possibleFailure.RunId == expectedFailureRun
            && (possibleFailure.HeadSha == original.ExpectedCommit || original.UseLegacyReceiptCommit && Patterns.Commit.IsMatch(possibleFailure.HeadSha)))
            return new(FailedRun: possibleFailure);

        ReleaseDispatchEvidence? evidence = receiptProof;
        if (evidence is null && (original.ExpectedCommit is not null || original.UseLegacyReceiptCommit && receiptRunId is not null))
        {
            evidence = proofProvider is null ? new(Proof: provider.ObserveDispatch(original))
                : proofProvider.ObserveReconciliationProof(original, original.UseLegacyReceiptCommit ? receiptRunId : runId);
            if (evidence.Proof is null && dispatched && runId is not null && !provider.RequiresDraftProof
                && ReadRelease(provider, original, runId, ReleaseFlow.Tag(original.Inputs["version"])) is ({ } receiptRun, { } receiptDraft))
                evidence = new(Proof: new(receiptRun, receiptDraft));
        }

        if (evidence?.Proof is not { } proof || !ExactRecoveredDraft(provider, original, proof) || runId is not null && runId != proof.Run.RunId)
            return new(Pending: evidence?.Pending ?? "The original provider has not proved the exact run and draft.", Mismatch: evidence?.Mismatch)
                { RunUrl = evidence?.RunUrl };

        RunObservation run = proof.Run with { Redirects = [.. (preliminary?.Redirects ?? []), .. proof.Run.Redirects] };
        return new(Proof: proof with { Run = run });
    }

    private const string RestoreDraft =
        "Restore the accepted draft at the destination and observe again, or withdraw this candidate and submit a new release version for a new candidate.";

    private static string DraftRefusalMessage(string reason) =>
        $"{reason} Nothing was published by Vericairn. {RestoreDraft}";

    private static string FailedDraftRun(RunObservation run) =>
        $"The latest attempt of run {run.RunId} finished with {run.Conclusion}.";

    private ReleaseResponse ObservePublication(ReleaseObserveRequest request, string identity, string product, RecordEnvelope operation,
        ReleaseDestinationBinding? selection, RecordEnvelope? recorded, bool bound, DispatchRequest original, string? runId, string tag,
        IReleaseProvider provider, string checksums)
    {
        if (recorded is null)
            return ReleaseProblem(identity, "observed-success", "refused", $"Release {request.Version} was observed as built but no release record exists; observe it again after the operation is recorded, or record the candidate.");

        string status = EstateModel.BodyString(recorded, "status") ?? "candidate";
        if (ReleaseDestinationBinding.BuildEvidence(recorded).Length > 1)
            return ReleaseProblem(identity, status, "release.build-operation", "The release's build evidence names different operations.");
        string destination = original.Destination;
        // Only a candidate of this destination has a draft to compare. A publication that is already public is recorded without one.
        bool candidate = bound && status == "candidate";
        ReleaseObservation? release;
        RunObservation? run = null;
        try
        {
            if (provider.RequiresDraftProof && candidate)
            {
                try
                {
                    release = provider.ObserveRelease(destination, tag, original.Settings);
                }
                catch (Exception exception) when (exception is ProviderRefusedException { DestinationDenied: false } or ProviderUncertainException)
                {
                    // A failed read of the release's details cannot establish absence.
                    return Judged(ObserveDraft(null, null, exception.Message));
                }
            }
            else
                (run, release) = ReadRelease(provider, original, runId, tag);

            if (candidate)
            {
                if (release is null || release.Draft || release.PublishedAt is null)
                    return Judged(ObserveDraft(release, run));
                // A candidate from before 0.9.7 signed the commit that its operation lacks. The published files are compared with it, and the
                // run, which can have been repeated or deleted since, is not judged.
                if (provider.RequiresDraftProof && !original.UseLegacyReceiptCommit)
                    run = ReadReleaseRun(provider, original, runId);
            }
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException)
        {
            return candidate ? Judged(RefuseDraft("provider", exception.Message))
                : ReleaseProblem(identity, "observed-success", "provider", exception.Message);
        }

        string[] redirects = [.. (run?.Redirects ?? []).Concat(release?.Redirects ?? []).Select(ReleaseFlow.DescribeRedirect)];
        EstateSession.CanonicalStamp stamp;
        EstateModel snapshot;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (Changed(model) is { } changed) return changed;
            if (!bound)
            {
                if (release is { Draft: false, PublishedAt: not null } && !FlowPosition.HoldsReservedAct(model, request.By)
                    && UnboundPublicationReservation(model, operation, selection!, release) is { } reserved)
                    return PublicationRefusal(request, identity, "observed-success", product, destination, provider.Provider, model, reserved);
                return UnboundObservation(identity, release);
            }

            if (status == "withdrawn")
                return new ReleaseResponse(identity, "withdrawn", $"Release {request.Version} is withdrawn. Observe its draft-deletion intent with --withdrawal; a withdrawal is never published by this observation.", true, ReleaseId: recorded.Id, Url: release?.Url);
            if (release is null || release.Draft || release.PublishedAt is null)
                return AlreadyPublished(recorded);
            if (status != "published")
                return RecordPublication(request, identity, product, release, destination, tag, checksums, redirects, provider, operation, selection, model, recorded, status);

            stamp = session.Stamp();
            snapshot = session.JudgeAfresh().Model;
        }

        if (Retirement(snapshot, product, request.Version) is { } historical)
            return RetiredRelease(identity, request.Version, historical, operation);
        if (!snapshot.ById.TryGetValue(recorded.Id, out RecordEnvelope? exact) || !snapshot.IsCurrent(exact))
            return ObservationConflict();
        if (selection is not null && !selection.Matches(snapshot, exact))
            return UnboundObservation(identity, release);

        Dictionary<PublicationEvidenceKey, EvidenceMatch> confirmed = [];
        // Read the selected release's live timing evidence before asking for a signature.
        var (reservation, unavailable) = PublicationReservation(snapshot, exact, now(), confirmed);
        lock (gate)
        {
            if (session.Stamp() != stamp)
                return ObservationConflict();
            if (unavailable)
                return ReleaseProblem(identity, "published", "provider", "Live confirmation needed to recover this publication is unavailable. Check provider access and observe again.");
            if (reservation is null)
                return AlreadyPublished(exact);
            if (!FlowPosition.HoldsReservedAct(snapshot, request.By))
                return PublicationRefusal(request, identity, "published", product, destination, provider.Provider, snapshot, reservation);

            return ReobservePublication(request, identity, exact, release, redirects, recordAccess.SignsWithPresence(snapshot, request.By),
                snapshot, stamp, reservation, confirmed, () => provider.ObserveRelease(destination, tag, original.Settings), selection);
        }

        ReleaseResponse AlreadyPublished(RecordEnvelope published) => new(identity, "published", $"release {request.Version} is published ({published.Id}); nothing to observe.", true, ReleaseId: published.Id, Url: release?.Url);

        ReleaseResponse ObservationConflict() =>
            ReleaseProblem(identity, bound ? status : "observed-success", "conflict", "The estate changed during publication observation. Observe again.");

        // The provider was read outside the gate. Nothing is offered or recorded for an edition retired or a release revised meanwhile.
        ReleaseResponse? Changed(EstateModel model) =>
            Retirement(model, product, request.Version) is { } retired ? RetiredRelease(identity, request.Version, retired, operation)
                : !model.IsCurrent(recorded) || selection is not null && BelongsTo(model, selection, recorded) != bound ? ObservationConflict() : null;

        ReleaseResponse Judged(ReleaseResponse answer)
        {
            lock (gate) return Changed(session.Load()) ?? answer;
        }

        ReleaseResponse ObserveDraft(ReleaseObservation? draft, RunObservation? draftRun, string? readProblem = null)
        {
            ReleaseObservation? presence = draft ?? provider.ObserveReleasePresence(destination, tag, original.Settings);
            if (presence is null)
                return RefuseDraft("release.draft-missing", $"The accepted draft {tag} is not there at {destination}.");
            if (!presence.Draft)
                return RefuseDraft("release.draft-proof", readProblem ?? $"Release {tag} is no longer a draft, and its publication could not be verified.");

            // A reconciled operation without a receipt carries its run in the signed observation.
            string? observedRunId = ReleasePin(RunExposure.Child(operation.Body, "observed"), "reference");
            string? draftRunId = runId ?? observedRunId;
            if (draftRunId is null)
                return UnprovenEarlierCandidate() ?? RefuseDraft("release.draft-proof", "The candidate's build operation does not identify a recorded run.");
            if (runId is not null && observedRunId is not null && runId != observedRunId)
                return RefuseDraft("release.draft-proof", "The dispatch receipt and the candidate's build observation name different runs.");

            if (provider.RequiresDraftProof)
            {
                ReleaseDispatchEvidence evidence = ReadDraftProof(provider, original, operation, draftRunId, dispatched: false, ordinary: true, out _);
                if (evidence.Proof is not { } proof)
                {
                    string code = evidence.Mismatch switch
                    {
                        ReleaseDraftMismatch.Identity => "release.publication-identity",
                        ReleaseDraftMismatch.Assets => "release.publication-assets",
                        _ => "release.draft-proof",
                    };
                    string reason = evidence.FailedRun is { } failure ? FailedDraftRun(failure)
                        : evidence.Pending ?? "The original provider has not proved the exact run and draft.";
                    return RefuseDraft(code, reason);
                }
                draft = proof.Draft;
            }
            else
            {
                if (runId is null)
                    draftRun = ReadReleaseRun(provider, original, draftRunId);
                if (draftRun is null || draftRun.RunId != draftRunId)
                    return RefuseDraft("release.draft-proof", $"The recorded run {draftRunId} could not be read.");
                if (draftRun is not { Status: "completed", Conclusion: "success" })
                    return RefuseDraft("release.draft-proof", $"The recorded run {draftRunId} does not show a completed successful attempt.");
                if (draftRun.HeadSha != EstateModel.BodyString(recorded, "commit"))
                    return RefuseDraft("release.publication-identity", $"The recorded run {draftRunId} no longer reports the candidate's commit.");
                if (draft is null)
                    return RefuseDraft("release.publication-assets", $"The files or digests of draft {tag} could not be read.");
            }

            string commit = EstateModel.BodyString(recorded, "commit")!;
            if (DraftDifference(recorded.Body, draft, tag, commit, checksums, provider.RequiresDraftProof) is { } difference)
                return RefuseDraft(difference.Code, difference.Detail);

            lock (gate)
            {
                EstateModel model = session.Load();
                if (Changed(model) is { } changed) return changed;
                bool accepted = OperatorActions.Accepted(model, recorded);
                string? publish = accepted ? PublicationCommand(provider, destination, tag, recorded.Body, commit, draft) : null;
                string instruction = !accepted ? AcceptCandidate(recorded.Id)
                    : publish is null ? UnsupportedPublication(recorded.Body)
                    : $"Publish with '{publish}', then observe again to record the publication." + OrdinaryDraftTargetNote(provider, draft);
                return new ReleaseResponse(identity, status, $"Release {request.Version} is a draft at {draft.Url ?? destination} and matches candidate {recorded.Id}. {instruction}",
                    true, ReleaseId: recorded.Id, Publish: publish, Url: draft.Url);
            }
        }

        // A candidate that 0.9.6 recorded after it lost the build number. No later observation can prove its draft, which is not at fault.
        ReleaseResponse? UnprovenEarlierCandidate()
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                if (Origin(model, operation, identity) != DispatchOrigin.EarlierVersion) return null;
                string accept = OperatorActions.Accepted(model, recorded) ? "compare" : $"accept candidate {recorded.Id} at its exact hash as the operator, compare";
                return ReleaseProblem(identity, status, "release.draft-proof",
                    $"Vericairn 0.9.6 recorded candidate {recorded.Id} without a build number. Vericairn 0.9.7 and later cannot prove which build made its draft, so they give no publish command for it. "
                    + $"The draft is there and is not the cause. Nothing was published by Vericairn. Next: {accept} the draft's files with the candidate, publish the draft by hand at {destination}, and observe again. "
                    + "That observation compares the published files with the candidate and records the publication.") with { ReleaseId = recorded.Id };
            }
        }

        ReleaseResponse RefuseDraft(string code, string reason) =>
            ReleaseProblem(identity, status, code, DraftRefusalMessage(reason)) with { ReleaseId = recorded.Id };
    }

    private static string AcceptCandidate(string id) =>
        $"Accept candidate {id} at its exact hash as the operator, then observe again immediately before publishing.";

    private static string OrdinaryDraftTargetNote(IReleaseProvider provider, ReleaseObservation draft) =>
        !provider.RequiresDraftProof && draft.TargetCommit is { Length: > 0 } target && !IsExactDraftTarget(target)
            ? " This provider does not report the commit it will tag. Vericairn checks the commit after publication."
            : string.Empty;

    private static bool IsExactDraftTarget(string? target) =>
        target is { Length: 40 or 64 } && target.All(char.IsAsciiHexDigit);

    private static string ChecksumNamesEvidence(string checksums) => $", attaching every file {checksums} names";

    private static (string Code, string Detail)? DraftDifference(JsonElement candidate, ReleaseObservation draft,
        string tag, string commit, string checksums, bool requiresDraftProof)
    {
        if (!draft.Draft || draft.Tag != tag)
            return ("release.publication-identity", $"The draft tag must be {tag}. The provider returned release {draft.Tag}{(draft.Draft ? "" : " as published")}.");
        bool wrongTarget = requiresDraftProof
            ? draft.TargetCommit != commit
            : IsExactDraftTarget(draft.TargetCommit) && !string.Equals(draft.TargetCommit, commit, StringComparison.OrdinalIgnoreCase);
        if (wrongTarget)
            return ("release.publication-identity", $"Draft {tag} does not report the candidate's commit {commit}.");
        if (!MatchesCandidateAssets(candidate, draft, checksums, out string difference))
            return ("release.publication-assets", difference);

        if (!draft.Assets.Any(asset => asset.Name == checksums))
            return ("release.publication-assets", $"Draft {tag} does not attach the checksum file {checksums}.");
        if (draft.ChecksumNames is not { } listed)
        {
            bool namesWereRead = candidate.TryGetProperty("evidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Array
                && evidence.EnumerateArray().Any(item => ReleasePin(item, "summary") is { } summary
                    && summary.StartsWith($"Draft release {tag} observed at ", StringComparison.Ordinal)
                    && summary.EndsWith(ChecksumNamesEvidence(checksums) + ".", StringComparison.Ordinal));
            return requiresDraftProof || namesWereRead ? ("release.publication-assets", $"The checksum file {checksums} could not be read.") : null;
        }
        HashSet<string> names = draft.Assets.Where(asset => asset.Name != checksums).Select(asset => asset.Name).ToHashSet(StringComparer.Ordinal);
        string? different = listed.FirstOrDefault(name => !names.Contains(name));
        if (different is not null)
            return ("release.publication-assets", $"The checksum file {checksums} lists {different}, which is not a candidate file.");
        string? omitted = names.Except(listed, StringComparer.Ordinal).Order(StringComparer.Ordinal).FirstOrDefault();
        if (omitted is not null)
            return ("release.publication-assets", $"The checksum file {checksums} is missing {omitted}.");
        if (listed.Count != names.Count)
            return ("release.publication-assets", $"The checksum file {checksums} lists a candidate file more than once.");
        return null;
    }

    /// <summary>
    /// Records the publication of this destination's accepted candidate: the exact release published, from the candidate's build, with the
    /// observation it pins and any redirect the provider followed. Caller holds the gate.
    /// </summary>
    private ReleaseResponse RecordPublication(ReleaseObserveRequest request, string identity, string product, ReleaseObservation release,
        string destination, string tag, string checksums, string[] redirects, IReleaseProvider provider, RecordEnvelope operation,
        ReleaseDestinationBinding? selection, EstateModel model, RecordEnvelope recorded, string status)
    {
        if (release.Tag != tag || release.TargetCommit != EstateModel.BodyString(recorded, "commit"))
            return ReleaseProblem(identity, status, "release.publication-identity", "The published release's tag and commit must match the recorded candidate.");
        if (!MatchesCandidateAssets(recorded.Body, release, checksums, out _))
            return ReleaseProblem(identity, status, "release.publication-assets", "The published release's artifact names, hashes and byte sizes must match the recorded candidate.");

        byte[]? publicationObservation = null;
        JsonElement publishedBody;
        try
        {
            publishedBody = Element(selection is null ? ReleaseFlow.PublishedBody(recorded.Body, release)
                : ReleaseFlow.PublishedBody(model, recorded, operation, release, out publicationObservation));
        }
        catch (InvalidOperationException exception) when (selection is not null)
        {
            return ReleaseProblem(identity, status, "refused", exception.Message);
        }

        if (PublicationReservation(model, AsPublished(recorded, publishedBody), now()).Reservation is { } reserved && !FlowPosition.HoldsReservedAct(model, request.By))
            return PublicationRefusal(request, identity, status, product, destination, provider.Provider, model, reserved);

        RecordReference subject = selection is null ? new("product", product, null) : recorded.Subject!;
        WriteOutcome published = WriteObservedPublication(request, subject, recorded, publishedBody, publicationObservation, redirects);
        if (!published.Ok)
            return ReleaseProblem(identity, published.Written is null ? status : "published", published.Problem!) with { Release = published.Written };

        string redirectEvidence = string.Concat(redirects.Select(hop => " " + hop));
        return new ReleaseResponse(identity, "published", $"release {request.Version} observed published at {release.PublishedAt}: {release.Url}{redirectEvidence}", true, Release: published.Written, ReleaseId: recorded.Id, PublishedAt: release.PublishedAt, Url: release.Url);
    }

    private static RecordEnvelope AsPublished(RecordEnvelope recorded, JsonElement publishedBody) => new(recorded.Type, recorded.Id, recorded.At, recorded.By,
        recorded.Subject, recorded.Supersedes, publishedBody, recorded.DeclaredHash, recorded.ComputedHash, [], recorded.Format);

    private WriteOutcome WriteObservedPublication(ReleaseObserveRequest request, RecordReference subject, RecordEnvelope candidate,
        JsonElement body, byte[]? publicationObservation, string[] redirects)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            bool withPresence = recordAccess.SignsWithPresence(model, request.By);
            if (withPresence)
                Presence.Expect([new PresenceSignature("release", request.Version, "records the release's observed publication")], "the publication is observed");

            if (redirects.Length == 0 || (model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat) < 3)
                return WriteRecord(new("release", request.By, body, $"{subject.Type}:{subject.Id}" + (subject.Hash is { } hash ? ":" + hash : string.Empty),
                    candidate.Id, Expected: candidate.ComputedHash), publicationObservation);

            using WorkingTreeLock.Hold? authority = session.WriteLock is null ? null : session.HoldWriteLock();
            model = session.Load();
            if (!isRecoveryOperator(model, request.By, false))
                return WriteOutcome.Fail(new("release.operator", LiveOperatorRequired, []));
            if (model.ById.GetValueOrDefault(candidate.Id) is not { } current || !model.IsCurrent(current) || current.ComputedHash != candidate.ComputedHash)
                return WriteOutcome.Fail(new("conflict", "The candidate changed while its publication was being observed. Observe it again.", []));
            if (recordAccess.RequestDeviceRefusal(model) is { } denied)
                return WriteOutcome.Fail(denied);

            var publishing = new RecordDraft("release", request.By, body, subject, candidate.Id)
            {
                Objects = publicationObservation is null ? [] : [publicationObservation],
            };
            // Both records are judged with the observation the publication pins, which is stored with it and only then.
            using IDisposable? staged = session.Stage(publishing.Objects);
            if (recordAccess.HeldSigner(publishing, model) is { Device: null } held)
                return WriteOutcome.Fail(new("refused", held.Refusal ?? "The acting principal has no admitted held signing device for the release evidence; retain and reconcile the original identity.", []));

            // The companion needs the signed publication's exact pin. Both signatures are obtained before the batch is stored.
            (AuthoredRecord? published, Problem? refusal) = recordAccess.AuthorLocked(publishing, model);
            if (published is null) return WriteOutcome.Fail(refusal!);

            var observation = new JsonObject
            {
                ["kind"] = "release",
                ["asOf"] = published.Envelope.At,
                ["summary"] = $"Records the redirects followed while observing publication of release {request.Version}.",
                ["facts"] = new JsonObject { ["redirects"] = new JsonArray(redirects.Select(hop => (JsonNode?)JsonValue.Create(hop)).ToArray()) },
                ["limitations"] = new JsonArray(),
            };
            var observing = new RecordDraft("observation", request.By, Element(observation), published.Envelope.Reference);
            EstateModel proposed = recordAccess.LoadWith([published]);
            if (withPresence)
                Presence.Expect([EstateService.DescribeRecord(observing, proposed)], "the followed redirects need their own signed observation");
            (AuthoredRecord? observed, refusal) = recordAccess.AuthorLocked(observing, proposed);
            if (observed is null) return WriteOutcome.Fail(refusal!);

            (IReadOnlyList<RecordWritten> stored, Problem? problem) = recordAccess.StoreTogetherLocked([published, observed],
                "Record the publication and its exact redirect observation.", null);
            RecordWritten? written = stored.Count == 0 ? null : stored[0];
            if (problem is not null && written is not null)
                return new(written, new("reconcile-required", "The publication was recorded but its record batch needs reconciliation. Inspect the retained batch before retrying.", problem.Findings));
            if (problem is null && global::Vericairn.Records.History.SignedHistory.IntervalDue(model, DateTimeOffset.UtcNow, adding: 2))
                recordAccess.WriteCheckpointLocked("interval", request.By);
            return new(written, problem);
        }
    }

    private bool MatchesCandidateIdentity(RecordEnvelope candidate, RecordEnvelope current, IReleaseProvider provider,
        string destination, string version, string? pinnedCommit)
    {
        string? commit = EstateModel.BodyString(candidate, "commit");
        if (EstateModel.BodyString(candidate, "repository") is not { } candidateDestination
            || provider.CanonicalDestination(candidateDestination) != provider.CanonicalDestination(destination)
            || EstateModel.BodyString(candidate, "version") != version
            || commit is null || pinnedCommit is not null && pinnedCommit != commit)
            return false;

        lock (gate)
        {
            EstateModel model = session.Load();
            if (!model.IsCurrent(candidate) || !SignatureChecks.IsAuthentic(model, candidate)
                || !model.IsCurrent(current) || !SignatureChecks.IsAuthentic(model, current)
                || EstateModel.BodyString(current, "status") != "observed-success")
                return false;

            JsonElement[] evidence = [.. RunExposure.Items(RunExposure.Child(candidate.Body, "evidence"))];
            JsonElement[] pins = ReleaseDestinationBinding.BuildEvidence(candidate);
            if (pins.Length > 0)
                return pins.Length == 1 && ReleaseDestinationBinding.OperationOf(pins[0]) == current.Id && ReleasePin(pins[0], "hash") == current.ComputedHash;

            // Older ordinary candidates kept the provider's draft URL and run in signed summaries.
            // Reuse that evidence only when it identifies one authentic observation that predates the candidate.
            string tag = ReleaseFlow.Tag(version);
            return model.OfType("operation").Where(operation => operation.AtTime <= candidate.AtTime
                && operation.Subject?.Id == candidate.Subject?.Id
                && EstateModel.BodyString(operation, "action") == ReleaseFlow.DispatchAction
                && EstateModel.BodyString(operation, "status") == "observed-success"
                && ReleasePin(RunExposure.Child(operation.Body, "target"), "version") == version
                && MatchesLegacyCandidateEvidence(operation, evidence, tag, commit)
                && SignatureChecks.IsAuthentic(model, operation)).Take(2).Select(operation => operation.Id).SequenceEqual([current.Id]);
        }
    }

    private static bool MatchesLegacyCandidateEvidence(RecordEnvelope operation, JsonElement[] evidence, string tag, string commit)
    {
        JsonElement observation = RunExposure.Child(operation.Body, "observed");
        if (ReleasePin(observation, "url") is not { } url)
            return false;
        // An observation without a run belongs to a candidate that names none.
        const string build = "Release build run ";
        string[] runs = [.. evidence.Select(item => ReleasePin(item, "summary")).OfType<string>().Where(summary => summary.StartsWith(build, StringComparison.Ordinal))];
        return evidence.Any(item => ReleasePin(item, "summary")?.StartsWith($"Draft release {tag} observed at {url} with ", StringComparison.Ordinal) == true)
            && (ReleasePin(observation, "reference") is { } run
                ? runs.Any(summary => summary.StartsWith($"{build}{run} on commit {commit} succeeded: ", StringComparison.Ordinal)) : runs.Length == 0);
    }

    private static bool MatchesCandidateAssets(JsonElement candidate, ReleaseObservation release, string checksums, out string difference)
    {
        difference = "The recorded candidate does not specify exact artifact names, hashes and byte sizes.";
        var expected = new Dictionary<string, ReleaseAsset>(StringComparer.Ordinal);
        foreach (JsonElement artifact in RunExposure.Items(RunExposure.Child(candidate, "artifacts")))
        {
            JsonElement bytes = RunExposure.Child(artifact, "bytes");
            if (ReleasePin(artifact, "name") is not { } name || ReleasePin(artifact, "hash") is not { } hash
                || bytes.ValueKind != JsonValueKind.Number || !bytes.TryGetInt64(out long size)
                || !expected.TryAdd(name, new(name, size, hash)))
                return false;
        }
        if (expected.Count == 0) return false;

        // The checksum manifest proves the artifact hashes. Format-3 candidates store the artifacts themselves.
        foreach (ReleaseAsset asset in release.Assets.Where(asset => asset.Name != checksums))
        {
            if (!expected.Remove(asset.Name, out ReleaseAsset? recorded))
                difference = $"The release includes an additional or repeated file, {asset.Name}.";
            else if (asset.Hash is null)
                difference = $"The digest for {asset.Name} could not be read.";
            else if (asset.Hash != recorded.Hash)
                difference = $"The hash of {asset.Name} differs from the candidate.";
            else if (asset.Bytes != recorded.Bytes)
                difference = $"The byte size of {asset.Name} differs from the candidate.";
            else
                continue;
            return false;
        }
        if (expected.Count > 0)
        {
            difference = $"The release is missing {string.Join(", ", expected.Keys.Order(StringComparer.Ordinal))}.";
            return false;
        }
        if (release.Assets.Count(asset => asset.Name == checksums) > 1)
        {
            difference = $"The release attaches {checksums} more than once.";
            return false;
        }
        IReadOnlyList<string> unattached = ReleaseProfile.Unattached(release, checksums);
        if (unattached.Count > 0)
        {
            difference = $"The release does not attach {ReleaseFlow.Unattached(unattached, checksums)}.";
            return false;
        }
        difference = "";
        return true;
    }

    private ReservedPublication? UnboundPublicationReservation(EstateModel model, RecordEnvelope operation,
        ReleaseDestinationBinding selection, ReleaseObservation release)
    {
        // Match the provider observation to a step without using the other destination's recorded release as evidence.
        var body = new JsonObject
        {
            ["version"] = selection.Version,
            ["repository"] = selection.Destination,
            ["commit"] = release.TargetCommit,
            ["status"] = "published",
            ["publishedAt"] = release.PublishedAt,
            ["url"] = release.Url ?? string.Empty,
        };
        var publication = new RecordEnvelope("release", operation.Id, operation.At, operation.By,
            operation.Subject ?? new RecordReference("product", selection.Product, null), null, Element(body),
            operation.DeclaredHash, operation.ComputedHash, [], operation.Format);
        return PublicationReservation(model, publication, now()).Reservation;
    }

    private static ReleaseResponse PublicationRefusal(ReleaseObserveRequest request, string identity, string status, string product,
        string destination, string provider, EstateModel model, ReservedPublication reserved)
    {
        // The command names a holder this Runtime lets observe. Only the current operator is one (CODE-179), and always holds the act.
        string? holder = FlowStops.RequestTo(model, reserved.Goal, reserved.Step.Step);
        string? currentOperator = model.CurrentEstate is { } estate ? EstateModel.BodyString(estate, "operator") : null;
        if (holder != currentOperator && FlowPosition.HoldsReservedAct(model, currentOperator)) holder = currentOperator;
        if (holder is null)
            return ReleaseProblem(identity, status, "refused", "The release flow reserves publish. An operator must be named before the publication can be recorded.");
        string selectors = FlowPosition.CommandValue().IsMatch(destination) && FlowPosition.CommandValue().IsMatch(provider)
            && identity == ReleaseFlow.Identity(provider, destination, request.Version)
            ? $"--provider {provider} --repository {destination}" : $"--product {product}";
        string command = $"vericairn release observe --version {request.Version} {selectors} --by {holder}";
        return ReleaseProblem(identity, status, "refused",
            $"The release flow reserves publish. {PrincipalName(model, holder)} ({holder}) must run `{command}`.");
    }

    private sealed record ReservedPublication(RecordEnvelope Goal, FlowPosition.StepInstance Step);

    private static (ReservedPublication? Reservation, bool Unavailable) PublicationReservation(EstateModel model, RecordEnvelope publication,
        DateTimeOffset at, Dictionary<PublicationEvidenceKey, EvidenceMatch>? replies = null, bool replay = false)
    {
        var external = model.MatchExternalEvidence;
        bool incomplete = false;
        foreach (RecordEnvelope goal in model.Current("goal").Where(FlowRuns.IsRun))
        {
            string status = GoalRules.Status(model, goal);
            if (status != "proposed" && !GoalRules.IsLiveRunStatus(status))
                continue;
            if (FlowRuns.Resolve(model, goal).Flow is not FlowDefinition flow || !flow.Steps.Any(ReservesPublication))
                continue;

            if (replies is not null)
            {
                var bindings = FlowRuns.Bindings(model, goal, flow, item: null);
                if (!flow.Steps.Where(ReservesPublication).SelectMany(step => step.Done).Any(predicate =>
                    RequiresRelease(predicate) && (TJson.Text(predicate, "bindings") is not null
                        || CouldMatch(FlowPosition.BindDonePredicate(model, predicate, bindings)))))
                    continue;
            }

            // Separate the budgets even when a step's exact selectors need a producer's output.
            using var confirmation = new EvidenceConfirmation { AllowsLiveReads = replies is not null };
            bool unavailable = false;
            bool missingReply = false;
            if (replies is not null)
            {
                model.MatchExternalEvidence = (name, evidence, criteria, reads) =>
                {
                    var key = (goal.Id, name, evidence.ComputedHash, criteria.GetRawText());
                    EvidenceMatch result;
                    if (replay)
                    {
                        missingReply |= !replies.TryGetValue(key, out result);
                    }
                    else
                    {
                        result = external?.Invoke(name, evidence, criteria, reads) ?? default;
                        replies[key] = result;
                    }

                    unavailable |= result.ObservedAt is null;
                    return result;
                };
            }

            FlowPosition.Position position;
            try
            {
                position = FlowPosition.Derive(model, goal, at, deliver: false, confirmation);
            }
            finally
            {
                model.MatchExternalEvidence = external;
            }

            foreach (FlowPosition.StepInstance instance in position.Running.Where(instance => ReservesPublication(instance.Step)))
            {
                bool matches = instance.Done.Any(check => check.Bound && RequiresRelease(check.Predicate) && Matches(check.Predicate));
                if (unavailable && (matches
                    ? missingReply || (instance.ReservedActDueAt is null
                        && position.Configuration?.Timing(instance.Step) is { Untimed: false, Start: not ("due" or "watch") })
                    : instance.Done.Any(check => RequiresRelease(check.Predicate) && CouldMatch(check.Predicate))))
                {
                    incomplete = true;
                    continue;
                }

                if (matches && (replies is null || ReleasePublicationObservations.Find(model, publication, at, instance.ReservedActDueAt) is null))
                    return (new(goal, instance), false);
            }
        }

        return (null, incomplete);

        static bool ReservesPublication(FlowStep step) => step.Reserved == "publish" && step.Done.Any(RequiresRelease);

        static bool RequiresRelease(JsonElement predicate) =>
            TJson.Text(predicate, "type") == "release" && GoalPredicates.Bounds(predicate).Min > 0;

        bool Matches(JsonElement predicate) => GoalPredicates.Count(model, predicate, null, within: [publication]).Matches.Count > 0;

        bool CouldMatch(JsonElement predicate)
        {
            JsonElement fields = TJson.Object(predicate, "fields");
            if (TJson.Text(fields, "version") is string version && !Unbound(version)
                && version != EstateModel.BodyString(publication, "version"))
                return false;
            if (TJson.Text(fields, "repository") is string repository && !Unbound(repository)
                && repository != EstateModel.BodyString(publication, "repository"))
                return false;
            return Unbound(TJson.Text(predicate, "subject")) || Unbound(TJson.Text(predicate, "subjectHash"))
                || Unbound(TJson.Text(predicate, "product")) || (fields.ValueKind == JsonValueKind.Object
                    && fields.EnumerateObject().Any(field => field.Value.ValueKind == JsonValueKind.String && Unbound(field.Value.GetString())))
                || Matches(predicate);
        }

        static bool Unbound(string? value) => value?.StartsWith("{unbound ", StringComparison.Ordinal) == true;
    }

    private ReleaseResponse ReobservePublication(ReleaseObserveRequest request, string identity, RecordEnvelope published,
        ReleaseObservation release, string[] redirects, bool withPresence, EstateModel model, EstateSession.CanonicalStamp stamp, ReservedPublication reservation,
        Dictionary<PublicationEvidenceKey, EvidenceMatch> confirmed, Func<ReleaseObservation?> readPublication, ReleaseDestinationBinding? selection)
    {
        if (!SamePublication(release))
            return ReleaseProblem(identity, "published", "conflict", $"The provider's publication differs from release {published.Id}. The reserved act requires an observation of that exact publication.");

        var body = new JsonObject
        {
            ["kind"] = "release",
            ["asOf"] = RecordParser.FormatTimestamp(now()),
            ["summary"] = $"Release {request.Version}'s recorded publication was observed by the holder of the reserved act publish.",
            ["facts"] = new JsonObject { ["event"] = ReleasePublicationObservations.Event, ["publishedAt"] = release.PublishedAt, ["url"] = release.Url },
            ["limitations"] = new JsonArray(),
        };
        // This observation is already the signed record pinned to the exact publication, so it also carries the redirects followed for it.
        if (redirects.Length > 0 && model.Manifest?.RecordFormat >= 3)
            body["facts"]!["redirects"] = new JsonArray(redirects.Select(hop => (JsonNode?)JsonValue.Create(hop)).ToArray());
        if (withPresence)
            Presence.Expect([EstateService.PublicationObservationSignature(request.Version)], "the publication is observed again");

        var draft = new RecordDraft("observation", request.By, Element(body), published.Reference);
        if (model.Manifest?.RecordFormat >= 3 && recordAccess.HeldSigner(draft, model) is { Device: null } held)
            return ReleaseProblem(identity, "published", "refused", held.Refusal ?? "The acting principal has no admitted held signing device for the release evidence; retain and reconcile the original identity.");

        string? holder = FlowStops.RequestTo(model, reservation.Goal, reservation.Step.Step);
        Dictionary<PublicationEvidenceKey, EvidenceMatch> checkedReplies = [];
        bool estateChangedBeforeConfirmation = false;
        WriteOutcome written = writePublicationObservation(draft, model, new(ConfirmAfterSigning, CheckAtStorage));
        return written.Ok
            ? new ReleaseResponse(identity, "published", $"release {request.Version} observed published again in observation {written.Written!.Id}.", true, ReleaseId: published.Id, PublishedAt: release.PublishedAt, Url: release.Url)
            : ReleaseProblem(identity, "published", written.Problem!);

        bool SamePublication(ReleaseObservation? observed) =>
            observed is { Draft: false, PublishedAt: not null } && observed.PublishedAt == EstateModel.BodyString(published, "publishedAt")
                && observed.Url == EstateModel.BodyString(published, "url");

        Problem? ConfirmAfterSigning()
        {
            // With a changed stamp, let the locked read diagnose the local change and discard the signature.
            if (session.Stamp() != stamp)
            {
                estateChangedBeforeConfirmation = true;
                return null;
            }
            try
            {
                if (!SamePublication(readPublication()))
                    return Changed("The provider's publication changed while signing");
            }
            catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException)
            {
                return Changed("The provider's publication could not be confirmed after signing");
            }

            var (current, unavailable) = PublicationReservation(model, published, now(), checkedReplies);
            if (unavailable)
                return Changed("Live confirmation needed to recover this publication is unavailable after signing");
            if (!SameReservation(current))
                return Changed("The evidence for the publish step changed while signing");

            return SameConfirmations(confirmed, checkedReplies) && SameConfirmations(checkedReplies, confirmed)
                ? null : Changed("Live confirmation for the publish step changed while signing");
        }

        Problem? CheckAtStorage(EstateModel current, RecordEnvelope signed)
        {
            if (!FlowPosition.HoldsReservedAct(current, request.By)
                || current.ById.TryGetValue(reservation.Goal.Id, out RecordEnvelope? goal)
                    && FlowStops.RequestTo(current, current.Latest(goal), reservation.Step.Step) != holder)
                return Changed("The holder of the reserved act publish changed while signing");
            if (!isRecoveryOperator(current, request.By, false))
                return new Problem("release.operator", LiveOperatorRequired, []);
            if (!current.ById.TryGetValue(published.Id, out RecordEnvelope? exact) || !current.IsCurrent(exact)
                || signed.Subject != exact.Reference || signed.By != request.By
                || (selection is not null && !selection.Matches(current, exact))
                || GoalPredicates.FieldString(signed, "facts.event") != ReleasePublicationObservations.Event
                || GoalPredicates.FieldString(signed, "facts.publishedAt") != EstateModel.BodyString(exact, "publishedAt")
                || GoalPredicates.FieldString(signed, "facts.url") != EstateModel.BodyString(exact, "url"))
                return Changed("The recorded release changed while signing");

            if (estateChangedBeforeConfirmation || session.Stamp() != stamp
                || (published.Subject is { } product && Retirement(current, product.Id, request.Version) is not null))
                return Changed("The estate changed while signing the publication observation");

            var (reserved, unavailable) = PublicationReservation(current, exact, now(), checkedReplies, replay: true);
            if (unavailable)
                return Changed("Live confirmation needed to recover this publication is unavailable at storage");
            if (!SameReservation(reserved))
                return Changed("The evidence for the publish step changed while signing");
            if (FlowStops.RequestTo(current, reserved!.Goal, reserved.Step.Step) != holder)
                return Changed("The holder of the reserved act publish changed while signing");
            return null;
        }

        bool SameReservation(ReservedPublication? current) => current is not null && current.Goal.Reference == reservation.Goal.Reference
            && current.Step.Ref == reservation.Step.Ref && current.Step.ReservedActDueAt == reservation.Step.ReservedActDueAt;

        bool SameConfirmations(Dictionary<PublicationEvidenceKey, EvidenceMatch> before, Dictionary<PublicationEvidenceKey, EvidenceMatch> after) =>
            before.Where(entry => entry.Key.Goal == reservation.Goal.Id).All(entry =>
                after.TryGetValue(entry.Key, out EvidenceMatch match) && match.ObservedAt == entry.Value.ObservedAt);

        static Problem Changed(string message) => new("conflict", message + ". Observe again.", []);
    }

    /// <summary>The current release operation a request names: by provider and destination, by product and version, or by a destination that one operation alone matches.</summary>
    private (RecordEnvelope? Operation, string? Problem) FindReleaseOperation(ReleaseObserveRequest request)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            List<RecordEnvelope> operations = model.Current("operation")
                .Where(o => EstateModel.BodyString(o, "action") == ReleaseFlow.DispatchAction)
                .Where(o => o.Body.TryGetProperty("target", out JsonElement t) && t.ValueKind == JsonValueKind.Object
                    && !t.TryGetProperty("priorReleaseIntent", out _) && t.TryGetProperty("version", out JsonElement v) && v.GetString() == request.Version)
                .ToList();
            bool bound = model.Manifest?.RecordFormat >= 3;
            if (bound)
            {
                operations = operations.Where(operation => ReleaseDestinationBinding.FromOperation(operation) is { } destination
                    && (string.IsNullOrWhiteSpace(request.Product) || SameProduct(model, destination.Product, request.Product))
                    && (string.IsNullOrWhiteSpace(request.Provider) || destination.Provider == request.Provider.Trim())).ToList();
            }
            if (!string.IsNullOrWhiteSpace(request.Provider) && !string.IsNullOrWhiteSpace(request.Repository))
            {
                string identity = ReleaseFlow.Identity(request.Provider.Trim(), request.Repository.Trim(), request.Version);
                RecordEnvelope[] byIdentity = [.. ReleaseIdentity(operations.Where(o => bound || string.IsNullOrWhiteSpace(request.Product)
                    || ReleasePin(o.Body.GetProperty("target"), "product") == request.Product), request.Provider.Trim(), request.Repository.Trim(),
                    request.Version, Providers.Release(request.Provider.Trim())).Take(2)];
                return byIdentity.Length switch
                {
                    1 => (byIdentity[0], null),
                    0 => (null, $"No operation is recorded under {identity}; a submission records the intent and dispatches the build."),
                    _ => (null, "Several recorded identities match this provider destination and version. Reconcile them before proceeding."),
                };
            }

            IEnumerable<RecordEnvelope> matching = operations;
            if (!bound && !string.IsNullOrWhiteSpace(request.Product))
            {
                matching = matching.Where(o => o.Body.GetProperty("target").TryGetProperty("product", out JsonElement p) && p.GetString() == request.Product);
            }

            if (!bound && !string.IsNullOrWhiteSpace(request.Provider))
            {
                matching = matching.Where(o => EstateModel.BodyString(o, "provider") == request.Provider);
            }

            if (!string.IsNullOrWhiteSpace(request.Repository))
            {
                matching = matching.Where(o => EstateModel.BodyString(o, "provider") is { } provider
                    && ReleaseIdentity([o], provider, request.Repository.Trim(), request.Version, Providers.Release(provider)).Any());
            }

            List<RecordEnvelope> found = matching.ToList();
            if (string.IsNullOrWhiteSpace(request.Product) && string.IsNullOrWhiteSpace(request.Repository))
            {
                return (null, "Name the product, or the destination (and the provider), of the release to observe.");
            }

            return found.Count switch
            {
                1 => (found[0], null),
                0 => (null, $"No current release operation of version {request.Version} matches; a submission records the intent and dispatches the build."),
                _ => (null, $"Several release operations of version {request.Version} match ({string.Join(", ", found.Select(o => EstateModel.BodyString(o, "identity")))}); name the provider and the destination."),
            };
        }
    }

    private static string ReleaseStopIdentity(string identity, EstateModel model, RecordEnvelope operation) =>
        identity + StopSeparator + model.Chain(operation)[0];

    /// <summary>
    /// The stop that holds the release, or held it last. From the release's current record back to its first: the stop that came after a
    /// record, or the one that the record was the first to name. A person's record keeps the name of the stop before.
    /// </summary>
    private static RecordEnvelope? StoppedRelease(EstateModel model, RecordEnvelope current, string identity)
    {
        IReadOnlyList<string> line = model.Chain(current);
        string stopIdentity = ReleaseStopIdentity(identity, model, current);
        RecordEnvelope[] stops = [.. model.OfType("operation").Where(record => OutwardExposure.IsStop(record)
            && EstateModel.BodyString(record, "identity")?.StartsWith(stopIdentity, StringComparison.Ordinal) == true)];
        for (int index = line.Count - 1; index >= 0; index--)
        {
            RecordEnvelope record = model.ById[line[index]];
            string held = stopIdentity + ":" + record.Id;
            RecordEnvelope[] after = [.. stops.Where(stop => EstateModel.BodyString(stop, "identity") is { } name && (name == held || name.StartsWith(held + ":", StringComparison.Ordinal)))];
            // The last one is open, or its approval ended and the stop after it is still to be written. A canceled one is the last word.
            if ((after.FirstOrDefault(stop => model.IsCurrent(stop) && EstateModel.BodyString(stop, "status") == "not-started")
                ?? after.FirstOrDefault(stop => Retired(model, stop) is not null) ?? after.FirstOrDefault(stop => !Followed(model, stop, after))) is { } last) return last;
            if (NamesItAnew(model, record) && NamedStop(record.Body) is { } named && model.ById.GetValueOrDefault(named.Stop) is { } pinned && OutwardExposure.IsStop(pinned)
                && pinned.ComputedHash == named.Hash) return pinned;
        }

        RecordEnvelope original = model.ById[line[0]];
        return OutwardExposure.IsStop(original) ? original : stops.FirstOrDefault(stop => EstateModel.BodyString(stop, "identity") == stopIdentity);

        // Whether another stop came after the ending of this one.
        static bool Followed(EstateModel model, RecordEnvelope stop, RecordEnvelope[] stops) => model.Chain(model.Latest(stop)).Any(id =>
            stops.Any(next => EstateModel.BodyString(next, "identity")!.EndsWith(":" + id, StringComparison.Ordinal)));
    }

    private static RecordEnvelope? RecordedRelease(EstateModel model, string product, string version) =>
        model.Current("release").FirstOrDefault(record => EstateModel.BodyString(record, "version") == version
            && (model.Manifest?.RecordFormat >= 3 ? SameProduct(model, record.Subject?.Id, product) : record.Subject?.Id == product));

    private const string ForeignOperationMessage = "This provider and destination already have an operation for a different product at this version.";

    private static bool IsForeignOperation(EstateModel model, RecordEnvelope? operation, string product) =>
        model.Manifest?.RecordFormat >= 3 && operation is not null
        && !SameProduct(model, PolicyRecords.Text(PolicyRecords.Property(operation.Body, "target"), "product"), product);

    private static bool SameProduct(EstateModel model, string? actual, string requested) =>
        actual is not null && LivingDocuments.ProductIdentity(model, actual) == LivingDocuments.ProductIdentity(model, requested);

    private static ReleaseEditionAuthority.Edition? Retirement(EstateModel model, string product, string version) =>
        ReleaseEditionAuthority.Read(model).For(product, version) is { State: "retired" } retired ? retired : null;

    private static string RetiredMessage(string version, ReleaseEditionAuthority.Edition retired) =>
        $"Release {version} is historical by operator decision {retired.Decision.Id}."
        + (retired.ActiveVersion is null ? " The recorded decisions do not identify a current successor."
            : $" Release {retired.ActiveVersion} is authorized to advance.");

    private static ReleaseResponse RetiredRelease(string identity, string version, ReleaseEditionAuthority.Edition retired, RecordEnvelope? operation = null) =>
        new(identity, "retired", RetiredMessage(version, retired), false,
            Operation: operation is null ? null : new(operation.ExpectedPath, operation.Id, operation.ComputedHash),
            Url: operation is null ? null : PolicyRecords.Text(PolicyRecords.Property(operation.Body, "observed"), "url"),
            Problem: new("refused", RetiredMessage(version, retired), []));

    private static ReleaseResponse UnboundObservation(string identity, ReleaseObservation? release, RecordWritten? operation = null, string? run = null)
    {
        string state = release is null ? "absent" : release.Draft ? "a draft" : "public";
        return new(identity, "observed-success", $"{identity}: the provider release is {state}. This destination has no matching release record.",
            true, Operation: operation, Run: run, Url: release?.Url);
    }

    private static void AddIfGiven(Dictionary<string, string> settings, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            settings[name] = value.Trim();
        }
    }

    private RecordEnvelope? CurrentOperation(string identity)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            return model.Current("operation").FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
        }
    }

    private static ReleaseResponse ReleaseProblem(string identity, string status, string code, string message) =>
        new(identity, status, message, false, Problem: new Problem(code, message, []));

    private static ReleaseResponse ReleaseProblem(string identity, string status, Problem problem) =>
        new(identity, status, problem.Message, false, Problem: problem);
}
