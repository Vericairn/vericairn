// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class OperatorCloseCommand : Command
{
    public OperatorCloseCommand(CommandContext context)
        : base("close", "List finished, reviewed and unaccepted steps with their exact results, reviews and exit questions, and apart from them each step held back with the review or state that holds it. Select some or all to sign their acceptances in one validated action on the operator's admitted device, such as operator close --select FIX-12 --by <operator-id>. Changed evidence refuses the whole selection, and every refusal prints the command that would work. Not exposed through MCP.")
    {
        var select = new Option<string[]>("--select") { Description = "Work-order key to close, or operator act's close:<key>; repeat to select more than one.", AllowMultipleArgumentsPerToken = true };
        var all = new Option<bool>("--all") { Description = "Close every displayed candidate; refuses if the complete membership changes." };
        var by = new Option<string?>("--by") { Description = "Operator principal acting on their own admitted device; required with a selection." };
        var from = new Option<string?>("--from") { Description = "Saved operator close --json listing, or '-' for standard input. Reuses its exact evidence pins." };
        Options.Add(select);
        Options.Add(all);
        Options.Add(by);
        Options.Add(from);
        SetAction(parse =>
        {
            // From 0.9.6 (FIX-202): operator act's close:<key> names the same step, and a key may be written in any case.
            string[] keys = [.. (parse.GetValue(select) ?? []).Select(OperatorCommandLines.StepKey)];
            bool every = parse.GetValue(all);
            bool closing = every || keys.Length > 0;
            string? actor = string.IsNullOrWhiteSpace(parse.GetValue(by)) ? null : parse.GetValue(by);
            // The command as asked, which each refusal corrects into the command that would work (FIX-202).
            var asked = new OperatorCloseLine(OperatorCommandLines.Prefix(parse, context), actor, every, keys, parse.GetValue(from), parse.GetValue(context.JsonOption));
            int Refuse(string message, string? operatorId = null) => context.Fail(message + OperatorCommandLines.Run(asked.Corrections(operatorId)));
            if (every && keys.Length > 0) return Refuse("Use either --select or --all.");
            if (keys.Distinct(StringComparer.Ordinal).Count() != keys.Length) return Refuse("Select each work-order key once.");
            if (!closing && parse.GetValue(from) is not null) return Refuse("Use --from with --select or --all.");
            bool needsOperator = closing && actor is null;
            return context.WithApi(parse.GetValue(context.EstateOption)!, api =>
            {
                // Without --by the refusal names the root operator, read from the estate (FIX-202).
                if (needsOperator)
                {
                    OperatorActListResponse root = api.OperatorActItems();
                    return Refuse("A selection requires --by <operator>, the operator acting on their own admitted device.", root.Ok ? root.By : null);
                }

                if (parse.GetValue(from) is string saved)
                    return context.WithBody(saved, json => Run(json.Deserialize<OperatorCloseCandidatesResponse>(ProtocolJson.Options)
                        ?? throw new JsonException("Supply a saved operator close listing.")));
                return Run(api.OperatorCloseCandidates());

                int Run(OperatorCloseCandidatesResponse candidates)
                {
                    if (!closing)
                    {
                        if (parse.GetValue(context.JsonOption)) WriteJson(candidates);
                        else
                        {
                            Show(context.Output, candidates.Items);
                            // From 0.9.6 (FIX-202): the steps not offered, each with what holds it, and the exact command that closes a listed one.
                            OperatorCommandLines.ShowHeld(context.Output, candidates.Held, "Held");
                            if (candidates.Ok && candidates.Items is { Count: > 0 })
                                context.Output.WriteLine("Close: " + (asked with { Select = [candidates.Items[0].Key], By = OperatorCommandLines.Operator, Json = false }));
                        }

                        if (candidates.Problem is not null) context.Error.WriteLine(candidates.Problem.Message);
                        return candidates.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                    }
                    if (!candidates.Ok) return Refused(candidates.Problem!, true);
                    if (candidates.Items is null || candidates.Items.Any(i => i is null || i.WorkOrder is null || i.Result is null || i.Reviews is null || i.Reviews.Any(r => r is null))
                        || candidates.Items.Select(i => i.Key).Distinct(StringComparer.Ordinal).Count() != candidates.Items.Count)
                        return context.Fail("Supply an intact operator close --json listing." + OperatorCommandLines.Run([asked.Rebind()]));
                    if (keys.Where(key => !candidates.Items.Any(i => i.Key == key)).ToArray() is { Length: > 0 } unknown)
                    {
                        // From 0.9.6 (FIX-202): each selected key that is not offered, held with what holds it, the keys that are, and the
                        // command with the keys that are ready.
                        string? Like(string key) => candidates.Items.Where(i => string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase)).Select(i => i.Key).FirstOrDefault();
                        OperatorCloseLine remaining = asked with { Select = [.. keys.Select(k => candidates.Items.Any(i => i.Key == k) ? k : Like(k)).OfType<string>()] };
                        if (!remaining.Closing) remaining = remaining with { From = null };
                        return Refused(new("refused", OperatorCommandLines.NotReady(unknown, candidates.Held, h => h.Key ?? h.Id, Like,
                                "is not a finished, reviewed and unaccepted step: no current work order has that key, it has no result yet, or its result is accepted.")
                            + (candidates.Items.Count == 0 ? "No step is ready to close." : "Ready to close: " + string.Join(", ", candidates.Items.Select(i => i.Key)) + ".")
                            + " Nothing was written." + OperatorCommandLines.Run(remaining.Corrections(actor)), []));
                    }

                    OperatorCloseItem[] chosen = [.. candidates.Items.Where(i => every || keys.Contains(i.Key, StringComparer.Ordinal))];
                    if (parse.GetValue(from) is not null)
                    {
                        OperatorCloseCandidatesResponse current = api.OperatorCloseCandidates();
                        if (!current.Ok) return Refused(current.Problem!, true);
                        // A saved file supplies pins, not trusted prose. Verify the displayed descriptions as well.
                        foreach (OperatorCloseItem item in chosen)
                        {
                            OperatorCloseItem? actual = current.Items.SingleOrDefault(i => i.Key == item.Key);
                            if (actual is null || JsonSerializer.Serialize(item, ProtocolJson.Options) != JsonSerializer.Serialize(actual, ProtocolJson.Options))
                                return Refused(new("conflict", "The saved selection differs from the current evidence. Read operator close again; nothing was written."
                                    + OperatorCommandLines.Run([asked.Rebind()]), []));
                        }
                    }
                    // Keep machine output one JSON response; the evidence is still shown before signing on standard error.
                    TextWriter display = parse.GetValue(context.JsonOption) ? context.Error : context.Output;
                    // A device that needs its owner's presence asks once per acceptance, or from 0.9.4 once per list of up to 16 under a presence
                    // session; the runtime announces and counts those checks, and the presence display shows them.
                    Show(display, chosen);
                    display.Flush();
                    OperatorCloseResponse response = api.OperatorClose(new(actor!, [.. chosen.Select(i => i.ToSelection())], every));
                    if (parse.GetValue(context.JsonOption)) WriteJson(response);
                    else
                    {
                        foreach (RecordWritten receipt in response.Written) context.Output.WriteLine($"Accepted: {receipt.Id} at {receipt.Hash}");
                        // From 0.9.4 (CODE-80) the runtime's problem is shown as its own words, marked and escaped.
                        if (response.Problem is not null) CommandContext.WriteRuntime(context.Error, response.Problem.Message);
                    }
                    // From 0.9.6 (FIX-202): a step that changed since the listing was read is read again; the refusal says exactly how.
                    if (response.Problem?.Code == "conflict" && response.Written.Count == 0)
                        context.Error.WriteLine(OperatorCommandLines.Run([asked.Rebind()]).TrimStart('\n'));
                    return response.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                }

                int Refused(Problem problem, bool fromRuntime = false)
                {
                    if (parse.GetValue(context.JsonOption)) WriteJson(new OperatorCloseResponse([], problem));
                    else if (fromRuntime) CommandContext.WriteRuntime(context.Error, problem.Message);
                    else context.Error.WriteLine(problem.Message);
                    return CommandContext.HasErrors;
                }

                void WriteJson<T>(T response) => context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
            }, readOnly: !closing || needsOperator);
        });
    }

    private static void Show(TextWriter output, IReadOnlyList<OperatorCloseItem> items)
    {
        if (items.Count == 0) output.WriteLine("No finished, reviewed and unaccepted steps.");
        foreach (OperatorCloseItem item in items)
        {
            output.WriteLine($"{item.Key}  work order {item.WorkOrder.Id} at {item.WorkOrder.Hash}");
            output.WriteLine($"  Exit question: {item.ExitQuestion}");
            output.WriteLine($"  Result {item.Result.Id} at {item.Result.Hash}: {item.Outcome}");
            output.WriteLine($"    {item.Summary}");
            foreach (OperatorCloseReview review in item.Reviews)
            {
                output.WriteLine($"  Passing review {review.Id} at {review.Hash}: {review.Independence}");
                output.WriteLine($"    {review.Summary}");
            }
        }
    }
}
