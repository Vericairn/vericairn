// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

/// <summary>Derives a workspace's reviewed commit coverage from its exact Git ancestry and the cuts this runtime recognizes.</summary>
internal static class RepositoryCommitCoverage
{
    internal sealed record Coverage(IReadOnlyList<string> Uncovered, IReadOnlyList<RecordEnvelope> Reviews, string? Problem)
    {
        internal IReadOnlyList<RecordEnvelope> Observations { get; init; } = [];
    }

    internal static Coverage Check(EstateModel model, RecordEnvelope? repository, WorkspaceHistory history, Func<RecordEnvelope, bool> cuts)
    {
        if (history.Problem is string problem) return new([], [], problem);
        if (repository is null || history.Head is null || history.Commits.Count == 0)
            return new(history.Commits, [], "The workspace's repository or exact commit history was not resolved.");
        string? remote = RepositoryReviewRange.RemoteOf(repository);
        if (!MatchesRepository(repository, history))
            return new(history.Commits, [], "The workspace's observed origin or root does not match the repository resource.");

        HashSet<string> lineage = model.Chain(repository).ToHashSet(StringComparer.Ordinal);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var reviews = new List<RecordEnvelope>();
        foreach (RecordEnvelope review in model.Current("review").OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal))
        {
            if (EstateModel.BodyString(review, "outcome") != "pass" || RepositoryReviewRange.Of(review) is not { } range
                || !history.Parents.ContainsKey(range.Head) || review.Subject is not { } subject
                || !model.ById.TryGetValue(subject.Id, out RecordEnvelope? reviewedRepository) || subject != reviewedRepository.Reference
                || RepositoryReviewRange.RemoteOf(reviewedRepository) != remote
                || !RangeReviewer(model, review, reviewedRepository))
                continue;
            HashSet<string> commits = Ancestry(range.Head, history);
            if (range.Base is string @base)
            {
                if (!lineage.Contains(reviewedRepository.Id) || @base == range.Head || !commits.Contains(@base)) continue;
                commits.ExceptWith(Ancestry(@base, history));
            }
            else
            {
                string[] roots = history.Roots.Where(commits.Contains).Take(2).ToArray();
                string? root = RepositoryReviewRange.RootOf(reviewedRepository) ?? (roots.Length == 1 ? roots[0] : null);
                if (root is null || range.Root != root || !history.Roots.Contains(root) || !commits.Contains(root)
                    || RepositoryReviewRange.NormalizeRemote(range.Remote) != remote
                    || !RepositoryBaselines.Matches(model.Manifest?.Estate, range))
                    continue;
            }

            if (commits.IsSubsetOf(covered) || !cuts(review)
                || EstateModel.BodyString(review, "renderedHash") is not string recorded
                || RenderedHash(reviewedRepository, range, history) != recorded) continue;
            covered.UnionWith(commits);
            reviews.Add(review);
        }

        var observations = new List<RecordEnvelope>();
        foreach (string commit in WorkerCommitObservation.Available(model.Manifest?.Estate) ? history.Commits : [])
        {
            if (!covered.Contains(commit) && WorkerCommitObservation.Find(model, lineage, history, commit) is { } observation)
            {
                covered.Add(commit);
                observations.Add(observation);
            }
        }
        return new([.. history.Commits.Where(c => !covered.Contains(c))], reviews, null) { Observations = observations };
    }

    private static bool RangeReviewer(EstateModel model, RecordEnvelope review, RecordEnvelope repository)
    {
        if (!GoalRules.IsPerson(model, review.By)) return false;
        string? independence = EstateModel.BodyString(review, "independence");
        return review.By == repository.By ? independence == "self"
            : independence == "operator" && model.HasRoleAt(review.By, Roles.Operator, review);
    }

    internal static bool MatchesRepository(RecordEnvelope repository, WorkspaceHistory history) =>
        RepositoryReviewRange.RemoteOf(repository) == RepositoryReviewRange.NormalizeRemote(history.Remote)
        && (RepositoryReviewRange.RootOf(repository) is not string root || history.Roots.Contains(root));

    // A baseline accepts history by identity. An ordinary review includes the full Git patch of every commit in the range.
    internal static string? RenderedHash(RecordEnvelope repository, RepositoryReviewRange range, WorkspaceHistory history)
    {
        string? rendering = Render(repository, range, history);
        return rendering is null ? null : ContentHash.Sha256(Encoding.UTF8.GetBytes(rendering));
    }

    internal static string? Render(RecordEnvelope repository, RepositoryReviewRange range, WorkspaceHistory history)
    {
        string? patch = range.Base is string @base ? history.RenderRange?.Invoke(@base, range.Head) : null;
        if (range.Base is not null && patch is null) return null;
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            format = "vericairn.repository-review/1",
            repository = repository.ComputedHash,
            @base = range.Base,
            head = range.Head,
            remote = RepositoryReviewRange.NormalizeRemote(range.Remote),
            root = range.Root,
            patch,
        }));
        return CanonicalJson.Serialize(document.RootElement);
    }

    internal static HashSet<string> Ancestry(string head, WorkspaceHistory history)
    {
        var commits = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(head);
        while (pending.TryPop(out string? commit))
        {
            if (commits.Add(commit) && history.Parents.TryGetValue(commit, out IReadOnlyList<string>? parents))
                foreach (string parent in parents) pending.Push(parent);
        }

        return commits;
    }
}
