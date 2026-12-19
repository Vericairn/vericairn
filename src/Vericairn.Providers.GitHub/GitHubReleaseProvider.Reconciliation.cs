// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubReleaseProvider
{
    private const string WorkflowDirectory = ".github/workflows/";
    private const string PackageWorkflow = WorkflowDirectory + "package.yml";
    private const string ChecksumsStep = "Checksums and notes";
    private const string ProofProfileSetting = "proof-profile";
    private const string FirstPartyProofProfile = "vericairn-release-v1";
    private const int MaximumChecksumBytes = 64 * 1024;

    /// <inheritdoc />
    public string CanonicalDestination(string destination) => destination.ToLowerInvariant();

    /// <inheritdoc />
    public bool RequiresDraftProof => true;

    /// <inheritdoc />
    public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireProofProfile(request);
        string repository = request.Destination;
        string workflow = request.Setting("workflow", "release.yml");
        if (!workflow.StartsWith(WorkflowDirectory, StringComparison.Ordinal)) workflow = WorkflowDirectory + workflow;
        if (!RepositoryName(repository) || !FileName(workflow[WorkflowDirectory.Length..]) ||
            request.ExpectedCommit is not { } commit || !Patterns.Commit.IsMatch(commit) ||
            request.Inputs.Count != 1 || !request.Inputs.TryGetValue("version", out string? version) || !FileName(version))
            return null;

        try
        {
            string tag = ReleaseFlow.Tag(version);
            if (Gh(out string selected, "release", "view", tag, "-R", repository, "--json", "databaseId") != 0 ||
                Number(Parse(selected), "databaseId") is not { } releaseId ||
                GitHubValue($"repos/{repository}/releases/{releaseId}") is not { } draft ||
                Number(draft, "id") != releaseId || Field(draft, "draft").ValueKind != JsonValueKind.True ||
                Text(draft, "target_commitish") != commit || Text(draft, "tag_name") != tag ||
                RunFromDraftNotes(Text(draft, "body"), version, commit) is not { } runId)
                return null;

            string reference = request.Setting("ref", "main");
            string runPath = $"repos/{repository}/actions/runs/{runId}";
            if (GitHubValue(runPath) is not { } run || !MatchesRun(run, runId, repository, workflow, reference, commit) ||
                !HasVersionArtifact(runPath, version) ||
                RunChecksums(runPath, repository, runId, commit) is not { } checksums)
                return null;

            string checksumName = request.Setting("checksums", "SHA256SUMS");
            ReleaseObservation? release = ExactDraft(repository, draft, tag, commit, checksumName, checksums);
            if (release is null || Text(run, "html_url") is not { } runUrl) return null;

            var observation = new RunObservation(runId.ToString(CultureInfo.InvariantCulture), "completed", "success", commit, runUrl,
                RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = "github-hosted" });
            return new(observation, release);
        }
        catch (Exception error) when (error is JsonException or ProviderRefusedException or ProviderUncertainException)
        {
            // Unreadable or unavailable evidence cannot establish either an exact match or an absence of dispatch.
            return null;
        }
    }

    private static void RequireProofProfile(DispatchRequest request)
    {
        string profile = request.Setting(ProofProfileSetting, FirstPartyProofProfile);
        if (profile != FirstPartyProofProfile)
            throw new ProviderRefusedException($"GitHub release proof profile '{profile}' is unsupported. Use '{FirstPartyProofProfile}' with a workflow that supplies its required packaging and draft evidence.");
    }

    private static long? RunFromDraftNotes(string? notes, string version, string commit)
    {
        if (notes is null) return null;
        const string prefix = "Evidence: workflow run ";
        string[] lines = notes.Split('\n', StringSplitOptions.TrimEntries);
        if (lines.FirstOrDefault() != $"Vericairn {version} (unsigned developer build)") return null;
        string[] commits = [.. lines.Where(line => line.StartsWith("Commit: ", StringComparison.Ordinal))];
        if (commits.Length != 1 || commits[0] != "Commit: " + commit) return null;

        string[] linked = [.. lines.Where(line => line.StartsWith(prefix, StringComparison.Ordinal))];
        if (linked.Length != 1) return null;
        ReadOnlySpan<char> link = linked[0].AsSpan(prefix.Length);
        int space = link.IndexOf(' ');
        return space > 0 && link[space..].StartsWith(" built and tested on ", StringComparison.Ordinal) &&
            long.TryParse(link[..space], NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0 ? id : null;
    }

    private static bool MatchesRun(JsonElement run, long runId, string repository, string workflow, string reference, string commit)
    {
        string? path = Text(run, "path");
        string? pathRef = path is not null && path.StartsWith(workflow + "@", StringComparison.Ordinal) ? path[(workflow.Length + 1)..] : null;
        string branch = RefName(reference);
        if (Number(run, "id") != runId || Number(run, "run_attempt") != 1 ||
            !string.Equals(Text(Field(run, "repository"), "full_name"), repository, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Text(Field(run, "head_repository"), "full_name"), repository, StringComparison.OrdinalIgnoreCase) ||
            Text(run, "event") != "workflow_dispatch" || Text(run, "head_sha") != commit || Text(run, "head_branch") != branch ||
            (path != workflow && pathRef is null) ||
            Text(run, "status") != "completed" || Text(run, "conclusion") != "success")
            return false;

        // The checked release uses the reusable package workflow from the same repository, exact ref and commit.
        string packagePath = repository + "/" + PackageWorkflow + "@";
        return Items(run, "referenced_workflows").Count(item =>
            Text(item, "path")?.StartsWith(packagePath, StringComparison.OrdinalIgnoreCase) == true &&
            Text(item, "sha") == commit && Text(item, "ref") is { } resolvedRef &&
            (pathRef is null || pathRef == resolvedRef || pathRef == RefName(resolvedRef)) &&
            resolvedRef == (reference.StartsWith("refs/", StringComparison.Ordinal) ? reference : "refs/heads/" + branch)) == 1;
    }

    private bool HasVersionArtifact(string runPath, string version)
    {
        // The pinned package workflow passes the checked version input through to this run's archive name.
        string name = "vericairn-" + version;
        if (GitHubValue($"{runPath}/artifacts?name={Uri.EscapeDataString(name)}") is not { } result ||
            Number(result, "total_count") != 1)
            return false;
        JsonElement[] artifacts = [.. Items(result, "artifacts")];
        return artifacts.Length == 1 && Text(artifacts[0], "name") == name &&
            Field(artifacts[0], "expired").ValueKind == JsonValueKind.False;
    }

    private Dictionary<string, string>? RunChecksums(string runPath, string repository, long runId, string commit)
    {
        if (GitHubValue(runPath + "/attempts/1/jobs?per_page=100") is not { } response) return null;
        JsonElement[] jobs = [.. Items(response, "jobs")];
        if (jobs.Length != Number(response, "total_count")) return null;
        JsonElement[] package = [.. jobs.Where(job => Text(job, "name") == "package / package")];
        if (package.Length != 1 || Number(package[0], "id") is not { } jobId || Number(package[0], "run_id") != runId ||
            Text(package[0], "head_sha") != commit || Text(package[0], "conclusion") != "success")
            return null;
        JsonElement[] steps = [.. Items(package[0], "steps").Where(step => Text(step, "name") == ChecksumsStep)];
        if (steps.Length != 1 || Text(steps[0], "conclusion") != "success" ||
            Time(Text(steps[0], "started_at")) is not { } started || Time(Text(steps[0], "completed_at")) is not { } completed ||
            Gh(out string log, "api", $"repos/{repository}/actions/jobs/{jobId}/logs") != 0)
            return null;

        // GitHub prefixes runner log lines with a timestamp. Read checksums only from the successful packaging step.
        using var reader = new StringReader(log);
        var checksums = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            int separator = line.IndexOf(' ');
            if (separator < 0 || Time(line[..separator]) is not { } at || at < started || at > completed ||
                !ChecksumEntry(line.AsSpan(separator + 1), out string name, out string hash))
                continue;
            if (!checksums.TryAdd(name, hash)) return null;
        }
        return checksums.Count > 0 ? checksums : null;
    }

    private ReleaseObservation? ExactDraft(string repository, JsonElement draft, string tag, string commit, string checksumName, Dictionary<string, string> runChecksums)
    {
        JsonElement[] assets = [.. Items(draft, "assets")];
        JsonElement[] manifests = [.. assets.Where(asset => Text(asset, "name") == checksumName)];
        if (manifests.Length != 1 || assets.Length != runChecksums.Count + 1 ||
            Number(manifests[0], "size") is not (> 0 and <= MaximumChecksumBytes) ||
            Number(manifests[0], "id") is not { } manifestId || Text(manifests[0], "state") != "uploaded" ||
            Gh(out string manifest, "api", "-H", "Accept: application/octet-stream", $"repos/{repository}/releases/assets/{manifestId}") != 0)
            return null;

        byte[] bytes = Encoding.UTF8.GetBytes(manifest);
        string checksumHash = ContentHash.Sha256(bytes);
        if (bytes.LongLength != Number(manifests[0], "size") ||
            Text(manifests[0], "digest") is { } manifestHash && manifestHash != checksumHash)
            return null;

        var verified = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StringReader(manifest);
        while (reader.ReadLine() is { } line)
        {
            if (!ChecksumEntry(line, out string name, out string hash) || !runChecksums.TryGetValue(name, out string? runHash) ||
                runHash != hash || !verified.TryAdd(name, hash))
                return null;
        }
        if (verified.Count != runChecksums.Count || !verified.TryAdd(checksumName, checksumHash)) return null;

        // The provider's digest is of the uploaded bytes. For every carried file it must match both manifests.
        var observed = new List<ReleaseAsset>();
        foreach (JsonElement asset in assets)
        {
            if (Text(asset, "name") is not { } name || !verified.Remove(name, out string? hash) ||
                Number(asset, "size") is not long size || size < 0 || Text(asset, "state") != "uploaded" ||
                name != checksumName && Text(asset, "digest") != hash)
                return null;
            observed.Add(new(name, size, name == checksumName ? null : hash));
        }

        return new(tag, true, Text(draft, "html_url"), commit, null,
            observed.OrderBy(asset => asset.Name, StringComparer.Ordinal).ToList(), RecordParser.FormatTimestamp(DateTimeOffset.UtcNow))
        {
            ChecksumNames = runChecksums.Keys.ToList(),
        };
    }

    private static bool ChecksumEntry(ReadOnlySpan<char> line, out string name, out string hash)
    {
        name = hash = string.Empty;
        if (line.Length < 67 || line[64] != ' ' || line[65] is not (' ' or '*')) return false;
        name = line[66..].ToString();
        hash = "sha256:" + line[..64].ToString();
        return FileName(name) && ContentHash.IsValid(hash);
    }

    private static bool RepositoryName(string value)
    {
        string[] parts = value.Split('/');
        return parts.Length == 2 && parts.All(FileName);
    }

    private static bool FileName(string value) => value.Length > 0 && value is not ("." or "..")
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');

    private static string RefName(string reference) => reference.StartsWith("refs/heads/", StringComparison.Ordinal) ? reference[11..]
        : reference.StartsWith("refs/tags/", StringComparison.Ordinal) ? reference[10..] : reference;

    private JsonElement? GitHubValue(string path) => Gh(out string result, "api", path) == 0 ? Parse(result) : null;

    private static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement field) ? field : default;

    private static string? Text(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;

    private static long? Number(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.Number } field && field.TryGetInt64(out long number) ? number : null;

    private static JsonElement.ArrayEnumerator Items(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : default;

    private static DateTimeOffset? Time(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset result) ? result : null;
}
