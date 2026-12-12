// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;

namespace Vericairn.Runtime.Service;

internal sealed partial class ReleaseCoordinationService
{
    private static void CheckBuild(EstateModel model, ReleaseSubmitRequest request, List<FindingDto> objections)
    {
        if (request.ClientBuild is null && model.Manifest?.RecordFormat < 3) return;
        string runtime = EstateService.Version;
        string? revision = runtime.Split('+').ElementAtOrDefault(1);
        if (request.ClientBuild != runtime || revision is null || !Patterns.Commit.IsMatch(revision))
            objections.Add(new("error", "release.client-build", "release-client", "The submitting client's full build identity is missing, unavailable or differs from the serving runtime."));
    }

    private void CheckSources(EstateModel model, ReleaseSubmitRequest request, string? commit, ProviderDescriptor provider, string destination,
        ReleasePolicyAssessment assessment, List<FindingDto> objections)
    {
        HashSet<string> releaseRepositories = ReleaseRepositories(model, provider, destination);
        if (model.Manifest?.RecordFormat >= 3 && releaseRepositories.Count == 0)
            objections.Add(new("error", "release.repository", "release-source", "No repository resource matches the effective release destination; its default branch head cannot be checked."));
        HashSet<string> reads = assessment.Basis.Repositories.Select(r => r.Identity).Concat(releaseRepositories).ToHashSet(StringComparer.Ordinal);
        foreach (var document in LivingDocuments.AtReleaseCommit(model, request.Product, commit, releaseRepositories))
            if (document.Repository is { } repository) reads.Add(repository);
        if (model.Manifest is not { } manifest) return;
        IReadOnlyDictionary<string, string> clones;
        try { clones = RepositoryClones.All(manifest.Estate); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            objections.Add(new("error", "release.clones", "release-source", "The clone registrations cannot be read."));
            return;
        }
        ISourceAdapter? source = Providers.Source("git");
        foreach (RecordEnvelope resource in model.Current("resource").Where(r => EstateModel.BodyString(r, "kind") == "repository"))
        {
            IReadOnlyList<string> chain = model.Chain(resource);
            if (!chain.Any(reads.Contains)) continue;
            bool release = chain.Any(releaseRepositories.Contains);
            string[] paths = chain.Where(clones.ContainsKey).Select(id => clones[id]).Distinct(StringComparer.Ordinal).ToArray();
            if (release && paths.Length == 0)
                objections.Add(new("error", "release.clone", resource.Id, "The release repository has no registered clone; its default branch head is unavailable."));
            foreach (string path in paths)
            {
                ReleaseSourceObservation? observed;
                try { observed = source?.InspectRelease(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { observed = null; }
                if (observed is null)
                {
                    objections.Add(new("error", "release.clone", resource.Id, "A registered source clone cannot be inspected by the installed source adapter."));
                    continue;
                }
                if (!observed.Clean) objections.Add(new("error", "release.clone-dirty", resource.Id, "A registered clone read by release admission has staged, modified or untracked files."));
                if (release && (commit is null || observed.DefaultHead is null || observed.DefaultHead != commit))
                    objections.Add(new("error", "release.default-head", resource.Id, "The requested commit does not equal the locally known default branch head, or that head is unavailable."));
            }
        }
    }

    // From 0.9.7 (FIX-208): every forty-digit commit id the release's documentation set names at the requested commit, in any of its
    // files, must be reached by a remote-tracking branch or a tag of the release repository's registered clone, read without fetching:
    // the release workflow compares the set where only the pushed history exists. An id written in plain text that the release clone
    // does not hold passes when the estate's own repository or another registered clone, whose origin names a different hosted
    // repository, publishes it, such as an estate commit the notes quote from a record; those are read only for such ids. A commit the
    // release clone holds is judged by the release clone alone. A product without a set at docs/releases/<version> has nothing
    // judged; a set that exists and cannot be read completely, such as from a shallow clone, is an objection, and a clone the adapter
    // cannot read at all, such as one whose object files are hard-linked with another clone, is already refused by the source check.
    private void CheckDocumentationCommits(EstateModel model, ReleaseSubmitRequest request, string? commit, ProviderDescriptor provider, string destination,
        List<FindingDto> objections)
    {
        if (commit is null || !Patterns.Commit.IsMatch(commit) || !DocumentationCommits.IsSetVersion(request.Version ?? "") || model.Manifest is not { } manifest) return;
        HashSet<string> releaseRepositories = ReleaseRepositories(model, provider, destination);
        ISourceAdapter? source = Providers.Source("git");
        if (releaseRepositories.Count == 0 || source is null) return;
        IReadOnlyDictionary<string, string> clones;
        try { clones = RepositoryClones.All(manifest.Estate); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return; }
        string set = "docs/releases/" + request.Version;
        const string Code = "release.documentation-commit";
        foreach (string path in releaseRepositories.Where(clones.ContainsKey).Select(id => clones[id]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            IReadOnlyList<SourceFile>? files;
            try { files = source.ReadTreeAtCommit(path, commit, [set]); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { files = null; }
            if (files is null)
            {
                byte[]? present;
                try { present = source.FileAtCommit(path, commit, set + "/manifest.json"); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { present = null; }
                if (present is not null)
                    objections.Add(new("error", Code, set, "The documentation set at the requested commit could not be read completely from the registered clone, such as a shallow clone, so the commit ids it names cannot be judged."));
                continue;
            }

            IReadOnlyList<DocumentationCommits.Occurrence> found = DocumentationCommits.Find(files
                .Where(f => f.Path.StartsWith(set + "/", StringComparison.Ordinal)).Select(f => (f.Path[(set.Length + 1)..], f.Bytes)));
            if (found.Count == 0) continue;
            CommitPublications? publications;
            string? reason = null;
            try { publications = source.Publications(path, [.. found.Select(o => o.Commit).Distinct(StringComparer.Ordinal)]); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException)
            {
                publications = null;
                reason = error is ProviderRefusedException ? " " + error.Message : null;
            }

            if (publications is null)
            {
                objections.Add(new("error", Code, set, "Whether a remote-tracking branch or tag of the registered clone reaches each commit id the documentation set names could not be read." + reason));
                continue;
            }

            var others = new List<CommitPublications>();
            string[] unresolved = DocumentationCommits.Unresolved(found, publications);
            HashSet<string> release = [.. releaseRepositories.Where(clones.ContainsKey).Select(id => clones[id])];
            foreach (string other in unresolved.Length == 0 ? [] : new[] { model.Root }.Concat(clones.Values.Order(StringComparer.Ordinal)).Where(p => !release.Contains(p)).Distinct(StringComparer.Ordinal))
            {
                try { if (source.Publications(other, unresolved) is { } read && DocumentationCommits.Speaks(read, publications)) others.Add(read); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException) { }
                if (unresolved.All(id => others.Any(o => o.Commits.TryGetValue(id, out CommitPublication held) && held == CommitPublication.Published))) break;
            }

            objections.AddRange(DocumentationCommits.Judge(found, publications, Code, "the registered clone", set + "/", "error", others,
                othersName: "the estate's and the other registered clones",
                hint: "another repository's commit passes when a link names that repository, or when the estate's repository or another registered clone publishes it"));
        }
    }

    private static ReleaseObjection Objection(FindingDto finding)
    {
        int next = finding.Message.IndexOf(" Next: ", StringComparison.Ordinal);
        string action = next >= 0 ? finding.Message[(next + 7)..] : finding.Code switch
        {
            "release.client-build" => "Use a client from the same exact build as the serving runtime; compare their full informational versions and check again.",
            "release.default-head" => "Refresh and verify the registered clone's origin default branch separately, then supply that exact commit and check again. The check never fetches.",
            "release.clone-dirty" => "Commit, stash or remove the changes in every registered clone read by the gate, then check again.",
            "release.clone" or "release.clones" or "release.repository" => "Register a readable clone of the destination repository resource and install its source adapter, then check again.",
            "release.documentation-commit" => "Name in the documentation set only commits a remote-tracking branch or tag of the registered clone reaches: generate its references from a pushed commit, revise any file that names another, commit and push, fetch the clone with its full history, then check again. The check never fetches.",
            "release.basis-size" => "Reduce what the basis names, the repositories and files it reads and the records it covers, to fit a basis's bound, then check again.",
            "release.basis-file-size" => "Reduce the retained source selection to fit each object within the estate's object limit, then check again.",
            "release.basis-retained" => "Reduce the files the basis reads from working trees, the estate's own documents and any selected repository read without an exact commit, then check again.",
            "release.signature" => "Admit and make available a signing device for the submitting principal before submission. The check itself never signs or requests presence.",
            "signature.before-admission" or "signature.revoked" or "signature.unadmitted" => "Verify the authoring clock and use a device admitted at the proposed record's time, then check again.",
            "signature.recovery-scope" => "Use an admitted ordinary signing device for submission; a recovery device cannot sign release records.",
            "layout.size" => "Reduce the proposed record or reported file to fit the estate's file limit, then check again.",
            "release.device" => "Reconnect with an admitted device for the submitting principal and the required connection profile, then check again.",
            "batch.unreadable" or "batch.outputs-incomplete" => "Inspect vericairn reconcile and recover the original batch and generated outputs before checking again; do not repeat its record writes.",
            "document.release-hold" or "release.companions" => "Resolve every listed document comparison or trigger and obtain its required review at the exact revision, then check again.",
            "release.expected" or "release.product" => "Reload the current product revision and supply its exact id and hash, then check again.",
            "release.commit" => "Supply the exact lower-case forty-digit release commit and check again.",
            "release.identity" => "Observe and reconcile the original release identity before retrying; use a new version for an already built release.",
            "release.author" or "release.principal" => "Choose an existing principal with current release authority and check again.",
            "release.security-reports" => "Ask the operator to read the security reports with vericairn security-reports poll and triage each one it names, then check again.",
            "release.security-reports-unavailable" => "Let the declared reader complete: log gh in as an administrator of the repository, or wait for the network or the rate allowance, then run vericairn security-reports poll and check again. Releasing without the reader takes the operator's new product revision without the securityReports declaration.",
            "release.setup" or "release.setting" => "Supply the declared release provider and all required destination settings, then check again.",
            _ => "Resolve the reported finding at its named subject, then run the submission check again.",
        };
        return new(finding.Code, finding.Location, finding.Message, action);
    }
}
