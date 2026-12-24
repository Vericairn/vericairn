// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Packs.Software;

internal static class SoftwareRepositoryPublication
{
    private const string ScanAndRevise = "Run vericairn changes scan --history and revise its resource to public after a passing scan.";
    private const string DeclaredAddressRemedy = "Check that the declared provider is installed and record the location field it serves. "
        + "For a GitHub declaration, set location.github to the repository's owner/name. Then update the product declaration "
        + "to point to the revised resource and register its clone. " + ScanAndRevise;

    private static readonly RepositoryHistoryPolicy History = new(
        "The scan excludes objects unreachable from advertised refs, pull-request, issue and discussion text, release assets, Actions logs and artifacts, and the wiki. "
        + "It does not read the repositories that submodules point to, the contents of compressed archives, or files kept in large-file storage. Review these gaps before changing the repository's visibility.",
        HistoryTextFindings);

    private static readonly RecordWriteRequirement HistoryScanWrite = new(
        EstateService.IsHistoryScanWrite,
        new("change.history-scan", "Record a repository history scan with vericairn changes scan --history.", []),
        new("change.history-scan", "A history scan requires an admitted signing device held by this runtime.", []));

    private static readonly RecordWriteRequirement CheckedPushReceiptWrite = new(
        EstateService.IsCheckedPushReceiptWrite,
        new("change.history-scan", "Only checked dispatch can record the first push's whole-history receipt.", []),
        new("change.history-scan", "The first checked push requires an admitted signing device held by this runtime.", []));

    private static readonly RecordWriteJudgment PublicationWrite = new(RepositoryPublication.HostWriteContract,
        record => record.Type is "resource" or "operator-request" or "operator-request-close", JudgePublication);

    internal static void Register(ProviderRegistry registry) =>
        registry.RegisterRepositoryHistory(History, HistoryScanWrite, CheckedPushReceiptWrite, PublicationWrite);

    private static Problem? JudgePublication(EstateService runtime, EstateModel current, EstateModel proposed, RecordEnvelope record)
    {
        if (RepositoryPublication.IsPublicRegistration(record))
            return JudgePublicRegistration(runtime, current, record);

        if (RepositoryPublication.IsRequest(record) && record.Supersedes is null)
        {
            if (!current.ById.TryGetValue(record.Subject!.Id, out RecordEnvelope? requested) || !current.IsCurrent(requested)
                || PublicationDestination(runtime, current, requested) is not { } intended
                || intended.Name != EstateModel.BodyString(record, "destination"))
                return new("operator-request.repository-publication",
                    "Request publication of the current repository resource at its declared host destination.", []);
            if (VisibilityReader(intended) is null)
                return new("operator-request.repository-publication",
                    "No installed provider can confirm publication on this host. Run vericairn changes scan --history for the repository, then revise its resource to public.", []);
        }

        if (RepositoryPublication.PreviousToPublic(proposed, record) is { } previous
            && JudgePublicRevision(runtime, current, proposed, previous, record) is { } denied)
            return denied;

        if (EstateModel.BodyString(record, "outcome") == "done" && RepositoryPublication.RequestForClose(current, record) is { } request)
        {
            RecordEnvelope? resource = RepositoryPublication.PublicResource(proposed, request);
            if (resource is null || !current.ById.ContainsKey(resource.Id) || !current.IsCurrent(resource)
                || !record.Body.TryGetProperty(RepositoryPublication.ProofField, out JsonElement proof)
                || Text(proof, "repository") != resource.Id || Text(proof, "repositoryHash") != resource.ComputedHash
                || PublicationDestination(runtime, current, resource) is not { } destination
                || destination.Name != EstateModel.BodyString(request, "destination")
                || destination.Provider is not { } provider
                || ChangeVisibility.Observe(provider, destination.Name, recordedPublic: true).Host != RepositoryVisibility.Public)
            {
                return new("change.visibility-mismatch",
                    "Keep the request open until the repository is recorded public and its provider confirms public visibility at the requested destination.", []);
            }
        }

        return null;
    }

    private static Problem? JudgePublicRevision(EstateService runtime, EstateModel current, EstateModel proposed,
        RecordEnvelope previous, RecordEnvelope revision)
    {
        if (!current.ById.ContainsKey(previous.Id) || !current.IsCurrent(previous)) return Unscanned();

        bool wasPublic = EstateModel.BodyString(previous, "kind") == "repository"
            && EstateModel.BodyString(previous, "visibility") == "public";
        if (PublicationDestination(runtime, proposed, revision) is not { } destination)
            return !wasPublic && HasGitHubAddressWithoutName(previous) ? Unscanned(DeclaredAddressRemedy) : Unscanned();

        EstateService.HistoryDestination? before = PublicationDestination(runtime, current, previous);
        if (before is not null && SameDestination(runtime.Providers, before, destination))
        {
            if (wasPublic) return null;
            if (runtime.MatchingPublicationHistoryReceipt(current, previous, before with { Remote = destination.Remote }) is null)
                return Unscanned();
        }
        else
        {
            if (!wasPublic)
                return before is null && HasGitHubAddressWithoutName(previous) ? Unscanned(DeclaredAddressRemedy) : Unscanned();
            // A proposed revision is not available to scan. Use the receipt of a registered resource at the new destination.
            if (runtime.MatchingRepointHistoryReceipt(current, RepointScanSources(runtime, current, destination), destination.Remote) is null)
                return Unscanned("Run changes scan --history with the resource ID registered for the new destination before moving this public repository.");
        }

        if (VisibilityReader(destination) is { } provider
            && ChangeVisibility.Observe(provider, destination.Name, recordedPublic: true).Host == RepositoryVisibility.Unavailable)
            return new(ChangeVisibility.UnavailableCode,
                "The provider could not read the repository host's visibility. Check the provider's sign-in and try the resource revision again.", []);
        return null;

        static Problem Unscanned(string remedy =
            "Run changes scan --history for this repository before recording public visibility.") => new("change.public-unscanned",
            "The repository needs a passing signed history scan of its current advertised refs. " + remedy, []);
    }

    private static IEnumerable<(RecordEnvelope Repository, EstateService.HistoryDestination Destination)> RepointScanSources(
        EstateService runtime, EstateModel model, EstateService.HistoryDestination destination)
    {
        foreach (RecordEnvelope resource in model.Current("resource"))
        {
            if (EstateModel.BodyString(resource, "kind") == "repository"
                && PublicationDestination(runtime, model, resource) is { } source
                && SameDestination(runtime.Providers, source, destination))
                yield return (resource, source);
        }
    }

    private static bool SameDestination(ProviderRegistry providers, EstateService.HistoryDestination first,
        EstateService.HistoryDestination second) => first.ProviderId == second.ProviderId
        && (first.Name == second.Name && first.Remote == second.Remote
            || providers.GuardDestination(first.ProviderId)?.MatchGuardAddress(first.Remote, second.Remote) is not null);

    private static IPullRequestProvider? VisibilityReader(EstateService.HistoryDestination destination) =>
        destination.Provider is { } provider && provider.Descriptor.Operations.Contains("observe-visibility", StringComparer.Ordinal)
            ? provider : null;

    private static EstateService.HistoryDestination? PublicationDestination(EstateService runtime, EstateModel model,
        RecordEnvelope repository)
    {
        try { return runtime.RepositoryHistoryDestination(model, repository); }
        catch (ProviderRefusedException) { return null; }
    }

    private static Problem? JudgePublicRegistration(EstateService runtime, EstateModel model, RecordEnvelope repository)
    {
        const string registerPrivate = " Register the repository as private, run vericairn changes scan --history, and revise its resource to public after a passing scan.";
        EstateService.HistoryDestination destination;
        try { destination = runtime.RepositoryHistoryDestination(model, repository); }
        catch (ProviderRefusedException)
        {
            string remedy = RecordedLocations.HoldsOnlyRootCommit(RepositoryLocation(repository))
                ? " Register the repository as private with its HTTPS address or GitHub repository name, and register its clone. " + ScanAndRevise
                : registerPrivate;
            return new(ChangeVisibility.UnavailableCode,
                "No installed provider could identify and read the repository host's visibility." + remedy, []);
        }

        if (VisibilityReader(destination) is not { } provider)
            return new(ChangeVisibility.UnavailableCode,
                "No installed provider can read the repository host's visibility." + registerPrivate, []);

        RepositoryVisibility observed = ChangeVisibility.Observe(provider, destination.Name, recordedPublic: true).Host;
        if (NonpublicRecordProblem(runtime, model, repository, destination) is { } conflict) return conflict;

        return observed switch
        {
            RepositoryVisibility.Public => null,
            RepositoryVisibility.Private => NotPublic("private"),
            RepositoryVisibility.Internal => NotPublic("internal"),
            _ => new(ChangeVisibility.UnavailableCode,
                "The provider could not read the repository host's visibility. Check the provider's sign-in and try again. Register the repository as private if the read remains unavailable.", []),
        };

        static Problem NotPublic(string visibility) => new(ChangeVisibility.MismatchCode,
            $"The host reports {visibility} visibility. Register the repository as private, then scan its history before revising it to public.", []);
    }

    // A shared field refuses a registration whatever the private record's provider can resolve. Only a revision, with its own
    // destination and scan, makes that record public.
    private static Problem? NonpublicRecordProblem(EstateService runtime, EstateModel model, RecordEnvelope registration,
        EstateService.HistoryDestination destination)
    {
        IReadOnlyList<IGuardDestinationProvider> providers = runtime.Providers.GuardDestinationProviders;
        JsonElement proposed = RepositoryLocation(registration);
        foreach (RecordEnvelope resource in model.Current("resource"))
        {
            // A service, storage or account at the address is no repository. It has no history to scan and no visibility to agree with.
            if (EstateModel.BodyString(resource, "kind") != "repository" || EstateModel.BodyString(resource, "visibility") == "public")
                continue;
            JsonElement location = RepositoryLocation(resource);
            if (RecordedLocations.Matches(providers, location, proposed) is not [{ } match, ..]) continue;

            if (RecordedLocations.HoldsOnlyRootCommit(location))
                return Refused("is recorded as nonpublic and holds only a root commit, which this registration shares. "
                    + "A fork has the root commit of its source, so the records do not show whether both are the same repository. "
                    + "Write that resource's own HTTPS address or GitHub repository name into its location, then register this repository again.");
            if (!NamesDestination(location))
                return Refused($"is recorded as nonpublic, and its location.{match.First} matches location.{match.Second} of this registration. "
                    + "The two records name different repositories. Check which record is wrong and correct its location. "
                    + $"Only if both are the same repository, write this registration's location into resource {resource.Id}, register its clone, "
                    + "run vericairn changes scan --history and revise that resource to public after a passing scan.");
            // A public record says that each place it names is public. A field left behind is corrected before that.
            string? other = RecordedLocations.Places(location).FirstOrDefault(place => !NamesDestination(place.Location)).Name;
            return Refused("already records this destination as nonpublic. "
                + (other is null ? "" : $"Its location.{other} is not this destination. Correct that field if it names another repository. ")
                + (PublicationDestination(runtime, model, resource) is null
                    ? DeclaredAddressRemedy : "Scan its history and revise that resource to public."));

            Problem Refused(string reason) => new(ChangeVisibility.MismatchCode, $"Resource {resource.Id} {reason}", []);
        }
        return null;

        // The refusal advises a scan only when the private record's own location is the repository that the person registers.
        bool NamesDestination(JsonElement location) => runtime.Providers.GuardDestination(destination.ProviderId) is { } provider
            && provider.Resolve(location) is { } own && provider.MatchGuardAddress(own.Address, destination.Remote) is not null;
    }

    private static JsonElement RepositoryLocation(RecordEnvelope repository) =>
        repository.Body.TryGetProperty("location", out JsonElement location) ? location : default;

    private static bool HasGitHubAddressWithoutName(RecordEnvelope repository)
    {
        JsonElement location = RepositoryLocation(repository);
        return Text(location, "github") is null && Text(location, "url") is { } address
            && GitHubGuardDestination.RepositoryName(address) is not null;
    }

    private static List<HistoryScanFinding> HistoryTextFindings(EstateModel model, RepositoryHistoryScan scan)
    {
        // Publication checks every blocked term and the active holds' keys, without the push trailer exemptions.
        string[] terms = [.. CommitMessages.In(model, DateTimeOffset.UtcNow).Lists.SelectMany(list => list.Terms)];
        IReadOnlyList<DisclosureHolds.Hold> holds = [.. DisclosureHolds.Active(model).Select(hold => hold with { Phrases = [] })];
        if (terms.Length == 0 && holds.Count == 0) return [];

        var findings = new List<HistoryScanFinding>();
        IEnumerable<HistoryScanText> sources = scan.Commits.Select(commit => new HistoryScanText(commit.Commit, "message", commit.Message))
            .Concat(scan.PolicyText);
        foreach (HistoryScanText source in sources)
        {
            if (DisclosureHolds.Disclosed(holds, source.Text) is not null)
                findings.Add(new(source.ObjectId, source.Kind, "disclosure-hold"));
            if (terms.Length > 0 && CommitMessages.HoldsBlockedTerm(source.Text, terms))
                findings.Add(new(source.ObjectId, source.Kind, CommitMessages.Term));
        }
        return findings;
    }

    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement text)
        && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}
