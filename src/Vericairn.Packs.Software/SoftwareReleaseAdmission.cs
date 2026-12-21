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
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed class SoftwareReleaseAdmission : IReleaseAdmissionCheck
{
    private const string Code = "release.documentation-commit";

    public string? NextAction(string code) => code switch
    {
        "release.commit" => "Supply the exact lower-case forty-digit release commit and check again.",
        "release.default-head" => "Refresh and verify the registered clone's origin default branch separately, then supply that exact commit and check again. The check never fetches.",
        "release.clone-dirty" => "Commit, stash or remove the changes in every registered clone read by the gate, then check again.",
        "release.clone" or "release.clones" or "release.repository" => "Register a readable clone of the destination repository resource and install its source adapter, then check again.",
        Code => "Name in the documentation set only commits a remote-tracking branch or tag of the registered clone reaches: generate its references from a pushed commit, revise any file that names another, commit and push, fetch the clone with its full history, then check again. The check never fetches.",
        _ => null,
    };

    public string? PreparedRevision(string? requested, IReadOnlyDictionary<string, string> settings) =>
        requested ?? (settings.TryGetValue("ref", out string? exactRef) && Patterns.Commit.IsMatch(exactRef) ? exactRef : null);

    public IReadOnlyList<FindingDto> Evaluate(EstateModel model, string version, string? revision, IReadOnlySet<string> releaseSources,
        IReadOnlySet<string> readSources, ProviderRegistry providers)
    {
        var objections = new List<FindingDto>();
        if (revision is not null && !Patterns.Commit.IsMatch(revision) || model.Manifest?.RecordFormat >= 3 && revision is null)
            objections.Add(new("error", "release.commit", "release", "Supply the prepared exact lower-case forty-digit commit; a branch name or preview verdict cannot authorize a release."));
        if (model.Manifest?.RecordFormat >= 3 && releaseSources.Count == 0)
            objections.Add(new("error", "release.repository", "release-source", "No repository resource matches the effective release destination; its default branch head cannot be checked."));
        if (model.Manifest is not { } manifest) return objections;
        IReadOnlyDictionary<string, string> clones;
        try { clones = RepositoryClones.All(manifest.Estate); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            objections.Add(new("error", "release.clones", "release-source", "The clone registrations cannot be read."));
            return objections;
        }

        ISourceAdapter? source = providers.Source("git");
        CheckSources(model, revision, releaseSources, readSources, source, clones, objections);
        if (revision is not null && Patterns.Commit.IsMatch(revision) && DocumentationCommits.IsSetVersion(version) && source is not null)
            CheckDocumentation(model, version, revision, releaseSources, source, clones, objections);
        return objections;
    }

    // From 0.9.7 (FIX-208): every forty-digit commit id the release's documentation set names at the requested commit, in any of its
    // files, must be reached by a remote-tracking branch or a tag of the release repository's registered clone, read without fetching:
    // the release workflow compares the set where only the pushed history exists. An id written in plain text that the release clone
    // does not hold passes when the estate's own repository or another registered clone, whose origin names a different hosted
    // repository, publishes it, such as an estate commit the notes quote from a record; those are read only for such ids. A commit the
    // release clone holds is judged by the release clone alone, as is the decoded manifest build pin. A product without a set at
    // docs/releases/<version> has nothing judged. A set that exists and cannot be read completely, such as from a shallow clone,
    // is an objection. The source check also refuses clones the adapter cannot inspect, such as one with hard-linked object files.
    private static void CheckDocumentation(EstateModel model, string version, string commit, IReadOnlySet<string> releaseRepositories,
        ISourceAdapter source, IReadOnlyDictionary<string, string> clones, List<FindingDto> objections)
    {
        string set = "docs/releases/" + version;
        string[] releaseClones = [.. releaseRepositories.Where(clones.ContainsKey).Select(id => clones[id]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        foreach (string path in releaseClones)
        {
            IReadOnlyList<SourceFile>? files;
            try
            {
                files = source is IPreservedSourceTree complete ? complete.ReadPreservedTreeAtCommit(path, commit, [set])
                    : source.ReadTreeAtCommit(path, commit, [set]);
            }
            catch (ProviderRefusedException error)
            {
                objections.Add(new("error", Code, set, "The documentation set could not be read completely. " + error.Message));
                continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { files = null; }
            if (files is null)
            {
                if (source is IPreservedSourceTree || HasManifest(path))
                    objections.Add(new("error", Code, set, "The documentation set at the requested commit could not be read completely from the registered clone, so the commit ids it names cannot be judged."));
                continue;
            }

            var scan = DocumentationCommits.Scan(files.Where(f => f.Path.StartsWith(set + "/", StringComparison.Ordinal))
                .Select(f => (f.Path[(set.Length + 1)..], f.Bytes)));
            objections.AddRange(DocumentationCommits.Unjudgeable(scan, Code, set + "/", "error"));
            if (scan.Ids.Length == 0) continue;
            CommitPublications? publications;
            string? reason = null;
            try { publications = source.Publications(path, scan.Ids); }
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
            string[] unresolved = DocumentationCommits.Unresolved(scan.References, publications);
            foreach (string other in unresolved.Length == 0 ? [] : new[] { model.Root }.Concat(clones.Values.Order(StringComparer.Ordinal))
                .Where(p => !releaseClones.Contains(p, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
            {
                try { if (source.Publications(other, unresolved) is { } read && DocumentationCommits.Speaks(read, publications)) others.Add(read); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException) { }
                if (unresolved.All(id => others.Any(o => DocumentationCommits.Publication(o, id) == CommitPublication.Published))) break;
            }

            objections.AddRange(DocumentationCommits.Judge(scan, publications, Code, "the registered clone", set + "/", "error", others,
                othersName: "the estate's and the other registered clones",
                hint: "another repository's commit passes when a link names that repository, or when the estate's repository or another registered clone publishes it"));
        }

        bool HasManifest(string path)
        {
            try { return source.FileAtCommit(path, commit, set + "/manifest.json") is not null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException)
            {
                return false;
            }
        }
    }

    private static void CheckSources(EstateModel model, string? commit, IReadOnlySet<string> releaseRepositories,
        IReadOnlySet<string> reads, ISourceAdapter? source, IReadOnlyDictionary<string, string> clones, List<FindingDto> objections)
    {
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
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException) { observed = null; }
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

    public OutwardEffectInputs? EffectInputs(EstateModel model, EstateSession session, string version, string? revision,
        IReadOnlySet<string> releaseSources, ProviderRegistry providers)
    {
        if (revision is null || !Patterns.Commit.IsMatch(revision)) return null;
        IWorkspaceProvider? source = providers.Workspace("git");
        if (releaseSources.Count == 0 && (source is null || model.Manifest?.RecordFormat < 3)) return null;
        RecordEnvelope[] matched = [.. model.Current("resource").Where(r => releaseSources.Contains(r.Id))];
        RecordEnvelope? repository = matched.FirstOrDefault();
        var clones = new List<(RecordEnvelope Repository, string Path)>();
        try
        {
            var view = RepositoryView.For(model, providers, session.Manifest.Estate);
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

        var verified = At(revision);
        string? clone = verified.Clone;
        ReleaseNoteExposure.Source? notes = clone is null ? null : ReleaseNoteExposure.ReadCommitted(session.Home, session.Manifest.Estate,
            providers.Source("git"), clone, revision, $"docs/releases/{version}/release-notes.md");
        // The workflow runs against this exact tree, including the files and documentation from which it builds the draft.
        return new()
        {
            Repository = verified.Repository,
            RepositoryAliases = matched,
            Commits = [revision],
            History = verified.History,
            HistoryOf = head => At(head).History,
            Notes = notes is null ? [] : [notes],
        };
    }
}
