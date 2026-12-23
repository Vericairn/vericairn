// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class ChangesAuditCommand : Command
{
    public ChangesAuditCommand(CommandContext context)
        : base("audit", "Compare the declared target's first-parent history with recorded checked merges and raise discrepancies for the operator.")
    {
        var product = new Option<string>("--product") { Description = "Current product record id declaring the checked repositories.", Required = true };
        var repository = new Option<string?>("--repository") { Description = "Declaration key, required when the product declares multiple repositories." };
        var by = new Option<string>("--by") { Description = "Principal id with repository-write authority in force.", Required = true };
        var from = new Option<string?>("--from") { Description = "Exact starting commit on the target's first-parent history, selected by the operator." };
        Options.Add(product);
        Options.Add(repository);
        Options.Add(by);
        Options.Add(from);
        SetAction(parsed => context.WithApi(parsed.GetValue(context.EstateOption)!, api =>
            ChangesOutput.Write(context, api.ChangesAudit(new ChangesAuditRequest(parsed.GetValue(product)!, parsed.GetValue(by)!)
            {
                Repository = parsed.GetValue(repository),
                From = parsed.GetValue(from),
            }), parsed.GetValue(context.JsonOption))));
    }
}
