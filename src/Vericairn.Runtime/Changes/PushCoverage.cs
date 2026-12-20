// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Changes;

/// <summary>
/// Which recorded checked pushes are complete (FIX-154, design/checked-changes.md § 6): a push observed at the remote after a passing,
/// zero-finding scan of exactly its range, whose base was the merge base with its target or the head of an earlier complete push of the
/// same repository and branch, so every commit its head carries that the target does not hold was scanned and its message checked by a
/// recorded checked push. Derived from the records, older ones included; a push records its basis in <c>target.basis</c> from 0.9.4.
/// Only a push scanned against the declaration's current target counts: one recorded against another target, as before the operator
/// moved the declaration, says nothing about what the current target holds, so its branch falls back to the merge base.
/// </summary>
internal static class PushCoverage
{
    private static readonly string[] ObservationPins =
        ["product", "productHash", "repository", "repositoryHash", "destination", "target", "head", "declaration", "declarationHash"];

    /// <summary>The basis of a push whose scan began at the merge base of its head with the target branch's observed head.</summary>
    internal const string MergeBase = "merge-base";

    /// <summary>How many complete pushes' heads a push passes to its adapter, newest first; beyond them the merge base serves.</summary>
    internal const int Limit = 16;

    /// <summary>A complete push: its current operation record and its head.</summary>
    internal sealed record Covered(string Operation, string Head);

    /// <summary>
    /// The complete recorded pushes of a repository's branch at a destination against a target, newest first, one for each head, at most
    /// <see cref="Limit"/>: the candidates a push's base is chosen from.
    /// </summary>
    internal static IReadOnlyList<Covered> Covering(EstateModel model, string repository, string destination, string branch, string target,
        Func<RecordEnvelope, bool>? verifyHandoff = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var judge = new Judge(model, Pushes(model, repository, destination, branch, target), verifyHandoff);
        return [.. judge.Pushes.Where(judge.Complete).OrderByDescending(p => p.AtTime).ThenByDescending(p => p.Id, StringComparer.Ordinal)
            .DistinctBy(p => Text(p, "head"), StringComparer.Ordinal).Take(Limit).Select(p => new Covered(p.Id, Text(p, "head")!))];
    }

    /// <summary>
    /// Whether a recorded push is complete against the target the declaration names now. Anything other than a current, observed checked
    /// push scanned against that target is not.
    /// </summary>
    internal static bool Complete(EstateModel model, RecordEnvelope push, string target, Func<RecordEnvelope, bool>? verifyHandoff = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(push);
        return EstateModel.BodyString(push, "status") == "observed-success" && CompleteWhenObserved(model, push, target, verifyHandoff);
    }

    // Used before settling an exact remote observation, so the resulting push includes the status request in its evidence.
    internal static bool CompleteWhenObserved(EstateModel model, RecordEnvelope push, string target, Func<RecordEnvelope, bool>? verifyHandoff = null)
    {
        if (!model.IsCurrent(push) || !Scanned(push) || Text(push, "repository") is not string repository || Text(push, "destination") is not string destination
            || Text(push, "branch") is not string branch || Text(push, "target") != target) return false;
        return new Judge(model, Pushes(model, repository, destination, branch, target), verifyHandoff).Complete(push);
    }

    // A dispatch revision precedes transport. Its exact local handoff can attest that the runtime passed that boundary.
    internal static bool HandedOffRange(EstateModel model, RecordEnvelope push, Func<RecordEnvelope, bool> hasHandoff) =>
        MatchingDispatch(model, push) is { } dispatch && hasHandoff(dispatch);

    // A portable completion needs the direct signed outcome and the exact signed remote read the push made before sealing it.
    // Reconciliation writes an uncertain bridge after a bare dispatch. The signed dispatch alone cannot replace a handoff.
    internal static bool SignedDirectCompletion(EstateModel model, RecordEnvelope push)
    {
        if (!Observed(push) || MatchingDispatch(model, push) is not { } dispatch || push.Supersedes != dispatch.Id
            || !SignedChain(model, push)) return false;

        return model.About(dispatch.Id, "operation").Any(observation =>
            model.IsCurrent(observation) && observation.By == push.By && observation.AtTime <= push.AtTime
            && EstateModel.BodyString(observation, "action") == "change-observe"
            && EstateModel.BodyString(observation, "status") == "observed-success"
            && EstateModel.BodyString(observation, "provider") == EstateModel.BodyString(push, "provider")
            && Text(observation, "operation") == dispatch.Id && Text(observation, "observation") == "push-head"
            && Text(observation, "state") == "present" && Text(observation, "remoteObserved") == Text(push, "head")
            && ObservationPins.All(pin => Text(observation, pin) == Text(push, pin))
            && observation.Supersedes is { } previous && model.ById.TryGetValue(previous, out RecordEnvelope? read)
            && EstateModel.BodyString(read, "status") == "dispatched" && SignedChain(model, observation));
    }

    private static bool SignedChain(EstateModel model, RecordEnvelope outcome) =>
        model.Chain(outcome).All(id => SignatureChecks.IsAuthentic(model, model.ById[id]));

    private static RecordEnvelope? MatchingDispatch(EstateModel model, RecordEnvelope push)
    {
        foreach (string id in model.Chain(push).Reverse())
        {
            RecordEnvelope revision = model.ById[id];
            string? status = EstateModel.BodyString(revision, "status");
            // A provider can refuse to start after the runtime hands the request to it.
            // Later observation of the same head does not turn that refusal into a send.
            if (status is "known-failure" or "canceled") return null;
            if (status != "dispatched") continue;
            return Scanned(revision)
                && EstateModel.BodyString(revision, "dispatchedAt") == EstateModel.BodyString(push, "dispatchedAt")
                && Text(revision, "head") == Text(push, "head") && Text(revision, "base") == Text(push, "base")
                && Text(revision, "basis") == Text(push, "basis") && Text(revision, "targetHead") == Text(push, "targetHead")
                && Text(revision, "remoteHead") == Text(push, "remoteHead") ? revision : null;
        }
        return null;
    }

    // The current, observed checked pushes of a branch, scanned against the target.
    private static List<RecordEnvelope> Pushes(EstateModel model, string repository, string destination, string branch, string target) =>
        [.. model.Current("operation").Where(o => Observed(o) && Text(o, "repository") == repository && Text(o, "destination") == destination
            && Text(o, "branch") == branch && Text(o, "target") == target)];

    // A checked push observed at the remote after its scan of exactly base..head passed with no finding, as the record rules require of it.
    private static bool Observed(RecordEnvelope push) => EstateModel.BodyString(push, "status") == "observed-success" && Scanned(push);

    private static bool Scanned(RecordEnvelope push) => EstateModel.BodyString(push, "action") == "change-push"
        && Text(push, "head") is string head && Patterns.Commit.IsMatch(head)
        && Text(push, "base") is string basis && Patterns.Commit.IsMatch(basis)
        && push.Body.TryGetProperty("scan", out JsonElement scan) && scan.ValueKind == JsonValueKind.Object
        && Field(scan, "verdict") == "passed" && Field(scan, "range") == basis + ".." + head
        && scan.TryGetProperty("findingCount", out JsonElement count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int n) && n == 0;

    private sealed class Judge(EstateModel model, List<RecordEnvelope> pushes, Func<RecordEnvelope, bool>? verifyHandoff)
    {
        private readonly Dictionary<string, bool> known = new(StringComparer.Ordinal);
        private readonly HashSet<string> open = new(StringComparer.Ordinal);
        internal List<RecordEnvelope> Pushes { get; } = pushes;

        // A chain that returns to a push still being judged rests on nothing, so it is not complete.
        internal bool Complete(RecordEnvelope push)
        {
            if (known.TryGetValue(push.Id, out bool complete)) return complete;
            if (!open.Add(push.Id)) return false;
            complete = Derive(push);
            open.Remove(push.Id);
            known[push.Id] = complete;
            return complete;
        }

        private bool Derive(RecordEnvelope push)
        {
            // Historical scan coverage still counts for existing callers. A host status needs handoff evidence for every leg.
            if (verifyHandoff is not null && !verifyHandoff(push)) return false;
            string basis = Text(push, "base")!;
            // From 0.9.4 a push records where its scan began: the merge base, or the complete push of the branch it continued, whose head
            // must be its base.
            if (Text(push, "basis") is string recorded)
            {
                if (recorded == MergeBase) return true;
                if (!Ulid.IsValid(recorded) || !model.ById.TryGetValue(recorded, out RecordEnvelope? named)) return false;
                RecordEnvelope continued = model.Latest(named);
                return Pushes.Contains(continued) && Text(continued, "head") == basis && Complete(continued);
            }

            // A push recorded before the field: one to a new branch began at the merge base, as every release did; one to an existing
            // branch began at the remote branch's head, which counts only where an earlier complete push of the branch left that head.
            if (Text(push, "remoteHead") is { Length: 0 }) return true;
            return Pushes.Any(other => other.Id != push.Id && Text(other, "head") == basis && Complete(other));
        }
    }

    private static string? Text(RecordEnvelope record, string name) =>
        record.Body.TryGetProperty("target", out JsonElement target) ? Field(target, name) : null;

    private static string? Field(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out JsonElement text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}
