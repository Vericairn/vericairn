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
                actor, every, typed, saved, json, context.UseEmbedded);
            if (!new[] { estate, actor, saved, destination }.OfType<string>().Concat(typed).All(OperatorShellCommand.IsRepresentable))
                return context.Fail("Supply the operator, work-order keys and paths using valid Unicode text.");
            string? refusal = destination is not null && closing ? "Use --out to save a listing before choosing steps."
                : every && keys.Length > 0 ? "Use either --select or --all."
                : keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ? "Select each work-order key once."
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
                        ? Guidance(api, readOnly: true, request: "Read the saved listing, then repeat your choice using --from.", output: destination)
                        : Guidance(api);
                    return context.Fail(refusal + hint);
                }, readOnly: true);
                return shown ? code : context.Fail(refusal);
            }

            return saved is null ? Execute(null)
                : OperatorCommandLines.WithListing<OperatorCloseCandidatesResponse>(context, estate, saved,
                    api => Guidance(api, readOnly: true, request: OperatorCommandLines.UnreadableListing(saved), refresh: true), Execute);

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
                                OperatorCloseLine line = asked with { Select = [candidates.Items[0].Key], By = root, Json = false };
                                OperatorReplayAdvice example = Replay(line, candidates, root);
                                context.Output.WriteLine(example.Blocks is [string command] && example.Request is null
                                    ? "Close: " + command : example.ToString().TrimStart('\n'));
                            }
                        }

                        if (candidates.Problem is not null)
                        {
                            context.Error.WriteLine(candidates.Problem.Message);
                            WriteGuidance(Guidance(api, readOnly: true));
                        }
                        return candidates.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                    }
                    if (!candidates.Ok) return Refused(candidates.Problem ?? new("refused", "Supply an intact operator close listing.", []),
                        true, Guidance(api, readOnly: true, refresh: saved is not null));
                    if (!Intact(candidates))
                        return context.Fail("Supply an intact operator close --json listing." + Guidance(api, readOnly: true, refresh: true));
                    if (keys.Where(key => !candidates.Items.Any(i => i.Key == key)).ToArray() is { Length: > 0 } unknown)
                    {
                        // From 0.9.7 (FIX-202): each selected key that is not offered, held with what holds it, the keys that are, and the
                        // command with the keys that are ready, all from the runtime's own listing, never a saved file.
                        OperatorCloseCandidatesResponse live = saved is null ? candidates : api.OperatorCloseCandidates();
                        IReadOnlyList<OperatorCloseItem> ready = live.Ok ? live.Items : [];
                        bool staleMembership = false;
                        var text = new System.Text.StringBuilder();
                        foreach (string key in unknown)
                        {
                            string name = typed[Array.IndexOf(keys, key)];
                            OperatorHeldItem? held = (live.Ok ? live.Held ?? [] : []).FirstOrDefault(h => h.Key == key);
                            bool stale = saved is not null && held is null && ready.Any(i => i.Key == key);
                            staleMembership |= stale;
                            text.Append(held is not null ? OperatorCommandLines.Holding(name, held)
                                : stale ? $"{OperatorCommandLines.Plain(name)} is ready now but missing from the saved listing."
                                : $"{OperatorCommandLines.Plain(name)} is not a finished, reviewed and unaccepted step: no current work order has that key, it has no result yet, or its result is accepted.").Append('\n');
                        }

                        text.Append(ready.Count == 0 ? "No step is ready to close." : "Ready to close: " + string.Join(", ", ready.Select(i => OperatorCommandLines.Plain(i.Key))) + ".");
                        return Refused(new("refused", text + " Nothing was written.", []),
                            guidance: Guidance(api, candidates, readOnly: staleMembership, refresh: staleMembership,
                                request: staleMembership ? OperatorCommandLines.UnreadableListing(saved) : null));
                    }

                    OperatorCloseItem[] chosen = [.. candidates.Items.Where(i => every || keys.Contains(i.Key, StringComparer.Ordinal))];
                    if (saved is not null)
                    {
                        OperatorCloseCandidatesResponse current = api.OperatorCloseCandidates();
                        if (!current.Ok) return Refused(current.Problem!, true, Guidance(api, readOnly: true));
                        if (OperatorCommandLines.CompareSelection(every, keys, candidates.Items, current.Items, i => i.Key) != ReplayChange.None)
                            return Refused(new("conflict", "The saved selection differs from the current evidence. Read operator close again; nothing was written.", []),
                                guidance: Guidance(api, candidates, refresh: true));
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
                    if (response.Written.Count == 0 && response.Problem is { } problem)
                        WriteGuidance(problem.Code == "conflict" ? Guidance(api, candidates, refresh: true)
                            : Guidance(api, candidates, readOnly: true, request: problem.Code == "denied"
                                || problem.Message.StartsWith("The operator needs their own admitted signing device", StringComparison.Ordinal)
                                    ? OperatorCommandLines.EligibleSigner() : null));
                    return response.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                }

                int Refused(Problem problem, bool fromRuntime = false, string guidance = "")
                {
                    if (json) WriteJson(new OperatorCloseResponse([], problem));
                    else if (fromRuntime) CommandContext.WriteRuntime(context.Error, problem.Message);
                    else context.Error.WriteLine(problem.Message);
                    WriteGuidance(guidance);
                    return CommandContext.HasErrors;
                }

                void WriteJson<T>(T response) => context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
            }, readOnly: !closing);

            void WriteGuidance(string guidance)
            {
                if (guidance.Length > 0) context.Error.WriteLine(guidance.TrimStart('\n'));
            }

            static bool Intact(OperatorCloseCandidatesResponse listing) =>
                listing.Ok && listing.Items is not null
                && listing.Items.All(i => i?.WorkOrder is not null && !string.IsNullOrWhiteSpace(i.Key) && i.Result is not null
                    && i.Reviews is not null && i.Reviews.All(r => r is not null))
                && listing.Items.Select(i => i.Key).Distinct(StringComparer.Ordinal).Count() == listing.Items.Count;

            // Use the live operator listing to verify --by, or to find the root operator when none was supplied.
            string? Operator(IEstateApi api) => api.OperatorActItems(actor) is { Ok: true, By: string eligible } ? eligible : null;

            string Guidance(IEstateApi api, OperatorCloseCandidatesResponse? source = null, bool readOnly = false,
                string? request = null, bool refresh = false, string? output = null)
            {
                OperatorCloseCandidatesResponse live = api.OperatorCloseCandidates();
                string? signer = readOnly ? null : Operator(api);
                if (!readOnly && signer is null)
                {
                    string? root = api.OperatorActItems() is { Ok: true, By: string eligible } ? eligible : null;
                    request ??= OperatorCommandLines.EligibleSigner(root);
                }
                return Replay(asked, live, signer, source, request, refresh, output).ToString();
            }

            static OperatorReplayAdvice Replay(OperatorCloseLine line, OperatorCloseCandidatesResponse live, string? signer,
                OperatorCloseCandidatesResponse? source = null, string? request = null, bool refresh = false, string? output = null)
            {
                IReadOnlyList<OperatorCloseItem>? Read()
                {
                    if (source is null && line.From == "-" && !Console.IsInputRedirected) return null;
                    OperatorCloseCandidatesResponse original = source ?? OperatorCommandLines.ReadListing<OperatorCloseCandidatesResponse>(line.From!);
                    return Intact(original) ? original.Items : null;
                }

                return OperatorCommandLines.Replay(line.Unselected, live.Ok ? live.Items : null, "closing.json", line.From,
                    line.From is not null || source is not null ? Read : null, signer is null ? null : items => line.Corrections(signer, items),
                    (candidate, before, current) => OperatorCommandLines.CompareSelection(candidate.All, candidate.Select, before, current, item => item.Key),
                    request, refresh, output);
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
