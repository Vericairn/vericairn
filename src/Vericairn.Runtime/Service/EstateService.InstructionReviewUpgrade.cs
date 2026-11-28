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
    private static bool NeedsInstructionRequest(EstateModel model, string? from, string? to, long format) =>
        format >= 3 && InstructionReviewUpgrade.Applies(from, to)
        && !model.OfType("operator-request").Any(InstructionReviewUpgrade.IsRequest);

    private (AuthoredRecord? Record, Problem? Refusal) InstructionRequest(EstateModel model, RecordEnvelope migration)
    {
        if (model.Manifest is null || model.RootOperator is not string operatorId)
            return (null, new Problem("refused", "No estate operator can receive the instruction-file review request.", []));
        var inventory = new List<string>();
        IWorkspaceProvider? workspace = Providers.Workspace("git");
        IReadOnlyDictionary<string, string> clones;
        try { clones = RepositoryClones.All(model.Manifest.Estate); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            clones = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        foreach (RecordEnvelope repository in model.Current("resource").Where(resource => EstateModel.BodyString(resource, "kind") == "repository")
            .OrderBy(resource => resource.Id, StringComparer.Ordinal))
        {
            string? clone = model.Chain(repository).Reverse().Select(id => clones.GetValueOrDefault(id)).FirstOrDefault(path => path is not null);
            WorkspaceHistory? history = clone is null || !Directory.Exists(clone) ? null : workspace?.CheckCloneHistory(clone);
            if (history is not { Problem: null, Head: string head } || !RepositoryCommitCoverage.MatchesRepository(repository, history)
                || history.ReadInstructionFiles?.Invoke(head) is not { Problem: null } files)
            {
                inventory.Add(InstructionReviewUpgrade.UnavailableText(repository.Id));
                continue;
            }
            inventory.AddRange(files.Files.OrderBy(file => file.Key, StringComparer.Ordinal).Select(file =>
                InstructionReviewUpgrade.Text(new(repository.Reference, new(file.Key, ContentHash.Sha256(file.Value), head)))));
        }
        if (inventory.Count == 0) inventory.Add(InstructionReviewUpgrade.EmptyText);

        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            to = operatorId,
            askedBy = migration.By,
            action = "Review repository instruction files after the Vericairn upgrade.",
            why = "Worker run admission requires signed human reviews of the exact instruction bytes.",
            recommendation = "Register missing clones, render each named commit with vericairn sources render-review <resource> --head <commit> --instructions, then record the passing reviews and close this request.",
            consequence = "Runs that use instruction files without reviews at their current hashes wait.",
            kind = "action",
            destination = InstructionReviewUpgrade.Destination,
            content = inventory.Select(text => new { kind = "text", hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)), text }).ToArray(),
        });
        return AuthorLocked(new RecordDraft("operator-request", migration.By, body, migration.Reference, Format: 3), model);
    }
}
