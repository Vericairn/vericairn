// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal static class ReleaseOutput
{
    /// <summary>Prints a release operation's outcome exactly as the runtime reported it: a problem fails, a rejected record lists its findings, and the exit code says whether the request advanced.</summary>
    public static int Write(CommandContext context, ReleaseResponse response, bool json, string? version = null, string? by = null, string? product = null)
    {
        // From 0.9.4 (CODE-80) the runtime's problem, and each finding it names, are shown as its own words, marked and escaped.
        if (response.Problem is not null) CommandContext.WriteRuntime(context.Error, response.Message);
        if (json)
        {
            context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
        }
        else
        {
            if (response.Check is { } check)
            {
                context.Output.WriteLine($"Checked commit: {check.Commit ?? "unavailable"}; product hash: {check.Expected ?? "unavailable"}");
                context.Output.WriteLine($"Client build: {check.ClientBuild ?? "unavailable"}; runtime build: {check.RuntimeBuild}");
                context.Output.WriteLine($"Retained basis would be {check.BasisBytes} bytes; nothing retained.");
            }
            if (response.Checkpoint?.Written is not null) context.ReportCheckpoint(response.Checkpoint);
            foreach (RecordWritten? written in new[] { response.Operation, response.Candidate, response.Release })
            {
                if (written is not null)
                {
                    context.Output.WriteLine($"{written.Path}  {written.Id}  {written.Hash}");
                }
            }

            if (response.Problem is null) context.Output.WriteLine(response.Message);
            if (response.Problem is { } problem)
                foreach (FindingDto finding in problem.Findings)
                    CommandContext.WriteRuntime(context.Output, $"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}");
            if (response.Policies is { } policies) context.Output.Write(policies.Text);
            if (response.Recovery is { } recovery)
                WriteRecovery(context.Output, recovery, version, by, product);
        }

        return response.Problem is { Code: "rejected" } ? HasErrors : response.Problem is not null ? Failed : response.Ok ? Clean : HasErrors;
    }

    private static void WriteRecovery(TextWriter output, ReleaseRecovery recovery, string? version, string? by, string? product)
    {
        CommandContext.WriteRuntime(output, $"Held operation {recovery.StopOperation}. Dispatch evidence is {recovery.Evidence}.");
        if (recovery.Rendering is { ValueKind: JsonValueKind.Object } rendering)
        {
            output.WriteLine("Exact material for operator review");
            output.WriteLine(CutRenderingJson.Serialize(rendering, pretty: true));
        }

        string actor = Ulid.IsValid(by) ? by! : "<operator-id>";
        string selection = $"--version {version ?? "<version>"} --product {(Ulid.IsValid(product) ? product : "<product-id>")} --by {actor}";
        if (recovery.NextAction == "review" && Ulid.IsValid(recovery.Request) && ContentHash.IsValid(recovery.RequestHash))
        {
            output.WriteLine($"Review and approve with presence using vericairn --embedded operator done {recovery.Request} --expected {recovery.RequestHash} --by {actor}");
        }
        else if (recovery.NextAction == "resume" && Ulid.IsValid(recovery.StopOperation))
        {
            output.WriteLine($"Resume the approved release with vericairn release observe --version {version ?? "<version>"} --by {actor} --resume {recovery.StopOperation}");
        }
        else if (recovery.NextAction == "reconcile")
        {
            output.WriteLine($"Reconcile the original provider identity with vericairn release observe {selection} --reconcile");
        }
    }
}
