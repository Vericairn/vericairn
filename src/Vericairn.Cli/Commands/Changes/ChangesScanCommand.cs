// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class ChangesScanCommand : Command
{
    public ChangesScanCommand(CommandContext context)
        : base("scan", "Scan everything reachable from every advertised remote ref and record the result. "
            + "A repository becomes public in the records only after a passing scan. One that is already public needs one completed scan before its first push, whatever it finds.")
    {
        var history = new Option<bool>("--history") { Description = "Scan all advertised history, including each distinct file or folder name, commit headers and messages, tag text, and ref names.", Required = true };
        history.Validators.Add(result =>
        {
            if (!result.GetValue(history)) result.AddError("Specify --history to scan the remote's advertised history.");
        });
        var product = new Option<string?>("--product") { Description = "Current product record ID when selecting a declaration key." };
        var repository = new Option<string?>("--repository") { Description = "Repository resource ID, or declaration key when --product is supplied. A resource that holds only a root commit needs its HTTPS address or GitHub name first." };
        var by = new Option<string>("--by") { Description = "Principal id with repository-write authority in force.", Required = true };
        Options.Add(history);
        Options.Add(product);
        Options.Add(repository);
        Options.Add(by);
        Validators.Add(result =>
        {
            if (result.GetValue(product) is null && result.GetValue(repository) is null)
                result.AddError("Specify a repository resource ID with --repository or select a declared repository with --product.");
        });
        SetAction(parsed => context.WithApi(parsed.GetValue(context.EstateOption)!, api =>
            ChangesOutput.Write(context, api.ChangesScan(new ChangesScanRequest(parsed.GetValue(product), parsed.GetValue(by)!,
                parsed.GetValue(repository))), parsed.GetValue(context.JsonOption))));
    }
}
