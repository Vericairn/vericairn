// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Cli;

internal sealed class RunCommand : Command
{
    public RunCommand(CommandContext context)
        : base("run", "Reconcile the exposure of worker runs.")
    {
        var reconcile = new Command("reconcile", "Review open unconfined runs whose recorded processes are gone. Reconcile the batch in one verified presence check on a device unlisted by every open unconfined run.");
        var settled = new Option<bool>("--settled") { Required = true, Description = "Include every eligible settled run in the batch." };
        var by = new Option<string?>("--by") { Description = "The person reconciling. Defaults to the estate's root operator or the paired principal." };
        var preview = new Option<bool>("--check") { Description = "List the eligible runs, their exit observations and process liveness without signing or recording." };
        var connection = new Option<string?>("--connection") { Description = "Use a paired connection by id. Without --check, prepare the exact batch for that connection's presence device. Use --json to get the prepared record." };
        reconcile.Options.Add(settled);
        reconcile.Options.Add(by);
        reconcile.Options.Add(preview);
        reconcile.Options.Add(connection);
        reconcile.SetAction(result =>
        {
            bool json = result.GetValue(context.JsonOption);
            bool check = result.GetValue(preview);
            string? person = result.GetValue(by);
            return result.GetValue(connection) is string id
                ? ReconcilePaired(context, id, person, check, json)
                : context.WithApi(result.GetValue(context.EstateOption)!, api => Reconcile(context, api, person, null, check, json),
                    readOnly: check, presence: !check);
        });
        Subcommands.Add(reconcile);
    }

    private static int ReconcilePaired(CommandContext context, string id, string? by, bool check, bool json)
    {
        try
        {
            var connections = new RuntimeConnections();
            if (connections.Find(id) is not RuntimeConnection connection)
                return context.Fail($"No connection {id} on this machine. 'vericairn connections list' shows the paired connection ids.");
            if (!check && connection.PresenceDevice is null)
                return context.Fail("This paired connection has no presence device. Use a connection paired with an Android device with verified attestation.");
            using VericairnClient client = connections.Connect(connection);
            return Reconcile(context, new CancellationBoundApi(client, context.CancellationToken), by, connection.PresenceDevice, check, json);
        }
        catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or HttpRequestException)
            && exception is not IClientOperationFailure)
        {
            return context.Fail(exception.Message);
        }
    }

    internal static int Reconcile(CommandContext context, IEstateApi api, string? by, string? presenceDevice, bool check, bool json)
    {
        RunReconcileResponse list = api.RunReconcile(new RunReconcileRequest(by));
        if (!list.Ok || check || list.Runs.Count == 0) return Render(list, printRuns: !json);

        PrintRuns(json ? context.Error : context.Output, list.Runs);
        RunReconcileResponse response = api.RunReconcile(new RunReconcileRequest(list.By, [.. list.Runs.Select(run => run.Settlement)])
        {
            PresenceDevice = presenceDevice,
        });
        return Render(response, printRuns: false);

        int Render(RunReconcileResponse result, bool printRuns)
        {
            if (json) context.Output.WriteLine(JsonSerializer.Serialize(result, ProtocolJson.Options));
            else
            {
                if (printRuns) PrintRuns(context.Output, result.Runs);
                if (result.Written is { } written) context.Output.WriteLine($"Reconciled {result.Runs.Count} runs in {written.Id}.");
                if (result.Prepared is { } prepared)
                    context.Output.WriteLine($"Prepared {prepared.Id} ({prepared.Hash}) for presence device {presenceDevice}. Use --json to get the unsigned record and plan for the device to sign and submit.");
                if (result.Problem is { } problem) CommandContext.WriteRuntime(context.Error, problem.Message);
                else if (result.Runs.Count == 0)
                    context.Output.WriteLine(result.OpenRuns == 0
                        ? "No open unconfined runs need reconciliation."
                        : OpenCount(result.OpenRuns) + " None is eligible for the batch on this machine.");
                else if (result.OpenRuns > result.Runs.Count)
                    context.Output.WriteLine(OpenCount(result.OpenRuns - result.Runs.Count, "other "));
            }

            return result.Ok ? CommandContext.Clean : CommandContext.HasErrors;
        }
    }

    private static string OpenCount(int count, string qualifier = "") =>
        count == 1 ? $"1 {qualifier}unconfined run remains open." : $"{count} {qualifier}unconfined runs remain open.";

    private static void PrintRuns(TextWriter output, IReadOnlyList<RunReconcileItem> runs)
    {
        foreach (RunReconcileItem run in runs)
        {
            CommandContext.WriteRuntime(output, $"{run.Run} {run.Status} (recorded processes {run.Liveness ?? "unreported"})");
            CommandContext.WriteRuntime(output, $"  Exit observation by {run.ObservedBy ?? "unknown"} {run.ObservedAt} {run.Observation}");
        }
    }
}
