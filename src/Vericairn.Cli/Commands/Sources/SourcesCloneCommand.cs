// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;

namespace Vericairn.Cli;

internal sealed class SourcesCloneCommand : Command
{
    public SourcesCloneCommand(CommandContext context)
        : base("clone", "Register this machine's clone of an adopted repository, so that living documents in it can be read at a commit, and install its pre-push guard; the path is machine configuration, never a record.")
    {
        var operations = new SourceOperations(context);
        var pathArgument = new Argument<string>("path") { Description = "Path of a git working tree on this machine; never recorded." };
        var resourceOption = new Option<string>("--resource") { Description = "Resource record id of the adopted repository.", Required = true };
        var boundaryOption = new Option<string?>("--boundary") { Description = "Operator-selected local directory that may contain the repository and its Git metadata. Defaults to the repository root." };
        var keepExisting = new Option<bool>("--keep-existing") { Description = "Run the verified saved copy of the current pre-push hook after the guard passes. The hook sees the saved copy's path as its name. Adapt hooks that depend on their own name or location." };
        Arguments.Add(pathArgument);
        Options.Add(boundaryOption);
        Options.Add(resourceOption);
        Options.Add(keepExisting);
        SetAction(parseResult => operations.SourcesClone(parseResult.GetValue(context.EstateOption)!, parseResult.GetValue(resourceOption)!, parseResult.GetValue(pathArgument)!, parseResult.GetValue(boundaryOption), parseResult.GetValue(keepExisting), parseResult.GetValue(context.JsonOption)));
    }
}
