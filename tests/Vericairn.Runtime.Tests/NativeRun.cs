// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>Runs production inventory admission and launchers against native-protocol stand-ins only.</summary>
internal sealed class NativeRun : IDisposable
{
    internal const string EstateCleanupFailure = "native-run-estate-cleanup";
    internal const string ProbeCleanupFailure = "native-run-probe-cleanup";

    public NativeRun(string harness, Action<NativeProbe, LaunchContext>? beforeDispatch = null, string? budget = null, bool keepOperatorKey = false,
        bool newer = false, bool qualify = false, Action? afterProbe = null, long recordFormat = 2, string? brief = null, bool retrieval = false, string? setupToken = null,
        Action<NativeProbe>? beforeInspection = null, string workspaceVisibility = "private")
    {
        Probe = new(harness, setupToken);
        RunEstate? run = null;
        try
        {
            run = new(budget: budget ?? """{"wallMinutes":60,"attemptsPerStep":3}""", keepOperatorKey: keepOperatorKey || qualify,
                recordFormat: recordFormat, brief: brief, workspaceVisibility: workspaceVisibility);
            Run = run;
            beforeInspection?.Invoke(Probe);
            Qualification = Configure(harness, beforeDispatch, keepOperatorKey, newer, qualify, afterProbe, retrieval);
        }
        catch (Exception original)
        {
            // A refused probe or qualification can leave test keys in the class home before callers own this fixture.
            // Preserve the first failure and retain both cleanup failures for the test to diagnose.
            try { run?.Dispose(); }
            catch (Exception cleanup) { original.Data[EstateCleanupFailure] = cleanup; }
            try { Probe.Dispose(); }
            catch (Exception cleanup) { original.Data[ProbeCleanupFailure] = cleanup; }
            throw;
        }
    }

    private RecordWritten? Configure(string harness, Action<NativeProbe, LaunchContext>? beforeDispatch, bool keepOperatorKey,
        bool newer, bool qualify, Action? afterProbe, bool retrieval)
    {
        if (newer) Probe.Behavior("version", harness == "codex" ? "codex-cli 0.160.0" : "2.1.297 (Claude Code)");
        var environment = new Dictionary<string, string>(Probe.Context.Environment, WorkerEnvironment.Names) { ["LANG"] = "C" };
        // Every run is given its own temporary directory, so the admitted inventory is inspected with one too.
        foreach (string name in RunDirectory.TemporaryVariables) environment.TryAdd(name, Path.Combine(Path.GetTempPath(), "inspection"));
        string[] variables = ["VERICAIRN_RUN", "VERICAIRN_STOP_FILE", "VERICAIRN_BRIEF", "VERICAIRN_CONDITION"];
        foreach (string name in variables) environment[name] = "synthetic-binding";
        var serverEnvironment = WorkerEnvironment.McpServer.Where(environment.ContainsKey).ToDictionary(n => n, n => environment[n], StringComparer.Ordinal);
        // As at dispatch, Vericairn's MCP server keeps the worker's own temporary directory.
        foreach (string name in RunDirectory.TemporaryVariables) serverEnvironment[name] = environment[name];
        IReadOnlyList<string> server = [.. Probe.Context.McpServer, "--estate", Run.Estate.Root, "mcp", "serve", "--as", Run.Estate.BuilderId];
        LaunchContext inspection = Probe.Context with { Environment = environment, McpServer = server, McpEnvironment = serverEnvironment };
        // A retrieval run's admitted inventory carries its web tools (RUN-04).
        if (retrieval) inspection = inspection with { Execution = JsonSerializer.SerializeToElement(new { requested = new { model = "model-a", effort = "high" }, retrieval = "public" }) };
        File.WriteAllText(inspection.McpConfiguration, JsonSerializer.Serialize(new { mcpServers = new { vericairn = new { command = server[0], args = server.Skip(1), env = serverEnvironment } } }));
        Run.Service.Providers.Register(Probe.Launcher);
        Run.Service.WorkerOptions = Run.Service.WorkerOptions with { Environment = environment, Vericairn = Probe.Context.McpServer };
        RecordWritten? qualification = null;
        if (qualify)
        {
            qualification = RunEstate.Ok(Run.Service.QualifyHarness(new(Probe.Launcher.Launcher, Run.Estate.OperatorId, Probe.Context.Settings)));
            if (!keepOperatorKey) new FileKeyStore(VericairnHome.Path()).Remove(Run.OperatorDevice);
        }
        RunPreflight inventory;
        LaunchContext prepared = Probe.Launcher.Prepare(inspection);
        try { inventory = Probe.Launcher.Probe(prepared); }
        finally
        {
            if (harness == "claude") WorkspaceCleanup.Delete(prepared.Environment["CLAUDE_CONFIG_DIR"]);
        }
        var configuration = new ReportedLauncher(Probe.Launcher).Configuration with { EnvironmentPolicy = new("native-test-policy", inventory.Components) };
        Run.Service.WorkerOptions = Run.Service.WorkerOptions with { Environment = environment, Vericairn = Probe.Context.McpServer,
            Configurations = new Dictionary<string, RunConfiguration>(StringComparer.Ordinal) { [Probe.Launcher.Launcher] = configuration } };
        Run.Service.Providers.Register(new HookedLauncher(Probe.Launcher, beforeCommand: c => beforeDispatch?.Invoke(Probe, c), probed: _ => afterProbe?.Invoke(), standInCannotSend: true));
        return qualification;
    }

    public NativeProbe Probe { get; }
    public RunEstate Run { get; }
    public RecordWritten? Qualification { get; }
    public RunResponse Start() => Run.Start(Probe.Launcher.Launcher, Probe.Launcher.Launcher == "codex" ? "native-codex" : "native-claude", Probe.Report);
    public void Dispose()
    {
        try { Run.Dispose(); }
        finally { Probe.Dispose(); }
    }
}
