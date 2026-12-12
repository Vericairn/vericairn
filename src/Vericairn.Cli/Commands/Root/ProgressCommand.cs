// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Records.Estate;
using Vericairn.Records.Types;

namespace Vericairn.Cli;

internal sealed class ProgressCommand : Command
{
    public ProgressCommand(CommandContext context)
        : base("progress", "Show the estate's recorded progress with latest local agent claims and worker observations labelled separately: where the estate stands, the work orders by state, each published release and what it contained, what comes next by release, the next eligible work and what waits on the operator. Required attention names only open obligations with exact references and inspection commands; ordinary after ordering is planning. --json includes complete attention references.")
    {
        var operations = new EstateViews(context);
        var release = new Option<string?>("--release") { Description = "Limit release-related progress to this exact release version." };
        var section = new Option<string[]>("--section")
        {
            Description = "Select work-orders, releases, eligible, operator or attention. Repeat to select several in JSON.",
            AllowMultipleArgumentsPerToken = false,
        };
        var format = new Option<string?>("--format") { Description = "Machine output: json, or csv with one section." };
        format.AcceptOnlyFromAmong("json", "csv");
        Options.Add(release);
        Options.Add(section);
        Options.Add(format);
        SetAction(result =>
        {
            string? version = result.GetValue(release);
            string[] sections = result.GetValue(section) ?? [];
            string? output = result.GetValue(format);
            bool json = result.GetValue(context.JsonOption);
            if (version is not null && !Patterns.SemanticVersion.IsMatch(version))
                return context.Fail("--release requires an exact semantic version, such as 0.9.7.");
            if (sections.FirstOrDefault(name => !ProgressExport.Sections.Contains(name, StringComparer.Ordinal)) is string unknown)
                return context.Fail($"Unknown progress section '{unknown}'. Choose {string.Join(", ", ProgressExport.Sections)}.");
            if (output == "csv" && (json || sections.Length != 1))
                return context.Fail("--format csv requires exactly one --section and cannot be combined with --json.");

            return operations.Progress(result.GetValue(context.EstateOption)!, json, context.Presentation.Read(result), version, sections, output);
        });
        Subcommands.Add(new ProgressTargetCommand(context));
        Subcommands.Add(new ProgressMetricsCommand(context));
    }
}
