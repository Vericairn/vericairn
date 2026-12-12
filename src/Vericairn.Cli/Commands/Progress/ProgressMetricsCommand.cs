// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;

namespace Vericairn.Cli;

internal sealed class ProgressMetricsCommand : Command
{
    public ProgressMetricsCommand(CommandContext context)
        : base("metrics", "Write vericairn.metrics/1 from the local estate's records over an explicit UTC window.")
    {
        var from = new Option<string>("--from") { Required = true, Description = "Start time (inclusive), in UTC as YYYY-MM-DDTHH:MM:SSZ." };
        var to = new Option<string>("--to") { Required = true, Description = "End time (exclusive), in UTC as YYYY-MM-DDTHH:MM:SSZ." };
        Options.Add(from);
        Options.Add(to);

        SetAction(parsed =>
        {
            if (!ProgressMetrics.TryWindow(parsed.GetValue(from), parsed.GetValue(to), out DateTimeOffset start, out DateTimeOffset end))
                return context.Fail("--from and --to require UTC timestamps as YYYY-MM-DDTHH:MM:SSZ, with --from earlier than --to.");

            string root = parsed.GetValue(context.EstateOption)!;
            return context.WithPinnedRoot(root, () => context.WithFiles(root, model =>
            {
                context.Output.Write(CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(ProgressMetrics.Render(model, start, end))));
                return model.Findings.HasErrors ? CommandContext.HasErrors : CommandContext.Clean;
            }));
        });
    }
}
