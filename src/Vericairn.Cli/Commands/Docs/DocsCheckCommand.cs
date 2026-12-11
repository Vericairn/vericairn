// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;

namespace Vericairn.Cli;

internal sealed class DocsCheckCommand : Command
{
    public DocsCheckCommand(CommandContext context)
        : base("check", "Refuse a documentation set that lacks a document, or a heading for a command, an API operation or a record type its manifest lists, or that names a commit no remote-tracking branch or tag of its repository reaches (a frozen set of an earlier release is reported, not refused); every gap is listed at once.")
    {
        var directoryArgument = new Argument<string>("directory") { Description = "The documentation set to check." };
        var documentsOption = new Option<string?>("--documents") { Description = "The product's declaration of the documents every set holds (a JSON array of file names); the set's manifest is checked against it." };
        var alsoOption = new Option<string[]>("--also") { Description = "Another repository's clone, such as the estate's, whose remote-tracking branches and tags may reach a commit the set names in plain text; repeat for each." };
        Arguments.Add(directoryArgument);
        Options.Add(documentsOption);
        Options.Add(alsoOption);
        SetAction(parseResult => Docs.Check(context, parseResult.GetValue(directoryArgument)!, parseResult.GetValue(documentsOption), parseResult.GetValue(context.JsonOption),
            also: parseResult.GetValue(alsoOption)));
    }
}
