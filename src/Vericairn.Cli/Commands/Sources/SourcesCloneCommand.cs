// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;

namespace Vericairn.Cli;

internal sealed class SourcesCloneCommand : Command
{
    public SourcesCloneCommand(CommandContext context)
        : base("clone", "Register this machine's clone of an adopted repository so its living documents can be read at a commit. "
            + "Registration installs the pre-push guard and stores the path in machine configuration. On Unix installation refuses a shared Git checkout.")
    {
        var operations = new SourceOperations(context);
        var pathArgument = new Argument<string>("path") { Description = "Path of a git working tree on this machine; never recorded." };
        var resourceOption = new Option<string>("--resource") { Description = "Resource record id of the adopted repository.", Required = true };
        var boundaryOption = new Option<string?>("--boundary") { Description = "Operator-selected local directory that may contain the repository and its Git metadata. Defaults to the repository root." };
        var keepExisting = new Option<bool>("--keep-existing") { Description = ChangesGuardCommand.KeepExistingDescription };
        Arguments.Add(pathArgument);
        Options.Add(boundaryOption);
        Options.Add(resourceOption);
        Options.Add(keepExisting);
        SetAction(parseResult => operations.SourcesClone(parseResult.GetValue(context.EstateOption)!, parseResult.GetValue(resourceOption)!, parseResult.GetValue(pathArgument)!, parseResult.GetValue(boundaryOption), parseResult.GetValue(keepExisting), parseResult.GetValue(context.JsonOption)));
    }
}
