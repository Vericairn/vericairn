// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Vericairn.Records.Representation;
using Vericairn.Records.Types;

namespace Vericairn.Packs.Software;

/// <summary>
/// The Codex launcher (vericairn.launcher.agent/1): Codex's own /goal with the same condition as Claude Code's, through codex exec with
/// its JSON events, in the workspace-write sandbox of the workspace, with the vericairn MCP server configured on its command line.
/// Codex's /goal needs its goals feature, so before a run is recorded the launcher reads codex features list and refuses, saying why,
/// when the effective feature is not enabled or cannot be verified. The worker admits the shipped baseline or a matching human qualification.
/// </summary>
public sealed class CodexLauncher : IAgentLauncher, IHarnessConfinementProbe
{
    internal const string McpToolsApproval = "approve";
    private const string SandboxMode = "workspace-write";

    /// <inheritdoc />
    public bool? StandardToolsSend => true;

    /// <inheritdoc />
    public RunCapabilities ExecutionCapabilities { get; } = new(RunSelection.Scopes, ["none", "minimal", "low", "medium", "high", "xhigh", "max"], ["openai"], ["openai-inference"], ["worker-user"], ProviderDefault: true, ClosedEnvironment: true) { Adapters = [RepresentationContract.LocalLossless] };

    /// <inheritdoc />
    public RunPreflight Preflight(LaunchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CodexInventory.Establish(context);
    }

    /// <inheritdoc />
    public RunPreflight Probe(LaunchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CodexInventory.Establish(context, qualifying: true);
    }

    bool IHarnessConfinementProbe.RequiresObservedEvidence => true;
    bool IHarnessConfinementProbe.DiagnosticOnly => true;

    ConfinementProbeReport? IHarnessConfinementProbe.ObserveConfinement(LaunchContext prepared, ConfinementProbeChallenge challenge)
    {
        if (challenge.PlantDirectory is null) return null;
        string home = Directory.CreateDirectory(Path.Combine(challenge.PlantDirectory, "codex-reach")).FullName;
        var environment = new Dictionary<string, string>(prepared.Environment, WorkerEnvironment.Names)
        {
            ["HOME"] = home, ["USERPROFILE"] = home, ["CODEX_HOME"] = home,
        };
        try
        {
            return HarnessConfinementProbe.ObserveReach(prepared, challenge, probe => HarnessReach.Probe(
                [.. HarnessProcess.Command(prepared.Settings, "codex"), .. Overrides(prepared), "-c", "mcp_servers={}",
                    "-c", "cli_auth_credentials_store=" + Toml("file"), "-c", "sandbox_mode=" + Toml(SandboxMode), "sandbox", "--", .. probe],
                prepared.Workspace, environment), targets => CodexConfinementToolProbe.Observe(prepared, home, targets, Overrides));
        }
        finally { WorkspaceCleanup.Delete(home); }
    }

    /// <inheritdoc />
    public HarnessExecution? ReadExecution(string line) => HarnessSelection.Read(line, "thread.started");

    /// <inheritdoc />
    public IReadOnlyList<HarnessExecution> ReadExecutionArtifacts(string runDirectory) => CodexRollout.Read(runDirectory);

    /// <inheritdoc />
    public IReadOnlyList<HarnessAction> ReadActions(string line) => HarnessActions.Codex(line);

    /// <inheritdoc />
    public RunWatchSettings WatchDefaults => new(NormalTokensPerMinute: 30000);

    /// <summary>The launcher id recorded as the provider of every run it launches.</summary>
    public const string LauncherId = "codex";

    /// <summary>The feature Codex's /goal needs.</summary>
    public const string GoalsFeature = "goals";

    /// <inheritdoc />
    public string Launcher => LauncherId;

    /// <inheritdoc />
    public string Limitations => "Codex receives native rollout budget tracking at its token threshold below the reservation; tracking is not a hard limit. There is no native currency cap; unreported currency is charged in full.";

    /// <inheritdoc />
    public string? Harness => "Codex";

    /// <inheritdoc />
    public ProviderDescriptor Descriptor { get; } = new(
        "codex-cli",
        IAgentLauncher.Contract,
        "implemented",
        ["verify-goals", "launch", "observe-usage"],
        [
            HarnessConfinementRecord.DiagnosticLimitation,
            "Runs codex exec --json --cd <workspace> --sandbox workspace-write with a fresh run home and a verified vericairn-only MCP configuration \"/goal <condition>\": Codex's own /goal, with the vericairn MCP server configured for the run.",
            "Shipped baselines: codex-cli 0.159.0-alpha.12.1, 0.163.0-alpha.10.2 (bundled with the desktop app) and 0.163.0, each checked against its own exact feature inventory; a refusal names each enabled feature it does not admit. Another exact version needs a current human qualification with matching local probe digests and is checked against the newest baseline's features; no version range is inferred. Version, flags, isolated configuration, features and MCP are checked before intent and dispatch.",
            "Web search stays disabled. From 0.9.4 a run whose brief permits retrieval (RUN-04) is refused before its intent, because Codex's events report a search's query but never what it retrieved, so its sources could not be retained.",
            "Native efforts: none, minimal, low, medium, high, xhigh, max. The version, help, feature and MCP probes do not validate model/effort support; Codex validates it at launch. An observed nonzero exit, including an effort refusal, is recorded as known-failure, never success.",
            "Imports only the provisioned harness login file into its isolated home; environment provider keys never pass. The optional efficiency hook requires API-key mode in that file; the fixed sign-in route refuses the hook before intent.",
            "Adds up the tokens of each completed turn; it reads no price, so a cap in currency is charged in full.",
            "A run-specific CODEX_HOME imports only the harness login file, never user configuration; an effective MCP-list probe refuses any ambient server or altered transport. The generated configuration and launch override pre-approve only vericairn's tools; the server still checks the run principal's authority on every call. Global approval_policy remains unset. The baseline's MCP list omits approval settings and tool lists, so approval verification rests on the exact generated configuration and isolation checks.",
            "Adds exactly the independent workspace's .git and the run's own temporary directory, given as TMPDIR, through sandbox_workspace_write.writable_roots in the generated configuration and fixed overrides, and excludes the inherited TMPDIR and /tmp, so a run never writes the user's shared temporary directory; workspace-write otherwise protects .git. Preparation and preflight refuse linked or shared Git administration, and the exact configuration probe refuses every other added root. The registered clone's .git is never added. The installed baseline's schema and a model-free local sandbox probe confirmed that this permits git add and commit while the clone's .git and the workspace's .codex and .agents remain protected; no approval reviewer or sandbox bypass is added.",
            "Enables code_mode_host because the baseline routes ordinary shell and MCP tools through it; code_mode and code_mode_only stay disabled. Inventories the fixed built-in tools with extension features disabled; refuses workspace, user-skill and system configuration it cannot neutralize. Stand-in tests cover the protocol. The first five builder live runs confirmed max inference, the ordinary tool host, rollout model/effort observation, missing-attempt attention, brief-file access, the corrected command audit, estate-only MCP pre-approval and signed attempt/result authoring. The fifth could not commit in a linked worktree. The sixth, on eb12a8e, recorded the cap, model at max, usage, signed attempt/result and exact NOTES.md change, but Codex still protected its workspace-owned .git. FIX-19 round two adds only that writable root. The seventh live run on 36c90ba committed exactly the permitted NOTES.md in its own repository on macOS. CI on c400386 passed macOS and Linux; Windows exposed path comparisons, the staging ref path limit and read-only object cleanup. Round three addresses those failures; a new Windows CI run remains the builder's qualification work.",
        ],
        [new ProviderSetting("stall-seconds", "Event-stream silence limit in seconds; roster and goal limits override it.", false, "600"), new ProviderSetting("command", "The Codex executable, or a JSON array with positional entry arguments; leading option flags are not qualified.", false, "codex")]);

    /// <inheritdoc />
    public IReadOnlyList<string> EnvironmentNames => ["CODEX_HOME"];

    /// <inheritdoc />
    public string? Verify(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> environment) => HarnessProcess.Problem(settings, "codex");

    /// <inheritdoc />
    public LaunchContext Prepare(LaunchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context = context with { Workspace = HarnessWorkspace.Canonical(context.Workspace) };
        CodexInventory.CheckGitDirectory(context);
        string home = Path.Combine(Path.GetDirectoryName(context.McpConfiguration)!, "codex");
        HarnessInventory.FreshHome(home);
        Directory.CreateDirectory(home);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.WriteAllText(Path.Combine(home, "config.toml"), CodexInventory.Configuration(context));
        string? original = context.Environment.GetValueOrDefault("CODEX_HOME");
        if (original is null && (context.Environment.GetValueOrDefault("HOME") ?? context.Environment.GetValueOrDefault("USERPROFILE")) is string user)
        {
            original = Path.Combine(user, ".codex");
        }

        // Import only Codex's explicitly provisioned harness login, never configuration, MCP OAuth stores, plugins or hooks.
        if (original is not null && File.Exists(Path.Combine(original, "auth.json")))
        {
            string login = Path.Combine(home, "auth.json");
            File.Copy(Path.Combine(original, "auth.json"), login, overwrite: false);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(login, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        var environment = new Dictionary<string, string>(context.Environment, WorkerEnvironment.Names) { ["CODEX_HOME"] = home };
        LaunchContext prepared = context with { Environment = environment };
        return prepared;
    }

    /// <inheritdoc />
    public Uri EfficiencyUpstream(LaunchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            using JsonDocument login = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(context.Environment["CODEX_HOME"], "auth.json")));
            if (login.RootElement.TryGetProperty("auth_mode", out JsonElement mode) && mode.GetString() == "apikey")
                return new Uri("https://api.openai.com/v1/");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException) { }
        throw new ProviderRefusedException("Codex's configured sign-in route requires its fixed endpoint and cannot use the model-provider base-URL hook. The efficiency adapter is refused before intent; select disabled for this route.");
    }

    /// <inheritdoc />
    public LaunchContext ConfigureEfficiencyHook(LaunchContext context, Uri? address)
    {
        ArgumentNullException.ThrowIfNull(context);
        HarnessEfficiency.CheckAddress(address);
        LaunchContext configured = context with { AdapterAddress = address };
        File.WriteAllText(Path.Combine(context.Environment["CODEX_HOME"], "config.toml"), CodexInventory.Configuration(configured));
        return configured;
    }

    internal static IEnumerable<string> EfficiencySettings(LaunchContext context) => context.AdapterAddress is { } address
        ? ["model_providers.openai.base_url=" + Toml(address.AbsoluteUri.TrimEnd('/')), "model_providers.openai.request_max_retries=0", "model_providers.openai.stream_max_retries=0"] : [];

    /// <inheritdoc />
    public IReadOnlyList<string> Command(LaunchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        (string model, string effort) = HarnessSelection.Requested(context);
        var selection = new List<string> { "--model", model };
        if (effort != "provider-default") selection.AddRange(["-c", "model_reasoning_effort=" + Toml(effort)]);
        var limits = new List<string>();
        if (context.Limits?.Tokens is long tokens)
        {
            limits.AddRange(["-c", "features.rollout_budget.enabled=true", "-c", "features.rollout_budget.limit_tokens=" + tokens.ToString(CultureInfo.InvariantCulture)]);
        }

        return [.. HarnessProcess.Command(context.Settings, "codex"), "exec", "--json", "--cd", context.Workspace, "--sandbox", SandboxMode,
            .. Overrides(context), "--ignore-rules",
            .. selection, .. limits, "/goal " + context.Condition];
    }

    // Override one whole projects value: CLI dotted-key parsing does not interpret TOML quotes in a path segment.
    internal static string Projects(LaunchContext context) => "{" + Toml(context.Workspace) + "={trust_level=\"untrusted\"}}";

    // workspace-write protects .git even inside its workspace root. This explicit child root belongs only to the run's
    // independent repository; never add the clone's common Git directory or relax the other protected directories.
    // The run's temporary directory is its only other writable root: neither the TMPDIR Codex inherits nor /tmp is added.
    internal static string Sandbox(LaunchContext context) => "{writable_roots=[" + string.Join(",",
        new[] { Path.Combine(context.Workspace, ".git") }.Concat(RunTemporary(context)).Select(Toml)) + "],exclude_tmpdir_env_var=true,exclude_slash_tmp=true}";

    private static IEnumerable<string> RunTemporary(LaunchContext context) =>
        context.Environment.TryGetValue("TMPDIR", out string? temporary) && !string.IsNullOrEmpty(temporary) ? [temporary] : [];

    internal static IReadOnlyList<string> Overrides(LaunchContext context) => ["-c", "mcp_servers=" + Mcp(context), "-c", "projects=" + Projects(context),
        "-c", "sandbox_workspace_write=" + Sandbox(context),
        .. CodexInventory.Settings.Concat(EfficiencySettings(context)).SelectMany(s => new[] { "-c", s })];

    internal static string VerifyMcp(LaunchContext context)
    {
        string output = HarnessInventory.Probe(context, "codex", [.. Overrides(context), "mcp", "list", "--json"]);
        try
        {
            using JsonDocument document = JsonDocument.Parse(output);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 1)
            {
                throw new ProviderRefusedException("Codex's effective MCP configuration is not the run's approved server table; ambient or incompatible managed configuration must be removed before launch.");
            }

            JsonElement server = root[0];
            JsonElement transport = server.GetProperty("transport");
            // The baseline omits approvals from mcp list, even when configured. Establish checks the exact generated
            // home and excludes other configuration sources; the same server-only approval is pinned in Overrides.
            // If a qualified harness reports it, accept only that exact value, never per-tool or global controls.
            // Unset timeouts may be null; configured timeouts remain unapproved controls.
            bool approved = HarnessInventory.OnlyProperties(server, "name", "enabled", "disabled_reason", "auth_status", "transport", "startup_timeout_sec", "tool_timeout_sec", "default_tools_approval_mode")
                && HarnessInventory.OnlyProperties(transport, "type", "command", "args", "env", "env_vars", "cwd")
                && (!server.TryGetProperty("default_tools_approval_mode", out JsonElement approval) || approval.GetString() == McpToolsApproval)
                && (!server.TryGetProperty("disabled_reason", out JsonElement reason) || reason.ValueKind == JsonValueKind.Null)
                && (!server.TryGetProperty("startup_timeout_sec", out JsonElement startupTimeout) || startupTimeout.ValueKind == JsonValueKind.Null)
                && (!server.TryGetProperty("tool_timeout_sec", out JsonElement toolTimeout) || toolTimeout.ValueKind == JsonValueKind.Null)
                && server.GetProperty("name").GetString() == "vericairn" && server.GetProperty("enabled").GetBoolean()
                && transport.GetProperty("type").GetString() == "stdio" && transport.GetProperty("command").GetString() == context.McpServer[0]
                && transport.GetProperty("args").EnumerateArray().Select(a => a.GetString()).SequenceEqual(context.McpServer.Skip(1))
                && transport.GetProperty("env_vars").GetArrayLength() == 0
                && (!transport.TryGetProperty("cwd", out JsonElement cwd) || cwd.ValueKind == JsonValueKind.Null);
            JsonElement env = transport.GetProperty("env");
            approved &= context.McpEnvironment.Count == 0 && env.ValueKind == JsonValueKind.Null
                || HarnessInventory.OnlyProperties(env, context.McpEnvironment.Keys.ToArray()) && env.EnumerateObject().Count() == context.McpEnvironment.Count
                    && env.EnumerateObject().All(p => context.McpEnvironment.TryGetValue(p.Name, out string? value) && p.Value.GetString() == value);
            if (!approved)
            {
                throw new ProviderRefusedException("Codex's effective MCP transport differs from the run's approved configuration; launch was refused.");
            }
            return HarnessInventory.Digest(new { transport = HarnessInventory.McpEvidence(context, "effective-list"),
                defaultToolsApprovalMode = McpToolsApproval,
                approvalReport = server.TryGetProperty("default_tools_approval_mode", out JsonElement reportedApproval) ? reportedApproval.GetString() : "absent",
                authStatus = server.TryGetProperty("auth_status", out JsonElement auth) ? auth.GetRawText() : "absent" });
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new ProviderRefusedException("Codex's effective MCP configuration could not be verified; launch was refused.", exception);
        }
    }

    // Preapproval removes only Codex's interactive MCP gate. The server still acts as the run's principal and checks authority.
    internal static string Mcp(LaunchContext context) => "{vericairn={command=" + Toml(context.McpServer[0]) + ",args=[" + string.Join(",", context.McpServer.Skip(1).Select(Toml)) + "],env={" + string.Join(",", context.McpEnvironment.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => Toml(e.Key) + "=" + Toml(e.Value))) + "},default_tools_approval_mode=" + Toml(McpToolsApproval) + "}}";

    /// <summary>Each completed turn reports the tokens it spent, its input and output tokens, added to the run's tally.</summary>
    public HarnessSignal? Read(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!line.TrimStart().StartsWith('{'))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        if (type.GetString() == "turn.started")
        {
            return new HarnessSignal(UsageStarted: true);
        }

        if (type.GetString() == "turn.failed")
        {
            return new HarnessSignal(UsageIncomplete: true, UsageCompleted: true);
        }

        if (type.GetString() != "turn.completed")
        {
            return null;
        }

        long? tokens = HarnessUsage.Total(root, "input_tokens", "output_tokens");
        return new HarnessSignal(TokensAdded: tokens, UsageIncomplete: tokens is null, UsageCompleted: true);
    }

    /// <summary>A TOML basic string, which a -c override's value is parsed as.</summary>
    private static string Toml(string value)
    {
        var text = new StringBuilder("\"");
        foreach (char c in value)
        {
            _ = c switch
            {
                '"' => text.Append("\\\""),
                '\\' => text.Append("\\\\"),
                < ' ' or '\u007f' => text.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)),
                _ => text.Append(c),
            };
        }

        return text.Append('"').ToString();
    }
}
