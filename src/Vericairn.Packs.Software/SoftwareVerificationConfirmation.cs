// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal delegate RunObservation? WorkflowVerification(string destination, string runId, string attempt, IReadOnlyList<string> requiredJobs);

/// <summary>Re-observes a release check at the declared CI before its signed evidence can count.</summary>
internal static class SoftwareVerificationConfirmation
{
    internal static void Register(ProviderRegistry registry, Func<WorkflowVerification?> github) =>
        registry.RegisterEvidenceMatcher(SoftwareReleaseVerification.CiEvidenceMatcher, (record, ci) => Confirm(github(), record, ci));

    private static EvidenceMatch Confirm(WorkflowVerification? provider, RecordEnvelope record, JsonElement ci)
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

        RunObservation? run;
        try
        {
            string destination = new Uri(origin).AbsolutePath.TrimStart('/');
            run = provider(destination, runId, attempt, TJson.Strings(ci, "requiredJobs").ToArray());
        }
        catch (Exception exception) when (exception is ProviderUncertainException or ProviderRefusedException)
        {
            return new(null, "This runtime could not read the run from GitHub Actions. Check provider access and retry goal next.");
        }

        if (run is null)
        {
            return new(null, "This runtime could not confirm the run attempt through the public GitHub Actions API. Check the repository, run, and provider access, then retry goal next.");
        }

        if (run is not { Method: "github-actions", Status: "completed", Conclusion: "success", Environment: { } observed } ||
            run.RunId != runId || run.HeadSha != TJson.Text(record.Body, "commit") ||
            SoftwareVerificationSource.GitHubRunRepository(run.Url, runId) != origin ||
            observed.GetValueOrDefault("repository") != origin || observed.GetValueOrDefault("runAttempt") != attempt ||
            observed.GetValueOrDefault("runWorkflow") != TJson.Text(ci, "workflow") ||
            observed.GetValueOrDefault("runEvent") != TJson.Text(ci, "event") ||
            observed.GetValueOrDefault("runWorkflowHash") != TJson.Text(ci, "workflowHash") ||
            !DateTimeOffset.TryParseExact(observed.GetValueOrDefault("runCompletedAt"), "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset completed) || completed > record.AtTime)
        {
            return new(null, "GitHub Actions did not confirm that exact run attempt, checkout, reviewed inputs, and required jobs at the recorded time. Check the declared workflow, pin, and run, then retry goal next.");
        }

        return new(completed);
    }
}
