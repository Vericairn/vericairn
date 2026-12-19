// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal delegate (RunObservation? Run, string? Reason) WorkflowVerification(string destination, string runId, string attempt, IReadOnlyList<string> requiredJobs, CancellationToken cancellationToken);

/// <summary>Uses the signed record to locate a run and confirms it live with the declared CI on each evaluation.</summary>
internal static class SoftwareVerificationConfirmation
{
    internal static void Register(ProviderRegistry registry, Func<WorkflowVerification?> github) =>
        registry.RegisterEvidenceMatcher(SoftwareReleaseVerification.CiEvidenceMatcher, (record, ci, reads) => Confirm(github(), record, ci, reads));

    private static EvidenceMatch Confirm(WorkflowVerification? provider, RecordEnvelope record, JsonElement ci, EvidenceConfirmation reads)
    {
        if (provider is null)
        {
            return new(null, "This runtime has no GitHub Actions confirmation adapter. Evaluate the release with a runtime that provides it.");
        }

        JsonElement report = TJson.Object(record.Body, "environment");
        if (TJson.Text(report, "runId") is not string runId || TJson.Text(report, "runAttempt") is not string attempt ||
            TJson.Text(report, "runUrl") is not string url || SoftwareVerificationSource.GitHubRunRepository(url, runId) is not string origin)
        {
            return new(null, "The verification does not identify an exact GitHub Actions run and attempt.");
        }

        // Share the live provider response. Each pointer still has to qualify against that response.
        string? commit = TJson.Text(record.Body, "commit");
        var key = (SoftwareReleaseVerification.CiEvidenceMatcher, origin, runId, attempt, commit, CanonicalJson.Serialize(ci));
        if (!reads.TryRead(key, ReadRun, out (RunObservation? Run, string? Reason) confirmation))
        {
            return new(null, BudgetExpired: true);
        }

        (RunObservation? run, string? reason) = confirmation;
        if (reason is not null)
        {
            return new(null, reason);
        }

        if (run is null)
        {
            return new(null, "This runtime could not confirm the run attempt through the public GitHub Actions API. Check the repository, run, and provider access, then retry goal next.");
        }

        if (run is not { Method: "github-actions", Status: "completed", Conclusion: "success", Environment: { } observed })
        {
            return new(null, "GitHub Actions did not confirm a completed, successful run. Check the attempt's status and conclusion, then retry goal next.");
        }

        if (run.RunId != runId || SoftwareVerificationSource.GitHubRunRepository(run.Url, runId) != origin ||
            observed.GetValueOrDefault("repository") != origin || observed.GetValueOrDefault("runAttempt") != attempt ||
            observed.GetValueOrDefault("runWorkflow") != TJson.Text(ci, "workflow") ||
            observed.GetValueOrDefault("runEvent") != TJson.Text(ci, "event"))
        {
            return new(null, "GitHub Actions did not confirm the declared repository, workflow, event, and run attempt. Check the declaration and run, then retry goal next.");
        }

        if (run.HeadSha != commit)
        {
            return new(null, "GitHub Actions did not confirm the exact release commit checkout. Record a run of the named commit.");
        }

        if (observed.GetValueOrDefault("runWorkflowHash") != TJson.Text(ci, "workflowHash"))
        {
            return new(null, "GitHub Actions did not confirm the pinned workflow bytes and checkout tree. Check the reviewed workflow manifest and the run, then retry goal next.");
        }

        if (!DateTimeOffset.TryParseExact(observed.GetValueOrDefault("runCompletedAt"), "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset completed) || completed > record.AtTime)
        {
            return new(null, "GitHub Actions did not confirm that the run completed by the verification's recorded time. Record the verification after the run has completed.");
        }

        return new(completed);

        (RunObservation? Run, string? Reason) ReadRun(CancellationToken cancellationToken)
        {
            try
            {
                string destination = new Uri(origin).AbsolutePath.TrimStart('/');
                return provider(destination, runId, attempt, TJson.Strings(ci, "requiredJobs").ToArray(), cancellationToken);
            }
            catch (Exception exception) when (exception is ProviderUncertainException or ProviderRefusedException)
            {
                return (null, "This runtime could not read the run from GitHub Actions. Check provider access and retry goal next.");
            }
        }
    }
}
