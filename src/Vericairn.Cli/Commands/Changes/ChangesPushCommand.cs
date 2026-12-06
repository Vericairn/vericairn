// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class ChangesPushCommand : Command
{
    public ChangesPushCommand(CommandContext context)
        : base("push", "Record intent, scan exactly the commits, then push the pinned head and record its observed outcome.")
    {
        var productOption = new Option<string>("--product") { Description = "Current product record id declaring the checked repositories.", Required = true };
        var branchOption = new Option<string>("--branch") { Description = "The branch to push or open, in the declared repository.", Required = true };
        var repositoryOption = new Option<string?>("--repository") { Description = "Declaration key, required when the product declares multiple repositories." };
        var worktreeOption = new Option<string?>("--worktree") { Description = "Worktree of the registered clone with the branch checked out at this head." };
        var headOption = new Option<string>("--head") { Description = "Exact commit expected at the branch or pull request head.", Required = true };
        var byOption = new Option<string>("--by") { Description = "Principal id with repository-write authority in force.", Required = true };
        var reconciliationOption = new Option<string?>("--reconciliation") { Description = "How the previous known failure under this identity was settled; required for a retry." };
        worktreeOption.Validators.Add(result =>
        {
            string? path = result.GetValue(worktreeOption);
            if (path is null) return;
            try { Path.GetFullPath(path); }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                result.AddError("--worktree must be a valid filesystem path.");
            }
        });
        Options.Add(productOption);
        Options.Add(repositoryOption);
        Options.Add(worktreeOption);
        Options.Add(branchOption);
        Options.Add(headOption);
        Options.Add(byOption);
        Options.Add(reconciliationOption);
        SetAction(parseResult => context.WithApi(parseResult.GetValue(context.EstateOption)!, api =>
            ChangesOutput.Write(context, api.ChangesPush(new ChangesPushRequest(
                parseResult.GetValue(productOption)!, parseResult.GetValue(branchOption)!, parseResult.GetValue(headOption)!, parseResult.GetValue(byOption)!, parseResult.GetValue(reconciliationOption))
            {
                Repository = parseResult.GetValue(repositoryOption),
                Worktree = parseResult.GetValue(worktreeOption) is { } path ? Path.GetFullPath(path) : null,
            }),
                parseResult.GetValue(context.JsonOption))));
    }
}
