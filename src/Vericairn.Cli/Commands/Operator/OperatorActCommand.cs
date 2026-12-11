// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Cli;

/// <summary>
/// From 0.9.4 (OPS-24): vericairn operator act --ready lists every operator item whose command is ready, each with what its signature
/// records; with a choice, it signs the chosen items in one reviewed act on the operator's own device, leaving the others waiting or
/// dismissing a request with a reason. From 0.9.6 (FIX-202) a work-order key names its close item, the listing shows apart each item that is
/// not offered with what holds it, and every refusal prints the exact command that would work.
/// </summary>
internal sealed class OperatorActCommand : Command
{
    public OperatorActCommand(CommandContext context)
        : base("act", "With --ready, list every operator item whose command is ready (acceptances of reviewed results, answers with their recommendations, a goal's, a release candidate's or a milestone's acceptance, and request closes), each with what its signature records, and apart from them each item held back with the review or state that holds it. Choose with --all or --select, such as operator act --ready --by <operator-id> --select close:FIX-12, leave items waiting with --skip and dismiss a request with --dismiss; the rest sign in one reviewed act on your own admitted device, under one presence check where presence sessions apply. A changed item refuses the whole act, and every refusal prints the command that would work. Not exposed through MCP.")
    {
        var ready = new Option<bool>("--ready") { Description = "List, or act on, every operator item whose command is ready. Required." };
        var all = new Option<bool>("--all") { Description = "Sign every listed item except those skipped or dismissed; refuses if the list changes." };
        var select = new Option<string[]>("--select") { Description = "Item id to sign, as listed, such as close:FIX-12; a work-order key alone names its close item. Repeat to select more than one. Unselected items wait.", AllowMultipleArgumentsPerToken = true };
        var skip = new Option<string[]>("--skip") { Description = "With --all, item id to leave waiting; repeatable.", AllowMultipleArgumentsPerToken = true };
        var dismiss = new Option<string[]>("--dismiss") { Description = "A request to dismiss, as <item id>=<your reason>; repeatable. Only a request is dismissed." };
        var by = new Option<string?>("--by") { Description = "Operator acting on their own admitted device; required to act. The listing is theirs; without it, the root operator's." };
        var stake = new Option<string>("--stake") { Description = "Each answer's decision stake: low, medium, high or critical.", DefaultValueFactory = _ => "low" };
        stake.AcceptOnlyFromAmong("low", "medium", "high", "critical");
        var from = new Option<string?>("--from") { Description = "The saved operator act --ready --json listing you read, or '-' for standard input; the act signs only its exact pins. Required to act unless you confirm in a terminal." };
        foreach (Option option in new Option[] { ready, all, select, skip, dismiss, by, stake, from }) Options.Add(option);
        SetAction(parse =>
        {
            bool every = parse.GetValue(all);
            // From 0.9.6 (FIX-202): a work-order key names its close item; every other name is kept as written.
            string[] selected = [.. (parse.GetValue(select) ?? []).Select(OperatorCommandLines.ItemId)];
            string[] skipped = [.. (parse.GetValue(skip) ?? []).Select(OperatorCommandLines.ItemId)];
            string?[] dismissedRaw = parse.GetValue(dismiss) ?? [];
            var dismissed = new Dictionary<string, string>(StringComparer.Ordinal);
            var dismissals = new List<KeyValuePair<string, string>>();
            bool malformed = false, twice = false;
            foreach (string? raw in dismissedRaw)
            {
                int equals = raw?.IndexOf('=', StringComparison.Ordinal) ?? -1;
                bool complete = raw is not null && equals > 0 && !string.IsNullOrWhiteSpace(raw[(equals + 1)..]);
                string item = OperatorCommandLines.ItemId(equals > 0 ? raw![..equals] : equals < 0 && !string.IsNullOrWhiteSpace(raw) ? raw! : "<request item>");
                string reason = complete ? raw![(equals + 1)..] : "<your reason>";
                malformed |= !complete;
                if (complete && !dismissed.TryAdd(item, reason)) twice = true;
                dismissals.Add(new(item, reason));
            }

            bool acting = every || selected.Length > 0 || dismissed.Count > 0 || malformed;
            string? actor = string.IsNullOrWhiteSpace(parse.GetValue(by)) ? null : parse.GetValue(by);
            string? saved = parse.GetValue(from);
            bool terminal = !Console.IsInputRedirected;
            // The command as asked, which each refusal corrects into the command that would work (FIX-202).
            var asked = new OperatorActLine(OperatorCommandLines.Prefix(parse, context), actor, every, selected, skipped, dismissals,
                parse.GetResult(stake) is { Implicit: false } ? parse.GetValue(stake) : null, saved, parse.GetValue(context.JsonOption));
            int Refuse(string message, string? operatorId = null) => context.Fail(message + OperatorActLine.Run(asked.Corrections(operatorId), terminal));
            if (!parse.GetValue(ready)) return Refuse("operator act needs --ready: it lists the operator items whose command is ready, and an act chooses only among them.");
            if (malformed) return Refuse("Dismiss a request as --dismiss <item id>=<your reason>.");
            if (twice) return Refuse("Dismiss each item once.");
            if (every && selected.Length > 0) return Refuse("Use either --select or --all.");
            if (skipped.Length > 0 && !every) return Refuse("--skip leaves items waiting from --all; without --all, an unselected item waits.");
            string[] named = [.. selected, .. skipped, .. dismissed.Keys];
            if (named.Distinct(StringComparer.Ordinal).Count() != named.Length) return Refuse("Name each item once, in one of --select, --skip or --dismiss.");
            if (!acting && saved is not null) return Refuse("Use --from with a choice.");
            // From the review of OPS-24: an act binds to a listing the operator read, a saved one (--from) or the one shown here and confirmed
            // in a terminal; never to a listing this command fetches and signs at once.
            bool confirm = acting && saved is null;
            if (confirm && actor is not null && !terminal)
                return Refuse("An act signs the listing you read: save it, read it, and pass it with --from; or run the act in a terminal and confirm the listing it shows.");
            // Without --by the listing is the root operator's; the refusal names them, read from the estate (FIX-202).
            bool needsOperator = acting && actor is null;
            return context.WithApi(parse.GetValue(context.EstateOption)!, api =>
            {
                if (needsOperator)
                {
                    OperatorActListResponse root = api.OperatorActItems();
                    return Refuse("An act requires --by <operator>, the operator acting on their own admitted device; without it the listing is the root operator's.", root.Ok ? root.By : null);
                }

                if (saved is not null)
                    return context.WithBody(saved, json => Run(json.Deserialize<OperatorActListResponse>(ProtocolJson.Options)
                        ?? throw new JsonException("Supply a saved operator act --ready listing.")));
                return Run(api.OperatorActItems(actor));

                int Run(OperatorActListResponse listing)
                {
                    if (!acting)
                    {
                        if (parse.GetValue(context.JsonOption)) WriteJson(listing);
                        else
                        {
                            Show(context.Output, listing, null);
                            // From 0.9.6 (FIX-202): the items not offered, each with what holds it, and the exact commands that act on the listing.
                            OperatorCommandLines.ShowHeld(context.Output, listing.Held, "Held for " + listing.By);
                            if (listing.Ok && listing.Items is { Count: > 0 } && listing.By is not null)
                            {
                                OperatorActLine example = asked with { By = listing.By, Select = [listing.Items[0].Id], From = null, Json = false };
                                context.Output.WriteLine("Sign from this listing: " + example.Listing + " > listing.json");
                                context.Output.WriteLine("  then: " + (example with { From = "listing.json" }));
                                context.Output.WriteLine("  or, confirming in a terminal: " + example);
                            }
                        }

                        if (listing.Problem is not null) CommandContext.WriteRuntime(context.Error, listing.Problem.Message);
                        if (Operator(listing) is string hint) context.Error.WriteLine(hint);
                        return listing.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                    }

                    if (!listing.Ok)
                    {
                        int refused = Refused(listing.Problem!, true);
                        if (Operator(listing) is string hint) context.Error.WriteLine(hint);
                        return refused;
                    }

                    if (listing.Items is null || listing.Items.Any(i => i?.Subject is null || i.Basis is null || i.Basis.Any(b => b is null))
                        || listing.Items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != listing.Items.Count || listing.By != actor)
                        return context.Fail("Supply an intact operator act --ready --json listing of --by's items." + OperatorActLine.Run(asked.Corrections(actor), terminal, bind: true));
                    if (named.Where(id => !listing.Items.Any(i => i.Id == id)).ToArray() is { Length: > 0 } unknown)
                    {
                        // From 0.9.6 (FIX-202): each name that is not a ready item, held with what holds it or written differently, the exact
                        // ready ids, and the command with the names that are ready.
                        string? Like(string name)
                        {
                            string[] matches = [.. listing.Items.Select(i => i.Id).Where(i => string.Equals(i, name, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(i[(i.IndexOf(':', StringComparison.Ordinal) + 1)..], name, StringComparison.OrdinalIgnoreCase))];
                            return matches.Length == 1 ? matches[0] : null;
                        }

                        string Keep(string id) => listing.Items.Any(i => i.Id == id) ? id : (listing.Held ?? []).Any(h => h.Id == id) ? string.Empty : Like(id) ?? string.Empty;
                        OperatorActLine remaining = asked with
                        {
                            Select = [.. asked.Select.Select(Keep).Where(i => i.Length > 0)],
                            Skip = [.. asked.Skip.Select(Keep).Where(i => i.Length > 0)],
                            Dismiss = [.. asked.Dismiss.Select(d => new KeyValuePair<string, string>(Keep(d.Key), d.Value)).Where(d => d.Key.Length > 0)],
                        };
                        if (!remaining.Acting) remaining = remaining with { From = null, Skip = [] };
                        return Refused(new("refused", OperatorCommandLines.NotReady(unknown, listing.Held, h => h.Id, Like, "is not in this listing of ready items, nor held in it.")
                            + (listing.Items.Count == 0 ? "No item is ready." : "Ready items: " + string.Join(", ", listing.Items.Select(i => i.Id)) + ".") + " Nothing was written."
                            + OperatorActLine.Run(remaining.Corrections(actor), terminal), []));
                    }

                    if (dismissed.Keys.FirstOrDefault(id => !listing.Items.Single(i => i.Id == id).Dismissable) is string notRequest)
                    {
                        OperatorActLine waiting = asked with { Dismiss = [.. asked.Dismiss.Where(d => d.Key != notRequest)], Skip = every ? [.. asked.Skip, notRequest] : asked.Skip };
                        if (!waiting.Acting) waiting = waiting with { From = null };
                        return Refused(new("refused", $"Item {notRequest} is not a request; only a request is dismissed, and any other item is left waiting. Nothing was written."
                            + OperatorActLine.Run(waiting.Corrections(actor), terminal), []));
                    }
                    OperatorActChoice[] choices = [.. listing.Items.Select(i => dismissed.TryGetValue(i.Id, out string? reason) ? i.Choose("dismiss", reason)
                        : (every ? !skipped.Contains(i.Id, StringComparer.Ordinal) : selected.Contains(i.Id, StringComparer.Ordinal)) ? i.Choose() : i.Choose("wait"))
                        .Where(c => every || c.Choice != "wait")];
                    if (parse.GetValue(from) is not null)
                    {
                        OperatorActListResponse current = api.OperatorActItems(actor);
                        if (!current.Ok) return Refused(current.Problem!, true);
                        // A saved file supplies pins, not trusted prose: what each signature records must be the current words too.
                        foreach (OperatorActItem item in listing.Items.Where(i => choices.Any(c => c.Item == i.Id)))
                        {
                            OperatorActItem? actual = current.Items.SingleOrDefault(i => i.Id == item.Id);
                            if (actual is null || JsonSerializer.Serialize(item, ProtocolJson.Options) != JsonSerializer.Serialize(actual, ProtocolJson.Options))
                                return Refused(new("conflict", "The saved listing differs from the current ready items. Read operator act --ready again; nothing was written."
                                    + OperatorActLine.Run(asked.Corrections(actor), terminal, bind: true), []));
                        }
                    }

                    // Keep machine output one JSON response; the reviewed act is still shown before signing on standard error.
                    TextWriter display = parse.GetValue(context.JsonOption) ? context.Error : context.Output;
                    Show(display, listing, choices);
                    display.Flush();
                    if (confirm)
                    {
                        display.Write("Type yes to sign this act exactly as listed: ");
                        display.Flush();
                        if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.Ordinal))
                            return Refused(new("refused", "The act was not confirmed; nothing was signed. Run it again and type yes, or save the listing and act from it."
                                + OperatorActLine.Run(asked.Corrections(actor), terminal, bind: true), []));
                    }
                    OperatorActResponse response = api.OperatorAct(new(actor!, choices, every, parse.GetValue(stake)!));
                    if (parse.GetValue(context.JsonOption)) WriteJson(response);
                    else
                    {
                        if (response.Act is not null) context.Output.WriteLine($"Act {response.Act}: {response.Written.Count} {(response.Written.Count == 1 ? "record" : "records")}");
                        foreach (OperatorActReceipt receipt in response.Written)
                            context.Output.WriteLine($"{(receipt.Choice == "dismiss" ? "Dismissed" : "Signed")}: {receipt.Item} as {receipt.Record.Id} at {receipt.Record.Hash}");
                        if (response.Problem is not null) CommandContext.WriteRuntime(context.Error, response.Problem.Message);
                    }

                    // From 0.9.6 (FIX-202): an item that changed since the listing was read is read again; the refusal says exactly how.
                    if (response.Problem?.Code == "conflict" && response.Written.Count == 0)
                        context.Error.WriteLine(OperatorActLine.Run(asked.Corrections(actor), terminal, bind: true).TrimStart('\n'));
                    return response.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                }

                // From 0.9.6 (FIX-202): a listing refused for the principal named, who is no operator, names the root operator's command.
                string? Operator(OperatorActListResponse listing)
                {
                    if (listing.Problem?.Code != "denied" || saved is not null) return null;
                    OperatorActListResponse root = api.OperatorActItems();
                    return root.Ok && root.By is not null && root.By != actor
                        ? OperatorActLine.Run((asked with { By = root.By }).Corrections(root.By), terminal).TrimStart('\n') : null;
                }

                int Refused(Problem problem, bool fromRuntime = false)
                {
                    if (parse.GetValue(context.JsonOption)) WriteJson(new OperatorActResponse(null, [], problem));
                    else if (fromRuntime) CommandContext.WriteRuntime(context.Error, problem.Message);
                    else context.Error.WriteLine(problem.Message);
                    return CommandContext.HasErrors;
                }

                void WriteJson<T>(T response) => context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
            }, readOnly: !acting || needsOperator);
        });
    }

    /// <summary>The listing, or the reviewed act: each item with what its signature records, its exact subject and basis, and the choice made.</summary>
    internal static void Show(TextWriter output, OperatorActListResponse listing, IReadOnlyList<OperatorActChoice>? choices)
    {
        IReadOnlyList<OperatorActItem> items = listing.Items ?? [];
        if (choices is null) output.WriteLine($"Ready for {listing.By}: {items.Count} {(items.Count == 1 ? "item" : "items")}");
        else
        {
            int signing = choices.Count(c => c.Choice == "sign"), dismissing = choices.Count(c => c.Choice == "dismiss");
            output.WriteLine($"One act as {listing.By} signs {signing} and dismisses {dismissing} of {items.Count} ready items; the rest wait, and nothing else is signed:");
        }

        foreach (OperatorActItem item in items)
        {
            string choice = choices?.FirstOrDefault(c => c.Item == item.Id)?.Choice ?? (choices is null ? string.Empty : "wait");
            output.WriteLine($"{item.Id}  [{item.Kind}] {item.Title}{(choice.Length == 0 ? string.Empty : "  -> " + choice)}");
            output.WriteLine($"  Signs: {item.Records}");
            output.WriteLine($"  Subject: {item.SubjectType} {item.Subject.Id} at {item.Subject.Hash}");
            foreach (OperatorClosePin basis in item.Basis) output.WriteLine($"  Basis: {basis.Id} at {basis.Hash}");
            foreach (OperatorActReview review in item.Reviews ?? []) output.WriteLine($"  Review {review.Id} at {review.Hash} by {review.By}: {review.Outcome}, {review.Independence}, of {review.SubjectHash}");
            if (item.Recommendation is not null) output.WriteLine($"  Recommendation {item.RecommendationHash}: {item.Recommendation}");
            if (item.Dismissable) output.WriteLine("  May be dismissed with a reason.");
        }
    }
}
