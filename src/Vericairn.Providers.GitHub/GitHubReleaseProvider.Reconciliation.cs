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
    private const string GeneralProofProfile = "github-release-v1";
    private const string FirstPartyRepository = "Vericairn/vericairn";
    private const int MaximumChecksumBytes = 64 * 1024;

    /// <inheritdoc />
    public string CanonicalDestination(string destination) => destination.ToLowerInvariant();

    /// <inheritdoc />
    public bool RequiresDraftProof => true;

    /// <inheritdoc />
    public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request) => ObserveReconciliationProof(request, null).Proof;

    ReleaseDispatchEvidence IReleaseDispatchProof.ObserveReconciliationProof(DispatchRequest request, string? recordedRunId) =>
        ObserveReconciliationProof(request, recordedRunId);

    private ReleaseDispatchEvidence ObserveReconciliationProof(DispatchRequest request, string? recordedRunId)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ProofProfile(request) != FirstPartyProofProfile)
            return new(Pending: "The declared release proof requires the original dispatch receipt.");

        string repository = request.Destination;
        string workflow = request.Setting("workflow", "release.yml");
        if (!workflow.StartsWith(WorkflowDirectory, StringComparison.Ordinal)) workflow = WorkflowDirectory + workflow;
        bool useReceiptCommit = request.UseLegacyReceiptCommit && recordedRunId is not null;
        string? commit = request.ExpectedCommit;
        if (!RepositoryName(repository) || !FileName(workflow[WorkflowDirectory.Length..]) ||
            (commit is null ? !useReceiptCommit : !Patterns.Commit.IsMatch(commit)) ||
            request.Inputs.Count != 1 || !request.Inputs.TryGetValue("version", out string? version) || !FileName(version))
            return new(Pending: "The original release dispatch settings or inputs are missing or unreadable.");

        var requests = new Requests(this, request.Settings);
        string tag = ReleaseFlow.Tag(version);
        string reference = request.Setting("ref", "main");
        string evidence = $"The draft for release tag {tag}";
        try
        {
            long receiptId = 0;
            JsonElement? receiptRun = null;
            if (recordedRunId is not null)
            {
                if (!long.TryParse(recordedRunId, NumberStyles.None, CultureInfo.InvariantCulture, out receiptId) || receiptId <= 0 ||
                    receiptId.ToString(CultureInfo.InvariantCulture) != recordedRunId)
                    return new(Pending: "The recorded release build run number is unreadable.");
                evidence = $"The release build run {recordedRunId}";
                receiptRun = requests.GetJson($"repos/{repository}/actions/runs/{recordedRunId}");
            }

            commit ??= useReceiptCommit && receiptRun is { } legacyRun ? Text(legacyRun, "head_sha") : null;
            if (commit is null || !Patterns.Commit.IsMatch(commit))
                return new(Pending: "The recorded release build run does not identify a readable commit.");
            if (receiptRun is { } known)
            {
                string? knownUrl = ExactRunUrl(known, receiptId, repository, workflow, reference, commit);
                if (useReceiptCommit && knownUrl is null)
                    return new(Pending: "The recorded release build run does not identify the exact release.");
                if (knownUrl is not null && RunningBuild(RunStatus(known), knownUrl) is { } active)
                    return active;
            }

            evidence = $"The draft for release tag {tag}";
            var (draft, draftRefusal) = ReadDraftEvidence(requests, repository, tag);
            if (draftRefusal is not null) return draftRefusal;

            evidence = $"The draft commit evidence for release tag {tag}";
            var (_, targetRefusal) = ProveDraftTarget(requests, repository, draft, tag, commit, allowSymbolicTarget: false);
            if (targetRefusal is not null) return targetRefusal;

            if (RunFromDraftNotes(Text(draft, "body"), version, commit) is not { } runId)
                return new(Pending: $"The draft notes for {tag} do not identify an exact release build run.");
            string runNumber = runId.ToString(CultureInfo.InvariantCulture);
            if (recordedRunId is not null && recordedRunId != runNumber)
                return new(Pending: $"The draft notes for {tag} do not identify the recorded release build run.");

            string runPath = $"repos/{repository}/actions/runs/{runNumber}";
            evidence = $"The release build run {runNumber}";
            if ((recordedRunId is null ? requests.GetJson(runPath) : receiptRun) is not { } run)
                return new(Pending: $"{evidence} is missing or unreadable on GitHub.");
            if (ExactRunUrl(run, runId, repository, workflow, reference, commit) is not { } runUrl)
                return new(Pending: $"{evidence} does not prove a successful build of the exact release.");
            string? status = RunStatus(run);
            if (RunningBuild(status, runUrl) is { } draftRun)
                return draftRun;
            if (status != "completed" || RunConclusion(run) != "success" ||
                !MatchesPackageWorkflow(run, repository, reference, commit))
                return new(Pending: $"{evidence} does not prove a successful build of the exact release.");
            evidence = $"The release artifact and run checksums for run {runNumber}";
            if (!HasVersionArtifact(requests, runPath, version) ||
                RunChecksums(requests, runPath, repository, runId, commit) is not { } checksums)
                return new(Pending: $"{evidence} are missing, unreadable or ambiguous.");

            string checksumName = request.Setting("checksums", "SHA256SUMS");
            evidence = $"The draft checksum file {checksumName}";
            var (release, pending, mismatch) = ExactDraft(requests, repository, draft, tag, commit, checksumName, checksums);
            if (release is null) return new(Pending: pending, Mismatch: mismatch);

            var observation = new RunObservation(runNumber, "completed", "success", commit, runUrl,
                RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = "github-hosted" });
            return new(Proof: new(observation, release with { Redirects = requests.Redirects }));
        }
        catch (ProviderRefusedException refusal) when (!refusal.DestinationDenied)
        {
            return new(Pending: $"{evidence} is unreadable. {refusal.Message}");
        }
    }

    private static (JsonElement Draft, ReleaseDispatchEvidence? Refusal) ReadDraftEvidence(Requests requests, string repository, string tag)
    {
        string evidence = $"The draft for release tag {tag}";
        if (FindRelease(requests, repository, tag) is not { } selected)
            return (default, new(Pending: $"{evidence} is missing, unreadable or ambiguous on GitHub."));
        if (Number(selected, "id") is not (> 0 and { } releaseId) ||
            requests.GetJson($"repos/{repository}/releases/{releaseId.ToString(CultureInfo.InvariantCulture)}") is not { } draft ||
            Number(draft, "id") is not { } observedId || Text(draft, "tag_name") is not { Length: > 0 } observedTag)
            return (default, new(Pending: $"{evidence} does not have readable GitHub release identity and tag evidence."));
        if (observedId != releaseId)
            return (default, new(Pending: $"{evidence} has a different GitHub release identity from the listing.", Mismatch: ReleaseDraftMismatch.Identity));
        if (observedTag != tag)
            return (default, new(Pending: $"{evidence} has a different tag in the GitHub release details.", Mismatch: ReleaseDraftMismatch.Identity));
        if (Field(draft, "draft").ValueKind != JsonValueKind.True)
            return (default, new(Pending: $"Release {tag} was not observed as a draft."));
        return (draft, null);
    }

    private static (bool RequiresExplicitTarget, ReleaseDispatchEvidence? Refusal) ProveDraftTarget(Requests requests,
        string repository, JsonElement draft, string tag, string commit, bool allowSymbolicTarget)
    {
        string evidence = $"The draft commit evidence for release tag {tag}";
        if (Text(draft, "target_commitish") is not { Length: > 0 } target ||
            target.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            return (false, new(Pending: $"{evidence} is missing or unreadable."));
        bool exactTarget = target.Length == commit.Length && target.All(char.IsAsciiHexDigit);
        StringComparison comparison = allowSymbolicTarget ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if ((exactTarget || !allowSymbolicTarget) && !target.Equals(commit, comparison))
            return (false, new(Pending: $"{evidence} does not match the submitted commit.", Mismatch: ReleaseDraftMismatch.Identity));

        // A symbolic target is allowed only for the receipt proof. An existing tag controls publication even for an exact target.
        string? taggedCommit = ResolveTagCommit(requests, repository, TagPrefix + tag, out bool missingTag);
        if (!missingTag && taggedCommit is null)
            return (false, new(Pending: $"The GitHub release tag {tag} cannot be read as an exact commit."));
        if (taggedCommit is not null && taggedCommit != commit)
            return (false, new(Pending: $"The GitHub release tag {tag} does not point to the submitted commit.", Mismatch: ReleaseDraftMismatch.Identity));
        return (missingTag && !exactTarget, null);
    }

    string IReleaseDispatchProof.ProofProfile(DispatchRequest request) => ProofProfile(request);

    private static string ProofProfile(DispatchRequest request)
    {
        bool firstParty = request.Destination.Equals(FirstPartyRepository, StringComparison.OrdinalIgnoreCase);
        string profile = request.Setting(ProofProfileSetting, firstParty ? FirstPartyProofProfile : GeneralProofProfile);
        if (profile is not (GeneralProofProfile or FirstPartyProofProfile))
            throw new ProviderRefusedException($"GitHub release proof profile '{profile}' is unsupported. Use '{GeneralProofProfile}' or '{FirstPartyProofProfile}'.");
        if (firstParty && profile != FirstPartyProofProfile)
            throw new ProviderRefusedException($"{FirstPartyRepository} requires the '{FirstPartyProofProfile}' proof profile. '{GeneralProofProfile}' is available for other repositories.");
        return profile;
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

    private static string? ExactRunUrl(JsonElement run, long runId, string repository, string workflow, string reference, string commit)
    {
        string? path = Text(run, "path");
        string branch = RefName(reference);
        string resolvedRef = reference.StartsWith("refs/", StringComparison.Ordinal) ? reference : "refs/heads/" + branch;
        if (Number(run, "id") != runId || Number(run, "run_attempt") != 1 ||
            !string.Equals(Text(Field(run, "repository"), "full_name"), repository, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Text(Field(run, "head_repository"), "full_name"), repository, StringComparison.OrdinalIgnoreCase) ||
            Text(run, "event") != "workflow_dispatch" || Text(run, "head_sha") != commit || Text(run, "head_branch") != branch ||
            path != workflow && path != workflow + "@" + branch && path != workflow + "@" + resolvedRef)
            return null;

        return ExactHtmlUrl(Text(run, "html_url"), $"/{repository}/actions/runs/{runId.ToString(CultureInfo.InvariantCulture)}");
    }

    private static bool MatchesPackageWorkflow(JsonElement run, string repository, string reference, string commit)
    {
        // The checked release uses the reusable package workflow from the same repository, exact ref and commit.
        string packagePath = repository + "/" + PackageWorkflow + "@";
        string resolvedRef = reference.StartsWith("refs/", StringComparison.Ordinal) ? reference : "refs/heads/" + reference;
        return Items(run, "referenced_workflows").Count(item =>
            Text(item, "path")?.StartsWith(packagePath, StringComparison.OrdinalIgnoreCase) == true &&
            Text(item, "sha") == commit && Text(item, "ref") == resolvedRef) == 1;
    }

    private static ReleaseDispatchEvidence? RunningBuild(string? status, string runUrl) =>
        status is not (null or "unknown" or "completed")
            ? new(Pending: $"The release build is {status.Replace('_', ' ')} at {runUrl}.") { RunUrl = runUrl }
            : null;

    private static bool HasVersionArtifact(Requests requests, string runPath, string version)
    {
        // The pinned package workflow passes the checked version input through to this run's archive name.
        string name = "vericairn-" + version;
        if (requests.Pages($"{runPath}/artifacts?name={Uri.EscapeDataString(name)}") is not { Count: > 0 } pages ||
            pages.Any(result => Number(result, "total_count") != 1))
            return false;
        JsonElement[] artifacts = [.. pages.SelectMany(result => Items(result, "artifacts"))];
        return artifacts.Length == 1 && Text(artifacts[0], "name") == name &&
            Field(artifacts[0], "expired").ValueKind == JsonValueKind.False;
    }

    private static Dictionary<string, string>? RunChecksums(Requests requests, string runPath, string repository, long runId, string commit)
    {
        if (requests.Pages(runPath + "/attempts/1/jobs?per_page=100") is not { Count: > 0 } pages) return null;
        JsonElement[] jobs = [.. pages.SelectMany(response => Items(response, "jobs"))];
        if (pages.Any(response => jobs.Length != Number(response, "total_count"))) return null;
        JsonElement[] package = [.. jobs.Where(job => Text(job, "name") == "package / package")];
        if (package.Length != 1 || Number(package[0], "id") is not { } jobId || Number(package[0], "run_id") != runId ||
            Text(package[0], "head_sha") != commit || Text(package[0], "conclusion") != "success")
            return null;
        JsonElement[] steps = [.. Items(package[0], "steps").Where(step => Text(step, "name") == ChecksumsStep)];
        if (steps.Length != 1 || Text(steps[0], "conclusion") != "success" ||
            Time(Text(steps[0], "started_at")) is not { } started || Time(Text(steps[0], "completed_at")) is not { } completed ||
            requests.GetJobLog($"repos/{repository}/actions/jobs/{jobId}/logs") is not { } log)
            return null;

        // GitHub prefixes runner log lines with a timestamp. Read checksums only from the successful packaging step.
        // The API truncates step times to whole seconds, so its last second includes the log's fractions of that second.
        TimeSpan hostSecond = TimeSpan.FromSeconds(1);
        using var reader = new StringReader(Encoding.UTF8.GetString(log));
        var checksums = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            int separator = line.IndexOf(' ');
            if (separator < 0 || Time(line[..separator]) is not { } at || at < started || at - completed >= hostSecond ||
                !ChecksumEntry(line.AsSpan(separator + 1), out string name, out string hash))
                continue;
            if (!checksums.TryAdd(name, hash)) return null;
        }
        return checksums.Count > 0 ? checksums : null;
    }

    private static (ReleaseObservation? Draft, string? Pending, ReleaseDraftMismatch? Mismatch) ExactDraft(Requests requests, string repository,
        JsonElement draft, string tag, string commit, string checksumName, Dictionary<string, string>? runChecksums = null)
    {
        if (Field(draft, "assets").ValueKind != JsonValueKind.Array)
            return (null, "The draft asset list is missing or unreadable.", null);
        JsonElement[] assets = [.. Items(draft, "assets")];
        JsonElement[] manifests = [.. assets.Where(asset => Text(asset, "name") == checksumName)];
        if (manifests.Length == 0)
            return (null, $"The checksum file is missing from the draft ({checksumName}).", ReleaseDraftMismatch.Assets);
        if (manifests.Length != 1)
            return (null, $"The draft checksum file {checksumName} is ambiguous because it is attached more than once.", ReleaseDraftMismatch.Assets);
        if (Number(manifests[0], "size") is not > 0 ||
            Download(requests, repository, manifests[0], MaximumChecksumBytes) is not { } bytes)
            return (null, $"The draft checksum file {checksumName} is unreadable or does not match its GitHub digest.", null);

        string checksumHash = ContentHash.Sha256(bytes);
        var verified = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StringReader(Encoding.UTF8.GetString(bytes));
        while (reader.ReadLine() is { } line)
        {
            if (!ChecksumEntry(line, out string name, out string hash))
                return (null, $"The draft checksum file {checksumName} is unreadable because it contains an invalid entry.", null);
            if (!verified.TryAdd(name, hash) || name == checksumName)
                return (null, $"The draft checksum file {checksumName} lists a duplicate or its own name ({name}).", ReleaseDraftMismatch.Assets);
            if (runChecksums is not null && (!runChecksums.TryGetValue(name, out string? runHash) || runHash != hash))
                return (null, $"The draft checksum file {checksumName} differs from the run's checksum for {name}.", ReleaseDraftMismatch.Assets);
        }
        if (runChecksums?.Keys.FirstOrDefault(name => !verified.ContainsKey(name)) is { } omitted)
            return (null, $"The draft checksum file {checksumName} omits {omitted}, which the run's checksum list names.", ReleaseDraftMismatch.Assets);

        string[] checksumNames = [.. (runChecksums ?? verified).Keys];
        verified.Add(checksumName, checksumHash);

        // The provider's digest describes the uploaded bytes. Every carried file must match the draft manifest.
        var observed = new List<ReleaseAsset>();
        foreach (JsonElement asset in assets)
        {
            if (Text(asset, "name") is not { } name || !FileName(name) ||
                Number(asset, "size") is not long size || size < 0 || Text(asset, "state") != "uploaded")
                return (null, "The draft has an unreadable asset or one that has not finished uploading.", null);
            if (!verified.Remove(name, out string? hash))
                return (null, $"Draft asset {name} has no checksum or is attached more than once.", ReleaseDraftMismatch.Assets);
            string? digest = Text(asset, "digest");
            if (name != checksumName && !ContentHash.IsValid(digest))
                return (null, $"Draft asset {name} lacks a readable GitHub digest.", null);
            if (name != checksumName && digest != hash)
                return (null, $"The GitHub digest does not match the checksum for draft asset {name}.", ReleaseDraftMismatch.Assets);
            observed.Add(new(name, size, name == checksumName && digest is null ? null : hash));
        }

        if (verified.Count > 0)
            return (null, $"The checksum file {checksumName} lists a file the draft does not attach ({verified.Keys.First()}).", ReleaseDraftMismatch.Assets);
        if (checksumNames.Length == 0)
            return (null, $"The checksum file {checksumName} lists no release files.", ReleaseDraftMismatch.Assets);

        return (new(tag, true, ReleaseHtmlUrl(draft, repository, tag), commit, null,
            observed.OrderBy(asset => asset.Name, StringComparer.Ordinal).ToList(), RecordParser.FormatTimestamp(DateTimeOffset.UtcNow))
        {
            ChecksumNames = checksumNames,
        }, null, null);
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

    private static JsonElement Parse(byte[] json)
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
