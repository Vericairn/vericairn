// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;

namespace Vericairn.Providers.GitHub;

/// <summary>The GitHub release provider over the REST API with the operator's existing GitHub CLI login.</summary>
public sealed partial class GitHubReleaseProvider : IReleaseProvider, IReleaseDispatchSettings, IReleaseDispatchProof, IReleaseDispatchRecordFacts
{
    private const string Host = "github.com";
    private const string RefSetting = "ref";
    private static readonly IReadOnlyDictionary<string, string> NoSettings = new Dictionary<string, string>();
    private readonly HttpClient verificationClient;

    /// <summary>Reads the existing GitHub CLI login for an authenticated request without storing it.</summary>
    public GitHubReleaseProvider() : this(
        info => BoundedProcess.Run(info, TimeSpan.FromSeconds(15), outputLimit: 4096, sensitiveOutput: true),
        DefaultClient, requireDiagnosticsOff: true, dispatchClient: DispatchClient)
    {
    }

    internal GitHubReleaseProvider(Func<ProcessStartInfo, ProcessResult> login, HttpMessageHandler handler,
        HttpClient? verificationClient = null)
        : this(login, new HttpClient(handler), requireDiagnosticsOff: handler is SocketsHttpHandler, verificationClient: verificationClient)
    {
    }

    internal GitHubReleaseProvider(Func<ProcessStartInfo, ProcessResult> run, HttpClient? verificationClient = null)
        : this(run, DefaultClient, requireDiagnosticsOff: true, dispatchClient: DispatchClient,
            verificationClient: verificationClient, run: run)
    {
    }

    private GitHubReleaseProvider(Func<ProcessStartInfo, ProcessResult> login, HttpClient client, bool requireDiagnosticsOff,
        HttpClient? dispatchClient = null, HttpClient? verificationClient = null,
        Func<ProcessStartInfo, ProcessResult>? run = null)
    {
        this.login = login;
        this.client = client;
        this.dispatchClient = dispatchClient ?? client;
        this.requireDiagnosticsOff = requireDiagnosticsOff;
        this.verificationClient = verificationClient ?? VerificationClient;
        this.run = run ?? (info => BoundedProcess.Run(info, TimeSpan.FromMinutes(2)));
    }

    /// <summary>The provider id recorded on every operation this implementation dispatches.</summary>
    public const string ProviderId = "github-releases";

    /// <inheritdoc />
    public string Provider => ProviderId;

    /// <inheritdoc />
    public ProviderDescriptor Descriptor { get; } = new(
        "github-releases-gh",
        IReleaseProvider.Contract,
        "implemented",
        ["dispatch", "observe-run", "observe-release", "observe-dispatch"],
        ["Requires the GitHub CLI on the PATH and the operator's existing login for authenticated requests.",
         "Uses the run receipt returned by dispatch. Missing receipts require exact run and draft evidence to reconcile.",
         "Never publishes; publication is the operator's manual step."],
        [
            new ProviderSetting("repository", "GitHub.com owner/name of the repository whose workflow builds the release.", true),
            new ProviderSetting("workflow", "The workflow file that builds the release into a draft.", false, "release.yml"),
            new ProviderSetting(RefSetting, "The workflow ref. Dispatch requires an exact protected refs/tags/ ref.", true),
            new ProviderSetting("checksums", "The release asset that lists every other asset's SHA-256.", false, "SHA256SUMS"),
            new ProviderSetting(ProofProfileSetting, $"The hosted proof contract. {GeneralProofProfile} is the default for other repositories. {FirstPartyProofProfile} is required for {FirstPartyRepository}.", false),
            new ProviderSetting(AuthoritiesSetting, "Exact HTTPS hosts for the GitHub API and its declared release evidence redirects.", false, DefaultAuthorities),
        ],
        "repository",
        ["github"]);

    bool IReleaseDispatchSettings.IsDispatchOnly(string setting) => setting == RefSetting;

    string IReleaseDispatchRecordFacts.AuthoritiesSetting => AuthoritiesSetting;

    bool IReleaseDispatchRecordFacts.ValidCommit(string? declared) => declared is not null && Patterns.Commit.IsMatch(declared);

    bool IReleaseDispatchRecordFacts.ValidAuthorities(string? declared) => ParseAuthorities(declared) is not null;

    IReadOnlyDictionary<string, string> IReleaseDispatchRecordFacts.WithLegacyAuthorities(IReadOnlyDictionary<string, string> settings) =>
        new Dictionary<string, string>(settings, StringComparer.Ordinal) { [AuthoritiesSetting] = DefaultAuthorities };

    /// <inheritdoc />
    public string? ResolveCommit(string destination, IReadOnlyDictionary<string, string> settings)
    {
        RequireRepository(destination);
        ArgumentNullException.ThrowIfNull(settings);
        string reference = settings.GetValueOrDefault("ref", "main");
        return new Requests(this, settings).GetJson($"repos/{destination}/commits/{Uri.EscapeDataString(reference)}") is { } commit &&
            Text(commit, "sha") is { } sha && Patterns.Commit.IsMatch(sha) ? sha : null;
    }

    /// <inheritdoc />
    public DispatchReceipt Dispatch(DispatchRequest request) => Dispatch(request, static () => { });

    /// <inheritdoc />
    public DispatchReceipt Dispatch(DispatchRequest request, Action handedOff)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireRepository(request.Destination);
        _ = ProofProfile(request);
        string reference = request.Setting("ref", "");
        if (!reference.StartsWith(TagPrefix, StringComparison.Ordinal) ||
            !reference[TagPrefix.Length..].Split('/').All(FileName))
            throw new ProviderRefusedException("Pin the operator-approved protected release tag as refs/tags/<name> in the reviewed release flow under PROC-25.");
        if (request.ExpectedCommit is not { } expected || !Patterns.Commit.IsMatch(expected))
            throw new ProviderRefusedException("Supply the exact reviewed commit for the protected release tag before dispatch.");

        string workflow = request.Setting("workflow", "release.yml");
        if (workflow.StartsWith(WorkflowDirectory, StringComparison.Ordinal)) workflow = workflow[WorkflowDirectory.Length..];
        if (!FileName(workflow)) throw new ProviderRefusedException("Supply the reviewed GitHub workflow file name before dispatch.");

        var requests = new Requests(this, request.Settings);
        RequireProtectedTag(requests, request.Destination, reference, expected);
        DateTimeOffset dispatchedAt = DateTimeOffset.UtcNow;
        string payload = JsonSerializer.Serialize(new { @ref = reference, inputs = request.Inputs });
        string endpoint = $"repos/{request.Destination}/actions/workflows/{workflow}";
        string releaseRef = Uri.EscapeDataString(reference[TagPrefix.Length..]);
        byte[]? response = requests.Dispatch(endpoint + "/dispatches", payload, handedOff,
            $"{endpoint}/runs?event=workflow_dispatch&branch={releaseRef}");
        string? url = null;
        long? id = null;
        if (response is { Length: > 0 })
        {
            try
            {
                JsonElement run = Parse(response);
                id = Number(run, "workflow_run_id");
                if (id is > 0) url = ExactHtmlUrl(Text(run, "html_url"),
                    $"/{request.Destination}/actions/runs/{id.Value.ToString(CultureInfo.InvariantCulture)}");
            }
            catch (JsonException)
            {
                // A malformed success response may follow a dispatch. It is not a pre-dispatch refusal.
            }
        }

        return (url is not null
            ? new DispatchReceipt(id!.Value.ToString(CultureInfo.InvariantCulture), url,
                $"Workflow {workflow} dispatched on {reference}; run {id} started.", RecordParser.FormatTimestamp(dispatchedAt))
            : new DispatchReceipt(null, null,
                $"Workflow {workflow} was dispatched on {reference}, but GitHub returned no exact run receipt. Observe and reconcile before any retry.",
                RecordParser.FormatTimestamp(dispatchedAt))) with { Redirects = requests.Redirects };
    }

    /// <inheritdoc />
    public RunObservation? ObserveRun(string destination, string runId) => ObserveRun(destination, runId, NoSettings);

    /// <inheritdoc />
    public RunObservation? ObserveRun(string destination, string runId, IReadOnlyDictionary<string, string> settings)
    {
        RequireRepository(destination);
        if (!long.TryParse(runId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
            return null;
        var requests = new Requests(this, settings);
        if (requests.GetJson($"repos/{destination}/actions/runs/{id.ToString(CultureInfo.InvariantCulture)}") is not { } run ||
            Number(run, "id") != id || Text(run, "head_sha") is not { } commit || !Patterns.Commit.IsMatch(commit) ||
            ExactHtmlUrl(Text(run, "html_url"), $"/{destination}/actions/runs/{id.ToString(CultureInfo.InvariantCulture)}") is not { } url)
            return null;

        string status = RunStatus(run) ?? "unknown";
        string? conclusion = RunConclusion(run);
        if (status == "completed" && conclusion is null) return null;
        return new RunObservation(runId, status, conclusion, commit, url, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            "github-actions", new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = "github-hosted" })
        { Redirects = requests.Redirects };
    }

    private static string? RunStatus(JsonElement run)
    {
        string? status = Text(run, "status");
        return status is "completed" or "queued" or "in_progress" or "requested" or "waiting" or "pending" ? status : null;
    }

    private static string? RunConclusion(JsonElement run) => Text(run, "conclusion") switch
    {
        "success" => "success", "failure" => "failure", "cancelled" => "cancelled", "skipped" => "skipped",
        "timed_out" => "timed_out", "action_required" => "action_required", "neutral" => "neutral",
        "stale" => "stale", "startup_failure" => "startup_failure", _ => null,
    };

    /// <inheritdoc />
    public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings)
    {
        RequireRepository(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        ArgumentNullException.ThrowIfNull(settings);
        string checksums = settings.GetValueOrDefault("checksums", "SHA256SUMS");
        var requests = new Requests(this, settings);
        if (FindRelease(requests, destination, tag) is not { } release ||
            Text(release, "tag_name") != tag || Field(release, "draft").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return null;

        JsonElement[] hosted = [.. Items(release, "assets")];
        JsonElement[] manifests = [.. hosted.Where(asset => Text(asset, "name") == checksums)];
        List<string>? names = null;
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);
        if (manifests.Length == 1 && Download(requests, destination, manifests[0], MaximumChecksumBytes) is { } bytes)
        {
            names = [];
            using var reader = new StringReader(Encoding.UTF8.GetString(bytes));
            while (reader.ReadLine() is { } line)
            {
                if (!ChecksumEntry(line, out string name, out string hash) || !sums.TryAdd(name, hash))
                    return null;
                names.Add(name);
            }
        }

        var assets = new List<ReleaseAsset>();
        foreach (JsonElement asset in hosted)
        {
            if (Text(asset, "name") is not { } name || !FileName(name) || Number(asset, "size") is not (>= 0 and { } size))
                return null;
            string? hash = sums.GetValueOrDefault(name);
            if (hash is not null && (Text(asset, "digest") is { } hostedHash
                ? hostedHash != hash
                : Download(requests, destination, asset, (int)ReleaseFlow.DocumentationLimit, hash) is null))
                return null;
            assets.Add(new(name, size, hash));
        }

        string? target = Text(release, "target_commitish");
        if (!Field(release, "draft").GetBoolean())
        {
            if (ResolveTagCommit(requests, destination, TagPrefix + tag) is not { } publishedCommit ||
                target is not null && Patterns.Commit.IsMatch(target) && target != publishedCommit)
                return null;
            target = publishedCommit;
        }
        string? publishedAt = Time(Text(release, "published_at")) is { } at ? RecordParser.FormatTimestamp(at) : null;
        return new ReleaseObservation(tag, Field(release, "draft").GetBoolean(),
            ReleaseHtmlUrl(release, destination, tag), target, publishedAt,
            assets.OrderBy(asset => asset.Name, StringComparer.Ordinal).ToList(), RecordParser.FormatTimestamp(DateTimeOffset.UtcNow))
        { ChecksumNames = names, Redirects = requests.Redirects };
    }

    /// <inheritdoc />
    public ReleaseObservation? ObserveReleasePresence(string destination, string tag, IReadOnlyDictionary<string, string> settings)
    {
        RequireRepository(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var requests = new Requests(this, settings);
        if (requests.GetJson($"repos/{destination}") is not { } repository ||
            !StringComparer.OrdinalIgnoreCase.Equals(Text(repository, "full_name"), destination) ||
            Field(Field(repository, "permissions"), "push").ValueKind != JsonValueKind.True)
            throw new ProviderRefusedException($"GitHub did not verify push access at {ApiHost} to observe draft release presence.");
        List<JsonElement>? pages;
        try
        {
            pages = requests.Pages($"repos/{destination}/releases?per_page=100");
        }
        catch (ProviderRefusedException refusal) when (!refusal.DestinationDenied)
        {
            throw new ProviderRefusedException($"The GitHub release listing at {ApiHost} could not be read. {refusal.Message}", refusal);
        }
        if (pages is null || pages.Any(page => page.ValueKind != JsonValueKind.Array))
            throw new ProviderRefusedException($"GitHub did not return a complete listing at {ApiHost} to establish release presence.");

        JsonElement[] releases = [.. pages.SelectMany(page => page.EnumerateArray())];
        if (releases.Any(release => string.IsNullOrWhiteSpace(Text(release, "tag_name"))))
            throw new ProviderRefusedException($"GitHub returned an unreadable release listing at {ApiHost}.");
        JsonElement[] matches = [.. releases.Where(release => Text(release, "tag_name") == tag)];
        if (matches.Length == 0) return null;
        if (matches.Length != 1 || Field(matches[0], "draft").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ProviderRefusedException($"GitHub returned ambiguous release presence at {ApiHost}.");
        JsonElement found = matches[0];
        return new ReleaseObservation(tag, Field(found, "draft").GetBoolean(),
            ReleaseHtmlUrl(found, destination, tag), null, null, [], RecordParser.FormatTimestamp(DateTimeOffset.UtcNow))
        { Redirects = requests.Redirects };
    }

    /// <inheritdoc />
    public string ManualPublicationCommand(string destination, string tag) => ManualPublicationCommand(destination, tag, "stable");

    /// <inheritdoc />
    public string ManualPublicationCommand(string destination, string tag, string channel)
    {
        RequireRepository(destination);
        return $"gh release edit {tag} -R {Host}/{destination} --draft=false " + (channel switch
        {
            "stable" => "--latest",
            "lts" => "--latest=false",
            "prerelease" or "nightly" => "--prerelease",
            _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown release channel."),
        });
    }

    /// <inheritdoc />
    public string ManualPublicationCommand(string destination, string tag, string channel, string acceptedCommit, ReleaseObservation draft)
    {
        string command = ManualPublicationCommand(destination, tag, channel);
        if (!draft.RequiresExplicitPublicationTarget) return command;
        if (!Patterns.Commit.IsMatch(acceptedCommit))
            throw new ArgumentException("The publication target must be an exact commit.", nameof(acceptedCommit));

        // GitHub creates a missing tag from the release target. A branch can move after the recorded run.
        return command + " --target " + acceptedCommit;
    }

    /// <inheritdoc />
    public byte[]? ReadAsset(string destination, string tag, string name) => ReadAsset(destination, tag, name, NoSettings, out _);

    /// <inheritdoc />
    public byte[]? ReadAsset(string destination, string tag, string name, IReadOnlyDictionary<string, string> settings,
        out IReadOnlyList<ProviderRedirect> redirects)
    {
        RequireRepository(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        redirects = [];
        if (!FileName(name)) return null;

        var requests = new Requests(this, settings);
        if (FindRelease(requests, destination, tag) is not { } release || Text(release, "tag_name") != tag)
            return null;
        JsonElement[] assets = [.. Items(release, "assets").Where(asset => Text(asset, "name") == name)];
        byte[]? result = assets.Length == 1 ? Download(requests, destination, assets[0], (int)ReleaseFlow.DocumentationLimit) : null;
        redirects = requests.Redirects;
        return result;
    }

    private static JsonElement? FindRelease(Requests requests, string repository, string tag)
    {
        string path = $"repos/{repository}/releases";
        JsonElement? published = requests.GetJson(path + "/tags/" + Uri.EscapeDataString(tag));
        if (published is not null) return published;

        // The tagged-release route serves published releases. Push access permits draft discovery on the authenticated list.
        List<JsonElement>? pages = requests.Pages(path + "?per_page=100");
        if (pages is null || pages.Any(page => page.ValueKind != JsonValueKind.Array)) return null;
        JsonElement[] matches = [.. pages.SelectMany(page => page.EnumerateArray()).Where(release => Text(release, "tag_name") == tag)];
        return matches.Length == 1 ? matches[0] : null;
    }

    private static byte[]? Download(Requests requests, string repository, JsonElement asset, int limit, string? expectedHash = null)
    {
        if (Number(asset, "id") is not (> 0 and { } id) || Number(asset, "size") is not (>= 0 and { } size) ||
            size > limit || Text(asset, "state") != "uploaded")
            return null;
        byte[]? bytes = requests.GetAsset($"repos/{repository}/releases/assets/{id.ToString(CultureInfo.InvariantCulture)}", (int)size, out bool redirected);
        string? hash = expectedHash ?? Text(asset, "digest");
        return bytes is not null && bytes.LongLength == size &&
            (hash is null ? !redirected : ContentHash.Sha256(bytes) == hash) ? bytes : null;
    }

    private static string? ExactHtmlUrl(string? value, string path) =>
        GitHubHtmlUri(value) is { } url && url.AbsolutePath.Equals(path, StringComparison.OrdinalIgnoreCase) ? url.AbsoluteUri : null;

    private static string? ReleaseHtmlUrl(JsonElement release, string repository, string tag)
    {
        const string untagged = "untagged-";
        string path = $"/{repository}/releases/tag/";
        if (GitHubHtmlUri(Text(release, "html_url")) is not { } url || !url.AbsolutePath.StartsWith(path, StringComparison.OrdinalIgnoreCase))
            return null;

        string suffix = url.AbsolutePath[path.Length..];
        return suffix.Equals(tag, StringComparison.OrdinalIgnoreCase) ||
            Field(release, "draft").ValueKind == JsonValueKind.True &&
            suffix.StartsWith(untagged, StringComparison.Ordinal) && suffix.Length > untagged.Length &&
            suffix[untagged.Length..].All(char.IsAsciiLetterOrDigit)
            ? url.AbsoluteUri : null;
    }

    private static Uri? GitHubHtmlUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps && url.IdnHost == Host &&
        url.IsDefaultPort && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 ? url : null;

    private static void RequireRepository(string destination)
    {
        if (!RepositoryName(destination))
            throw new ProviderRefusedException("Use the declared GitHub.com owner/name as the release destination.");
    }
}
