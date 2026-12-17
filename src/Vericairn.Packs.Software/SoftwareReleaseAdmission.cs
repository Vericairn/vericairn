// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;

namespace Vericairn.Packs.Software;

internal sealed class SoftwareReleaseAdmission : IReleaseAdmissionCheck
{
    private const string Code = "release.documentation-commit";

    public string? NextAction(string code) => code == Code
        ? "Name in the documentation set only commits a remote-tracking branch or tag of the registered clone reaches: generate its references from a pushed commit, revise any file that names another, commit and push, fetch the clone with its full history, then check again. The check never fetches."
        : null;

    // From 0.9.7 (FIX-208): every forty-digit commit id the release's documentation set names at the requested commit, in any of its
    // files, must be reached by a remote-tracking branch or a tag of the release repository's registered clone, read without fetching:
    // the release workflow compares the set where only the pushed history exists. An id written in plain text that the release clone
    // does not hold passes when the estate's own repository or another registered clone, whose origin names a different hosted
    // repository, publishes it, such as an estate commit the notes quote from a record; those are read only for such ids. A commit the
    // release clone holds is judged by the release clone alone. A product without a set at docs/releases/<version> has nothing
    // judged; a set that exists and cannot be read completely, such as from a shallow clone, is an objection, and a clone the adapter
    // cannot read at all, such as one whose object files are hard-linked with another clone, is already refused by the source check.
    public IReadOnlyList<FindingDto> Evaluate(EstateModel model, string version, string? commit, IReadOnlySet<string> releaseRepositories,
        ProviderRegistry providers)
    {
        if (commit is null || !Patterns.Commit.IsMatch(commit) || !DocumentationCommits.IsSetVersion(version) || model.Manifest is not { } manifest) return [];
        ISourceAdapter? source = providers.Source("git");
        if (releaseRepositories.Count == 0 || source is null) return [];
        IReadOnlyDictionary<string, string> clones;
        try { clones = RepositoryClones.All(manifest.Estate); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return []; }
        string set = "docs/releases/" + version;
        var objections = new List<FindingDto>();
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
        return objections;
    }
}
