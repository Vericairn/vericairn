// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubReleaseProvider
{
    private readonly Func<ProcessStartInfo, ProcessResult> run;

    private const string VerificationOrigin = "https://api.github.com/";
    private const string DispatchEvent = "workflow_dispatch";
    private const string ReviewedWorkflow = ".github/workflows/ci.yml";
    private const string ReviewedReusableWorkflow = ".github/workflows/package.yml";
    // The reviewed dispatch uses the event checkout throughout, and ci-gate requires the full shard plan.
    // Review both workflow definitions and their qualifying inputs before changing either digest.
    private const string ReviewedWorkflowHash = "sha256:2f9a2c6741d374ec8a03133d0541c53d95f98126ac6ae91dc506545dc88e6a90";
    private const string ReviewedReusableWorkflowHash = "sha256:b1982aea3dcb20f8caed1bf4d88c9a15488c91036d53dda4680602dc660ea9fc";
    private const int JobsPerPage = 100;
    private const int MaxJobs = 500;
    private const int MaxVerificationReads = 24;
    private static readonly HttpClient VerificationClient = new(Releases.GitHubReleaseSource.CreateHandler())
    {
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    // A general check report can still be recorded with the user's existing GitHub CLI login.
    internal RunObservation? ObserveVerificationRun(string destination, string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (!Patterns.GitHubRepository.IsMatch(destination) || !SoftwareVerificationSource.IsGitHubId(runId))
            return ObserveCliRun(destination, runId);

        string repository = destination.ToLowerInvariant();
        return ReadGeneralVerificationRun(ReadCliVerificationApi, repository, runId) ?? ObserveCliRun(destination, runId);
    }

    private static RunObservation? ReadGeneralVerificationRun(Func<string, JsonElement?> read, string repository, string runId)
    {
        string origin = "https://github.com/" + repository;
        string runPath = $"repos/{repository}/actions/runs/{runId}";
        JsonElement run = read(runPath) ?? default;
        string? attempt = PositiveId(run, "run_attempt");
        if (PositiveId(run, "id") != runId || PositiveId(run, "workflow_id") is not string workflow
            || Text(run, "html_url") is not string url || SoftwareVerificationSource.GitHubRunRepository(url, runId) != origin
            || Text(run, "head_sha") is not string head || !Patterns.Commit.IsMatch(head))
        {
            return null;
        }

        string status = Text(run, "status") ?? "unknown";
        string? conclusion = Text(run, "conclusion");
        string? runEvent = Text(run, "event");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["runner"] = "github-actions",
            ["runWorkflow"] = workflow,
            ["checkSource"] = workflow,
            ["repository"] = origin,
        };
        if (runEvent is not null)
            environment["runEvent"] = runEvent;
        if (attempt is not null)
            environment["runAttempt"] = attempt;

        // A dispatch selects its workflow at the event commit. Job head metadata alone is not a checkout.
        if (status == "completed" && conclusion == "success" && runEvent == DispatchEvent && attempt is not null
            && Text(run, "updated_at") is string completedAt && RecordParser.IsTimestamp(completedAt)
            && Text(Field(run, "head_commit"), "id") == head && SameRepository(run, repository))
        {
            string? workflowHash = WorkflowHash(read, run, repository, head, requireReviewedCheckout: false);
            if (workflowHash is not null)
            {
                environment["runWorkflowHash"] = workflowHash;
                environment["runCompletedAt"] = completedAt;
            }
        }

        return new RunObservation(runId, status, conclusion, head, url, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions", environment);
    }

    // The release observer uses a separate REST path. The general check keeps its CLI fallback.
    private RunObservation? ObserveCliRun(string destination, string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (Gh(out string output, "run", "view", runId, "-R", destination, "--json", "databaseId,status,conclusion,headSha,url,workflowDatabaseId") != 0)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("databaseId", out JsonElement id) || id.ValueKind != JsonValueKind.Number
            || !id.TryGetInt64(out long databaseId) || databaseId.ToString(CultureInfo.InvariantCulture) != runId
            || !SoftwareVerificationSource.IsGitHubId(runId))
        {
            return null;
        }

        string? conclusion = root.TryGetProperty("conclusion", out JsonElement c) && c.ValueKind == JsonValueKind.String && c.GetString()!.Length > 0 ? c.GetString() : null;
        string url = root.GetProperty("url").GetString() ?? string.Empty;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = "github-hosted" };
        if (root.TryGetProperty("workflowDatabaseId", out JsonElement workflow) && workflow.ValueKind == JsonValueKind.Number
            && workflow.TryGetInt64(out long workflowId) && workflowId > 0
            && SoftwareVerificationSource.GitHubRunRepository(url, runId) is string repository)
        {
            string observedWorkflow = workflowId.ToString(CultureInfo.InvariantCulture);
            environment["runWorkflow"] = observedWorkflow;
            environment["checkSource"] = observedWorkflow;
            environment["repository"] = repository;
        }
        return new RunObservation(runId, root.GetProperty("status").GetString() ?? "unknown", conclusion, root.GetProperty("headSha").GetString() ?? string.Empty,
            url, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions", environment);
    }

    private JsonElement? ReadCliVerificationApi(string endpoint)
    {
        try
        {
            if (Gh(out string output, "api", "--hostname", "github.com", endpoint) != 0) return null;
            using JsonDocument document = JsonDocument.Parse(output);
            return document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is ProviderRefusedException or JsonException)
        {
            return null;
        }
    }

    private int Gh(out string output, params string[] arguments)
    {
        var info = new ProcessStartInfo("gh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["GH_PROMPT_DISABLED"] = "1";
        info.Environment["NO_COLOR"] = "1";
        ProcessResult result = run(info);
        if (result.Outcome != ProcessOutcome.Exited)
        {
            string message = result.Outcome == ProcessOutcome.NotStarted
                ? "The GitHub CLI (gh) could not be started; install it on the PATH and log in yourself."
                : $"gh {result.Description}.";
            throw new ProviderRefusedException(message);
        }

        output = result.ExitCode == 0 ? result.StandardOutput : result.StandardError + result.StandardOutput;
        return result.ExitCode!.Value;
    }

    // Gate evaluation reads GitHub directly over TLS without an operator login. Recording a provider report
    // or keeping its receipt does not confirm the declared release check.
    internal (RunObservation? Run, string? Reason) ConfirmVerificationRun(string destination, string runId, string attempt,
        IReadOnlyList<string> requiredJobs, CancellationToken cancellationToken)
    {
        if (!Patterns.GitHubRepository.IsMatch(destination) || !SoftwareVerificationSource.IsGitHubId(runId)
            || !SoftwareVerificationSource.IsGitHubId(attempt))
        {
            return (null, null);
        }

        if (!SoftwareReleaseVerification.SupportsGitHubRequiredJobs(requiredJobs))
        {
            return (null, SoftwareReleaseVerification.GitHubRequiredJobProblem);
        }

        int requests = 0;
        try
        {
            RunObservation? run = ReadVerificationRun(ReadProvider, destination.ToLowerInvariant(), runId, attempt, requiredJobs, out string? reason);
            return (run, reason);
        }
        catch (VerificationReadRefusedException exception)
        {
            return (null, exception.Message);
        }

        JsonElement? ReadProvider(string endpoint)
        {
            if (++requests > MaxVerificationReads || cancellationToken.IsCancellationRequested)
                throw new VerificationReadRefusedException("GitHub Actions confirmation exceeded its read budget. Retry goal next.");

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, VerificationOrigin + endpoint);
                request.Headers.UserAgent.ParseAdd("Vericairn");
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using HttpResponseMessage response = verificationClient.SendAsync(request, cancellationToken).GetAwaiter().GetResult();
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    throw new VerificationReadRefusedException("GitHub's public API refused access. Confirm the run is public and retry goal next when API access is available.");
                }
                if ((int)response.StatusCode >= 500)
                    throw new VerificationReadRefusedException("GitHub's public API is unavailable. Retry goal next.");

                if (!response.IsSuccessStatusCode) return null;
                using JsonDocument document = JsonDocument.Parse(response.Content.ReadAsStream(cancellationToken));
                return document.RootElement.Clone();
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
            {
                throw new VerificationReadRefusedException("This runtime could not read the run from GitHub Actions because it could not reach its public API. Check provider access and retry goal next.", exception);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    // The exception messages are adapter-owned diagnostics. Provider content is never surfaced as a wait reason.
    private sealed class VerificationReadRefusedException(string message, Exception? inner = null) : Exception(message, inner)
    {
    }

    private static RunObservation? ReadVerificationRun(Func<string, JsonElement?> read, string repository, string runId,
        string? requiredAttempt, IReadOnlyList<string> requiredJobs, out string? reason)
    {
        reason = null;
        string origin = "https://github.com/" + repository;
        string runPath = $"repos/{repository}/actions/runs/{runId}";
        string attemptPath = requiredAttempt is null ? runPath : $"{runPath}/attempts/{requiredAttempt}";
        JsonElement run = read(attemptPath) ?? default;
        string? attempt = PositiveId(run, "run_attempt");
        string? workflow = PositiveId(run, "workflow_id");
        if (PositiveId(run, "id") != runId || Text(run, "html_url") is not string url
            || SoftwareVerificationSource.GitHubRunRepository(url, runId) is not string reportedOrigin
            || Text(run, "head_sha") is not string head || !Patterns.Commit.IsMatch(head)
            || requiredAttempt is not null && (attempt != requiredAttempt || workflow is null || reportedOrigin != origin))
        {
            return null;
        }

        string status = Text(run, "status") ?? "unknown";
        string? conclusion = Text(run, "conclusion");
        string? runEvent = Text(run, "event");
        // Recording preserves the reported workflow and repository. Only a matching source can carry checkout evidence.
        bool matchingSource = reportedOrigin == origin && workflow is not null;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["runner"] = matchingSource ? "github-actions" : "github-hosted",
        };
        if (workflow is not null)
        {
            environment["runWorkflow"] = workflow;
            environment["checkSource"] = workflow;
            environment["repository"] = reportedOrigin;
        }
        if (matchingSource && runEvent is not null)
            environment["runEvent"] = runEvent;
        if (matchingSource && attempt is not null)
            environment["runAttempt"] = attempt;

        // A dispatch selects its workflow at the event commit. Job head metadata alone is not a checkout.
        // Live confirmation also requires the reviewed workflow definitions that fix the checkout.
        if (matchingSource && status == "completed" && conclusion == "success" && runEvent == DispatchEvent && attempt is not null
            && Text(run, "updated_at") is string completedAt && RecordParser.IsTimestamp(completedAt)
            && Text(Field(run, "head_commit"), "id") == head && SameRepository(run, repository))
        {
            if (requiredAttempt is not null && !VerifyJobs(read, attemptPath, runId, requiredAttempt, head, completedAt, requiredJobs))
            {
                reason = "GitHub Actions did not confirm successful completion of the required jobs for this run attempt. Check ci-gate and retry goal next.";
                return null;
            }

            string? workflowHash = null;
            try
            {
                workflowHash = WorkflowHash(read, run, repository, head, requireReviewedCheckout: requiredAttempt is not null);
            }
            catch (ProviderRefusedException) when (requiredAttempt is null)
            {
                // General verification can record the run report when supplemental checkout evidence is unavailable.
            }
            if (workflowHash is not null)
            {
                environment["runWorkflowHash"] = workflowHash;
                environment["runCompletedAt"] = completedAt;
            }
            else if (requiredAttempt is not null)
            {
                reason = "GitHub Actions did not confirm the reviewed checkout contract. Use the reviewed ci.yml and its same-commit package.yml as described in the release-flow procedure.";
                return null;
            }
        }

        return new RunObservation(runId, status, conclusion, head, url, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions", environment);
    }

    private static bool VerifyJobs(Func<string, JsonElement?> read, string attemptPath, string runId, string attempt,
        string commit, string completedAt, IReadOnlyList<string> requiredJobs)
    {
        var required = requiredJobs.ToHashSet(StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int? total = null;
        for (int page = 1; page <= MaxJobs / JobsPerPage; page++)
        {
            JsonElement root = read($"{attemptPath}/jobs?per_page={JobsPerPage}&page={page}") ?? default;
            JsonElement jobs = Field(root, "jobs");
            if (Field(root, "total_count") is not { ValueKind: JsonValueKind.Number } count
                || !count.TryGetInt32(out int expected) || expected < required.Count || expected > MaxJobs
                || total is not null && total != expected
                || jobs.ValueKind != JsonValueKind.Array || jobs.GetArrayLength() != Math.Min(JobsPerPage, expected - ids.Count))
            {
                return false;
            }

            total = expected;
            foreach (JsonElement job in jobs.EnumerateArray())
            {
                if (PositiveId(job, "id") is not string id || !ids.Add(id))
                    return false;

                string? name = Text(job, "name");
                if (name is not null && required.Contains(name)
                    && (!found.Add(name) || PositiveId(job, "run_id") != runId || Text(job, "head_sha") != commit
                        || Field(job, "run_attempt").ValueKind != JsonValueKind.Undefined && PositiveId(job, "run_attempt") != attempt
                        || Text(job, "status") != "completed" || Text(job, "conclusion") != "success"
                        || Text(job, "completed_at") is not string jobEnd || !RecordParser.IsTimestamp(jobEnd)
                        || string.CompareOrdinal(jobEnd, completedAt) > 0))
                {
                    return false;
                }
            }

            if (ids.Count == expected)
                return found.SetEquals(required);
        }

        return false;
    }

    private static bool SameRepository(JsonElement run, string repository)
    {
        JsonElement runRepository = Field(run, "repository");
        JsonElement headRepository = Field(run, "head_repository");
        return PositiveId(runRepository, "id") is string id && PositiveId(headRepository, "id") == id
            && string.Equals(Text(runRepository, "full_name"), repository, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Text(headRepository, "full_name"), repository, StringComparison.OrdinalIgnoreCase);
    }

    private static string? WorkflowHash(Func<string, JsonElement?> read, JsonElement run, string repository, string head,
        bool requireReviewedCheckout)
    {
        if (WorkflowPath(Text(run, "path")) is not string workflow)
            return null;

        var paths = new HashSet<string>(StringComparer.Ordinal) { workflow };
        JsonElement references = Field(run, "referenced_workflows");
        if (references.ValueKind == JsonValueKind.Array)
        {
            string prefix = repository + "/";
            foreach (JsonElement reference in references.EnumerateArray())
            {
                if (Text(reference, "sha") != head || Text(reference, "path") is not string qualified
                    || !qualified.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || WorkflowPath(qualified[prefix.Length..]) is not string path)
                {
                    return null;
                }

                paths.Add(path);
            }
        }
        else if (references.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return null;
        }

        if (requireReviewedCheckout && (workflow != ReviewedWorkflow || paths.Count != 2 || !paths.Contains(ReviewedReusableWorkflow)))
            return null;

        JsonElement exact = read($"repos/{repository}/git/commits/{head}") ?? default;
        if (Text(exact, "sha") != head || Text(Field(exact, "tree"), "sha") is not string tree || !Patterns.Commit.IsMatch(tree))
            return null;

        // The tree covers scripts, local actions, build inputs and any other file in the event checkout.
        var pins = new Dictionary<string, string>(StringComparer.Ordinal) { ["checkoutTree"] = tree };
        foreach (string path in paths)
        {
            JsonElement file = read($"repos/{repository}/contents/{path}?ref={head}") ?? default;
            if (Text(file, "type") != "file" || Text(file, "path") != path
                || Text(file, "encoding") != "base64" || Text(file, "content") is not string content)
            {
                return null;
            }

            try
            {
                pins.Add(path, ContentHash.Sha256(Convert.FromBase64String(content)));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        if (requireReviewedCheckout && (pins[ReviewedWorkflow] != ReviewedWorkflowHash
            || pins[ReviewedReusableWorkflow] != ReviewedReusableWorkflowHash))
        {
            return null;
        }

        return ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(pins)));
    }

    private static string? WorkflowPath(string? path)
    {
        const string directory = ".github/workflows/";
        if (path is null || !path.StartsWith(directory, StringComparison.Ordinal))
            return null;

        int separator = path.IndexOf('@');
        string file = separator < 0 ? path : path[..separator];
        return (file.EndsWith(".yml", StringComparison.Ordinal) || file.EndsWith(".yaml", StringComparison.Ordinal))
            && file[directory.Length..].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
            ? file : null;
    }

    private static string? PositiveId(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture) : null;
}
