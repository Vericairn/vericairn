// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubReleaseProvider
{
    // Keep a release dispatch's ordinary status lookup separate from a release check's checkout contract.
    internal RunObservation? ObserveVerificationRun(string destination, string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (!Patterns.GitHubRepository.IsMatch(destination) || !SoftwareVerificationSource.IsGitHubId(runId))
        {
            return ObserveRun(destination, runId);
        }

        string repository = destination.ToLowerInvariant();
        string origin = "https://github.com/" + repository;
        using JsonDocument? observation = ReadVerificationApi($"repos/{repository}/actions/runs/{runId}");
        JsonElement run = observation?.RootElement ?? default;
        if (PositiveId(run, "id") != runId || PositiveId(run, "workflow_id") is not string workflow ||
            Text(run, "html_url") is not string url || SoftwareVerificationSource.GitHubRunRepository(url, runId) != origin ||
            Text(run, "head_sha") is not string head || !Patterns.Commit.IsMatch(head))
        {
            return ObserveRun(destination, runId);
        }

        string status = Text(run, "status") ?? "unknown";
        string? conclusion = Text(run, "conclusion");
        string? runEvent = Text(run, "event");
        string? attempt = PositiveId(run, "run_attempt");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["runner"] = "github-actions",
            ["runWorkflow"] = workflow,
            ["checkSource"] = workflow,
            ["repository"] = origin,
        };
        if (runEvent is not null)
        {
            environment["runEvent"] = runEvent;
        }

        if (attempt is not null)
        {
            environment["runAttempt"] = attempt;
        }

        // A dispatch selects its workflow at the event commit. The product's declaration pins the reviewed
        // workflow files whose check jobs use that exact checkout. A PR's recorded head can denote another commit.
        if (status == "completed" && conclusion == "success" && runEvent == "workflow_dispatch" && attempt is not null
            && Text(Property(run, "head_commit"), "id") == head && SameRepository(run, repository)
            && WorkflowHash(run, repository, head) is string workflowHash)
        {
            environment["runWorkflowHash"] = workflowHash;
        }

        return new RunObservation(runId, status, conclusion, head, url, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions", environment);
    }

    private static bool SameRepository(JsonElement run, string repository)
    {
        JsonElement runRepository = Property(run, "repository");
        JsonElement headRepository = Property(run, "head_repository");
        return PositiveId(runRepository, "id") is string id && PositiveId(headRepository, "id") == id
            && string.Equals(Text(runRepository, "full_name"), repository, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Text(headRepository, "full_name"), repository, StringComparison.OrdinalIgnoreCase);
    }

    private string? WorkflowHash(JsonElement run, string repository, string head)
    {
        if (WorkflowPath(Text(run, "path")) is not string workflow)
        {
            return null;
        }

        var paths = new HashSet<string>(StringComparer.Ordinal) { workflow };
        JsonElement references = Property(run, "referenced_workflows");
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

        var pins = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            using JsonDocument? response = ReadVerificationApi($"repos/{repository}/contents/{path}?ref={head}");
            JsonElement file = response?.RootElement ?? default;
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

        return ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(pins)));
    }

    private JsonDocument? ReadVerificationApi(string endpoint)
    {
        try
        {
            return Gh(out string output, "api", "--hostname", "github.com", endpoint) == 0 ? JsonDocument.Parse(output) : null;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or JsonException)
        {
            return null;
        }
    }

    private static string? WorkflowPath(string? path)
    {
        const string directory = ".github/workflows/";
        if (path is null || !path.StartsWith(directory, StringComparison.Ordinal))
        {
            return null;
        }

        int separator = path.IndexOf('@');
        string file = separator < 0 ? path : path[..separator];
        return (file.EndsWith(".yml", StringComparison.Ordinal) || file.EndsWith(".yaml", StringComparison.Ordinal))
            && file[directory.Length..].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
            ? file : null;
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) ? value : default;

    private static string? Text(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string? PositiveId(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture) : null;
}
