// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Types;
using Vericairn.Runtime.Release;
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
                WriteRecovery(context.Output, response, recovery, version, by, product);
        }

        if (response.Problem is { Code: "rejected" } || response is { Status: "known-failure", Problem.Code: "provider" })
            return HasErrors;
        return response.Problem is not null ? Failed : response.Ok ? Clean : HasErrors;
    }

    private static void WriteRecovery(TextWriter output, ReleaseResponse response, ReleaseRecovery recovery, string? version, string? by, string? product)
    {
        CommandContext.WriteRuntime(output, $"Held operation {recovery.StopOperation}. Dispatch evidence is {recovery.Evidence}.");
        if (recovery.Rendering is { ValueKind: JsonValueKind.Object } rendering)
        {
            output.WriteLine("Exact material for operator review");
            output.WriteLine(CutRenderingJson.Serialize(rendering, pretty: true));
        }

        string actor = Ulid.IsValid(by) ? by! : "<operator-id>";
        if (recovery.NextAction == "review" && response.Problem is null && recovery.Rendering is { ValueKind: JsonValueKind.Object }
            && Ulid.IsValid(recovery.Request) && ContentHash.IsValid(recovery.RequestHash))
        {
            output.WriteLine($"Review and approve with presence using vericairn --embedded operator done {recovery.Request} --expected {recovery.RequestHash} --by {actor}");
        }
        else if (recovery.NextAction == "resume" && Ulid.IsValid(recovery.StopOperation))
        {
            output.WriteLine($"Resume the approved release with vericairn release observe --version {version ?? "<version>"} --by {actor} --resume {recovery.StopOperation}");
        }
        else if (recovery.NextAction == "reconcile")
        {
            WriteReconciliation(output, response.Identity, version, by, product);
        }
    }

    private static void WriteReconciliation(TextWriter output, string identity, string? version, string? by, string? product)
    {
        const string guidance = "Use vericairn release observe --reconcile with the original provider and destination.";
        if (version is null || !Patterns.SemanticVersion.IsMatch(version) || version.Any(char.IsControl) || !Ulid.IsValid(by))
        {
            output.WriteLine(guidance);
            return;
        }

        // The signed identity uses a provider slug and ends in the selected version's tag. A destination can contain colons.
        string tag = ":" + ReleaseFlow.Tag(version);
        int separator = identity.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || identity.Length <= separator + 1 + tag.Length || !identity.EndsWith(tag, StringComparison.Ordinal)
            || !Patterns.Slug.IsMatch(identity[..separator]))
        {
            output.WriteLine(guidance);
            return;
        }

        string provider = identity[..separator];
        string destination = identity[(separator + 1)..^tag.Length];
        bool windows = OperatingSystem.IsWindows();
        bool encoded;
        // A leading slash can be a parser alias. Attach it to the option to bind it as the repository value.
        string repositoryOption = destination.StartsWith('/')
            ? OperatorShellCommand.QuoteOption("--repository", destination, windows, out encoded)
            : "--repository " + OperatorShellCommand.Quote(destination, windows, out encoded);
        if (encoded)
        {
            output.WriteLine(guidance);
            CommandContext.WriteRuntime(output, $"Provider {provider}. Destination {destination}.");
            return;
        }

        string productOption = Ulid.IsValid(product) ? $" --product {product}" : string.Empty;
        output.WriteLine($"Reconcile the original provider identity with vericairn release observe --version {version}{productOption} --by {by} --provider {provider} {repositoryOption} --reconcile");
    }
}
