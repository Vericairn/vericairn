// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static bool RevisesInstructionInventory(RecordDraft draft) =>
        draft.Type == "operator-request" && draft.Supersedes is not null && draft.Subject?.Type == "migration"
        && BodyText(draft.Body, "destination") == InstructionReviewUpgrade.Destination;

    private static Problem InstructionInventoryPresenceRefusal() => new("rejected", InstructionReviewUpgrade.RevisionPresenceMessage,
        [new("error", InstructionReviewUpgrade.RevisionPresenceCode, "operator-request", InstructionReviewUpgrade.RevisionPresenceMessage)]);

    private bool InstructionInventoryMatches(EstateModel model, RecordEnvelope request) =>
        InstructionReviewUpgrade.ContentAtCurrentResources(model, request).Order(StringComparer.Ordinal)
            .SequenceEqual(InstructionInventory(model).Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static string InstructionInventoryMismatch(RecordEnvelope request) =>
        $"Upgrade request {request.Id} disagrees with the committed repository instruction inventory on this machine.";

    private const string InstructionInventoryRepair =
        "Restore the registered clones and their inventory heads, or have the migration author sign a superseding request with the exact inventory using an admitted presence-required device.";

    private string? InstructionClosureProblem(EstateModel model, RecordEnvelope closure)
    {
        if (closure.Type != "operator-request-close" || EstateModel.BodyString(closure, "outcome") != "done"
            || closure.Subject is not { } subject || !model.ById.TryGetValue(subject.Id, out RecordEnvelope? request)
            || request.Reference != subject || !InstructionReviewUpgrade.IsRequest(request)) return null;

        if (InstructionClosureInventoryProblem(model, request) is string inventoryProblem) return inventoryProblem;

        ExposureOrigins origins = runAdmission.Origins(model);
        return InstructionReviewUpgrade.ClosureProblem(model, request, closure, review =>
            origins.CanCut(review) ? null : origins.InstructionReviewProblem(review) ?? InstructionReviewUpgrade.IncompleteMessage);
    }

    private static Problem RefuseInstructionRequest(AuthoredRecord record, string problem) =>
        new("rejected", problem, [new("error", "operator-request.instructions", record.RelativePath, problem)]);

    private static bool NeedsInstructionRequest(EstateModel model, string? from, string? to, long format, RecordEnvelope? pending) =>
        format >= 3 && InstructionReviewUpgrade.Applies(from, to)
        && ExistingInstructionRequest(model, pending) is null;

    private static RecordEnvelope? ExistingInstructionRequest(EstateModel model, RecordEnvelope? migration) =>
        model.Current("operator-request").FirstOrDefault(request => InstructionReviewUpgrade.IsRequest(request)
            && (migration is null || request.Subject == migration.Reference)
            && SignatureChecks.IsAuthentic(model, request));

    private string? InstructionClosureInventoryProblem(EstateModel model, RecordEnvelope request)
    {
        string[] lines = [.. InstructionReviewUpgrade.ContentAtCurrentResources(model, request)];
        InstructionReviewUpgrade.File?[] pins = lines.SequenceEqual([InstructionReviewUpgrade.EmptyText], StringComparer.Ordinal)
            ? [] : [.. lines.Select(InstructionReviewUpgrade.Parse)];
        var remaining = pins.OfType<InstructionReviewUpgrade.File>().GroupBy(pin => pin.Repository)
            .ToDictionary(group => group.Key, group => group.Select(pin => pin.Pin).ToArray());
        var changed = new List<string>();
        var removed = new List<string>();
        var unverifiable = new List<string>();
        if (lines.Length == 0 || pins.Any(pin => pin is null))
            unverifiable.Add("The request contains an unavailable or invalid inventory entry.");

        IWorkspaceProvider? workspace = Providers.Workspace("git");
        foreach (var (repository, committed, problem) in CommittedInstructionSources(model, workspace))
        {
            remaining.Remove(repository.Reference, out RepositoryInstructionReview[]? expected);
            if (committed is null)
            {
                unverifiable.Add(problem!);
                continue;
            }

            string Name(string path) => $"{JsonSerializer.Serialize(path)} (repository {repository.Id})";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in (expected ?? []).GroupBy(pin => pin.Commit))
            {
                WorkspaceInstructions? pinned = null;
                foreach (RepositoryInstructionReview pin in group)
                {
                    string name = Name(pin.Path);
                    if (!seen.Add(pin.Path))
                    {
                        unverifiable.Add($"The request repeats {name}.");
                        continue;
                    }
                    if (!committed.Inventory.Files.TryGetValue(pin.Path, out byte[]? current))
                    {
                        removed.Add(name);
                        continue;
                    }

                    pinned ??= PinnedInstructions(repository, committed, workspace!, group.Key);
                    if (pinned.Problem is not null || !pinned.Files.TryGetValue(pin.Path, out byte[]? previous)
                        || ContentHash.Sha256(previous) != pin.Hash)
                    {
                        unverifiable.Add($"Could not verify the pinned bytes of {name} at {pin.Commit}.");
                        continue;
                    }
                    if (!current.AsSpan().SequenceEqual(previous)) changed.Add(name);
                }
            }
            changed.AddRange(committed.Inventory.Files.Keys.Where(path => !seen.Contains(path)).Select(Name));
        }
        foreach (var (repository, files) in remaining)
            unverifiable.AddRange(files.Select(file => $"No current repository matches the pin for {JsonSerializer.Serialize(file.Path)} (repository {repository.Id})."));

        var details = new List<string>();
        if (changed.Count > 0) details.Add($"The changed or new instruction files are {ListFiles(changed)}.");
        if (removed.Count > 0) details.Add($"The removed instruction files are {ListFiles(removed)}.");
        details.AddRange(unverifiable);
        return details.Count == 0 ? null : $"{InstructionInventoryMismatch(request)} {string.Join(" ", details)} "
            + "Have the migration author make a presence-signed revision with the current inventory. "
            + "Keep the existing pins and reviews for unchanged files, remove pins for deleted files, and record new reviews of exactly the changed or new files. "
            + $"If no instruction files remain, use the inventory entry {JsonSerializer.Serialize(InstructionReviewUpgrade.EmptyText)}. "
            + "Repair any unavailable inventory or unverifiable pins before retrying the closure.";

        static string ListFiles(List<string> files) => string.Join(", ", files.Order(StringComparer.Ordinal));
    }

    private sealed record CommittedInstructions(string ClonePath, WorkspaceHistory History, WorkspaceInstructions Inventory);

    private static WorkspaceInstructions PinnedInstructions(RecordEnvelope repository, CommittedInstructions committed,
        IWorkspaceProvider workspace, string commit)
    {
        if (commit == committed.History.Head) return committed.Inventory;

        // A branch switch can leave the pin outside HEAD's ancestry. It still has to be an exact
        // commit in this registered repository, with readable, verified bytes at the listed path.
        WorkspaceHistory history = committed.History.Parents.ContainsKey(commit) ? committed.History
            : workspace.CheckCommitHistory(committed.ClonePath, commit);
        if (history.Problem is null && (history.Head == commit || committed.History.Parents.ContainsKey(commit))
            && RepositoryCommitCoverage.MatchesRepository(repository, history)
            && history.ReadInstructionFiles?.Invoke(commit) is WorkspaceInstructions instructions)
            return instructions;
        return new(new Dictionary<string, byte[]>(StringComparer.Ordinal), "The pinned commit could not be verified.");
    }

    private string[] InstructionInventory(EstateModel model)
    {
        var inventory = new List<string>();
        foreach (var (repository, committed, problem) in CommittedInstructionSources(model, Providers.Workspace("git")))
        {
            if (committed is null)
                inventory.Add(InstructionReviewUpgrade.UnavailableText(repository.Id, problem!));
            else
                inventory.AddRange(committed.Inventory.Files.OrderBy(file => file.Key, StringComparer.Ordinal).Select(file =>
                    InstructionReviewUpgrade.Text(new(repository.Reference, new(file.Key, ContentHash.Sha256(file.Value), committed.History.Head!)))));
        }
        if (inventory.Count == 0) inventory.Add(InstructionReviewUpgrade.EmptyText);
        return [.. inventory];
    }

    private static IEnumerable<(RecordEnvelope Repository, CommittedInstructions? Committed, string? Problem)>
        CommittedInstructionSources(EstateModel model, IWorkspaceProvider? workspace)
    {
        IReadOnlyDictionary<string, string>? clones;
        try { clones = RepositoryClones.All(model.Manifest!.Estate); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            clones = null;
        }

        foreach (RecordEnvelope repository in model.Current("resource").Where(resource => EstateModel.BodyString(resource, "kind") == "repository")
            .OrderBy(resource => resource.Id, StringComparer.Ordinal))
        {
            string? clone = model.Chain(repository).Reverse().Select(id => clones?.GetValueOrDefault(id)).FirstOrDefault(path => path is not null);
            string register = $"Register a complete clone with vericairn sources clone <clone> --resource {repository.Id}.";
            if (clone is null || !Directory.Exists(clone))
            {
                string reason = clones is null ? "The local clone registry could not be read. Repair the local clone registry first."
                    : clone is null ? "No clone is registered on this machine." : "The registered clone is unavailable on this machine.";
                yield return (repository, null, reason + " " + register);
                continue;
            }
            WorkspaceHistory? history = workspace?.CheckCloneHistory(clone);
            if (history is not { Problem: null, Head: string head } || !RepositoryCommitCoverage.MatchesRepository(repository, history))
            {
                string reason = workspace is null ? "No Git workspace provider is installed. Install the built-in Git workspace provider."
                    : history?.Problem ?? "The clone's origin or root does not match the repository resource.";
                yield return (repository, null, reason + " " + register);
                continue;
            }
            WorkspaceInstructions? files = history.ReadInstructionFiles?.Invoke(head);
            if (files is not { Problem: null })
            {
                yield return (repository, null, files?.Problem
                    ?? "The workspace provider cannot inventory committed instruction files. Select the built-in Git workspace provider.");
                continue;
            }
            yield return (repository, new(clone, history, files), null);
        }
    }

    private (AuthoredRecord? Record, Problem? Refusal) InstructionRequest(EstateModel model, RecordEnvelope migration)
    {
        if (model.Manifest is null || model.RootOperator is not string operatorId)
            return (null, new Problem("refused", "No estate operator can receive the instruction-file review request.", []));

        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            to = operatorId,
            askedBy = migration.By,
            action = "Review repository instruction files after the Vericairn upgrade.",
            why = "Worker run admission requires signed human reviews of the exact instruction bytes. An unreconciled run from before 0.9.5 has no device inventory, so it can affect every signer. " + RunExposure.InstructionReviewReconciliationRemedy,
            recommendation = "Follow the remedy on any unavailable inventory line. Render each named or repaired commit with vericairn sources render-review <resource> --head <commit> --instructions. The migration author can replace unavailable or outdated lines with the exact inventory in a superseding request signed with an admitted presence-required device using vericairn records new operator-request --supersedes <request> --by <migration-author> --subject <migration-pin> --body <file>. Keep the pins and reviews for unchanged files when revising a completed upgrade's request. Record any missing passing reviews of the listed files with the reviewers' admitted presence-required devices from sessions with no outside-derived exposure, and close the request.",
            consequence = "Runs that use instruction files without reviews at their current hashes wait.",
            kind = "action",
            destination = InstructionReviewUpgrade.Destination,
            content = InstructionInventory(model).Select(text => new { kind = "text", hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)), text }).ToArray(),
        });
        var draft = new RecordDraft("operator-request", migration.By, body, migration.Reference, Format: 3);
        (AuthoredRecord? request, Problem? refusal) = AuthorLocked(draft, model);
        if (request is null || request.Envelope.Signatures.Count > 0) return (request, refusal);

        string message = $"The instruction-file review request must be signed by migration author {migration.By}. Rerun the upgrade on a machine that holds one of that author's admitted device keys.";
        return (null, new Problem("rejected", message, [new("error", "signature.required", "operator-request", message)]));
    }
}
