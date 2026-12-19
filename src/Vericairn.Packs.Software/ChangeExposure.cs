// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal static class ChangeExposure
{
    private const string HistoryReader = "workspace history reader";
    private const string NoteSourceReader = "release note source reader";
    private const string NoteInventoryReader = "release note inventory reader";

    internal static OutwardEffectInputs? ReadCheckedIntent(EstateService service, RecordEnvelope repository, Func<string> clone,
        JsonElement pins) =>
        Read(service, repository, clone, RunExposure.Text(pins, "target")!, RunExposure.Text(pins, "head")!,
            RunExposure.Text(pins, "branch")!, RunExposure.Text(pins, "targetHead"), RunExposure.Text(pins, "remoteHead"));

    internal static EffectReviewExposure Prepare(EstateService service, EstateService.ChangeConfiguration configuration,
        string head, string branch, string? targetHead, string? remoteHead)
    {
        var observations = new List<EffectReviewObservation>();
        try
        {
            if (Read(service, configuration.Repository, () => service.ChangeClone(configuration), configuration.Target,
                    head, branch, targetHead, remoteHead, observations) is not { } inputs) return new([], observations);
            return new([.. inputs.Records.Concat(inputs.Notes.SelectMany(note => note.Records ?? [])).Distinct()], observations)
            {
                Observe = inputs.ObserveCarriedMaterial,
            };
        }
        catch (Exception)
        {
            observations.AddRange(EffectReviewExposure.UnavailableObservations());
            return new([], observations);
        }
    }

    private static OutwardEffectInputs? Read(EstateService service, RecordEnvelope repository, Func<string> locateClone, string target,
        string head, string branch, string? targetHead, string? remoteHead, List<EffectReviewObservation>? observations = null)
    {
        ProviderRegistry providers = service.Providers;
        IWorkspaceProvider? workspace = providers.Workspace("git");
        if (workspace is null && observations is null) return null;
        ISourceAdapter? source = providers.Source("git");
        if (workspace is null) Missing(observations, HistoryReader);
        if (source is null) Missing(observations, NoteSourceReader);

        string clone = locateClone();
        WorkspaceHistory Read(string commit) => workspace!.CheckCommitHistory(clone, commit);
        WorkspaceHistory? history = workspace is null ? null : Read(head);
        HashSet<string>? carried = history?.Commits.ToHashSet(StringComparer.Ordinal);
        if (history is not null && carried is not null)
            ExcludePresentCommits(history, carried, Read, head, targetHead, remoteHead);

        return new OutwardEffectInputs
        {
            Repository = repository,
            History = history,
            HistoryOf = workspace is null ? null : Read,
            Commits = carried is null ? [] : [.. carried.Order(StringComparer.Ordinal)],
            Notes = NoteInputs(service, source, target, head, clone, branch, targetHead, remoteHead, carried, observations),
        };
    }

    private static void ExcludePresentCommits(WorkspaceHistory history, HashSet<string> carried, Func<string, WorkspaceHistory> read,
        string head, string? targetHead, string? remoteHead)
    {
        foreach (string known in new[] { targetHead, remoteHead }.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (history.Parents.ContainsKey(known))
            {
                carried.ExceptWith(RepositoryCommitCoverage.Ancestry(known, history));
                continue;
            }
            WorkspaceHistory preceding = read(known);
            if (preceding.Problem is null && preceding.Head == known)
                carried.ExceptWith(preceding.Commits);
        }

        // Missing ancestry cannot prove that commits have been covered or that the destination already holds them.
        if (history.Problem is not null || history.Head != head || history.Commits.Count == 0) carried.Add(head);
    }

    private static List<ReleaseNoteExposure.Source> NoteInputs(EstateService service, ISourceAdapter? source, string target,
        string head, string clone, string branch, string? targetHead, string? remoteHead, HashSet<string>? carried,
        List<EffectReviewObservation>? observations)
    {
        if (carried is { Count: 0 } || targetHead is null || source is null && observations is null) return [];
        if (service.Providers.PushAdapter is not { } push)
        {
            Missing(observations, NoteInventoryReader);
            return [];
        }
        var plan = new PushPlan(branch, target, head, remoteHead ?? targetHead, remoteHead, targetHead);
        if (push.ChangedPaths(clone, plan) is not { } paths)
        {
            Missing(observations, NoteInventoryReader);
            return source is null ? [] : [new("release note inventory at the change head", head, null)];
        }
        if (source is null) return [];

        var notes = new List<ReleaseNoteExposure.Source>();
        string home = service.Session.Home;
        string estate = service.Session.Manifest.Estate;
        foreach ((string commit, IReadOnlyList<string> names) in paths)
        {
            if (carried is not null && !carried.Contains(commit)) continue;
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

    private static void Missing(List<EffectReviewObservation>? observations, string capability)
    {
        if (observations is null) return;
        observations.Add(new(EffectReviewExposureKind.Holds, "unavailable " + capability,
            "exact outgoing material", EffectReviewExposureState.Unknown));
        observations.Add(new(EffectReviewExposureKind.Reads, "unavailable " + capability,
            "exact outgoing material", EffectReviewExposureState.Unknown));
    }
}
