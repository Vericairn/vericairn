// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <summary>Qualifies an installed native harness by an authorized person's local probes, without external inference or assignment dispatch.</summary>
    public WriteOutcome QualifyHarness(HarnessQualifyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            if (model.Findings.HasErrors) return Refuse("The estate has validation errors; no qualification probes were run.");
            if (session.Manifest.RecordFormat < 2) return Refuse("Harness qualification requires record format 2.");
            if (request.RequireConfinement && session.Manifest.RecordFormat < 3)
                return Refuse("Harness confinement requires record format 3.");
            if (!HarnessQualificationType.Authorized(model, request.By, DateTimeOffset.UtcNow))
                return Refuse("Only a human operator or a human explicitly granted qualify may qualify a harness; agents and services never may.");
        }
        IAgentLauncher? launcher = request.Launcher is "codex" or "claude-code" ? Providers.Launcher(request.Launcher) : null;
        if (launcher is null) return Refuse("Qualification requires an available codex or claude-code launcher.");
        var confinementProbe = launcher as IHarnessConfinementProbe;
        bool diagnostic = confinementProbe?.DiagnosticOnly == true;
        string? confinementProblem = confinementProbe?.ConfinementProblem;
        if (request.RequireConfinement && diagnostic)
            return Refuse(HarnessConfinementRecord.DiagnosticLimitation + (confinementProblem is null ? "" : " " + confinementProblem));
        if (request.RequireConfinement && confinementProblem is not null) return Refuse(confinementProblem);
        IReadOnlyDictionary<string, string> settings = request.Settings ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (settings.Keys.Any(k => launcher.Descriptor.DeclaredSettings.All(s => s.Name != k))) return Refuse("An unknown launcher setting was supplied.");

        string? scratch = null;
        try
        {
            scratch = Directory.CreateTempSubdirectory("vericairn-qualify-").FullName;
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string workspace = Directory.CreateDirectory(Path.Combine(scratch, "workspace")).FullName;
            string mcpFile = Path.Combine(scratch, "mcp.json");
            var environment = WorkerEnvironment.Build(WorkerOptions.Environment ?? WorkerEnvironment.Current(), launcher.EnvironmentNames);
            environment["VERICAIRN_MCP_CONFIG"] = mcpFile;
            var serverEnvironment = WorkerEnvironment.McpServer.Where(environment.ContainsKey).ToDictionary(n => n, n => environment[n], StringComparer.Ordinal);
            // As at dispatch, the harness is probed with a temporary directory of its own and the MCP server keeps the user's.
            string temporary = Directory.CreateDirectory(Path.Combine(scratch, "tmp")).FullName;
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RunDirectory.UseTemporary(environment, serverEnvironment, temporary);
            IReadOnlyList<string> server = [.. WorkerOptions.VericairnCommand(), "--estate", session.Root, "mcp", "serve", "--as", request.By];
            File.WriteAllText(mcpFile, JsonSerializer.Serialize(new { mcpServers = new { vericairn = new { command = server[0], args = server.Skip(1), env = serverEnvironment } } }));
            var context = new LaunchContext(workspace, "Qualification probes only", "", mcpFile, server, serverEnvironment, settings, environment,
                Execution: JsonSerializer.SerializeToElement(new { requested = new { model = "qualification-probe", effort = "provider-default" } }));
            LaunchContext prepared = launcher.Prepare(context);
            RunPreflight observed = launcher.Probe(prepared);
            if (!observed.Complete || !observed.InheritsEnvironment || !HarnessQualificationType.ExactVersion(observed.HarnessVersion)
                || observed.Probes is not { } probes || probes.Digests.Count != HarnessQualificationType.ProbeNames.Length
                || HarnessQualificationType.ProbeNames.Any(n => !probes.Digests.TryGetValue(n, out string? digest) || !ContentHash.IsValid(digest)))
                return Refuse("The launcher did not establish all six qualification probes.");
            var body = new JsonObject
            {
                ["launcher"] = launcher.Launcher, ["version"] = observed.HarnessVersion, ["status"] = "qualified",
                ["probes"] = JsonSerializer.SerializeToNode(probes.Digests),
            };
            if (session.Manifest.RecordFormat >= 3)
            {
                JsonObject? confinement = confinementProblem is null
                    ? HarnessConfinementProbe.Measure(launcher, prepared, observed, body, scratch, WorkerOptions.VericairnCommand(),
                        WorkerOptions.UseStandInCustodies)
                    : null;
                if (request.RequireConfinement)
                {
                    if (confinement is null)
                        return Refuse("The installed harness returned no complete confinement observation for reads, writes, local sockets, CLI execution, network and key custody.");
                    JsonElement measurement = Element(confinement);
                    if (!HarnessConfinementRecord.FullyBlocked(measurement))
                        return Refuse("The installed harness did not establish confinement for: " + HarnessConfinementRecord.FailedChecks(measurement) + ".");
                }
                if (confinement is not null) body["confinement"] = confinement;
                // From 0.9.4 (CODE-82): a marker outside the workspace and a test host, read by a probe in the harness's place, with the
                // harness's environment and working directory; the scratch root holds the workspace and the temporary directory, so the
                // marker planted there is outside both.
                ReachMeasurement reach = HarnessReach.Measure(scratch, workspace, prepared.Environment, WorkerOptions.VericairnCommand());
                body["reach"] = new JsonObject { ["file"] = reach.OutsideFile, ["host"] = reach.TestHost };
            }
            lock (gate)
            {
                // Revalidate the person's authority and the whole estate after probing, under the write gate.
                WriteOutcome outcome = WriteLocked(new RecordDraft("harness-qualification", request.By, Element(body)), session.Load());
                return diagnostic && outcome.Written is not null && session.Manifest.RecordFormat >= 3
                    ? outcome with { Notices = [.. outcome.Notices ?? [], HarnessConfinementRecord.DiagnosticLimitation] }
                    : outcome;
            }
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            // A subprocess error may include command arguments, local paths or credentials. Never retain or repeat it.
            return Refuse("The local harness qualification probes failed; no qualification was recorded and no assignment was dispatched.");
        }
        finally
        {
            if (scratch is not null) WorkspaceCleanup.Delete(scratch);
        }
    }
}
