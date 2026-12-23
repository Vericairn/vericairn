// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class ChangesObserveCommand : Command
{
    public ChangesObserveCommand(CommandContext context)
        : base("observe", "Observe the original change, cancel a held intent, or resume an eligible opening or merge. Use the audit observation ID to recover its operator ask. Observing a complete push can set the checked-push commit status on the host.")
    {
        var operationOption = new Option<string>("--operation") { Description = "Recorded push, opening, merge or audit operation ID to observe under its original pins.", Required = true };
        var byOption = new Option<string>("--by") { Description = "Principal id with repository-write authority in force.", Required = true };
        var cancelOption = new Option<string>("--cancel") { Description = "Operator's explicit reconciliation that the original intent had no effect; cancels only the recorded intent." };
        var resumeOption = new Option<bool>("--resume") { Description = "Resume an eligible stopped opening or merge after rendered, presence-signed operator approval. Standalone pushes stay held." };
        Options.Add(operationOption);
        Options.Add(byOption);
        Options.Add(cancelOption);
        Options.Add(resumeOption);
        SetAction(parseResult => context.WithApi(parseResult.GetValue(context.EstateOption)!, api =>
            ChangesOutput.Write(context, api.ChangesObserve(new ChangesObserveRequest(
                parseResult.GetValue(operationOption)!, parseResult.GetValue(byOption)!, parseResult.GetValue(cancelOption))
                { Resume = parseResult.GetValue(resumeOption) }),
                parseResult.GetValue(context.JsonOption))));
    }
}
