// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software.Compatibility;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed class ChangeExposure : ICheckedChangeSupport
{
    internal static ChangeExposure Instance { get; } = new();

    public string RangeHoldReason => CheckedEffectCompatibility.MergeRangeHoldMessage;

    public string StoreOpening(string home, string estate, byte[] bytes) =>
        ChangePayload.PutOpening(home, estate, bytes);

    public byte[]? ReadOpening(string home, string estate, string hash) =>
        ChangePayload.ReadOpening(home, estate, hash);

    internal EffectReviewExposure Prepare(EstateService service, EstateService.ChangeConfiguration configuration,
        string head, string branch, string? targetHead, string? remoteHead)
    {
        if (Read(service, configuration, head, branch, targetHead, remoteHead) is not { } inputs) return new([], []);
        return new([.. inputs.Records.Concat(inputs.Notes.SelectMany(note => note.Records ?? [])).Distinct()], [])
        {
            Observe = inputs.ObserveCarriedMaterial,
        };
    }

    public OutwardEffectInputs? Read(EstateService service, EstateService.ChangeConfiguration configuration,
        string head, string branch, string? targetHead, string? remoteHead)
    {
        ProviderRegistry providers = service.Providers;
        if (providers.Workspace("git") is not { } workspace) return null;
        string clone = service.ChangeClone(configuration);
        WorkspaceHistory Read(string commit) => workspace.CheckCommitHistory(clone, commit);
        WorkspaceHistory history = Read(head);
        var carried = history.Commits.ToHashSet(StringComparer.Ordinal);
        foreach (string known in new[] { targetHead, remoteHead }.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (history.Parents.ContainsKey(known))
            {
                carried.ExceptWith(RepositoryCommitCoverage.Ancestry(known, history));
                continue;
            }
            WorkspaceHistory preceding = Read(known);
            if (preceding.Problem is null && preceding.Head == known)
                carried.ExceptWith(preceding.Commits);
        }

        // Missing ancestry cannot prove that commits have been covered or that the destination already holds them.
        if (history.Problem is not null || history.Head != head || history.Commits.Count == 0) carried.Add(head);
        return new OutwardEffectInputs
        {
            Repository = configuration.Repository,
            History = history,
            HistoryOf = Read,
            Commits = [.. carried.Order(StringComparer.Ordinal)],
            Notes = NoteInputs(service, configuration, head, clone, branch, targetHead, remoteHead, carried),
        };
    }

    private static List<ReleaseNoteExposure.Source> NoteInputs(EstateService service, EstateService.ChangeConfiguration configuration, string head, string clone, string branch,
        string? targetHead, string? remoteHead, HashSet<string> carried)
    {
        if (carried.Count == 0 || targetHead is null || service.Providers.PushAdapter is not { } push || service.Providers.Source("git") is not { } source)
            return [];
        var plan = new PushPlan(branch, configuration.Target, head, remoteHead ?? targetHead, remoteHead, targetHead);
        if (push.ChangedPaths(clone, plan) is not { } paths)
            return [new("release note inventory at the change head", head, null)];
        var notes = new List<ReleaseNoteExposure.Source>();
        string home = service.Session.Home;
        string estate = service.Session.Manifest.Estate;
        foreach ((string commit, IReadOnlyList<string> names) in paths)
        {
            if (!carried.Contains(commit)) continue;
            foreach (string path in names.Where(ReleaseNoteExposure.IsNotesPath))
            {
                ReleaseNoteExposure.Source? note = ReleaseNoteExposure.ReadCommitted(home, estate, source, clone, commit, path);
                if (note is not null)
                {
                    notes.Add(note);
                    continue;
                }

                // A deletion carries no new note. If the exact-byte reader failed while the note is present,
                // there is no proof that the effect carries a rendered payload with known sources.
                try
                {
                    if (push.ChangedFileText(clone, plan, commit, path) is not null) notes.Add(new(path, commit, null));
                }
                catch (ProviderRefusedException)
                {
                    notes.Add(new(path, commit, null));
                }
            }
        }
        return notes;
    }
}
