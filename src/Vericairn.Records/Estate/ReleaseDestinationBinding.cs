// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>The product and version observed by one provider at its original destination.</summary>
internal sealed record ReleaseDestinationBinding(string Product, string Version, string Provider, string Destination)
{
    internal const string DispatchAction = "dispatch-release-workflow";
    internal const string EvidenceLocation = "release-build-operation:";
    // The checked release exit first named the same operation this way (CODE-179). It is read as the same pin and never written.
    internal const string EarlierEvidenceLocation = "operation:";
    internal const string PublicationLocation = "release-publication-operation:";

    internal static ReleaseDestinationBinding? FromOperation(RecordEnvelope operation)
    {
        if (operation.Type != "operation" || EstateModel.BodyString(operation, "action") != DispatchAction)
            return null;

        var target = PolicyRecords.Property(operation.Body, "target");
        string? product = PolicyRecords.Text(target, "product");
        string? version = PolicyRecords.Text(target, "version");
        string? provider = EstateModel.BodyString(operation, "provider");
        string? identity = EstateModel.BodyString(operation, "identity");
        if (product is null || version is null || provider is null || identity is null
            || (operation.Subject is { } subject && (subject.Type != "product" || subject.Id != product))
            || PolicyRecords.Property(target, "priorReleaseIntent").ValueKind != JsonValueKind.Undefined)
            return null;

        // The identity carries the original destination even when a provider uses its own settings names.
        string prefix = provider + ":";
        string suffix = ":v" + version;
        if (identity.Length <= prefix.Length + suffix.Length
            || !identity.StartsWith(prefix, StringComparison.Ordinal) || !identity.EndsWith(suffix, StringComparison.Ordinal))
            return null;

        return new(product, version, provider, identity[prefix.Length..^suffix.Length]);
    }

    internal bool MatchesRelease(EstateModel model, RecordEnvelope release) =>
        PolicyRecords.ReleaseMatchesProduct(model, release, Product)
        && EstateModel.BodyString(release, "version") == Version
        && EstateModel.BodyString(release, "repository") == Destination;

    internal bool Matches(EstateModel model, RecordEnvelope release)
    {
        if (!MatchesRelease(model, release)) return false;

        JsonElement[] pins = BuildEvidence(release);
        if (pins.Length > 0)
        {
            return pins.Length == 1 && Resolve(model, pins[0]) is { } operation && FromOperation(operation) is { } bound
                && bound.Provider == Provider && bound.MatchesRelease(model, release)
                && (EstateModel.BodyString(release, "status") != "published"
                    || (release.Supersedes is string prior && model.ById.GetValueOrDefault(prior) is { } candidate
                        && model.Counts(candidate) && ReleaseType.IsPublicationOf(model, candidate, release)));
        }

        // Older candidates name their destination but did not pin a provider. Prefer evidence already present at the
        // candidate. For a manually recorded candidate that preceded its build, use later evidence only if unambiguous.
        RecordEnvelope original = model.ById.GetValueOrDefault(model.Chain(release)[0]) ?? release;
        var builds = model.OfType("operation").Where(model.Counts)
            .Where(operation => EstateModel.BodyString(operation, "status") == "observed-success")
            .Select(operation => (operation.AtTime, Binding: FromOperation(operation)))
            .Where(build => build.Binding?.MatchesRelease(model, release) == true).ToArray();
        var earlier = builds.Where(build => build.AtTime <= original.AtTime).ToArray();
        return (earlier.Length == 0 ? builds : earlier).Select(build => build.Binding!.Provider)
            .Distinct(StringComparer.Ordinal).Take(2).SequenceEqual([Provider]);
    }

    /// <summary>
    /// The build operations a release's evidence pins, in either form. An operation named in both forms is one pin, so more than one pin
    /// means that the evidence disagrees or repeats itself, and every reader refuses it.
    /// </summary>
    internal static JsonElement[] BuildEvidence(RecordEnvelope release) => BuildEvidence(release.Body);

    internal static JsonElement[] BuildEvidence(JsonElement body)
    {
        JsonElement[] pins = [.. EvidenceAt(body, EvidenceLocation)];
        return [.. pins, .. EvidenceAt(body, EarlierEvidenceLocation).Where(earlier => !pins.Any(pin =>
            OperationOf(pin) == OperationOf(earlier) && PolicyRecords.Text(pin, "hash") == PolicyRecords.Text(earlier, "hash")))];
    }

    /// <summary>
    /// Whether the record rules judge a release's build pin. The earlier form alone was never judged by them, so an estate that holds it
    /// stays valid.
    /// </summary>
    internal static bool PinsBuild(RecordEnvelope release) => release.Format >= 3 && EvidenceAt(release, EvidenceLocation).Any();

    internal static bool BuildFormsDisagree(RecordEnvelope release) =>
        EvidenceAt(release, EvidenceLocation).Any() && EvidenceAt(release, EarlierEvidenceLocation).Any()
        && BuildEvidence(release).Length > 1;

    internal static IEnumerable<JsonElement> PublicationEvidence(RecordEnvelope release) =>
        release.Format < 3 ? [] : EvidenceAt(release, PublicationLocation);

    internal static string PublicationSummary(string url, string at) => $"Observed public at {url} on {at}.";

    internal static byte[] PublicationObservation(string operation, string operationHash, string url, string publishedAt) =>
        CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
        {
            operation = new { id = operation, hash = operationHash },
            url,
            publishedAt,
        }));

    private static IEnumerable<JsonElement> EvidenceAt(RecordEnvelope release, string locationPrefix) =>
        EvidenceAt(release.Body, locationPrefix);

    private static IEnumerable<JsonElement> EvidenceAt(JsonElement body, string locationPrefix) =>
        PolicyRecords.Items(PolicyRecords.Property(body, "evidence")).Where(evidence => At(evidence, locationPrefix));

    private static bool At(JsonElement evidence, string locationPrefix) =>
        PolicyRecords.Text(evidence, "location")?.StartsWith(locationPrefix, StringComparison.Ordinal) == true;

    /// <summary>The operation a build pin names, in either form.</summary>
    internal static string OperationOf(JsonElement evidence) => PolicyRecords.Text(evidence, "location")![
        (At(evidence, EvidenceLocation) ? EvidenceLocation : EarlierEvidenceLocation).Length..];

    internal static RecordEnvelope? Resolve(EstateModel model, JsonElement evidence) =>
        model.ById.GetValueOrDefault(OperationOf(evidence)) is { Type: "operation" } operation
            && model.Counts(operation) && PolicyRecords.Text(evidence, "hash") == operation.ComputedHash
            && EstateModel.BodyString(operation, "status") == "observed-success" ? operation : null;
}
