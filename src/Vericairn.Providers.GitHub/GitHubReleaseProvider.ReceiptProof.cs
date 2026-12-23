// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubReleaseProvider
{
    ReleaseDispatchEvidence? IReleaseDispatchProof.ObserveReceiptProof(DispatchRequest request, string? recordedRunId)
    {
        if (ProofProfile(request) != GeneralProofProfile)
            return null;
        if (recordedRunId is null)
            return new(Pending: "There is no recorded dispatch receipt run number, so the GitHub release proof cannot be made. Reconcile the original identity. Use release observe --cancel <reason> to record its disposition after verified non-dispatch.");
        if (!long.TryParse(recordedRunId, NumberStyles.None, CultureInfo.InvariantCulture, out long runId) || runId <= 0)
            return new(Pending: "The dispatch receipt run number is unreadable.");

        string repository = request.Destination;
        RequireRepository(repository);
        if (request.ExpectedCommit is not { } commit || !Patterns.Commit.IsMatch(commit))
            return new(Pending: "The submitted release commit is missing or unreadable.");
        if (!request.Inputs.TryGetValue("version", out string? version) || !FileName(version))
            return new(Pending: "The submitted release version is missing or unreadable.");
        string workflow = request.Setting("workflow", "release.yml");
        if (!workflow.StartsWith(WorkflowDirectory, StringComparison.Ordinal)) workflow = WorkflowDirectory + workflow;
        if (!FileName(workflow[WorkflowDirectory.Length..]))
            return new(Pending: "The declared workflow for the release is unreadable.");
        string reference = request.Setting("ref", "main");
        string tag = ReleaseFlow.Tag(version);

        var requests = new Requests(this, request.Settings);
        string evidence = "The dispatch receipt run";
        try
        {
            // This endpoint describes the current attempt of the exact run. Do not list or search runs.
            string runPath = $"{repository}/actions/runs/{runId.ToString(CultureInfo.InvariantCulture)}";
            if (requests.GetJson("repos/" + runPath) is not { } run)
                return new(Pending: "The dispatch receipt run is missing or unreadable on GitHub.");
            if (Number(run, "id") != runId || ExactHtmlUrl(Text(run, "html_url"), "/" + runPath) is not { } runUrl)
                return new(Pending: "The GitHub run number or run URL does not match the dispatch receipt.");
            if (!string.Equals(Text(Field(run, "repository"), "full_name"), repository, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Text(Field(run, "head_repository"), "full_name"), repository, StringComparison.OrdinalIgnoreCase))
                return new(Pending: "The dispatch receipt run does not identify the destination repository.");
            if (Text(run, "event") != "workflow_dispatch")
                return new(Pending: "The dispatch receipt run is missing its workflow_dispatch event.");
            string[] path = Text(run, "path")?.Split('@', 2) ?? [];
            if (path.Length == 0 || path[0] != workflow)
                return new(Pending: "The dispatch receipt run does not identify the declared workflow.");
            string refName = RefName(reference);
            if (Text(run, "head_branch") != refName || path.Length == 2 && path[1] != reference && path[1] != refName)
                return new(Pending: "The dispatch receipt run does not identify the declared ref.");
            if (Text(run, "head_sha") != commit)
                return new(Pending: "The dispatch receipt run does not identify the submitted commit.");
            if (Number(run, "run_attempt") is not > 0)
                return new(Pending: "The latest run attempt is missing or unreadable.");
            if (Text(run, "status") != "completed")
                return new(Pending: "The latest run attempt has not completed.");
            if (RunConclusion(run) is not { } conclusion)
                return new(Pending: "The latest completed run attempt has a missing or unreadable conclusion.");

            var observedRun = new RunObservation(recordedRunId, "completed", conclusion, commit, runUrl,
                RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = "github-hosted" })
            { Redirects = requests.Redirects };
            if (conclusion != "success")
                return new(FailedRun: observedRun);

            evidence = $"The draft for release tag {tag}";
            if (FindRelease(requests, repository, tag) is not { } selected)
                return new(Pending: $"{evidence} is missing, unreadable or ambiguous on GitHub.");
            if (Number(selected, "id") is not (> 0 and { } releaseId) ||
                requests.GetJson($"repos/{repository}/releases/{releaseId.ToString(CultureInfo.InvariantCulture)}") is not { } draft ||
                Number(draft, "id") != releaseId || Text(draft, "tag_name") != tag)
                return new(Pending: $"{evidence} does not have matching GitHub release identity and tag evidence.");
            if (Field(draft, "draft").ValueKind != JsonValueKind.True)
                return new(Pending: $"Release {tag} was not observed as a draft.");

            // As in 0.9.6, the successful run supplies the candidate commit. A symbolic target can remain until
            // GitHub creates the tag, but an existing release tag or an exact draft target must agree with that commit.
            evidence = $"The draft commit evidence for release tag {tag}";
            if (Text(draft, "target_commitish") is not { Length: > 0 } target || target.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
                return new(Pending: $"{evidence} is missing or unreadable.");
            if (target.Length == commit.Length && target.All(char.IsAsciiHexDigit) && !target.Equals(commit, StringComparison.OrdinalIgnoreCase))
                return new(Pending: $"{evidence} does not match the submitted commit.");
            string? taggedCommit = ResolveTagCommit(requests, repository, TagPrefix + tag, out bool missingTag);
            if (!missingTag && taggedCommit is null)
                return new(Pending: $"The GitHub release tag {tag} cannot be read as an exact commit.");
            if (taggedCommit is not null && taggedCommit != commit)
                return new(Pending: $"The GitHub release tag {tag} does not point to the submitted commit.");

            string checksumName = request.Setting("checksums", "SHA256SUMS");
            if (!FileName(checksumName))
                return new(Pending: "The declared checksum file name is unreadable.");
            evidence = $"The draft checksum file {checksumName}";
            var (release, pending) = ExactDraft(requests, repository, draft, tag, commit, checksumName);
            if (release is null)
                return new(Pending: pending);
            return new(Proof: new(observedRun, release with { Redirects = requests.Redirects.Skip(observedRun.Redirects.Count).ToArray() }));
        }
        catch (ProviderRefusedException refusal) when (!refusal.DestinationDenied)
        {
            return new(Pending: $"{evidence} is unreadable. {refusal.Message}");
        }
    }
}
