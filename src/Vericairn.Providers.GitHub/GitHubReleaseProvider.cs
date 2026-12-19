// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

/// <summary>The GitHub provider for releases, over the GitHub CLI on the PATH, logged in by the user; Vericairn never sees or stores the token.</summary>
public sealed partial class GitHubReleaseProvider : IReleaseProvider
{
    private const string Host = "github.com";
    private readonly Func<ProcessStartInfo, Action?, ProcessResult> run;

    /// <summary>Runs the GitHub CLI with a two-minute deadline and bounded output for each command.</summary>
    public GitHubReleaseProvider() : this((info, started) => BoundedProcess.Run(info, TimeSpan.FromMinutes(2), launched: started))
    {
    }

    internal GitHubReleaseProvider(Func<ProcessStartInfo, ProcessResult> run)
    {
        this.run = (info, started) =>
        {
            ProcessResult result = run(info);
            if (result.Started) started?.Invoke();
            return result;
        };
    }

    private GitHubReleaseProvider(Func<ProcessStartInfo, Action?, ProcessResult> run)
    {
        this.run = run;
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
        ["Requires the GitHub CLI on the PATH and a login of the user's own; agents hold no token.", "Uses the run URL returned by the dispatch. Missing receipts require exact run and draft evidence to reconcile.", "Never publishes; publication is the operator's manual step."],
        [
            new ProviderSetting("repository", "GitHub.com owner/name of the repository whose workflow builds the release.", true),
            new ProviderSetting("workflow", "The workflow file that builds the release into a draft.", false, "release.yml"),
            new ProviderSetting("ref", "The workflow ref. Dispatch requires an exact protected refs/tags/ ref.", false, "main"),
            new ProviderSetting("checksums", "The release asset that lists every other asset's SHA-256.", false, "SHA256SUMS"),
            new ProviderSetting(ProofProfileSetting, "The hosted proof contract for matching the workflow run, packaging evidence and draft assets.", false, FirstPartyProofProfile),
        ],
        "repository",
        ["github"]);

    /// <inheritdoc />
    public string? ResolveCommit(string destination, IReadOnlyDictionary<string, string> settings)
    {
        RequireRepository(destination);
        ArgumentNullException.ThrowIfNull(settings);
        string reference = settings.TryGetValue("ref", out string? named) ? named : "main";
        return Gh(out string output, "api", $"repos/{destination}/commits/{Uri.EscapeDataString(reference)}", "--jq", ".sha") == 0
            ? output.Trim() : null;
    }

    /// <inheritdoc />
    public DispatchReceipt Dispatch(DispatchRequest request) => Dispatch(request, static () => { });

    /// <inheritdoc />
    public DispatchReceipt Dispatch(DispatchRequest request, Action handedOff)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireRepository(request.Destination);
        RequireProofProfile(request);
        string reference = request.Setting("ref", "");
        if (!reference.StartsWith(TagPrefix, StringComparison.Ordinal) ||
            !reference[TagPrefix.Length..].Split('/').All(FileName))
            throw new ProviderRefusedException("Pin the operator-approved protected release tag as refs/tags/<name> in the reviewed release flow under PROC-25.");
        if (request.ExpectedCommit is not { } expected || !Patterns.Commit.IsMatch(expected))
            throw new ProviderRefusedException("Supply the exact reviewed commit for the protected release tag before dispatch.");
        if (Gh(out _, "auth", "status", "--hostname", Host) != 0)
        {
            throw new ProviderRefusedException("The GitHub CLI is not logged in on this machine; run 'gh auth login' yourself. Vericairn stores no token.");
        }

        string workflow = request.Setting("workflow", "release.yml");
        List<string> arguments = ["workflow", "run", workflow, "-R", request.Destination, "--ref", reference];
        foreach ((string key, string value) in request.Inputs.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            arguments.Add("-f");
            arguments.Add($"{key}={value}");
        }

        RequireProtectedTag(request.Destination, reference, expected);
        DateTimeOffset dispatchedAt = DateTimeOffset.UtcNow;
        int code = Gh(out string output, mayHaveEffect: true, [.. arguments], handedOff);
        if (code != 0)
        {
            string text = output.Trim();
            if (text.Contains("could not find", StringComparison.OrdinalIgnoreCase) || text.Contains("HTTP 404", StringComparison.OrdinalIgnoreCase) || text.Contains("HTTP 403", StringComparison.OrdinalIgnoreCase) || text.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) || text.Contains("HTTP 422", StringComparison.OrdinalIgnoreCase))
            {
                throw new ProviderRefusedException($"GitHub refused the dispatch before any run started: {text}");
            }

            throw new ProviderUncertainException($"The dispatch command failed after the request may have been sent: {text}");
        }

        // A recent run on this workflow and ref may belong to another dispatch. Use the receipt GitHub
        // returned to this command. Older versions of gh may return no run URL.
        string prefix = $"/{request.Destination}/actions/runs/";
        if (Uri.TryCreate(output.Trim(), UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps &&
            url.Host.Equals(Host, StringComparison.OrdinalIgnoreCase) && url.UserInfo.Length == 0 &&
            url.Query.Length == 0 && url.Fragment.Length == 0 &&
            url.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(url.AbsolutePath.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long run) && run > 0)
        {
            return new DispatchReceipt(run.ToString(CultureInfo.InvariantCulture), url.AbsoluteUri,
                $"Workflow {workflow} dispatched on {reference}; run {run} started.", RecordParser.FormatTimestamp(dispatchedAt));
        }

        return new DispatchReceipt(null, null, $"Workflow {workflow} was dispatched on {reference}, but GitHub returned no exact run receipt. Observe and reconcile before any retry.",
            RecordParser.FormatTimestamp(dispatchedAt));
    }

    /// <inheritdoc />
    public RunObservation? ObserveRun(string destination, string runId)
    {
        RequireRepository(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (Gh(out string output, "run", "view", runId, "-R", destination, "--json", "databaseId,status,conclusion,headSha,url") != 0)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;
        string? conclusion = root.TryGetProperty("conclusion", out JsonElement c) && c.ValueKind == JsonValueKind.String && c.GetString()!.Length > 0 ? c.GetString() : null;
        return new RunObservation(runId, root.GetProperty("status").GetString() ?? "unknown", conclusion, root.GetProperty("headSha").GetString() ?? string.Empty, root.GetProperty("url").GetString() ?? string.Empty, RecordParser.FormatTimestamp(DateTimeOffset.UtcNow), "github-actions", new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = "github-hosted" });
    }

    /// <inheritdoc />
    public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings)
    {
        RequireRepository(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        ArgumentNullException.ThrowIfNull(settings);
        string checksums = settings.TryGetValue("checksums", out string? named) && !string.IsNullOrWhiteSpace(named) ? named : "SHA256SUMS";
        string repository = destination;
        if (Gh(out string output, "release", "view", tag, "-R", repository, "--json", "tagName,isDraft,url,targetCommitish,publishedAt,assets") != 0)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);
        List<string>? names = null;
        if (ReadAsset(repository, tag, checksums) is byte[] listed)
        {
            names = [];
            using var reader = new StreamReader(new MemoryStream(listed), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is string line)
            {
                string[] parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[0].Length == 64)
                {
                    string name = parts[1].TrimStart('*', ' ');
                    if (!sums.ContainsKey(name)) names.Add(name);
                    sums[name] = "sha256:" + parts[0].ToLowerInvariant();
                }
            }
        }

        var assets = new List<ReleaseAsset>();
        foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
        {
            string name = asset.GetProperty("name").GetString() ?? string.Empty;
            assets.Add(new ReleaseAsset(name, asset.GetProperty("size").GetInt64(), sums.TryGetValue(name, out string? hash) ? hash : null));
        }

        string? publishedAt = root.TryGetProperty("publishedAt", out JsonElement p) && p.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? RecordParser.FormatTimestamp(at) : null;
        string? target = root.TryGetProperty("targetCommitish", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        return new ReleaseObservation(root.GetProperty("tagName").GetString() ?? tag, root.GetProperty("isDraft").GetBoolean(), root.GetProperty("url").GetString(), target, publishedAt, assets.OrderBy(a => a.Name, StringComparer.Ordinal).ToList(), RecordParser.FormatTimestamp(DateTimeOffset.UtcNow))
        {
            ChecksumNames = names,
        };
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
    public byte[]? ReadAsset(string destination, string tag, string name)
    {
        RequireRepository(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.IndexOfAny(['/', '\\']) >= 0 || name is "." or "..")
        {
            return null;
        }

        string directory = Path.Combine(Path.GetTempPath(), "vericairn-asset-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, name);
            return Gh(out _, "release", "download", tag, "-R", destination, "-p", name, "-D", directory, "--clobber") == 0 && File.Exists(file) ? File.ReadAllBytes(file) : null;
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static void RequireRepository(string destination)
    {
        if (!RepositoryName(destination))
            throw new ProviderRefusedException("Use the declared GitHub.com owner/name as the release destination.");
    }

    private int Gh(out string output, params string[] arguments) => Gh(out output, mayHaveEffect: false, arguments);

    private int Gh(out string output, bool mayHaveEffect, string[] arguments, Action? handedOff = null)
    {
        var info = new ProcessStartInfo("gh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        // This provider's signed owner/name destinations always name repositories on GitHub.com.
        info.Environment["GH_HOST"] = Host;
        info.Environment["GH_PROMPT_DISABLED"] = "1";
        info.Environment["NO_COLOR"] = "1";
        ProcessResult result = run(info, handedOff);
        if (result.Outcome != ProcessOutcome.Exited)
        {
            string message = result.Outcome == ProcessOutcome.NotStarted
                ? "The GitHub CLI (gh) could not be started; install it on the PATH and log in yourself."
                : $"gh {result.Description}.";
            if (mayHaveEffect && result.Started)
            {
                throw new ProviderUncertainException(message + " The workflow request may have been sent; observe and reconcile before any retry.");
            }

            throw new ProviderRefusedException(message);
        }

        output = result.ExitCode == 0 ? result.StandardOutput : result.StandardError + result.StandardOutput;
        return result.ExitCode!.Value;
    }
}
