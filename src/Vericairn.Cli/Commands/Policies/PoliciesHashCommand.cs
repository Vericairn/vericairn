// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;

namespace Vericairn.Cli;

internal sealed class PoliciesHashCommand : Command
{
    public PoliciesHashCommand(CommandContext context)
        : base("hash", "Print a prepared policy or duty body's definition hash. Without --retain, the command reads only the body and writes nothing.")
    {
        var body = new Option<string>("--body") { Description = "Prepared policy or duty body JSON file, or '-' for standard input.", Required = true };
        var retain = new Option<bool>("--retain") { Description = "Store the canonical definition, with basis omitted, in this estate's object store for rendered approval." };
        Options.Add(body);
        Options.Add(retain);
        var operations = new PolicyOperations(context);
        SetAction(p => operations.Hash(p.GetValue(context.EstateOption)!, p.GetValue(body)!, p.GetValue(context.JsonOption), p.GetValue(retain)));
    }
}
