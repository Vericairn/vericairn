// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class ChangesScanCommand : Command
{
    public ChangesScanCommand(CommandContext context)
        : base("scan", "Scan everything reachable from every advertised remote ref and record the result.")
    {
        var history = new Option<bool>("--history") { Description = "Scan all advertised repository history.", Required = true };
        history.Validators.Add(result =>
        {
            if (!result.GetValue(history)) result.AddError("Specify --history to scan the remote's advertised history.");
        });
        var product = new Option<string>("--product") { Description = "Current product record id declaring the checked repositories.", Required = true };
        var repository = new Option<string?>("--repository") { Description = "Declaration key, required when the product declares multiple repositories." };
        var by = new Option<string>("--by") { Description = "Principal id with repository-write authority in force.", Required = true };
        Options.Add(history);
        Options.Add(product);
        Options.Add(repository);
        Options.Add(by);
        SetAction(parsed => context.WithApi(parsed.GetValue(context.EstateOption)!, api =>
            ChangesOutput.Write(context, api.ChangesScan(new ChangesScanRequest(parsed.GetValue(product)!, parsed.GetValue(by)!,
                parsed.GetValue(repository))), parsed.GetValue(context.JsonOption))));
    }
}
