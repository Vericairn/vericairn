// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Cli;

internal sealed class OperatorCloseCommand : Command
{
    public OperatorCloseCommand(CommandContext context)
        : base("close", "List finished, reviewed and unaccepted steps with their exact results, reviews and exit questions, and apart from them each step held back with the review or state that holds it. Select some or all to sign their acceptances in one validated action on the operator's admitted device, such as operator close --select FIX-12 --by <operator-id>. Changed evidence refuses the whole selection, and a refusal prints a corrected command or asks for the inputs needed to retry. Not exposed through MCP.")
    {
        var select = new Option<string[]>("--select") { Description = "Work-order key to close, or operator act's close:<key>; repeat to select more than one.", AllowMultipleArgumentsPerToken = true };
        var all = new Option<bool>("--all") { Description = "Close every displayed candidate; refuses if the complete membership changes." };
        var by = new Option<string?>("--by") { Description = "Operator principal acting on their own admitted device; required with a selection." };
        var from = new Option<string?>("--from") { Description = "Saved operator close --json listing, or '-' for standard input. Reuses its exact evidence pins." };
        Options.Add(select);
        Options.Add(all);
        Options.Add(by);
        Options.Add(from);
        var output = OperatorShellCommand.OutputOption();
        Options.Add(output);
        var encoding = OperatorShellCommand.AddEncodingOption(this, context.EstateOption, select, by, from, output);
        SetAction(parse =>
        {
            bool encoded = parse.GetValue(encoding);
            string? Decode(string? value) => OperatorShellCommand.Decode(value, encoded);
            // From 0.9.7 (FIX-202): operator act's close:<key> names the same step, and a key may be written in any case.
            string[] typed = [.. (parse.GetValue(select) ?? []).Select(value => Decode(value)!)];
            string[] keys = [.. typed.Select(OperatorCommandLines.StepKey)];
            bool every = parse.GetValue(all);
            bool closing = every || keys.Length > 0;
            string? actor = Decode(parse.GetValue(by));
            if (string.IsNullOrWhiteSpace(actor)) actor = null;
            string estate = Decode(parse.GetValue(context.EstateOption))!;
            string? saved = Decode(parse.GetValue(from));
            string? destination = Decode(parse.GetValue(output));
            bool json = parse.GetValue(context.JsonOption) || destination is not null;
            // The command as asked, which each refusal corrects into the commands that would work (FIX-202).
            var asked = new OperatorCloseLine(parse.GetResult(context.EstateOption) is { Implicit: false } ? estate : null,
                actor, every, keys, saved, json);
            string? refusal = every && keys.Length > 0 ? "Use either --select or --all."
                : keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ? "Select each work-order key once."
                : destination is not null && closing ? "Use --out to save a listing before choosing steps."
                : !closing && saved is not null ? "Use --from with --select or --all."
                : closing && actor is null ? "A selection requires --by <operator>, the operator acting on their own admitted device."
                : null;
            if (refusal is not null)
            {
                // From 0.9.7 (FIX-202): the refusal with the commands that would work, read from the estate so that they name the real operator
                // and only keys that are ready; where the estate cannot be read, the refusal alone.
                // Outside an estate, the refusal is the one error printed (FIX-202, round 2).
                if (!CommandContext.IsEstate(estate)) return context.Fail(refusal);
                bool shown = false;
                int code = context.WithApi(estate, api =>
                {
                    shown = true;
                    string hint = destination is not null && closing
                        ? " Read the saved listing, then repeat your choice using --from." + ReadOnlyListing(api, destination)
                        : Commands(api);
                    return context.Fail(refusal + hint);
                }, readOnly: true);
                return shown ? code : context.Fail(refusal);
            }

            return saved is null ? Execute(null)
                : OperatorCommandLines.WithListing<OperatorCloseCandidatesResponse>(context, estate, saved,
                    api => ReadOnlyListing(api, OperatorCommandLines.NewListingFile("closing.json")), Execute);

            int Execute(OperatorCloseCandidatesResponse? input) => context.WithApi(estate, api =>
            {
                return Run(input ?? api.OperatorCloseCandidates());

                int Run(OperatorCloseCandidatesResponse candidates)
                {
                    if (!closing)
                    {
                        if (destination is not null && candidates.Ok) return OperatorShellCommand.SaveListing(context, destination, candidates);
                        if (json) WriteJson(candidates);
                        else
                        {
                            Show(context.Output, candidates.Items);
                            // From 0.9.7 (FIX-202): the steps not offered, each with what holds it, and the exact command that closes a listed one,
                            // as the root operator, whose listing operator act shows without --by.
                            OperatorCommandLines.ShowHeld(context.Output, candidates.Held, "Held");
                            if (candidates.Ok && candidates.Items is { Count: > 0 } && Operator(api) is string root)
                            {
                                string example = (asked with { Select = [candidates.Items[0].Key], By = root, Json = false }).ToString();
                                context.Output.WriteLine(OperatorShellCommand.Fits(example) ? "Close: " + example
                                    : OperatorCommandLines.Run([example]).TrimStart('\n'));
                            }
                        }

                        if (candidates.Problem is not null) context.Error.WriteLine(candidates.Problem.Message);
                        return candidates.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                    }
                    if (!candidates.Ok) return Refused(candidates.Problem!, true);
                    if (candidates.Items is null || candidates.Items.Any(i => i is null || i.WorkOrder is null || i.Result is null || i.Reviews is null || i.Reviews.Any(r => r is null))
                        || candidates.Items.Select(i => i.Key).Distinct(StringComparer.Ordinal).Count() != candidates.Items.Count)
                        return context.Fail("Supply an intact operator close --json listing." + Rebind(api));
                    if (keys.Where(key => !candidates.Items.Any(i => i.Key == key)).ToArray() is { Length: > 0 } unknown)
                    {
                        // From 0.9.7 (FIX-202): each selected key that is not offered, held with what holds it, the keys that are, and the
                        // command with the keys that are ready, all from the runtime's own listing, never a saved file.
                        OperatorCloseCandidatesResponse live = saved is null ? candidates : api.OperatorCloseCandidates();
                        IReadOnlyList<OperatorCloseItem> ready = live.Ok ? live.Items : [];
                        var text = new System.Text.StringBuilder();
                        foreach (string key in unknown)
                        {
                            string name = typed[Array.IndexOf(keys, key)];
                            OperatorHeldItem? held = (live.Ok ? live.Held ?? [] : []).FirstOrDefault(h => h.Key == key);
                            text.Append(held is not null ? OperatorCommandLines.Holding(name, held)
                                : $"{OperatorCommandLines.Plain(name)} is not a finished, reviewed and unaccepted step: no current work order has that key, it has no result yet, or its result is accepted.").Append('\n');
                        }

                        text.Append(ready.Count == 0 ? "No step is ready to close." : "Ready to close: " + string.Join(", ", ready.Select(i => OperatorCommandLines.Plain(i.Key))) + ".");
                        return Refused(new("refused", text + " Nothing was written." + Commands(api), []));
                    }

                    OperatorCloseItem[] chosen = [.. candidates.Items.Where(i => every || keys.Contains(i.Key, StringComparer.Ordinal))];
                    if (saved is not null)
                    {
                        OperatorCloseCandidatesResponse current = api.OperatorCloseCandidates();
                        if (!current.Ok) return Refused(current.Problem!, true);
                        // A saved file supplies pins, not trusted prose. Verify the displayed descriptions as well.
                        foreach (OperatorCloseItem item in chosen)
                        {
                            OperatorCloseItem? actual = current.Items.SingleOrDefault(i => i.Key == item.Key);
                            if (actual is null || JsonSerializer.Serialize(item, ProtocolJson.Options) != JsonSerializer.Serialize(actual, ProtocolJson.Options))
                                return Refused(new("conflict", "The saved selection differs from the current evidence. Read operator close again; nothing was written."
                                    + Rebind(api), []));
                        }
                    }
                    // Keep machine output one JSON response; the evidence is still shown before signing on standard error.
                    TextWriter display = json ? context.Error : context.Output;
                    // A device that needs its owner's presence asks once per acceptance, or from 0.9.4 once per list of up to 16 under a presence
                    // session; the runtime announces and counts those checks, and the presence display shows them.
                    Show(display, chosen);
                    display.Flush();
                    OperatorCloseResponse response = api.OperatorClose(new(actor!, [.. chosen.Select(i => i.ToSelection())], every));
                    if (json) WriteJson(response);
                    else
                    {
                        foreach (RecordWritten receipt in response.Written) context.Output.WriteLine($"Accepted: {receipt.Id} at {receipt.Hash}");
                        // From 0.9.4 (CODE-80) the runtime's problem is shown as its own words, marked and escaped.
                        if (response.Problem is not null) CommandContext.WriteRuntime(context.Error, response.Problem.Message);
                    }
                    // From 0.9.7 (FIX-202): a step that changed since the listing was read is read again; the refusal says exactly how.
                    if (response.Written.Count == 0 && response.Problem?.Code == "conflict")
                        context.Error.WriteLine(Rebind(api).TrimStart('\n'));
                    if (response.Written.Count == 0 && response.Problem?.Code == "denied" && Operator(api) is null)
                        context.Error.WriteLine(ChooseOperator(api).TrimStart('\n'));
                    return response.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                }

                int Refused(Problem problem, bool fromRuntime = false)
                {
                    if (json) WriteJson(new OperatorCloseResponse([], problem));
                    else if (fromRuntime) CommandContext.WriteRuntime(context.Error, problem.Message);
                    else context.Error.WriteLine(problem.Message);
                    return CommandContext.HasErrors;
                }

                void WriteJson<T>(T response) => context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
            }, readOnly: !closing);

            // Use the live operator listing to verify --by, or to find the root operator when none was supplied.
            string? Operator(IEstateApi api) => api.OperatorActItems(actor) is { Ok: true, By: string eligible } ? eligible : null;

            string ReadOnlyListing(IEstateApi api, string file) => api.OperatorCloseCandidates().Ok
                ? OperatorCommandLines.Run([asked.SaveListing(file)]) : string.Empty;

            string ChooseOperator(IEstateApi api)
            {
                string root = api.OperatorActItems() is { Ok: true, By: string eligible }
                    ? " The root operator can use --by " + OperatorCommandLines.Plain(eligible) + " from their own admitted device."
                    : string.Empty;
                return "\nChoose an eligible operator with --by who can sign on their own admitted device." + root
                    + OperatorCommandLines.Run([asked.Unselected.ToString()]);
            }

            // The commands that would carry out the selection, built only from the runtime's own candidates and naming a real operator.
            string Commands(IEstateApi api)
            {
                OperatorCloseCandidatesResponse live = api.OperatorCloseCandidates();
                if (!live.Ok) return string.Empty;
                if (Operator(api) is not string operatorId) return ChooseOperator(api);
                // From the review of round 3: a key that names no ready step leaves only the listing, and the refusal says which.
                string[] unresolved = [.. typed.Where(k => !live.Items.Any(i => i.Key == OperatorCommandLines.StepKey(k))).Distinct(StringComparer.Ordinal)];
                return (unresolved.Length == 0 ? string.Empty : "\nNo ready step is named by " + string.Join(", ", unresolved.Select(OperatorCommandLines.Plain))
                    + ", so only the listing is printed and nothing is closed.") + OperatorCommandLines.Run(asked.Corrections(operatorId, live.Items)
                        .Select(line => line.Closing && line.From == "-" ? line.Rebind() : line.ToString()), asked.Unselected.ToString());
            }

            // The listing to save again and the selection from it, as the operator named, keys that are ready only.
            string Rebind(IEstateApi api)
            {
                OperatorCloseCandidatesResponse live = api.OperatorCloseCandidates();
                if (!live.Ok) return string.Empty;
                if (Operator(api) is not string operatorId) return ChooseOperator(api);
                // From the review of round 3: the save-then-close pair only when every selected key is still a ready step; else the listing.
                OperatorCloseLine line = asked with { By = operatorId, Select = [.. keys.Distinct(StringComparer.Ordinal)] };
                string listing = line.Unselected.ToString();
                return OperatorCommandLines.Run([line.Closing && keys.All(k => live.Items.Any(i => i.Key == k)) ? line.Rebind() : listing], listing);
            }
        });
    }

    private static void Show(TextWriter output, IReadOnlyList<OperatorCloseItem> items)
    {
        // From 0.9.7 (FIX-202): every word that comes from records, or from a saved listing, is shown with its control characters escaped.
        static string P(string? text) => OperatorCommandLines.Plain(text);
        if (items.Count == 0) output.WriteLine("No finished, reviewed and unaccepted steps.");
        foreach (OperatorCloseItem item in items)
        {
            output.WriteLine($"{P(item.Key)}  work order {P(item.WorkOrder.Id)} at {P(item.WorkOrder.Hash)}");
            output.WriteLine($"  Exit question: {P(item.ExitQuestion)}");
            output.WriteLine($"  Result {P(item.Result.Id)} at {P(item.Result.Hash)}: {P(item.Outcome)}");
            output.WriteLine($"    {P(item.Summary)}");
            foreach (OperatorCloseReview review in item.Reviews)
            {
                output.WriteLine($"  Passing review {P(review.Id)} at {P(review.Hash)}: {P(review.Independence)}");
                output.WriteLine($"    {P(review.Summary)}");
            }
        }
    }
}
