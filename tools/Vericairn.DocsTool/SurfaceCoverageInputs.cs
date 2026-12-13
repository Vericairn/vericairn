// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Mcp;
using Vericairn.Protocol;

namespace Vericairn.DocsTool;

internal static partial class ReferenceSet
{
    public static void PrintSurfaceCoverageInputs()
    {
        using JsonDocument api = JsonDocument.Parse(OpenApiDocument.Json);
        var inputs = new
        {
            version = ReleaseVersion,
            commit = Commit,
            operations = Operations(api.RootElement),
            cliCommands = Walk(CliApp.Build(), string.Empty).Select(command => command.Path).Order(StringComparer.Ordinal),
            mcpTools = ToolRegistry.Definitions().Select(tool => tool!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal),
        };
        Console.WriteLine(JsonSerializer.Serialize(inputs, Indented));
    }
}
