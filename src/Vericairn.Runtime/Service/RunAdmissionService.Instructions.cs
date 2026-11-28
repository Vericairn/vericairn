// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

internal sealed partial class RunAdmissionService
{
    private static void CheckInstructions(EstateModel model, RecordEnvelope repository, WorkspaceHistory history, RunExposure exposure,
        Func<RecordEnvelope, bool> canCut)
    {
        string source = repository.Reference.ToString();
        if (history.Problem is not null || history.Head is not string head || history.ReadInstructionFiles is null)
        {
            exposure.UnknownInstructions(source, "Verify the workspace base or register a complete clone of the repository before starting the run.");
            return;
        }

        WorkspaceInstructions inventory = history.ReadInstructionFiles(head);
        if (inventory.Problem is string inventoryProblem)
        {
            exposure.UnknownInstructions(source, inventoryProblem);
            return;
        }

        var hashes = inventory.Files.ToDictionary(file => file.Key, file => ContentHash.Sha256(file.Value), StringComparer.Ordinal);
        exposure.InstructionFiles = hashes;
        if (hashes.Count == 0) return;
        if (!RepositoryCommitCoverage.MatchesRepository(repository, history))
        {
            exposure.UnknownInstructions(source, "Register a clone whose origin or root matches this repository resource before starting the run.");
            return;
        }

        var inventories = new Dictionary<string, WorkspaceInstructions>(StringComparer.Ordinal) { [head] = inventory };
        var approvals = new Dictionary<string, RecordEnvelope>(StringComparer.Ordinal);
        foreach ((RecordEnvelope review, RepositoryInstructionReview file) in RepositoryInstructionReview.Passing(model, repository, before: null, canCut: canCut))
        {
            if (approvals.ContainsKey(file.Path) || hashes.GetValueOrDefault(file.Path) != file.Hash
                || !history.Parents.ContainsKey(file.Commit)) continue;
            if (!inventories.TryGetValue(file.Commit, out WorkspaceInstructions? reviewed))
            {
                reviewed = history.ReadInstructionFiles(file.Commit);
                inventories.Add(file.Commit, reviewed);
            }

            if (reviewed.Problem is null && reviewed.Files.TryGetValue(file.Path, out byte[]? bytes) && ContentHash.Sha256(bytes) == file.Hash)
                approvals.Add(file.Path, review);
            if (approvals.Count == hashes.Count) break;
        }

        foreach ((string path, string hash) in hashes)
        {
            string evidence = $"{source} {JsonSerializer.Serialize(path)} {hash} at {head}";
            if (approvals.TryGetValue(path, out RecordEnvelope? review))
            {
                exposure.Absent("reads", "unreviewed instruction file", evidence);
                exposure.Handoff(review);
            }
            else
            {
                exposure.UnreviewedInstruction(evidence);
            }
        }
    }

    private static string? PreparedInstructions(IWorkspaceProvider workspaces, PreparedWorkspace workspace, RunExposure exposure)
    {
        if (exposure.WorkspaceBase != workspace.Commit) return "The prepared commit differs from the admitted instruction inventory.";
        try { return workspaces.CheckPreparedInstructions(workspace, exposure.InstructionFiles); }
        catch (ProviderRefusedException exception) { return exception.Message; }
    }
}
