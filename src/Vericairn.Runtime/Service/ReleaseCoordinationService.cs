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
    Func<NewRecordRequest, ImmutableArray<byte[]>, WriteOutcome> writeRecord,
    Func<RecordDraft, EstateModel, PublicationObservationChecks, WriteOutcome> writePublicationObservation,
    Func<EstateModel, string, string, string?, IReadOnlySet<string>, string?, ReleasePolicyAssessment> assessPolicies,
    Func<ReleasePolicyAssessment, IReadOnlyList<string>, IReadOnlyList<RecordReference>, byte[]> serializeBasis,
    Func<ReleasePolicyAssessment, IReadOnlyList<string>, IReadOnlyList<RecordReference>, string> retainBasis,
    Func<DateTimeOffset> now,
    Action<string> boundary,
    Func<string?, bool, bool, EstateModel?, IReadOnlyList<FindingDto>> securityReports,
    Func<long> basisBound,
    Func<EstateModel, string, JsonObject, RecordReference, RecordEnvelope?, OutwardEffectInputs?, Problem?> setOutwardExposure,
    Func<RecordEnvelope, string, Problem> ensureOutwardExposureRequest)
{
    private readonly object gate = recordAccess.Gate;
    private readonly EstateSession session = recordAccess.Session;
    private readonly HashSet<string> releaseDispatches = new(StringComparer.Ordinal);
    private ProviderRegistry Providers => providers();

    private PresenceCounter Presence => recordAccess.Presence;

    /// <summary>
    /// Writes release evidence through the record boundary, which announces its prompt and signs the record itself, once (FIX-124). In
    /// record format 3 it is written only when the acting principal's admitted device held here would sign it, which is found without
    /// signing: the stored record's own signature proves the device could sign it, so no trial signature precedes it (FIX-130). The
    /// observation a publication pins is judged with the record and stored with it, so a refused publication retains nothing (FIX-201).
    /// </summary>
    private WriteOutcome WriteRecord(NewRecordRequest request, byte[]? publicationObservation = null)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            if (model.Manifest?.RecordFormat >= 3 && recordAccess.HeldSigner(new RecordDraft(request.Type, request.By, request.Body), model) is { Device: null } held)
                return WriteOutcome.Fail(new("refused", held.Refusal ?? "The acting principal has no admitted held signing device for the release evidence; retain and reconcile the original identity.", []));
            return writeRecord(request, publicationObservation is null ? [] : [publicationObservation]);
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
                product = Text(target, "product"), commit = Text(target, "commit") ?? Text(target, "ref");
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
            bool observesBuild = status is "not-started" or "dispatched" or "uncertain";
            bool observesPublication = status == "observed-success" && recorded is not null
                && EstateModel.BodyString(recorded, "status") == "candidate" && (!bound || selection!.Matches(model, recorded));
            // Recovery signs a single observation with its own presence prompt.
            if (!observesBuild && !observesPublication) return null;
            var kinds = new List<PresencePlannedKind>();
            if (observesBuild && EstateService.ReleaseBuildEntry(provider, destination, request.Version, product, commit, settings,
                status == "not-started" ? 2 : 1) is { } build) kinds.Add(build);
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
        IReleaseAdmissionCheck? releaseCheck, bool probe = true, IReadOnlyList<RecordReference>? excluded = null)
    {
        (List<string> changed, List<string> compared) = ReleaseDocumentChecks(model, request.Product, request.Version, request.By, now(), commit, provider, destination);
        IReadOnlySet<string> repositories = ReleaseRepositories(model, provider, destination);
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
            setOutwardExposure(model, request.By, proposedBody, new("product", request.Product, null),
                previous is null ? null : model.ById.GetValueOrDefault(previous), releaseCheck?.EffectInputs(model, session, request.Version, commit, repositories, Providers));
            proposedBody["evidence"]!.AsArray().Add(BasisReference(assessment, retention.Reference));
            AddDocuments(proposedBody, compared);
            objections.AddRange(recordAccess.CheckReleaseRecord(new("operation", request.By, Element(proposedBody), new("product", request.Product, null), previous, now()), model));
        }
        else if (!model.HasRole(request.By, Roles.Operator) && !model.HasScope(request.By, Scopes.LocalEngineering, now()))
            objections.Add(new("error", "release.author", "release", "Release authority is no longer in force for the acting principal."));
        return (assessment, objections.Distinct().ToList(), compared, basis.LongLength);
    }

    private static JsonObject BasisReference(ReleasePolicyAssessment assessment, string hash) => new()
    {
        ["summary"] = $"Release admission basis {assessment.Basis.Digest}, at {assessment.Basis.AsOf} (submission time); exact policy, duty and source evidence.", ["hash"] = hash,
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

    internal static (List<string> Changed, List<string> Compared) ReleaseDocumentChecks(EstateModel model, string product, string version, string? by, DateTimeOffset at, string? commit, ProviderDescriptor provider, string destination)
    {
        IReadOnlySet<string> repositories = ReleaseRepositories(model, provider, destination);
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
    private static HashSet<string> ReleaseRepositories(EstateModel model, ProviderDescriptor provider, string destination) =>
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
        ReleaseResponse response = Submit(request, checkOnly: false, checkpoint);
        return checkpoint.Value is null ? response : response with { Checkpoint = checkpoint.Value };
    }

    internal ReleaseResponse ReleaseCheck(ReleaseSubmitRequest request, Func<EstateModel, string, EstateModel>? readView = null) =>
        Submit(request, checkOnly: true, readView: readView);

    private ReleaseResponse Submit(ReleaseSubmitRequest request, bool checkOnly,
        System.Runtime.CompilerServices.StrongBox<TriggeredCheckpoint?>? checkpoint = null, Func<EstateModel, string, EstateModel>? readView = null)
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
        IReleaseAdmissionCheck? releaseCheck = Providers.ReleaseAdmission(sourceProvider);
        var requested = new Dictionary<string, string>(request.Settings ?? new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);
        AddIfGiven(requested, "repository", request.Repository);
        AddIfGiven(requested, "ref", request.Ref);
        AddIfGiven(requested, "workflow", request.Workflow);
        IReadOnlyDictionary<string, string> settings = profile.Settings(descriptor, providerId, requested);
        if (settings.Keys.Any(key => ReleaseMetadataKeys.Contains(key, StringComparer.Ordinal)))
            setup.Add(new("error", "release.metadata-setting", "release", "Release line metadata belongs in the release fields, not provider settings."));
        foreach (string missing in descriptor.DeclaredSettings.Where(s => s.Required && (!settings.TryGetValue(s.Name, out string? value) || string.IsNullOrWhiteSpace(value))).Select(s => s.Name)
            .Concat(descriptor.Destination is { } key && (!settings.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value)) ? [key] : []).Distinct(StringComparer.Ordinal))
            setup.Add(new("error", "release.setting", "release:" + missing, $"The provider '{providerId}' needs the settings {missing}. Supply it on the request or product destination."));
        string destination = descriptor.Destination is { } destinationKey ? settings.GetValueOrDefault(destinationKey) ?? "unavailable" : providerId;
        if (string.IsNullOrWhiteSpace(destination)) destination = "unavailable";
        string identity = ReleaseFlow.Identity(providerId, destination, request.Version);
        // From 0.9.4 (FIX-159): a submission acts on nothing while the estate reports an error, before any presence prompt, the release
        // gate's checkpoint, the intent or the provider. The refusal names the errors, and beside them every objection the submission's
        // check reads, which signs, records and dispatches nothing.
        if (!checkOnly && ActingRefusal.BeforeActing(prepared, "submitting release " + request.Version) is Problem invalid)
        {
            ReleaseResponse check = Submit(request, checkOnly: true);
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

        ReleaseResponse WriteStop(EstateModel model, JsonObject intent, RecordEnvelope original)
        {
            JsonObject stop = intent.DeepClone().AsObject();
            stop["identity"] = ReleaseStopIdentity(identity, model, original);
            stop["target"]!["priorReleaseIntent"] = model.Chain(original)[0];
            if (releaseCommit is not null) stop["target"]!["commit"] = releaseCommit;
            Problem? exposure = setOutwardExposure(model, request.By, stop, effectSubject, null,
                releaseCheck?.EffectInputs(model, session, request.Version, releaseCommit, ReleaseRepositories(model, descriptor, destination), Providers));
            if (exposure is null || stop["exposure"]?["verdict"]?.GetValue<string>() != "stop")
                return ReleaseProblem(identity, "not-started", exposure ?? new("refused", "The exposure changed before its stop was recorded. Review the original release operation before retrying.", []));

            WriteOutcome written = recordAccess.WriteLocked(new("operation", request.By, Element(stop), effectSubject, At: now()), model);
            if (!written.Ok) return ReleaseProblem(identity, "not-started", written.Problem!);
            RecordEnvelope operation = session.Load().ById[written.Written!.Id];
            return ReleaseProblem(identity, "not-started", ensureOutwardExposureRequest(operation, destination)) with { Operation = written.Written };
        }

        // Every record the submission signs with presence is announced before the first prompt (FIX-124).
        bool withPresence = !checkOnly && recordAccess.SignsWithPresence(prepared, request.By);
        // From 0.9.4 (ID-16) the same submission composes its presence session's list: the release gate's checkpoint and the release build's
        // records, by kind. A submission whose ref is no commit lists no release build, and its signatures keep one check each.
        using IDisposable? counted = checkOnly ? null : Presence.Action("release submit " + request.Version, withPresence ? SubmitPresence(prepared, request.Version) : null,
            SubmitSession(request, providerId, destination, identity, releaseCommit, settings));
        // All gates run before the durable claim. Resolving a provider ref is not part of admission.
        lock (gate)
        {
            if (!checkOnly && prepared.Manifest?.RecordFormat >= 3)
            {
                EstateModel live = ReadModel();
                if (Retirement(live, request.Product, request.Version) is { } noLongerActive)
                    return RetiredRelease(identity, request.Version, noLongerActive);
                RecordEnvelope? existing = live.Current("operation").FirstOrDefault(r => EstateModel.BodyString(r, "identity") == identity);
                if (IsForeignOperation(live, existing, request.Product))
                    return ReleaseProblem(identity, "not-started", "release.identity", ForeignOperationMessage);
            }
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
            if (!checkOnly && current is not null && StoppedRelease(model, current, identity) is { } held)
                return ReleaseProblem(identity, "not-started", ensureOutwardExposureRequest(held, destination))
                    with { Operation = new(held.ExpectedPath, held.Id, held.ComputedHash) };
            JsonObject intentBody = ReleaseFlow.IntentBody(providerId, destination, settings, request.Version, request.Product);
            AddReleaseMetadata(intentBody["target"]!.AsObject(), request);
            JsonObject claimBody = current is null ? intentBody : ReleaseFlow.RetryIntent(current.Body, intentBody, string.IsNullOrWhiteSpace(request.Reconciliation) ? "Pending admission." : request.Reconciliation);
            if (current is not null) claimBody["dispatchedAt"] = RecordParser.FormatTimestamp(now());
            var first = Admission(model, request, releaseCommit, descriptor, destination, claimBody, current?.Id, releaseCheck);
            first.Objections.AddRange(setup);
            first.Objections.AddRange(security);
            if (Retirement(model, request.Product, request.Version) is { } retiredEdition)
                first.Objections.Add(new("error", "release.retired", identity, RetiredMessage(request.Version, retiredEdition)));
            string? identityProblem = IsForeignOperation(model, current, request.Product) ? ForeignOperationMessage
                : releaseDispatches.Contains(identity) ? "A dispatch is still in progress; observe and reconcile it before any retry." : status switch
            {
                "observed-success" => "This release was already observed as built; a corrective release is a new version.",
                "not-started" => "The intent has no dispatch receipt; its effect is unknown. Observe and reconcile it before any retry.",
                "dispatched" or "uncertain" => "The operation is unresolved; observe and reconcile it before any retry.",
                // The recorded observation says why the attempt failed, for example each file its draft's checksum file names and the
                // draft does not attach (FIX-140), so the check names what the reconciliation settles.
                "known-failure" or "canceled" when string.IsNullOrWhiteSpace(request.Reconciliation) => "Retry only with a reconciliation stating how the earlier attempt was settled under this identity."
                    + (status == "known-failure" && current!.Body.TryGetProperty("observed", out JsonElement observed) && observed.ValueKind == JsonValueKind.Object
                        && observed.TryGetProperty("summary", out JsonElement summary) && summary.ValueKind == JsonValueKind.String ? " The attempt was observed: " + summary.GetString() : string.Empty),
                _ => null,
            };
            if (identityProblem is not null) first.Objections.Add(new("error", "release.identity", identity, identityProblem));
            if (checkOnly)
            {
                List<ReleaseObjection> objections = first.Objections.Distinct().Select(f => Objection(f, releaseCheck)).ToList();
                string message = withheld
                    ? "The visible records raised no submission objection at the requested commit."
                    : "Submission check passed at the requested commit.";
                ReleaseResponse checkedResponse = objections.Count == 0
                    ? new(identity, "checked", message + " Nothing was signed, recorded, retained or dispatched; submission will check again.", true, Policies: first.Assessment.View)
                    : GateRefusal(identity, "check-refused", first.Assessment, first.Objections, releaseCheck);
                if (withheld) checkedResponse = checkedResponse with { Message = checkedResponse.Message + " Some estate records were withheld." };
                return checkedResponse with { Check = new(releaseCommit, request.Expected, request.ClientBuild, EstateService.Version, first.BasisBytes, objections) };
            }
            if (first.Objections.Count > 0) return GateRefusal(identity, status is "not-started" ? "uncertain" : status ?? "not-started", first.Assessment, first.Objections, releaseCheck);
            boundary("prepared");
            EstateModel freshModel = session.Read();
            if (Retirement(freshModel, request.Product, request.Version) is { } changedEdition)
                return RetiredRelease(identity, request.Version, changedEdition);
            var fresh = Admission(freshModel, request, releaseCommit, descriptor, destination, claimBody, current?.Id, releaseCheck);
            if (fresh.Objections.Count > 0) return GateRefusal(identity, "not-started", fresh.Assessment, fresh.Objections, releaseCheck);
            admitted = fresh.Assessment;
            Retain(first.Assessment, first.Compared, claimBody, excluded, basisEvidence);
            if (!first.Assessment.HasSameInputsAndFindings(admitted)) Retain(admitted, fresh.Compared, claimBody, excluded, basisEvidence);
            AddDocuments(claimBody, fresh.Compared);
            EstateModel claimModel = session.Load();
            Problem? exposure = setOutwardExposure(claimModel, request.By, claimBody, effectSubject, current,
                releaseCheck?.EffectInputs(claimModel, session, request.Version, releaseCommit, ReleaseRepositories(claimModel, descriptor, destination), Providers));
            bool stopped = exposure is not null && claimBody["exposure"]?["verdict"]?.GetValue<string>() == "stop";
            if (current is not null && exposure?.Code is "operation.exposure" or "operation.exposure-unknown")
            {
                if (withPresence) Presence.Revise([ReleaseOperation(request.Version, "not-started")], "the retried release workflow waits for review of its exposure");
                return WriteStop(claimModel, intentBody, current) with { Policies = admitted.View };
            }
            if (exposure is not null && !stopped)
                return ReleaseProblem(identity, status ?? "not-started", exposure) with { Policies = admitted.View };
            if (exposure is not null && withPresence)
                Presence.Revise([ReleaseOperation(request.Version, "not-started")], "the exposure holds the release workflow for a person before dispatch");
            // The intent is the last record signed before the dispatch, which runs within its two-minute bound: the session must outlast it.
            if (exposure is null) recordAccess.Sessions?.EffectAhead(PresenceSessionService.EffectDeadline);
            WriteOutcome claim = recordAccess.WriteLocked(new("operation", request.By, Element(claimBody), new("product", request.Product, null), current?.Id, now()), claimModel);
            if (!claim.Ok) return ReleaseProblem(identity, status ?? "not-started", claim.Problem!) with { Policies = admitted.View, BasisEvidence = basisEvidence };
            previousId = claim.Written!.Id;
            claimRevision = session.Load().ById[previousId];
            if (exposure is not null)
                return ReleaseProblem(identity, "not-started", ensureOutwardExposureRequest(claimRevision, destination))
                    with { Operation = claim.Written, Policies = admitted.View, BasisEvidence = basisEvidence };
            excluded.Add(claimRevision.Reference);
            previousBody = claimRevision.Body;
            releaseDispatches.Add(identity);
        }

        try
        {
            boundary("before-dispatch");
            lock (gate)
            {
                EstateModel currentModel = session.Load();
                HashSet<string> ownPaths = excluded.Select(e => currentModel.ById[e.Id].ExpectedPath).ToHashSet(StringComparer.Ordinal);
                EstateModel basisModel = session.LoadFiles(session.Files().Where(f => !ownPaths.Contains(f.Path)).ToArray());
                var fresh = Admission(basisModel, request, releaseCommit, descriptor, destination, JsonNode.Parse(previousBody.GetRawText())!.AsObject(),
                    currentModel.ById[previousId].Supersedes, releaseCheck, probe: false, excluded: excluded);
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
                Problem? exposure = setOutwardExposure(currentModel, request.By, checkedBody, effectSubject, currentModel.ById[previousId],
                    releaseCheck?.EffectInputs(currentModel, session, request.Version, releaseCommit, ReleaseRepositories(currentModel, descriptor, destination), Providers));
                bool heldForExposure = exposure?.Code is "operation.exposure" or "operation.exposure-unknown";
                if (exposure is not null) fresh.Objections.Add(new("error", exposure.Code, identity, exposure.Message));
                if (!admitted.HasSameInputsAndFindings(fresh.Assessment, [claimRevision]) && !fresh.Objections.Any(f => ReleaseBasisRetention.SizeCodes.Contains(f.Code)))
                    Retain(fresh.Assessment, fresh.Compared, checkedBody, excluded, basisEvidence);
                admitted = fresh.Assessment;
                if (fresh.Objections.Count > 0)
                {
                    JsonObject canceled = ReleaseFlow.Canceled(Element(checkedBody), "Admission changed before dispatch; no provider was called. " + string.Join(" | ", fresh.Objections.Select(f => f.Message)));
                    // A cancellation that no device here may sign is never announced: nothing more is asked.
                    if (withPresence)
                        Presence.Revise(cannotSign ? [] : [ReleaseOperation(request.Version, "canceled"), .. heldForExposure
                            ? new[] { ReleaseOperation(request.Version, "not-started") } : []], cannotSign
                            ? "the admission changed before dispatch and no device here may sign the intent's cancellation"
                            : "the admission changed before dispatch, so the intent is canceled instead");
                    WriteOutcome settled = cannotSign
                        ? WriteOutcome.Fail(new("refused", signerRefusal ?? "No admitted held signer that signed the intent remains to record cancellation.", []))
                        : recordAccess.WriteLocked(new("operation", request.By, Element(canceled), new("product", request.Product, null), previousId, now()), currentModel);
                    if (settled.Ok && heldForExposure)
                    {
                        JsonObject stoppedIntent = ReleaseFlow.IntentBody(providerId, destination, settings, request.Version, request.Product);
                        AddReleaseMetadata(stoppedIntent["target"]!.AsObject(), request);
                        return WriteStop(session.Load(), stoppedIntent, claimRevision) with { Policies = admitted.View, BasisEvidence = basisEvidence };
                    }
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
            }
            // The provider is called outside the gate: a dispatch may wait for the host, and every other operation must keep answering.
            JsonObject body;
            try
            {
                DispatchReceipt receipt = provider!.Dispatch(new DispatchRequest(destination, settings, new Dictionary<string, string>(StringComparer.Ordinal) { ["version"] = request.Version }, releaseCommit));
                body = ReleaseFlow.AfterDispatch(previousBody, receipt);
            }
            catch (ProviderRefusedException exception)
            {
                body = ReleaseFlow.AfterRefusal(previousBody, exception.Message);
            }
            catch (ProviderUncertainException exception)
            {
                body = ReleaseFlow.AfterUncertainty(previousBody, exception.Message);
            }

            WriteOutcome revision = WriteRecord(new NewRecordRequest("operation", request.By, Element(body), $"product:{request.Product}", previousId));
            if (!revision.Ok)
            {
                Problem problem = revision.Problem! with { Message = revision.Problem!.Message + " The dispatch receipt was not recorded; observe and reconcile under this identity before any retry." };
                return ReleaseProblem(identity, "uncertain", problem);
            }

            string newStatus = body["status"]!.GetValue<string>();
            string? run = body["target"]!.AsObject().TryGetPropertyValue("run", out JsonNode? runNode) ? runNode?.GetValue<string>() : null;
            string message = newStatus switch
            {
                "dispatched" => "The intent was recorded before the dispatch. Observe the run and the draft; publication stays the operator's manual step.",
                "uncertain" => "The dispatch may or may not have started a run. Observe and reconcile under this identity before any retry.",
                _ => "Nothing was dispatched. Fix the cause, then retry with a reconciliation.",
            };
            return new ReleaseResponse(identity, newStatus, message, newStatus == "dispatched", revision.Written, Run: run, Policies: admitted.View, BasisEvidence: basisEvidence);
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
        if (request.Withdrawal is not null) return ObserveWithdrawal(request);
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
        // Every record the observation signs with presence is announced before the first prompt, once the path is known (FIX-124). From
        // 0.9.4 (ID-16) it composes its presence session's list: the release build's revisions and the release record, by kind.
        using IDisposable counted = Presence.Action("release observe " + request.Version, null, request.Withdrawal is null && request.Cancel is null ? ObserveSession(request) : null);
        bool withPresence;
        lock (gate)
        {
            EstateModel initial = session.Load();
            withPresence = recordAccess.SignsWithPresence(initial, request.By);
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
            if (Retirement(initial, product, request.Version) is { } retired)
                return RetiredRelease(identity, request.Version, retired, current);
            if (initial.Manifest?.RecordFormat >= 3)
            {
                selection = ReleaseDestinationBinding.FromOperation(current);
                if (selection is null)
                    return ReleaseProblem(identity, status, "refused", "The original release operation does not identify a provider and destination.");
            }

            if (releaseDispatches.Contains(identity))
            {
                return ReleaseProblem(identity, "uncertain", "refused", $"A dispatch under {identity} is still in progress; observe and reconcile it once the dispatch returns.");
            }

            if (request.Cancel is not null)
            {
                if (status is not ("not-started" or "uncertain" or "known-failure"))
                {
                    return ReleaseProblem(identity, status, "refused", $"An operation that is {status} is not canceled; cancellation settles an intent that was never dispatched or an outcome reconciled as having had no effect.");
                }

                if (withPresence) Presence.Expect([ReleaseOperation(request.Version, "canceled")], "the intent is canceled");
                WriteOutcome canceled = WriteRecord(new NewRecordRequest("operation", request.By, Element(ReleaseFlow.Canceled(body, request.Cancel)), $"product:{product}", current.Id));
                return canceled.Ok ? new ReleaseResponse(identity, "canceled", $"{identity}: canceled; {request.Cancel}", true, canceled.Written) : ReleaseProblem(identity, status, canceled.Problem!);
            }

            if (OutwardExposure.IsStop(current))
                return ReleaseProblem(identity, status, current.Body.GetProperty("exposure").GetProperty("code").GetString()!,
                    "The release workflow is held for a person. The provider was never called.")
                    with { Operation = new(current.ExpectedPath, current.Id, current.ComputedHash) };

            if (status == "not-started")
            {
                // An intent without a receipt is not proof that no effect happened. Persist that uncertainty before observing it. Its
                // prompts are announced with those of the build observed finished: the revision and the candidate.
                if (withPresence)
                {
                    bool candidateFollows = selection is null || RecordedRelease(initial, product, request.Version) is null;
                    Presence.Expect([ReleaseOperation(request.Version, "uncertain"), ReleaseOperation(request.Version, "observed-success"),
                        .. candidateFollows ? [Candidate(request.Version)] : Array.Empty<PresenceSignature>()], "the intent is observed");
                }
                body = Element(ReleaseFlow.AfterUncertainty(body, "The intent has no dispatch receipt; the external effect is unknown and must be observed and reconciled."));
                WriteOutcome uncertain = WriteRecord(new NewRecordRequest("operation", request.By, body, $"product:{product}", current.Id));
                if (!uncertain.Ok)
                {
                    return ReleaseProblem(identity, "uncertain", uncertain.Problem!);
                }

                current = CurrentOperation(identity)!;
                status = "uncertain";
                recovered = uncertain.Written;
            }
        }

        string? runId = body.GetProperty("target").TryGetProperty("run", out JsonElement runElement) ? runElement.GetString() : null;
        IReleaseProvider? provider = Providers.Release(providerId);
        if (provider is null)
        {
            return ReleaseProblem(identity, status, "refused", $"The operation was dispatched through '{providerId}', which has no implementation on the runtime's machine; it is observed only through that provider, never another.");
        }

        RecordResponse? productRecord = readRecord(product);
        ReleaseProfile profile = productRecord is not null && productRecord.Type == "product" ? ReleaseProfile.FromProductBody(productRecord.Envelope.GetProperty("body")) : ReleaseProfile.None;
        var recordedSettings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in target.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Name is not ("version" or "product" or "run") && !ReleaseMetadataKeys.Contains(p.Name, StringComparer.Ordinal)))
        {
            recordedSettings[property.Name] = property.Value.GetString()!;
        }

        IReadOnlyDictionary<string, string> settings = profile.Settings(provider.Descriptor, providerId, recordedSettings);
        string destination = selection?.Destination
            ?? (provider.Descriptor.Destination is string key && settings.TryGetValue(key, out string? named) ? named : request.Repository ?? providerId);
        if (selection is not null && provider.Descriptor.Destination is string destinationKey)
        {
            settings = new Dictionary<string, string>(settings, StringComparer.Ordinal) { [destinationKey] = destination };
        }
        string checksums = settings.TryGetValue("checksums", out string? checksumFile) ? checksumFile : "SHA256SUMS";
        ReleaseObservation? release;
        RunObservation? run;
        try
        {
            run = runId is null ? null : provider.ObserveRun(destination, runId);
            release = provider.ObserveRelease(destination, tag, settings);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException)
        {
            return ReleaseProblem(identity, status, "provider", exception.Message);
        }

        EstateModel model;
        lock (gate) model = session.Load();
        if (Historical(model) is { } historical) return historical;

        RecordEnvelope? recorded = RecordedRelease(model, product, request.Version);
        switch (status)
        {
            case "observed-success":
                return ObservePublication(request, identity, product, release, destination, tag, provider, settings, current!, selection);
            case "dispatched" or "uncertain":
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
                    return new ReleaseResponse(identity, status, $"{identity}: {status}, pending ({waiting}). {recordedNow}; observe again later{(status == "uncertain" ? ", or cancel once reconciliation shows no effect" : string.Empty)}.", true, Operation: recovered, Pending: waiting, Run: run?.RunId, Url: run?.Url ?? release?.Url);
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
                        EstateModel freshModel = session.Load();
                        (List<string> changed, List<string> compared) = ReleaseDocumentChecks(freshModel, product, request.Version, request.By, now(), built, provider.Descriptor, destination);
                        observedPolicies = assessPolicies(freshModel, product, request.Version, built, ReleaseRepositories(freshModel, provider.Descriptor, destination), revisionBody["target"]?["releaseLine"]?.GetValue<string>() ?? "current");
                        List<FindingDto> objections = [.. observedPolicies.Objections, .. changed.Select(message => new FindingDto("warning", "document.release-hold", "release-documents", message))];
                        if (objections.Count > 0)
                        {
                            return ReleaseProblem(identity, status, new Problem("refused", $"Release {request.Version} waits at built commit {built}: {string.Join(" | ", objections.Select(o => o.Message))}. No candidate was recorded; the observed effect remains under its original identity.", objections)) with { Policies = observedPolicies.View };
                        }
                        Retain(observedPolicies, compared, revisionBody, [], observedBasis);
                    }
                }

                WriteOutcome revision;
                lock (gate)
                {
                    if (selection is not null)
                    {
                        model = session.Load();
                        if (Historical(model) is { } retired) return retired;
                        recorded = RecordedRelease(model, product, request.Version);
                    }

                    if (withPresence && recovered is null)
                    {
                        bool candidateFollows = revisionBody["status"]?.GetValue<string>() == "observed-success" && recorded is null;
                        Presence.Expect([ReleaseOperation(request.Version, revisionBody["status"]!.GetValue<string>()), .. candidateFollows ? [Candidate(request.Version)] : Array.Empty<PresenceSignature>()],
                            "the build is observed");
                    }
                    revision = WriteRecord(new NewRecordRequest("operation", request.By, Element(revisionBody), $"product:{product}", current.Id));
                    if (selection is not null && recorded is not null && revision.Ok) model = session.Load();
                }
                if (!revision.Ok)
                {
                    return ReleaseProblem(identity, status, revision.Problem!);
                }

                string newStatus = revisionBody["status"]!.GetValue<string>();
                if (newStatus != "observed-success")
                {
                    string observedSummary = revisionBody["observed"]?["summary"]?.GetValue<string>() is { } summary ? " " + summary : string.Empty;
                    return new ReleaseResponse(identity, newStatus, $"{identity}: {newStatus}.{observedSummary} Retry with a reconciliation once the cause is settled.", false, revision.Written, Run: run?.RunId, Url: run?.Url);
                }

                string? commit = run?.HeadSha ?? release?.TargetCommit;
                if (commit is null || commit.Length != 40)
                {
                    return ReleaseProblem(identity, newStatus, "refused", "The release was observed but its exact commit is unknown; the candidate record needs the commit the run built.");
                }

                if (recorded is not null) return AlreadyRecorded(model, recorded, revision.Written);

                string attachedEvidence = release!.ChecksumNames is null ? string.Empty : $", attaching every file {checksums} names";
                var evidence = new List<string> { $"Draft release {tag} observed at {release.Url} with {release.Assets.Count} assets and checksums for every {(profile.DeclaresArtifacts ? "declared artifact" : "asset")}{attachedEvidence}." };
                if (run is not null)
                {
                    evidence.Insert(0, $"Release build run {run.RunId} on commit {run.HeadSha} succeeded: {run.Url}");
                }

                (ReleaseRecordFormat formats, string formatEvidence, bool stated) = CandidateFormats(provider, destination, tag, request.Version, release, profile, checksums);
                evidence.Add(formatEvidence);
                JsonObject candidateBody = ReleaseFlow.CandidateBody(request.Version, destination, commit, release, evidence, request.Qualified ?? [], request.Signing, request.Limitations ?? [], profile, checksums, formats);
                CopyReleaseMetadata(target, candidateBody);
                if (selection is not null)
                {
                    RecordWritten build = revision.Written!;
                    candidateBody["evidence"]!.AsArray().Insert(0, new JsonObject
                    {
                        ["summary"] = "Exact successful release build operation.",
                        ["location"] = ReleaseDestinationBinding.EvidenceLocation + build.Id,
                        ["hash"] = build.Hash,
                    });
                }
                foreach (string hash in observedBasis) candidateBody["evidence"]!.AsArray().Insert(0, new JsonObject { ["summary"] = "Exact policy and duty basis at observed candidate admission.", ["hash"] = hash });
                WriteOutcome candidate;
                lock (gate)
                {
                    if (selection is not null)
                    {
                        model = session.Load();
                        if (Historical(model) is { } retired) return retired;
                        if (RecordedRelease(model, product, request.Version) is { } earlier)
                            return AlreadyRecorded(model, earlier, revision.Written);
                    }
                    candidate = WriteRecord(new NewRecordRequest("release", request.By, Element(candidateBody), $"product:{product}"));
                }
                if (!candidate.Ok)
                {
                    return ReleaseProblem(identity, newStatus, candidate.Problem!);
                }

                string? publish = PublicationCommand(provider, destination, tag, Element(candidateBody));
                string formatNote = stated ? string.Empty : $" The draft states no record formats, so the candidate carries this runtime's ({formats.Describe()}); a superseding revision corrects them if the release's differ.";
                string publication = publish is null ? UnsupportedPublication(Element(candidateBody))
                    : $"Publication is the operator's: after accepting candidate {candidate.Written!.Id} at its exact hash, publish with '{publish}', then observe again to record the observed publication.";
                return new ReleaseResponse(identity, newStatus, $"{identity}: observed-success; release {request.Version} recorded as a candidate at commit {commit[..12]}.{formatNote} {publication}", true, revision.Written, candidate.Written, Run: run?.RunId, Publish: publish, Url: release.Url);
            }

            default:
                return new ReleaseResponse(identity, status, $"{identity}: {status}. Retry with a reconciliation once the cause is settled.", false);
        }


        ReleaseResponse? Historical(EstateModel snapshot) =>
            Retirement(snapshot, product, request.Version) is { } retired
                ? RetiredRelease(identity, request.Version, retired,
                    snapshot.Current("operation").FirstOrDefault(operation => EstateModel.BodyString(operation, "identity") == identity) ?? current)
                : null;

        ReleaseResponse AlreadyRecorded(EstateModel snapshot, RecordEnvelope existing, RecordWritten? revision)
        {
            if (selection is not null && !selection.Matches(snapshot, existing))
                return UnboundObservation(identity, release, revision, run?.RunId);
            string? recordedStatus = EstateModel.BodyString(existing, "status");
            return new ReleaseResponse(identity, "observed-success", $"{identity}: observed-success; release {request.Version} is already recorded as {recordedStatus} ({existing.Id}).",
                true, revision, ReleaseId: existing.Id, Run: run?.RunId, Url: release?.Url);
        }
    }

    /// <summary>
    /// The record formats a candidate records: those the release states in the manifest of the documentation set its draft carries,
    /// read through the provider and held to the hash its checksum file names; otherwise this runtime's own, and the evidence says
    /// which, and why.
    /// </summary>
    private static (ReleaseRecordFormat Formats, string Evidence, bool Stated) CandidateFormats(IReleaseProvider provider, string destination, string tag, string version, ReleaseObservation release, ReleaseProfile profile, string checksums)
    {
        ReleaseAsset? documentation = release.Assets
            .Where(a => a.Name != checksums && profile.Classify(a.Name, version).Role == "documentation")
            .OrderBy(a => a.Name, StringComparer.Ordinal).FirstOrDefault();
        string why;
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
                archive = provider.ReadAsset(destination, tag, documentation.Name);
            }
            catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException)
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
                return (stated, $"Record formats as the release states them in the manifest of its documentation set {documentation.Name} ({documentation.Hash}): {stated.Describe()}.", true);
            }
            else
            {
                why = $"{documentation.Name} {missing}";
            }
        }

        ReleaseRecordFormat own = ReleaseRecordFormat.ThisBuild;
        return (own, $"The draft states no record formats, since {why}; recorded are those of the Vericairn {EstateService.Version.Split('+')[0]} that observed it, {own.Describe()}, and a superseding revision corrects them if the release's differ.", false);
    }

    private ReleaseResponse ObservePublication(ReleaseObserveRequest request, string identity, string product, ReleaseObservation? release,
        string destination, string tag, IReleaseProvider provider, IReadOnlyDictionary<string, string> settings,
        RecordEnvelope operation, ReleaseDestinationBinding? selection)
    {
        EstateSession.CanonicalStamp stamp;
        EstateModel snapshot;
        RecordEnvelope? recorded;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (Retirement(model, product, request.Version) is { } retired)
                return RetiredRelease(identity, request.Version, retired, operation);
            recorded = RecordedRelease(model, product, request.Version);
            if (recorded is null)
                return ReleaseProblem(identity, "observed-success", "refused", $"Release {request.Version} was observed as built but no release record exists; observe it again after the operation is recorded, or record the candidate.");

            string? status = EstateModel.BodyString(recorded, "status");
            if (selection is not null && !selection.Matches(model, recorded))
            {
                if (release is { Draft: false, PublishedAt: not null } && !FlowPosition.HoldsReservedAct(model, request.By)
                    && UnboundPublicationReservation(model, operation, selection, release) is { } reserved)
                    return PublicationRefusal(request, identity, "observed-success", product, destination, provider.Provider, model, reserved);
                return UnboundObservation(identity, release);
            }

            if (status == "withdrawn")
                return new ReleaseResponse(identity, "withdrawn", $"Release {request.Version} is withdrawn. Observe its draft-deletion intent with --withdrawal; a withdrawal is never published by this observation.", true, ReleaseId: recorded.Id, Url: release?.Url);
            if (release is null || release.Draft || release.PublishedAt is null)
            {
                if (status == "published") return AlreadyPublished(recorded);
                string where = release?.Url ?? destination;
                string? publish = PublicationCommand(provider, destination, tag, recorded.Body);
                string unsupported = publish is null ? " " + UnsupportedPublication(recorded.Body) : string.Empty;
                return new ReleaseResponse(identity, status ?? "candidate", $"release {request.Version} is recorded as {status} and observed as {(release is null ? "absent" : "a draft")} at {where}; publication is the operator's manual step after accepting the candidate.{unsupported}", true, ReleaseId: recorded.Id, Publish: publish, Url: release?.Url);
            }

            if (status != "published")
                return RecordPublication(request, identity, product, release, destination, provider, operation, selection, model, recorded, status ?? "candidate");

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

            return ReobservePublication(request, identity, exact, release, recordAccess.SignsWithPresence(snapshot, request.By),
                snapshot, stamp, reservation, confirmed, () => provider.ObserveRelease(destination, tag, settings), selection);
        }

        ReleaseResponse AlreadyPublished(RecordEnvelope published) => new(identity, "published", $"release {request.Version} is published ({published.Id}); nothing to observe.", true, ReleaseId: published.Id, Url: release?.Url);

        ReleaseResponse ObservationConflict() =>
            ReleaseProblem(identity, "published", "conflict", "The estate changed during publication observation. Observe again.");
    }

    private ReleaseResponse RecordPublication(ReleaseObserveRequest request, string identity, string product, ReleaseObservation release,
        string destination, IReleaseProvider provider, RecordEnvelope operation, ReleaseDestinationBinding? selection, EstateModel model,
        RecordEnvelope recorded, string status)
    {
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

        var publication = new RecordEnvelope(recorded.Type, recorded.Id, recorded.At, recorded.By, recorded.Subject,
            recorded.Supersedes, publishedBody, recorded.DeclaredHash, recorded.ComputedHash, [], recorded.Format);
        if (PublicationReservation(model, publication, now()).Reservation is { } reserved && !FlowPosition.HoldsReservedAct(model, request.By))
            return PublicationRefusal(request, identity, status, product, destination, provider.Provider, model, reserved);

        if (recordAccess.SignsWithPresence(model, request.By))
            Presence.Expect([new PresenceSignature("release", request.Version, "records the release's observed publication")], "the publication is observed");
        string subject = selection is null ? $"product:{product}" : $"product:{recorded.Subject!.Id}" +
            (recorded.Subject.Hash is string hash ? $":{hash}" : string.Empty);
        WriteOutcome published = WriteRecord(new NewRecordRequest("release", request.By, publishedBody, subject, recorded.Id, Expected: recorded.ComputedHash),
            publicationObservation);
        return published.Ok
            ? new ReleaseResponse(identity, "published", $"release {request.Version} observed published at {release.PublishedAt}: {release.Url}", true, Release: published.Written, ReleaseId: recorded.Id, PublishedAt: release.PublishedAt, Url: release.Url)
            : ReleaseProblem(identity, status, published.Problem!);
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
        string? holder = FlowStops.RequestTo(model, reserved.Goal, reserved.Step.Step);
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
        ReleaseObservation release, bool withPresence, EstateModel model, EstateSession.CanonicalStamp stamp, ReservedPublication reservation,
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
            if (model.Manifest?.RecordFormat >= 3)
            {
                operations = operations.Where(operation => ReleaseDestinationBinding.FromOperation(operation) is { } destination
                    && (string.IsNullOrWhiteSpace(request.Product) || SameProduct(model, destination.Product, request.Product))
                    && (string.IsNullOrWhiteSpace(request.Provider) || destination.Provider == request.Provider.Trim())
                    && (string.IsNullOrWhiteSpace(request.Repository) || destination.Destination == request.Repository.Trim())).ToList();
            }
            if (!string.IsNullOrWhiteSpace(request.Provider) && !string.IsNullOrWhiteSpace(request.Repository))
            {
                string identity = ReleaseFlow.Identity(request.Provider.Trim(), request.Repository.Trim(), request.Version);
                RecordEnvelope? byIdentity = operations.FirstOrDefault(o => EstateModel.BodyString(o, "identity") == identity);
                return byIdentity is null ? (null, $"No operation is recorded under {identity}; a submission records the intent and dispatches the build.") : (byIdentity, null);
            }

            IEnumerable<RecordEnvelope> matching = operations;
            if (model.Manifest?.RecordFormat is not >= 3 && !string.IsNullOrWhiteSpace(request.Product))
            {
                matching = matching.Where(o => o.Body.GetProperty("target").TryGetProperty("product", out JsonElement p) && p.GetString() == request.Product);
            }

            if (model.Manifest?.RecordFormat is not >= 3 && !string.IsNullOrWhiteSpace(request.Provider))
            {
                matching = matching.Where(o => EstateModel.BodyString(o, "provider") == request.Provider);
            }

            if (model.Manifest?.RecordFormat is not >= 3 && !string.IsNullOrWhiteSpace(request.Repository))
            {
                matching = matching.Where(o => (EstateModel.BodyString(o, "identity") ?? string.Empty).EndsWith($":{request.Repository}:v{request.Version}", StringComparison.Ordinal));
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
        identity + ":exposure:" + model.Chain(operation)[0];

    private static RecordEnvelope? StoppedRelease(EstateModel model, RecordEnvelope current, string identity)
    {
        RecordEnvelope original = model.ById[model.Chain(current)[0]];
        if (OutwardExposure.IsStop(original)) return original;
        string stopIdentity = ReleaseStopIdentity(identity, model, current);
        return model.OfType("operation").FirstOrDefault(record => OutwardExposure.IsStop(record) && EstateModel.BodyString(record, "identity") == stopIdentity);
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
