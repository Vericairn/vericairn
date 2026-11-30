// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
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
        ExposureOrigins origins)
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
        var reviewProblems = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((RecordEnvelope review, RepositoryInstructionReview file) in RepositoryInstructionReview.Passing(model, repository, before: null, _ => true))
        {
            if (approvals.ContainsKey(file.Path) || hashes.GetValueOrDefault(file.Path) != file.Hash
                || !history.Parents.ContainsKey(file.Commit)) continue;
            if (!inventories.TryGetValue(file.Commit, out WorkspaceInstructions? reviewed))
            {
                reviewed = history.ReadInstructionFiles(file.Commit);
                inventories.Add(file.Commit, reviewed);
            }

            if (reviewed.Problem is not null || !reviewed.Files.TryGetValue(file.Path, out byte[]? bytes) || ContentHash.Sha256(bytes) != file.Hash)
                continue;
            if (origins.CanCut(review))
                approvals.Add(file.Path, review);
            else if (origins.InstructionReviewProblem(review) is string problem)
                reviewProblems.TryAdd(file.Path, problem);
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
                if (reviewProblems.TryGetValue(path, out string? problem))
                    exposure.InstructionReviewOriginProblem ??= problem;
                else if (origins.UnreconciledLegacyRun is string run)
                    exposure.InstructionReviewOriginProblem ??= $"Run {run} predates 0.9.5 and remains open for exposure accounting. It did not record a device inventory, so it can affect every review signer. {RunExposure.InstructionReviewReconciliationRemedy}";
            }
        }
    }

    private static Problem PreparedInstructionRefusal(RunExposure exposure, string detail) =>
        new("operation.exposure-unknown", detail, exposure.Findings("operation.exposure-unknown"));

    private static string? PreparedInstructions(IWorkspaceProvider workspaces, PreparedWorkspace workspace, RunExposure exposure)
    {
        if (exposure.WorkspaceBase != workspace.Commit) return "The prepared commit differs from the admitted instruction inventory.";
        try { return workspaces.CheckPreparedInstructions(workspace, exposure.InstructionFiles); }
        catch (ProviderRefusedException exception) { return exception.Message; }
    }
}
