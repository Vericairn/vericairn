// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;

namespace Vericairn.Cli;

internal sealed class RuntimeInstallCommand : Command
{
    public RuntimeInstallCommand(CommandContext context, Func<string, bool, bool, int>? install = null)
        : base("install", "Install the daemon as a per-user login service and wait for it to serve. Stop any runtime already serving this estate and home first.")
    {
        var operations = new DaemonLifecycle(context);
        install ??= (root, planOnly, json) => operations.RuntimeInstall(root, planOnly, json);
        var planOption = new Option<bool>("--plan") { Description = "Show the unit and the commands without installing anything." };
        Options.Add(planOption);
        SetAction(parseResult => install(parseResult.GetValue(context.EstateOption)!, parseResult.GetValue(planOption), parseResult.GetValue(context.JsonOption)));
    }
}
