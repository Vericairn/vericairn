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
                actor, every, typed, saved, json, context.UseEmbedded,
                parse.GetResult(all)?.Tokens is [var allArgument] ? allArgument.Value : null,
                parse.GetResult(context.EmbeddedOption)?.Tokens is [var embeddedArgument] ? embeddedArgument.Value : null);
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
                string? hint = null;
                if (CommandContext.IsEstate(estate))
                    context.WithApi(estate, api =>
                    {
                        hint = Guidance(api, output: destination);
                        return CommandContext.Clean;
                    }, readOnly: true);
                hint ??= OperatorCommandLines.InputRequestWhenUnavailable<OperatorCloseCandidatesResponse>(saved, destination) is string input ? "\n" + input : null;
                return context.Fail(refusal + hint);
            }

            if (!closing && OperatorShellCommand.OutputRequest(destination) is string outputRequest)
                return context.Fail("Could not save the listing. " + outputRequest);

            return saved is null ? Execute(null)
                : OperatorCommandLines.WithListing<OperatorCloseCandidatesResponse>(context, estate, saved,
                    api => Guidance(api, unreadable: true), Execute);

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
                            OperatorCommandLines.ShowHeld(context.Output, candidates.Held, "Held");
                            if (candidates.Ok)
                                context.Output.WriteLine(Guidance(api, live: candidates).TrimStart('\n'));
                        }

                        if (candidates.Problem is { } listingProblem)
                        {
                            if (json) context.Error.WriteLine(listingProblem.Message);
                            else context.ReportRuntimeProblem(listingProblem);
                            WriteGuidance(Guidance(api, live: candidates));
                        }
                        return candidates.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                    }
                    if (!candidates.Ok) return Refused(candidates.Problem ?? new("refused", "Supply an intact operator close listing.", []),
                        true, Guidance(api, unreadable: saved is not null));
                    if (!Intact(candidates))
                        return context.Fail("Supply an intact operator close --json listing." + Guidance(api, unreadable: true));

                    OperatorCloseCandidatesResponse live = saved is null ? candidates : api.OperatorCloseCandidates();
                    if (!live.Ok) return Refused(live.Problem!, true, Guidance(api, live: live));
                    IReadOnlyList<OperatorHeldItem> held = live.Held ?? [];
                    OperatorSelection original = Select(candidates.Items, saved is null ? held : []);
                    OperatorSelection current = saved is null ? original : Select(live.Items, held);
                    string[] changes = OperatorCommandLines.SelectionChanges(every, original, current,
                        candidates.Items, live.Items, held, i => i.Key, h => h.Key);
                    if (original.Problems.Count > 0 || current.Problems.Count > 0 || changes.Length > 0)
                    {
                        string readyItems = live.Items.Count == 0 ? "No step is ready to close."
                            : "Ready to close: " + string.Join(", ", live.Items.Select(i => OperatorCommandLines.Plain(i.Key))) + ".";
                        return Refused(new("refused", readyItems + " Nothing was written.", []),
                            guidance: Guidance(api, candidates, live));
                    }

                    OperatorCloseItem[] chosen = [.. candidates.Items.Where(i => every || keys.Contains(i.Key, StringComparer.Ordinal))];
                    if (OperatorCommandLines.PinsChanged(every, original.Names.Values, candidates.Items, live.Items, i => i.Key))
                        return Refused(new("conflict", "The saved selection differs from the current evidence. Read operator close again; nothing was written.", []),
                            guidance: Guidance(api, candidates, live, allowReplay: true));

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
                        if (response.Problem is { } writeProblem) context.ReportRuntimeProblem(writeProblem);
                    }
                    // From 0.9.7 (FIX-202): a step that changed since the listing was read is read again; the refusal says exactly how.
                    if (response.Written.Count == 0 && response.Problem is { } problem)
                        WriteGuidance(Guidance(api, candidates, allowReplay: problem.Code == "conflict",
                            request: problem.Code == "denied" || problem.Message.StartsWith("The operator needs their own admitted signing device", StringComparison.Ordinal)
                                ? OperatorCommandLines.EligibleSigner() : "Review the refusal before retrying."));
                    return response.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                }

                int Refused(Problem problem, bool fromRuntime = false, string guidance = "")
                {
                    if (json) WriteJson(new OperatorCloseResponse([], problem));
                    else if (fromRuntime) context.ReportRuntimeProblem(problem);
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

            OperatorSelection Select(IReadOnlyList<OperatorCloseItem> items, IReadOnlyList<OperatorHeldItem> held) =>
                OperatorCommandLines.SelectClose(typed, items, held);

            string Guidance(IEstateApi api, OperatorCloseCandidatesResponse? source = null, OperatorCloseCandidatesResponse? live = null,
                bool allowReplay = false, string? request = null, string? output = null, bool unreadable = false)
            {
                live ??= api.OperatorCloseCandidates();
                if (closing && actor is not null && api.OperatorActItems(actor) is not { Ok: true, By: not null })
                {
                    request ??= OperatorCommandLines.EligibleSigner();
                    allowReplay = false;
                }

                IReadOnlyList<OperatorCloseItem>? Read()
                {
                    if (source is null && saved == "-" && context.OperatorStandardInput is null && !Console.IsInputRedirected) return null;
                    OperatorCloseCandidatesResponse original = source ?? OperatorCommandLines.ReadListing<OperatorCloseCandidatesResponse>(saved!, context.OperatorStandardInput);
                    return Intact(original) ? original.Items : null;
                }

                return OperatorCommandLines.Replay(asked, live.Ok ? live.Items : null, live.Held ?? [], "closing.json",
                    saved is not null || source is not null ? Read : null, Select, i => i.Key, h => h.Key,
                    request, allowReplay, output, unreadable).ToString();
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
