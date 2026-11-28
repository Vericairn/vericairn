// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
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
            || !InstructionReviewUpgrade.IsRequest(request)) return null;

        if (!InstructionInventoryMatches(model, request))
            return $"{InstructionInventoryMismatch(request)} {InstructionInventoryRepair} Then retry the closure.";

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

    private string[] InstructionInventory(EstateModel model)
    {
        var inventory = new List<string>();
        IWorkspaceProvider? workspace = Providers.Workspace("git");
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
                inventory.Add(InstructionReviewUpgrade.UnavailableText(repository.Id, reason + " " + register));
                continue;
            }
            WorkspaceHistory? history = workspace?.CheckCloneHistory(clone);
            if (history is not { Problem: null, Head: string head } || !RepositoryCommitCoverage.MatchesRepository(repository, history))
            {
                string reason = workspace is null ? "No Git workspace provider is installed. Install the built-in Git workspace provider."
                    : history?.Problem ?? "The clone's origin or root does not match the repository resource.";
                inventory.Add(InstructionReviewUpgrade.UnavailableText(repository.Id, reason + " " + register));
                continue;
            }
            WorkspaceInstructions? files = history.ReadInstructionFiles?.Invoke(head);
            if (files is not { Problem: null })
            {
                inventory.Add(InstructionReviewUpgrade.UnavailableText(repository.Id, files?.Problem
                    ?? "The workspace provider cannot inventory committed instruction files. Select the built-in Git workspace provider."));
                continue;
            }
            inventory.AddRange(files.Files.OrderBy(file => file.Key, StringComparer.Ordinal).Select(file =>
                InstructionReviewUpgrade.Text(new(repository.Reference, new(file.Key, ContentHash.Sha256(file.Value), head)))));
        }
        if (inventory.Count == 0) inventory.Add(InstructionReviewUpgrade.EmptyText);
        return [.. inventory];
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
            recommendation = "Follow the remedy on any unavailable inventory line. Render each named or repaired commit with vericairn sources render-review <resource> --head <commit> --instructions. The migration author can replace unavailable or outdated lines with the exact inventory in a superseding request signed with an admitted presence-required device using vericairn records new operator-request --supersedes <request> --by <migration-author> --subject <migration-pin> --body <file>. Then record the passing reviews with the reviewers' admitted presence-required devices from sessions with no outside-derived exposure, and close the request.",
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
