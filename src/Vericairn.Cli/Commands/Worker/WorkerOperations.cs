// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal sealed class WorkerOperations(CommandContext context)
{
    private static readonly string[] ExecutionCapabilityLists = ["scopes", "efforts", "providers", "destinations", "dataBoundaries"];

    /// <summary>Lists the coding-agent launchers, labeling a generic one as not complete agent support.</summary>
    public int WorkerLaunchers(string root, bool json) => context.WithApi(root, api =>
    {
        IReadOnlyList<ProviderRow> rows = api.Launchers();
        if (json)
        {
            context.Output.WriteLine(JsonSerializer.Serialize(rows, ProtocolJson.Options));
            return Clean;
        }

        if (rows.Count == 0)
        {
            context.Output.WriteLine("No coding-agent launcher is available to the runtime here.");
            return Clean;
        }

        foreach (ProviderRow row in rows)
        {
            context.Output.WriteLine($"{row.Provider}  {row.Implementation}  {row.Contract}  {row.Status}{(row.Provider == "generic" ? "  (" + Vericairn.Runtime.Workers.IAgentLauncher.GenericLabel + ")" : string.Empty)}");
            if (row.Execution is JsonElement execution)
            {
                foreach (string field in ExecutionCapabilityLists)
                {
                    context.Output.WriteLine($"  {field}: {string.Join(", ", execution.GetProperty(field).EnumerateArray().Select(v => v.GetString()))}");
                }
                context.Output.WriteLine($"  complete environment inventory: {execution.GetProperty("closedEnvironment").GetBoolean()}");
                if (execution.TryGetProperty("adapters", out JsonElement adapters))
                    context.Output.WriteLine("  adapters (machine admission required): " + string.Join(", ", adapters.EnumerateArray().Select(a => a.GetString())));
            }
            foreach (ProviderSettingRow setting in row.Settings)
            {
                context.Output.WriteLine($"  {setting.Name,-10} {(setting.Required ? "required" : setting.Default is null ? "optional" : "default " + setting.Default)}: {setting.Summary}");
            }

            foreach (string limitation in row.Limitations)
            {
                context.Output.WriteLine($"  limitation: {limitation}");
            }
        }

        return Clean;
    });

    /// <summary>Records a human's exact-version native harness qualification from local probes, without launching an agent.</summary>
    public int WorkerQualify(string root, string launcher, string by, string[] options, bool json, bool requireConfinement)
    {
        Dictionary<string, string>? settings = CommandSettings.Parse(options, out string? problem);
        return settings is null ? context.Fail(problem!) : context.WithApi(root, api => context.ReportOutcome(api.QualifyHarness(new(launcher, by, settings) { RequireConfinement = requireConfinement }), json));
    }

    /// <summary>Reads the estate locally and runs the full native probes without touching its writable runtime.</summary>
    public int WorkerQualifyCheck(string root, string launcher, string[] options, bool json)
    {
        Dictionary<string, string>? settings = CommandSettings.Parse(options, out string? problem);
        if (settings is null) return context.Fail(problem!);
        if (!IsEstate(root)) return context.Fail(NotAnEstate(root));
        HarnessQualificationCheck check;
        try
        {
            // A writable runtime can recover interrupted settlements as it opens. Open only canonical records and probe this
            // machine even if the estate happens to have a daemon.
            using var reader = EstateService.OpenReadOnly(root);
            check = reader.CheckHarness(launcher, settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return context.Fail("The local estate could not be read for the harness check.");
        }

        string? qualify = !check.RequiresFormatUpgrade && (check.InventoryEstablished && !check.Qualified || check.Version is { Matches: false })
            ? WorkerQualifyCommand.RecordCommand(launcher) : null;
        if (json)
        {
            context.Output.WriteLine(JsonSerializer.Serialize(new
            {
                check.Launcher, check.InventoryEstablished, check.SignIn, check.Version, check.Model, check.ModelStatus,
                check.Qualified, check.Problem, qualification = qualify,
            }, ProtocolJson.Options));
        }
        else
        {
            context.Output.WriteLine($"{launcher} inventory: {(check.InventoryEstablished ? "established" : "unavailable")}");
            context.Output.WriteLine(check.SignIn is { } signIn
                ? $"  sign-in: {signIn.Form}, {signIn.AccountType} ({signIn.AccountTypeSource})"
                : "  sign-in: unavailable");
            if (check.Version is { } version)
                context.Output.WriteLine($"  installed version {version.Installed}, qualified version {version.Qualified}");
            context.Output.WriteLine(check.Model is null ? "  model setting: unconfigured"
                : $"  model setting: {check.Model} ({(check.ModelStatus == "blocked" ? "matches an estate blocked term" : "clear of estate blocked terms")})");
            if (check.Problem is not null) context.Output.WriteLine("  " + check.Problem);
            if (qualify is not null)
            {
                context.Output.WriteLine("  Run " + qualify);
                if (settings.ContainsKey("command")) context.Output.WriteLine("  Reuse the same --setting command override.");
            }
        }

        return check.Qualified && check.ModelStatus == "clear" ? Clean : HasErrors;
    }

    /// <summary>
    /// Runs a coding agent on an assignment: starts the run, then waits in the foreground until it settles and reports its usage, a
    /// Ctrl+C asking it to stop; with --detach, returns once the daemon serving the estate has launched it. With --prepare-only, prepares
    /// the run's workspace alone and prints where it is.
    /// </summary>
    public int WorkerRun(string root, WorkerRunOptions options, bool json)
    {
        ArgumentNullException.ThrowIfNull(options);
        Dictionary<string, string>? settings = CommandSettings.Parse(options.Settings, out string? problem);
        if (settings is null || !RunChoices.TryParse(options.Choices, out JsonElement? execution, out JsonElement? allocation, out problem))
        {
            return context.Fail(problem!);
        }

        if (options.PrepareOnly && options.Detach) return context.Fail("--prepare-only launches nothing for --detach to leave running; use one or the other.");
        return context.WithApi(root, api =>
        {
            if (options.Detach && !context.UsingDaemon)
            {
                return context.Fail("--detach leaves the run to the daemon that serves the estate, and no daemon serves it here: start one with vericairn runtime start, or run in the foreground.");
            }

            var request = new RunStartRequest(options.Assignment, options.Launcher, options.Agent, options.By, options.Repository, options.Goal, options.Branch, options.Base, options.WallMinutes, settings,
                options.Choices?.Configuration, execution, allocation, options.Choices?.ContextPackage) { Search = options.Choices?.Search };
            RunResponse started = options.PrepareOnly ? api.RunPrepare(request) : api.RunStart(request);
            if (!started.Ok)
            {
                return started.Problem is { Findings.Count: > 0 } rejected ? context.ReportOutcome(WriteOutcome.Fail(rejected), json) : context.Fail(started.Message);
            }

            if (options.PrepareOnly)
            {
                // The location alone on the first line, so that a script can take it.
                if (json) context.Output.WriteLine(JsonSerializer.Serialize(started, ProtocolJson.Options));
                else
                {
                    context.Output.WriteLine(started.Workspace);
                    context.Output.WriteLine("  " + started.Message);
                }

                return Clean;
            }

            if (!json)
            {
                context.Output.WriteLine($"run {started.Run}  {started.Status}  {started.Workspace}");
                context.Output.WriteLine($"  cap {RunConsole.Units(started.Cap)}");
                context.Output.WriteLine("  " + started.Message);
            }

            // From 0.9.4 (CODE-73): the overlaps run admission found, beside the run's output.
            foreach (string notice in started.Notices ?? []) context.Error.WriteLine(notice);

            if (options.Detach)
            {
                if (json)
                {
                    context.Output.WriteLine(JsonSerializer.Serialize(started, ProtocolJson.Options));
                }

                return Clean;
            }

            RunRow? row = RunConsole.Follow(context, api, started.Run, options.By, out Problem? missingRowProblem);
            if (json)
            {
                context.Output.WriteLine(missingRowProblem is null
                    ? JsonSerializer.Serialize(row, ProtocolJson.Options)
                    : JsonSerializer.Serialize(new { settlementProblem = missingRowProblem }, ProtocolJson.Options));
            }
            else
            {
                RunConsole.PrintSettled(context, row, missingRowProblem);
            }

            return row?.Status == "observed-success" ? Clean : HasErrors;
        });
    }

    /// <summary>Asks a run to stop and prints the facts observed; a stop that was not observed is printed as requested.</summary>
    public int WorkerStop(string root, string run, string by, string? reason, int? grace, bool json) => context.WithApi(root, api =>
    {
        RunStopResponse response = api.RunStop(run, new RunStopRequest(by, reason, grace));
        if (response.Problem is not null && response.Stop is null)
        {
            return context.Fail(response.Message);
        }

        if (json)
        {
            context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
        }
        else
        {
            context.Output.WriteLine($"run {response.Run}  stop {response.State}");
            if (response.Stop is not null)
            {
                RunConsole.PrintStop(context, response.Stop);
            }

            context.Output.WriteLine("  " + response.Message);
            context.ReportRuntimeFindings(response.Problem);
        }

        return response.Ok ? Clean : HasErrors;
    });

    /// <summary>Retries an exited run's settlement from retained facts, or settles a run whose supervising worker died, and reports any unresolved reason.</summary>
    public int WorkerSettle(string root, string run, string by, bool recordsChecked, bool json) => context.WithApi(root, api =>
    {
        RunSettleResponse response = api.RunSettle(run, new RunSettleRequest(by) { RecordsChecked = recordsChecked });
        if (json) context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
        else
        {
            context.Output.WriteLine($"run {response.Run}  {response.Status}");
            context.Output.WriteLine("  " + response.Message);
            context.ReportRuntimeFindings(response.Problem);
        }
        // A refused or unresolved settlement fails the command, as a refused stop does.
        return response.Ok ? Clean : Failed;
    });

    /// <summary>Lists agent runs with their exposure, usage and stops, and the ledgers of their goals.</summary>
    public int WorkerRuns(string root, bool json) => context.WithApi(root, api =>
    {
        RunsResponse response = api.Runs();
        if (json)
        {
            context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
            return Clean;
        }

        if (response.Runs.Count == 0)
        {
            context.Output.WriteLine("No agent runs.");
        }

        foreach (RunRow row in response.Runs)
        {
            RunConsole.PrintRun(context, row);
        }

        if (response.ReadingRunsByMachine.Count > 0)
        {
            context.Output.WriteLine("Open reading runs by machine");
            foreach (ReadingRunsRow machine in response.ReadingRunsByMachine) context.Output.WriteLine(RunExposurePresentation.ReadingRuns(machine));
        }

        if (response.ExposureStops.Count > 0)
        {
            context.Output.WriteLine("Exposure stops");
            foreach (ExposureStopRow stop in response.ExposureStops)
            {
                context.Output.WriteLine(RunExposurePresentation.Stop(stop));
                RunConsole.PrintExposure(context, stop.Exposure, "    ");
            }
        }

        RunConsole.PrintRefusals(context, response.ExposureRefusals);

        foreach (LedgerRow ledger in response.Goals)
        {
            context.Output.WriteLine($"goal {ledger.Goal}  {ledger.Status}  {ledger.Title}");
            context.Output.WriteLine($"  budget {string.Join(", ", ledger.Units.Select(u => $"{u.Unit} {u.Spent} of {u.Budget}{(u.Currency is null ? string.Empty : " " + u.Currency)} charged, {u.Remaining} remain"))}; {ledger.InFlight} of {ledger.Concurrency} runs in flight; {ledger.AttemptsPerStep} attempts per step");
            if (ledger.Refusals.Count > 0)
            {
                foreach (RunFence refusal in ledger.Refusals) context.Output.WriteLine($"  fenced: [{refusal.Code}] {refusal.Reason}");
            }
            else
            {
                foreach (string fence in ledger.Fenced) context.Output.WriteLine($"  fenced: {fence}");
            }
        }

        return Clean;
    });
}
