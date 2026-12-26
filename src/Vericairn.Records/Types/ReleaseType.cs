// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>An identified release of a product: exact commit, artifacts by hash, evidence, compatibility and status.</summary>
public sealed class ReleaseType : IRecordType
{
    /// <summary>Release states: a candidate is recorded before any publication; published is recorded after the publication is observed; withdrawn keeps the identity.</summary>
    public static readonly ImmutableArray<string> Statuses = ["candidate", "published", "withdrawn"];

    /// <summary>Runtime identifiers an artifact may target.</summary>
    public static readonly ImmutableArray<string> Platforms = ["any", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64"];

    /// <summary>Keys a published revision may change relative to the candidate it supersedes; everything else must be identical.</summary>
    private static readonly string[] PublicationKeys = ["status", "publishedAt", "url"];

    /// <summary>
    /// True when <paramref name="latest"/> directly supersedes <paramref name="candidate"/> and keeps its contents apart from
    /// publication facts, as the two records alone show it. From record format 3 both name the same product record, and a candidate
    /// that pins its build operation is published by a revision that keeps the pin and adds the observation it hashes: the operation,
    /// the URL and the time. The check that takes the estate also follows product revisions and confirms that the operation counts and
    /// that the observation is retained.
    /// </summary>
    public static bool IsPublicationOf(RecordEnvelope candidate, RecordEnvelope latest) => IsPublication(null, candidate, latest);

    /// <summary>
    /// True when <paramref name="latest"/> directly supersedes <paramref name="candidate"/> and keeps its contents apart from
    /// publication facts, as <paramref name="model"/> judges it. From record format 3 both describe one product, across its revisions.
    /// A candidate that pins its build operation needs that exact counted operation, for the same product, version and destination, and
    /// the publication observation retained among the estate's objects.
    /// </summary>
    public static bool IsPublicationOf(EstateModel model, RecordEnvelope candidate, RecordEnvelope latest)
    {
        ArgumentNullException.ThrowIfNull(model);
        return IsPublication(model, candidate, latest);
    }

    private static bool IsPublication(EstateModel? model, RecordEnvelope candidate, RecordEnvelope latest)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(latest);
        if (candidate.Type != "release" || latest.Type != "release" || latest.Supersedes != candidate.Id || EstateModel.BodyString(latest, "status") != "published")
        {
            return false;
        }

        if (latest.Format >= 3 && (EstateModel.BodyString(candidate, "status") != "candidate"
            || candidate.Subject is not { Type: "product" } product || latest.Subject?.Type != "product"
            || !(model is null ? product.Id == latest.Subject.Id : PolicyRecords.ReleaseMatchesProduct(model, candidate, latest.Subject.Id))))
        {
            return false;
        }

        // A candidate that pins its build in the earlier form alone can have been published without an observation of its own.
        var build = ReleaseDestinationBinding.BuildEvidence(candidate);
        if (build.Length > 1 || ReleaseDestinationBinding.BuildEvidence(latest).Length > 1)
            return false;
        var publication = ReleaseDestinationBinding.PublicationEvidence(latest).Take(2).ToArray();
        bool bound = latest.Format >= 3 && (publication.Length > 0 || ReleaseDestinationBinding.PinsBuild(candidate) || ReleaseDestinationBinding.PinsBuild(latest));
        if (bound && (candidate.Subject != latest.Subject || build.Length != 1 || publication.Length != 1
            || !PublicationEvidenceMatches(model, candidate, latest, build[0], publication[0])))
        {
            return false;
        }

        bool FixedField(string name) => Array.IndexOf(PublicationKeys, name) < 0 && (!bound || name != "evidence");
        var left = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var right = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Text.Json.JsonProperty property in candidate.Body.EnumerateObject().Where(p => FixedField(p.Name)))
        {
            left[property.Name] = property.Value.GetRawText();
        }

        foreach (System.Text.Json.JsonProperty property in latest.Body.EnumerateObject().Where(p => FixedField(p.Name)))
        {
            right[property.Name] = property.Value.GetRawText();
        }

        return left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out string? value) && value == pair.Value);
    }

    private static bool PublicationEvidenceMatches(EstateModel? model, RecordEnvelope candidate, RecordEnvelope latest,
        System.Text.Json.JsonElement build, System.Text.Json.JsonElement publication)
    {
        string? url = EstateModel.BodyString(latest, "url"), at = EstateModel.BodyString(latest, "publishedAt");
        string operation = ReleaseDestinationBinding.OperationOf(build);
        if (url is null || at is null || PolicyRecords.Text(build, "hash") is not { } operationHash
            || PolicyRecords.Text(publication, "location") != ReleaseDestinationBinding.PublicationLocation + operation
            || PolicyRecords.Text(publication, "summary") != ReleaseDestinationBinding.PublicationSummary(url, at))
        {
            return false;
        }

        byte[] expected = ReleaseDestinationBinding.PublicationObservation(operation, operationHash, url, at);
        string hash = ContentHash.Sha256(expected);
        if (PolicyRecords.Text(publication, "hash") != hash) return false;

        // The estate alone shows that the pinned operation counts, what it built and that the observation is held.
        if (model is not null && (ReleaseDestinationBinding.Resolve(model, build) is not { } resolved
            || ReleaseDestinationBinding.FromOperation(resolved) is not { } binding || !binding.MatchesRelease(model, candidate)
            || !RetainedObservationMatches(model, hash, expected)))
        {
            return false;
        }

        var earlierEvidence = PolicyRecords.Items(PolicyRecords.Property(candidate.Body, "evidence")).ToArray();
        var latestEvidence = PolicyRecords.Items(PolicyRecords.Property(latest.Body, "evidence")).ToArray();
        return latestEvidence.Length == earlierEvidence.Length + 1 && PolicyRecords.Equal(latestEvidence[^1], publication)
            && earlierEvidence.Zip(latestEvidence, PolicyRecords.Equal).All(equal => equal);
    }

    private static bool RetainedObservationMatches(EstateModel model, string hash, byte[] expected)
    {
        try
        {
            return model.ObjectReader?.Invoke(hash) is { } retained && expected.AsSpan().SequenceEqual(retained);
        }
        catch (EstatePathRefusedException)
        {
            return false;
        }
    }

    private static IEnumerable<RecordEnvelope> OperatorAcceptances(EstateModel model, RecordEnvelope candidate) =>
        model.About(candidate.Id, "acceptance").Where(acceptance => acceptance.Subject?.Hash == candidate.ComputedHash
            && model.HasRoleAt(acceptance.By, Roles.Operator, acceptance));

    /// <summary>
    /// True when <paramref name="latest"/>, the latest revision of the release record <paramref name="earlier"/> is a revision of,
    /// withdraws that release. Whatever was said of an earlier revision (of a first candidate that was corrected and then withdrawn,
    /// for one) is answered by the withdrawal, and nothing is left to reconsider.
    /// </summary>
    public static bool IsWithdrawalOf(RecordEnvelope earlier, RecordEnvelope latest)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentNullException.ThrowIfNull(latest);
        return earlier.Type == "release" && latest.Type == "release" && latest.Id != earlier.Id && EstateModel.BodyString(latest, "status") == "withdrawn";
    }

    /// <inheritdoc />
    public string Name => "release";

    /// <inheritdoc />
    public string Summary => "An identified release of a product: version, exact commit, artifacts by hash and platform, software bill of materials, notices, evidence, record-format compatibility, signing state, limitations and status. A candidate precedes publication; a published revision supersedes it after the operator's acceptance and the observed publication.";

    /// <inheritdoc />
    public string? SubjectType => "product";

    /// <inheritdoc />
    public bool SubjectHashRequired => false;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("version", "semver", true, "Product version."),
        new("repository", "owner/name", true, "Source repository."),
        new("commit", "hex", true, "The exact commit built (40 hex digits)."),
        new("status", string.Join('|', Statuses), true, "candidate, published (needs the operator's acceptance of the candidate) or withdrawn."),
        new("artifacts", "object[]", true, "name, hash, bytes, platform; the distributable files. May be empty only for a candidate."),
        new("recordFormat", "object", true, "reads (integer[]) and writes (integer): which record formats this release handles."),
        new("sbom", "hash", false, "Hash of the software bill of materials artifact."),
        new("notices", "hash", false, "Hash of the third-party notices artifact."),
        new("evidence", "object[]", true, "summary, optional hash and location: test runs, qualification, cold starts."),
        new("qualified", "string[]", true, "Platforms whose qualification is recorded for this release; may be empty."),
        new("signing", "string", true, "For example 'unsigned developer build' until signing material exists."),
        new("limitations", "string[]", true, "Known limitations; may be empty."),
        new("publishedAt", FieldKinds.Timestamp, false, "When the publication was observed (published only)."),
        new("url", "string", false, "Where the published release is observed (published only)."),
        new("line", "string", false, "Release line: 1 to 40 lower-case letters, digits, dots or hyphens, beginning with a letter or digit; defaults to current.", 3),
        new("channel", "stable|lts|prerelease|nightly", false, "Publication channel; defaults to stable. A stable or lts line may carry prereleases of its next version.", 3),
        new("endOfSupport", FieldKinds.Timestamp, false, "RFC 3339 end of support; required only for lts, no earlier than publishedAt.", 3),
        new("backportOf", "object", false, "Exact {id, hash} of a current published release of this product in another line.", 3),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        body.Text("version", true, 100, Patterns.SemanticVersion, "a semantic version");
        body.Text("repository", true, 200, Patterns.GitHubRepository, "owner/name");
        body.Text("commit", true, 40, Patterns.Commit, "a 40-character lower-case hex commit id");
        string? status = body.Enum("status", true, Statuses);
        IReadOnlyList<BodyReader>? artifacts = body.NestedArray("artifacts", true, allowEmpty: true);
        foreach (BodyReader artifact in artifacts ?? [])
        {
            artifact.Text("name", true, 300);
            artifact.Hash("hash", true);
            artifact.Number("bytes", true, 0, 1L << 40);
            artifact.Enum("platform", true, Platforms);
            artifact.NoOtherKeys();
        }

        BodyReader? format = body.Nested("recordFormat", true);
        if (format is not null)
        {
            format.Number("writes", true, 1, 1000);
            if (format.Has("reads"))
            {
                format.Allow("reads");
                if (!format.Element.TryGetProperty("reads", out System.Text.Json.JsonElement reads) || reads.ValueKind != System.Text.Json.JsonValueKind.Array || !reads.EnumerateArray().All(r => r.ValueKind == System.Text.Json.JsonValueKind.Number) || reads.GetArrayLength() == 0)
                {
                    format.Error("body.type", "reads", "'reads' must be a non-empty array of integers.");
                }
            }
            else
            {
                format.Error("body.missing", "reads", "'reads' is required.");
            }

            format.NoOtherKeys();
        }

        body.Hash("sbom", false);
        body.Hash("notices", false);
        foreach (BodyReader evidence in body.NestedArray("evidence", true, allowEmpty: true) ?? [])
        {
            evidence.Text("summary", true, 2000);
            evidence.Hash("hash", false);
            evidence.Text("location", false, 500);
            evidence.NoOtherKeys();
        }

        body.StringArray("qualified", true, allowEmpty: true, maxItemLength: 50);
        body.Text("signing", true, 200);
        body.StringArray("limitations", true, allowEmpty: true, maxItemLength: 2000);
        string? publishedAt = body.Timestamp("publishedAt", status == "published");
        body.Text("url", status == "published", 500);
        ReleaseLines.ValidateRelease(context, publishedAt);
        // The operation and release can be stamped by different clocks. The counted operation and its exact hash establish the evidence.
        var buildPins = ReleaseDestinationBinding.BuildEvidence(context.Record);
        bool bindsBuild = ReleaseDestinationBinding.PinsBuild(context.Record);
        if (ReleaseDestinationBinding.BuildFormsDisagree(context.Record) || bindsBuild && (buildPins.Length > 1 || (buildPins.Length == 1
            && (ReleaseDestinationBinding.Resolve(context.Model, buildPins[0]) is not { } operation
                || ReleaseDestinationBinding.FromOperation(operation) is not { } binding
                || !binding.MatchesRelease(context.Model, context.Record)))))
        {
            context.BodyError("release.build-operation", "Pin the exact successful build operation of this product, version and destination.");
        }
        body.NoOtherKeys();
        if (context.Principal(context.Record.By) is null)
        {
            context.Error("release.author", $"Recording principal {context.Record.By} has no principal record.");
            return;
        }

        if (!context.HasRole(context.Record.By, Roles.Operator) && !context.HasScope(context.Record.By, Scopes.LocalEngineering))
        {
            context.Error("release.author", "Releases are recorded by the operator or under the 'local-engineering' scope.");
        }

        if (status != "candidate" && (artifacts is null || artifacts.Count == 0))
        {
            context.BodyError("release.artifacts", "A published or withdrawn release names its artifacts.");
        }

        bool publicationPin = ReleaseDestinationBinding.PublicationEvidence(context.Record).Any();
        if (publicationPin && status != "published")
            context.BodyError("release.publication-operation", "Publication evidence belongs on the published revision.");

        if (status == "published")
        {
            RecordEnvelope? candidate = context.Record.Supersedes is null ? null : context.Find(context.Record.Supersedes);
            if (candidate is null || candidate.Type != Name)
            {
                context.Error("release.candidate", "A published release supersedes the candidate record that was accepted.");
                return;
            }

            bool accepted = OperatorAcceptances(context.Model, candidate)
                .Any(acceptance => acceptance.Subject == candidate.Reference && context.Model.IsCurrentAt(acceptance, context.Record));
            if (!accepted)
            {
                bool stored = !context.CheckingBody && !context.Model.IsProposed(context.Record)
                    && context.Find(context.Record.Id)?.Reference == context.Record.Reference;
                if (stored && OperatorAcceptances(context.Model, candidate).FirstOrDefault() is { } formerAcceptance)
                {
                    accepted = true;
                    context.Findings.Info("release.acceptance-history", context.Location,
                        $"Stored publication keeps its admission through operator acceptance {formerAcceptance.Id} of the exact candidate. The publication falls outside the period when an operator acceptance of this candidate stood in record order.");
                }
                else if (stored)
                {
                    context.Error("release.unaccepted", "Publication follows the operator's acceptance of the exact candidate; none is recorded.");
                }
                else
                {
                    context.Error("release.unaccepted", "Publication requires an operator's acceptance of the exact candidate that stood when the publication was recorded.");
                }
            }

            if (accepted
                && (ReleaseDestinationBinding.PinsBuild(candidate) || bindsBuild || publicationPin || ReleaseDestinationBinding.BuildFormsDisagree(candidate))
                && !IsPublicationOf(context.Model, candidate, context.Record))
            {
                context.BodyError("release.build-operation", "Publication keeps the accepted candidate, its exact build operation and the retained publication observation.");
            }

            if (publishedAt is not null && string.CompareOrdinal(publishedAt, candidate.At) < 0)
            {
                context.Error("release.published-at", "A release cannot be published before its candidate was recorded.");
            }
        }

        if (context.Model.IsCurrent(context.Record))
        {
            string? version = EstateModel.BodyString(context.Record, "version");
            if (context.Model.Current(Name).Any(other => other.Id != context.Record.Id && PolicyRecords.ReleaseMatchesProduct(context.Model, other, context.Record.Subject?.Id) && EstateModel.BodyString(other, "version") == version))
            {
                context.Error("release.duplicate-version", $"Another current release of this product already has version {version}.");
            }
        }
    }
}
