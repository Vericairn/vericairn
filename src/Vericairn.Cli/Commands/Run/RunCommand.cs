// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class RunCommand : Command
{
    public RunCommand(CommandContext context)
        : base("run", "Reconcile the exposure of settled worker runs.")
    {
        var reconcile = new Command("reconcile", "Review settled open reading runs and reconcile them in one presence check on a device the runs did not list.");
        var settled = new Option<bool>("--settled") { Required = true, Description = "Include the full set of settled open unconfined reading runs." };
        var by = new Option<string?>("--by") { Description = "The person reconciling. Defaults to the estate's root operator." };
        var preview = new Option<bool>("--check") { Description = "List the runs and exit observations without signing or recording." };
        reconcile.Options.Add(settled);
        reconcile.Options.Add(by);
        reconcile.Options.Add(preview);
        reconcile.SetAction(result =>
        {
            bool json = result.GetValue(context.JsonOption);
            bool check = result.GetValue(preview);
            return context.WithApi(result.GetValue(context.EstateOption)!, api =>
            {
                RunReconcileResponse list = api.RunReconcile(new RunReconcileRequest(result.GetValue(by)));
                if (!list.Ok || check || list.Runs.Count == 0) return Render(list, printRuns: !json);

                foreach (RunReconcileItem run in list.Runs)
                    (json ? context.Error : context.Output).WriteLine($"{run.Run} {run.Status} {run.ObservedAt} observed by {run.ObservedBy} {run.Observation}");
                RunReconcileResponse response = api.RunReconcile(new RunReconcileRequest(list.By, [.. list.Runs.Select(run => run.Settlement)]));
                return Render(response, printRuns: false);
            }, readOnly: check, presence: !check);

            int Render(RunReconcileResponse response, bool printRuns)
            {
                if (json) context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
                else
                {
                    if (printRuns)
                        foreach (RunReconcileItem run in response.Runs)
                            context.Output.WriteLine($"{run.Run} {run.Status} {run.ObservedAt} observed by {run.ObservedBy} {run.Observation}");
                    if (response.Written is { } written) context.Output.WriteLine($"Reconciled {response.Runs.Count} runs in {written.Id}.");
                    if (response.Problem is { } problem) context.Error.WriteLine(problem.Message);
                    else if (response.Runs.Count == 0) context.Output.WriteLine("No settled reading runs need reconciliation.");
                }

                return response.Ok ? 0 : 1;
            }
        });
        Subcommands.Add(reconcile);
    }
}
