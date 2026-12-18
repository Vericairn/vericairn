// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

internal sealed record RequiredEffectReview(string Name, string Source, string Code, string Reason);

/// <summary>The exact material carried by an outward effect, as selected by its runtime composer.</summary>
internal sealed record OutwardEffectInputs
{
    internal IReadOnlyList<RecordReference> Records { get; init; } = [];
    internal IReadOnlyList<ReleaseNoteExposure.Source> Notes { get; init; } = [];
    internal RecordReference? Step { get; init; }
    internal RecordEnvelope? Repository { get; init; }
    internal IReadOnlyList<RecordEnvelope> RepositoryAliases { get; init; } = [];
    internal IReadOnlyList<string> Commits { get; init; } = [];
    internal WorkspaceHistory? History { get; init; }
    internal Func<string, WorkspaceHistory?>? HistoryOf { get; init; }
    internal RequiredEffectReview? RequiredReview { get; init; }
    internal string? RuntimeAuthoredCommit { get; init; }
    internal bool ExactOperatorCommitDelta { get; init; }
    internal IReadOnlyList<string>? Sends { get; init; }

    internal void Charge(EstateModel model, ExposureOrigins origins, RunExposure exposure, bool privateEstate, AgentRuns.Run? bound)
    {
        ChargeNotes(exposure);

        foreach (RecordReference pin in Records.Concat(Notes.SelectMany(note => note.Records ?? [])).Distinct())
        {
            if (Exact(model, pin) is { } record)
                ChargeRecord(record);
            else
                Unknown("unavailable carried record", pin.ToString());
        }

        if (bound is not null) ChargeRun(exposure, origins.OfRun(bound), "effect run");
        RecordReference? step = Step;
        if (step is null && bound?.Assignment is { } assignmentId && model.ById.TryGetValue(assignmentId, out RecordEnvelope? assignment)
            && FlowRuns.StepOf(assignment) is not null)
            step = assignment.Reference;
        if (step is not null)
        {
            if (Exact(model, step) is { Type: "assignment" } producer && FlowRuns.StepOf(producer) is not null
                && WorkView.OrderOfAssignment(model, producer) is { } order)
            {
                ChargeRecord(producer, "producing step");
                RecordEnvelope? goal = FlowRuns.RunOf(model, order, producer);
                exposure.FromRecords(model, origins, privateEstate, false, producer, order, goal, default);
            }
            else Unknown("unavailable producing step", step.ToString());
        }

        ChargeCommits(model, origins, exposure);

        void Unknown(string name, string source)
        {
            exposure.Hold(name, source, unknown: true);
            exposure.Read(name, source, unknown: true);
        }

        void ChargeRecord(RecordEnvelope record, string name = "carried record")
        {
            string source = record.Reference.ToString();
            if (privateEstate || RunExposure.Private(record)) exposure.Hold(name, source);
            else exposure.Absent("holds", name, source);
            if (origins.Cut(record) is not null)
            {
                exposure.Absent("reads", name + " with a reviewed hand-off", source);
                return;
            }

            ExposureOrigins.Origin[] provenance = [.. origins.Of(record)];
            if (RunExposure.OutsideOriginal(record)) exposure.Read("carried outside text", source);
            else if (!provenance.Any(origin => origin.Reads)) exposure.Absent("reads", name, source);
            foreach (ExposureOrigins.Origin origin in provenance)
            {
                if (origin.Holds) exposure.Hold("writer held private material", source + " via " + origin.Source, origin.Unknown);
                if (origin.Reads) exposure.Read("outside-derived carried record", source + " via " + origin.Source, origin.Unknown);
            }
        }
    }

    internal IReadOnlyList<EffectReviewObservation> ObserveCarriedMaterial(EffectReviewEvidenceContext context)
    {
        var exposure = new RunExposure();
        ChargeNotes(exposure);
        ChargeCommits(context.Model, context.Origins, exposure);
        return exposure.EffectObservations();
    }

    private void ChargeNotes(RunExposure exposure)
    {
        foreach (ReleaseNoteExposure.Source note in Notes.DistinctBy(note => (note.Path, note.Hash)))
        {
            string source = note.Path + " at " + note.Hash;
            if (note.Records is null)
            {
                exposure.Hold("unobserved release notes", source, unknown: true);
                exposure.Read("unobserved release notes", source, unknown: true);
            }
            else exposure.Absent("reads", "unknown release note provenance", source);
        }
    }

    private void ChargeCommits(EstateModel model, ExposureOrigins origins, RunExposure exposure)
    {
        if (Commits.Count == 0) return;
        var carried = Commits.ToHashSet(StringComparer.Ordinal);
        string source = Repository?.Reference.ToString() ?? "the effect's repository";
        RecordEnvelope[] repositories = Repository is null ? [] : [.. RepositoryAliases.Prepend(Repository).DistinctBy(repository => repository.Id)];
        if (repositories.Length == 0) exposure.Hold("carried commit material", source, unknown: true);
        foreach (RecordEnvelope repository in repositories)
        {
            string identity = repository.Reference.ToString();
            string? visibility = EstateModel.BodyString(repository, "visibility");
            if (visibility == "public") exposure.Absent("holds", "carried commit material", identity);
            else exposure.Hold("carried commit material", identity, unknown: visibility is null or "n/a");
        }

        HashSet<string>? uncovered = null;
        if (History is { Problem: null } history && carried.IsSubsetOf(history.Commits))
        {
            foreach (RecordEnvelope repository in repositories)
            {
                RepositoryCommitCoverage.Coverage coverage = RepositoryCommitCoverage.Check(model, repository, history, review => origins.CanCut(review, history));
                if (coverage.Problem is not null) continue;
                if (uncovered is null) uncovered = coverage.Uncovered.Where(carried.Contains).ToHashSet(StringComparer.Ordinal);
                else uncovered.IntersectWith(coverage.Uncovered);
                if (uncovered.Count == 0) break;
            }
        }
        if (RuntimeAuthoredCommit is { } authored)
        {
            if (uncovered is null && ExactOperatorCommitDelta && carried.SetEquals([authored])) uncovered = new(StringComparer.Ordinal);
            else uncovered?.Remove(authored);
        }
        if (uncovered is null) exposure.Read("carried commit coverage", source, unknown: true);
        else if (Commits.FirstOrDefault(uncovered.Contains) is { } first) exposure.Read("uncovered carried commits", source + " at " + first);
        else exposure.Absent("reads", "uncovered carried commits", source);

        if (repositories.Length == 0) return;
        var lineage = repositories.SelectMany(model.Chain).ToHashSet(StringComparer.Ordinal);
        var histories = new Dictionary<string, WorkspaceHistory?>(StringComparer.Ordinal);
        foreach (AgentRuns.Run run in AgentRuns.All(model))
        {
            if (run.Target("repository") is not { } repository || !lineage.Contains(repository)) continue;
            var range = RunExposure.Child(run.Latest.Body, "commits");
            if (RunExposure.Text(range, "base") is not { } start || RunExposure.Text(range, "head") is not { } head || start == head) continue;

            if (carried.Contains(head) && (uncovered is null || uncovered.Contains(head)))
            {
                ChargeRun(exposure, origins.OfRun(run), "run carried by a commit", head);
                continue;
            }

            WorkspaceHistory? rangeHistory;
            if (History is { Problem: null } inventory && inventory.Parents.ContainsKey(head)) rangeHistory = inventory;
            else if (!histories.TryGetValue(head, out rangeHistory))
            {
                rangeHistory = HistoryOf?.Invoke(head);
                histories.Add(head, rangeHistory);
            }
            if (rangeHistory is not { Problem: null } checkedHistory || !checkedHistory.Parents.ContainsKey(head)
                || !repositories.Any(candidate => RepositoryCommitCoverage.MatchesRepository(candidate, checkedHistory)))
            {
                ChargeUnknownRange(run);
                continue;
            }

            HashSet<string> covered = RepositoryCommitCoverage.Ancestry(head, checkedHistory);
            if (!covered.Contains(start))
            {
                ChargeUnknownRange(run);
                continue;
            }
            covered.ExceptWith(RepositoryCommitCoverage.Ancestry(start, checkedHistory));
            if (Commits.FirstOrDefault(commit => covered.Contains(commit) && (uncovered is null || uncovered.Contains(commit))) is { } overlap)
                ChargeRun(exposure, origins.OfRun(run), "run carried by a commit", overlap);
            else if (Commits.FirstOrDefault(covered.Contains) is { } cut)
                ChargeRun(exposure, origins.OfRun(run) with { Reads = false }, "run carried by a reviewed commit", cut);
        }

        void ChargeUnknownRange(AgentRuns.Run run)
        {
            ExposureOrigins.Origin origin = origins.OfRun(run);
            ChargeRun(exposure, origin with { Reads = origin.Reads && uncovered is not { Count: 0 }, Unknown = true },
                "unverified intersection with a run's commits");
        }
    }

    internal static RecordEnvelope? Exact(EstateModel model, RecordReference pin) =>
        model.ById.TryGetValue(pin.Id, out RecordEnvelope? record) && record.Reference == pin && model.Counts(record) ? record : null;

    internal static void ChargeRun(RunExposure exposure, ExposureOrigins.Origin origin, string name, string? commit = null)
    {
        string source = commit is null ? origin.Source : origin.Source + " at " + commit;
        if (origin.Holds) exposure.Hold(name, source, origin.Unknown);
        else exposure.Absent("holds", name, source);
        if (origin.Reads) exposure.Read(name, source, origin.Unknown);
        else exposure.Absent("reads", name, source);
    }
}
