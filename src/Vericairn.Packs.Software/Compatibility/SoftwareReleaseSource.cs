// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software.Compatibility;

internal sealed class SoftwareReleaseSource(ProviderRegistry providers)
{
    // The effective provider's repository location declaration selects the Software pack source policy.
    internal ReleaseSourcePolicy? For(ProviderDescriptor provider) =>
        provider.ServedLocations.Contains("github", StringComparer.Ordinal) ? new(ReleaseRepositories, ReadExposure, Check) : null;

    private void Check(EstateModel model, ReleaseSubmitRequest request, string? commit, ProviderDescriptor provider,
        string destination, ReleasePolicyAssessment assessment, List<FindingDto> objections)
    {
        CheckSources(model, request, commit, provider, destination, assessment, objections);
        CheckDocumentationCommits(model, request, commit, provider, destination, objections);
    }

    // Match the effective build destination, including request overrides, through the provider's resource location keys.
    // Every revision of a matching resource denotes the same repository, including an older declaration or clone registration.
    internal static IReadOnlySet<string> ReleaseRepositories(EstateModel model, ProviderDescriptor provider, string destination) =>
        model.Current("resource").Where(r => EstateModel.BodyString(r, "kind") == "repository" &&
            r.Body.TryGetProperty("location", out JsonElement location) && location.ValueKind == JsonValueKind.Object &&
            provider.ServedLocations.Any(key => location.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String &&
                string.Equals(value.GetString(), destination, key == "github" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            .SelectMany(model.Chain).ToHashSet(StringComparer.Ordinal);

    private OutwardEffectInputs? ReadExposure(EstateModel model, string home, string estate, ProviderDescriptor provider, string destination, string? commit, string version)
    {
        if (commit is null || !Patterns.Commit.IsMatch(commit)) return null;
        IReadOnlySet<string> repositories = ReleaseRepositories(model, provider, destination);
        IWorkspaceProvider? source = providers.Workspace("git");
        if (repositories.Count == 0 && (source is null || model.Manifest?.RecordFormat < 3)) return null;
        RecordEnvelope[] matched = [.. model.Current("resource").Where(r => repositories.Contains(r.Id))];
        RecordEnvelope? repository = matched.FirstOrDefault();
        var clones = new List<(RecordEnvelope Repository, string Path)>();
        try
        {
            var view = RepositoryView.For(model, providers, estate);
            foreach (RecordEnvelope candidate in matched)
                if (view.Clone(candidate.Id) is string path) clones.Add((candidate, path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Admission already diagnoses unreadable clone registrations; the exposure inventory remains unknown.
            clones.Clear();
        }

        (RecordEnvelope? Repository, string? Clone, WorkspaceHistory? History) At(string head)
        {
            if (source is not null)
                foreach ((RecordEnvelope candidate, string path) in clones)
                {
                    WorkspaceHistory history = source.CheckCommitHistory(path, head);
                    if (history.Problem is null && history.Head == head && RepositoryCommitCoverage.MatchesRepository(candidate, history))
                        return (candidate, path, history);
                }
            return (repository, clones.Count == 0 ? null : clones[0].Path, null);
        }

        var verified = At(commit);
        string? clone = verified.Clone;
        ReleaseNoteExposure.Source? notes = clone is null ? null : ReleaseNoteExposure.ReadCommitted(home, estate,
            providers.Source("git"), clone, commit, $"docs/releases/{version}/release-notes.md");
        // The workflow runs against this exact tree, including the files and documentation from which it builds the draft.
        return new()
        {
            Repository = verified.Repository,
            RepositoryAliases = matched,
            Commits = [commit],
            History = verified.History,
            HistoryOf = head => At(head).History,
            Notes = notes is null ? [] : [notes],
        };
    }

    private void CheckSources(EstateModel model, ReleaseSubmitRequest request, string? commit, ProviderDescriptor provider, string destination,
        ReleasePolicyAssessment assessment, List<FindingDto> objections)
    {
        IReadOnlySet<string> releaseRepositories = ReleaseRepositories(model, provider, destination);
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
        ISourceAdapter? source = providers.Source("git");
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
        IReadOnlySet<string> releaseRepositories = ReleaseRepositories(model, provider, destination);
        ISourceAdapter? source = providers.Source("git");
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

}
