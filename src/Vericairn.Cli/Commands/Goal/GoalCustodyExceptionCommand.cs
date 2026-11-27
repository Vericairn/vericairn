// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;

namespace Vericairn.Cli;

internal sealed class GoalCustodyExceptionCommand : Command
{
    public GoalCustodyExceptionCommand(CommandContext context)
        : base("custody-exception", "Record a sponsor's custody exception for a goal's current revision. The worker's custody guard still applies to every agent launch. Only the sponsor, or an operator for a goal an agent sponsors, may record the exception.")
    {
        var operations = new GoalOperations(context);
        var byOption = new Option<string>("--by") { Description = "Acting principal id (ULID).", Required = true };
        var goalArgument = new Argument<string>("goal") { Description = "Goal record id (any revision)." };
        var reasonOption = new Option<string>("--reason") { Description = "The reason for the exception record.", Required = true };
        var expiresOption = new Option<string>("--expires") { Description = "When the exception stops being in force, for example 2026-10-20T00:00:00Z.", Required = true };
        Arguments.Add(goalArgument);
        Options.Add(byOption);
        Options.Add(reasonOption);
        Options.Add(expiresOption);
        SetAction(parseResult => operations.GoalCustodyException(parseResult.GetValue(context.EstateOption)!, parseResult.GetValue(goalArgument)!, parseResult.GetValue(byOption)!, parseResult.GetValue(reasonOption)!, parseResult.GetValue(expiresOption)!, parseResult.GetValue(context.JsonOption)));
    }
}
