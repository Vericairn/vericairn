// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class OperatorUnfinishedCommand : Command
{
    public OperatorUnfinishedCommand(CommandContext context)
        : base("unfinished", "Show this clone's unfinished operator action and what finishing it needs. With --finish, recover the audit of a recorded merge and finish the action once its target checks pass. With --cancel, record why you are stopping the action, clear its unfinished mark, and retain its prior effects.")
    {
        var finish = new Option<bool>("--finish") { Description = "Finish the action from its records; requires --by." };
        var cancel = new Option<string?>("--cancel") { Description = "Reason to cancel or abandon the action. Requires --expected and --by." };
        var expected = new Option<string?>("--expected") { Description = "Exact action identity shown by operator unfinished. Required with --cancel." };
        var by = new Option<string?>("--by") { Description = "Operator principal acting on their own admitted device. Required with --finish or --cancel." };
        var wait = new Option<int>("--wait-seconds") { Description = "With --finish, the maximum wait for pending target checks, from 0 to 240 seconds; 0 observes once.", DefaultValueFactory = _ => 120 };
        Options.Add(finish);
        Options.Add(cancel);
        Options.Add(expected);
        Options.Add(by);
        Options.Add(wait);
        SetAction(parse =>
        {
            bool finishing = parse.GetValue(finish);
            string? reason = parse.GetValue(cancel);
            string? expectedAction = parse.GetValue(expected);
            string? principal = parse.GetValue(by);
            if (reason is not null)
            {
                if (finishing) return context.Fail("Choose one of --finish or --cancel.");
                if (string.IsNullOrWhiteSpace(reason)) return context.Fail("--cancel requires a reason.");
                if (string.IsNullOrWhiteSpace(expectedAction)) return context.Fail("--cancel requires --expected <action-identity>.");
                if (string.IsNullOrWhiteSpace(principal)) return context.Fail("--cancel requires --by <operator>.");
                if (parse.GetResult(wait) is { Implicit: false }) return context.Fail("Use --wait-seconds with --finish.");
            }
            else
            {
                if (expectedAction is not null) return context.Fail("Use --expected with --cancel.");
                if (finishing && string.IsNullOrWhiteSpace(principal)) return context.Fail("--finish requires --by <operator>.");
                if (!finishing && principal is not null) return context.Fail("Use --by with --finish or --cancel.");
            }
            return context.WithApi(parse.GetValue(context.EstateOption)!, api =>
            {
                bool json = parse.GetValue(context.JsonOption);
                if (!finishing && reason is null)
                {
                    OperatorUnfinishedResponse unfinished = api.OperatorUnfinished();
                    if (json) context.Output.WriteLine(JsonSerializer.Serialize(unfinished, ProtocolJson.Options));
                    else Show(context.Output, unfinished);
                    if (unfinished.Problem is not null && !json) CommandContext.WriteRuntime(context.Error, unfinished.Problem.Message);
                    return unfinished.Problem is null ? CommandContext.Clean : CommandContext.HasErrors;
                }
                OperatorRecordResponse response;
                bool transportFailed = false;
                try
                {
                    response = reason is null
                        ? api.OperatorFinish(new(principal!, parse.GetValue(wait)))
                        : api.OperatorAbandon(new(principal!, expectedAction!, reason));
                }
                // A definite refusal had no effect to wait for; the client boundary reports it.
                catch (Exception exception) when (exception is OperationCanceledException or TimeoutException or HttpRequestException && exception is not ClientRefusedException)
                {
                    transportFailed = true;
                    response = reason is null
                        ? new("operator-record", "stopped", "The client stopped waiting; the runtime may still be settling its current recorded observation.", false,
                            "Wait for that observation to settle, then run vericairn operator unfinished again.")
                        : new(expectedAction!, "stopped", "The client stopped waiting before it received the cancellation outcome.", false,
                            "Run vericairn operator unfinished to check this clone's current state.");
                }
                if (json) context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
                else
                {
                    // From 0.9.4 (CODE-80) a problem the runtime reports is shown as its own words, marked and escaped.
                    bool runtimeText = !transportFailed && (reason is not null || !response.Ok);
                    if (runtimeText) CommandContext.WriteRuntime(context.Output, response.Message);
                    else context.Output.WriteLine(response.Message);
                    if (response.Record is RecordWritten record) context.Output.WriteLine($"Record: {record.Id} at {record.Hash}");
                    if (response.Change?.PullRequest is string pull) context.Output.WriteLine("Pull request: " + pull);
                    if (response.Change?.Audit is RecordWritten audit) context.Output.WriteLine($"Target audit: {audit.Id} at {audit.Hash}");
                    if (response.Change?.AuditAsk is RecordWritten ask) context.Output.WriteLine($"Target audit ask: {ask.Id} at {ask.Hash}");
                    context.ReportRuntimeFindings(response.Problem);
                    if (runtimeText) CommandContext.WriteRuntime(context.Output, response.NextStep);
                    else context.Output.WriteLine(response.NextStep);
                }
                return transportFailed ? CommandContext.Failed : response.Ok ? CommandContext.Clean : CommandContext.HasErrors;
            });
        });
    }

    private static void Show(TextWriter output, OperatorUnfinishedResponse response)
    {
        if (response.Action is not OperatorUnfinishedAction action)
        {
            if (response.Problem is null) output.WriteLine("This clone has no unfinished operator action.");
            return;
        }
        output.WriteLine("Unfinished: " + action.Summary + ".");
        output.WriteLine("Action identity: " + action.Identity);
        output.WriteLine(action.Record is RecordWritten record ? $"Record: {record.Id} at {record.Hash}" : $"Record: {action.RecordId}, not in this clone");
        output.WriteLine($"Branch: {action.Branch}; head: {action.Head ?? "not committed"}");
        if (action.PullRequest is string pull) output.WriteLine("Pull request: " + pull);
        if (action.Merge is RecordWritten merge)
            output.WriteLine($"Merge: operation {merge.Id}" + (action.MergeCommit is null ? string.Empty : $" at {action.MergeCommit}")
                + $"; target checks: {action.CheckStatus ?? "not yet observed"}" + (action.TargetObservation is RecordWritten target ? $" (observation {target.Id})" : string.Empty));
        output.WriteLine("Stage: " + action.Stage + (action.Finishable ? "; its records can finish it." : "; its records alone cannot finish it."));
        output.WriteLine(action.NextStep);
    }
}
