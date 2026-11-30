// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using static Vericairn.Cli.Tests.ExampleJourneyRunner;

namespace Vericairn.Cli.Tests;

internal sealed class TallyReleaseUpgrade : IExampleJourneySurface
{
    public string Name => "tally-release-upgrade";

    public CliHarness.Outcome Run(ExampleCommand command, Func<ExampleCommand, CliHarness.Outcome> invoke) => command.Arguments switch
    {
        ["release-inputs"] => new(0, JsonSerializer.Serialize(new
        {
            previousVersion = Input("PREVIOUS_VERSION"),
            candidateVersion = Input("CANDIDATE_VERSION"),
            candidateInputs = Input("CANDIDATE_INPUTS"),
        }), ""),
        ["estate", "init", ..] when UsesPreviousRelease(command) => invoke(command with
        {
            Arguments = [.. WithoutOption(command.Arguments, "--commit"), "--release", "--from", Input("PREVIOUS_INPUTS")],
        }),
        // A people-only flow can be proposed under the previous release, which predates typed flow paths.
        ["goal", "propose", ..] when UsesPreviousRelease(command) => invoke(command with
        {
            Arguments = WithoutOption(command.Arguments, "--flow-path"),
        }),
        // Repository-bound assignments arrived in 0.9.4. The older people route uses the same typed brief.
        ["work", "assign", ..] when UsesPreviousRelease(command) && Input("PREVIOUS_VERSION") == "0.9.3" => invoke(command with
        {
            Arguments = WithoutOption(command.Arguments, "--repository"),
        }),
        ["estate", "init", ..] or ["goal", "propose", ..] or ["work", "assign", ..] => invoke(command),
        _ => throw new InvalidDataException("Unknown tally release upgrade fixture action."),
    };

    private static bool UsesPreviousRelease(ExampleCommand command)
    {
        if (command.Variant != "people" || command.Executable is null) return false;
        if (command.Executable != Input("PREVIOUS_BINARY"))
            throw new InvalidDataException("The tally release must start with the previous release's command line.");
        return true;
    }

    private static string[] WithoutOption(string[] arguments, string option)
    {
        int index = Array.IndexOf(arguments, option);
        if (index < 0 || index == arguments.Length - 1)
            throw new InvalidDataException($"The tally release fixture must supply {option} and its value.");
        return [.. arguments[..index], .. arguments[(index + 2)..]];
    }

    private static string Input(string name) => Environment.GetEnvironmentVariable("VERICAIRN_EXAMPLES_" + name) is { Length: > 0 } value
        ? value : throw new InvalidDataException($"The tally release upgrade needs VERICAIRN_EXAMPLES_{name} from the archive smoke.");
}
