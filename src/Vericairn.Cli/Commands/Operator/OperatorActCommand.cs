// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Cli;

/// <summary>
/// From 0.9.4 (OPS-24): vericairn operator act --ready lists every operator item whose command is ready, each with what its signature
/// records; with a choice, it signs the chosen items in one reviewed act on the operator's own device, leaving the others waiting or
/// dismissing a request with a reason. From 0.9.7 (FIX-202) a work-order key names the one item about that work order, the listing shows
/// apart each item that is not offered with what holds it, and every refusal prints the exact command that would work.
/// </summary>
internal sealed partial class OperatorActCommand : Command
{
    public OperatorActCommand(CommandContext context)
        : base("act", "With --ready, list every operator item whose command is ready (acceptances of reviewed results, answers with their recommendations, a goal's, a release candidate's or a milestone's acceptance, and request closes), each with what its signature records, and apart from them each item held back with the review or state that holds it. Choose with --all or --select, such as operator act --ready --by <operator-id> --select close:FIX-12, leave items waiting with --skip and dismiss a request with --dismiss; the rest sign in one reviewed act on your own admitted device, under one presence check where presence sessions apply. A changed item refuses the whole act, and every refusal prints the command that would work. Use --review-request and --device to read a complete held rendering over the signed local connection. Not exposed through MCP.")
    {
        var ready = new Option<bool>("--ready") { Description = "List, or act on, every operator item whose command is ready. Required." };
        var all = new Option<bool>("--all") { Description = "Sign every listed item except those skipped or dismissed; refuses if the list changes." };
        var select = new Option<string[]>("--select") { Description = "Item id to sign, as listed, such as close:FIX-12; a work-order key names the one item about that work order and is refused when it names more than one. Repeat to select more than one. Unselected items wait.", AllowMultipleArgumentsPerToken = true };
        var skip = new Option<string[]>("--skip") { Description = "With --all, item id to leave waiting; repeatable.", AllowMultipleArgumentsPerToken = true };
        var dismiss = new Option<string[]>("--dismiss") { Description = "A request to dismiss, as <item id>=<your reason>; repeatable. Only a request is dismissed." };
        var by = new Option<string?>("--by") { Description = "Operator acting on their own admitted device; required to act. The listing is theirs; without it, the root operator's." };
        var stake = new Option<string>("--stake") { Description = "Each answer's decision stake: low, medium, high or critical.", DefaultValueFactory = _ => "low" };
        stake.AcceptOnlyFromAmong("low", "medium", "high", "critical");
        var from = new Option<string?>("--from") { Description = "The saved operator act --ready --json listing you read, or '-' for standard input; the act signs only its exact pins. Required to act unless you confirm in a terminal." };
        var reviewRequest = new Option<string?>("--review-request") { Description = "Read the complete canonical rendering of this current held request on the runtime's desktop." };
        var device = new Option<string?>("--device") { Description = "The addressed operator's admitted local device for --review-request." };
        foreach (Option option in new Option[] { ready, all, select, skip, dismiss, by, stake, from, reviewRequest, device }) Options.Add(option);
        SetAction(parse =>
        {
            if (parse.GetValue(reviewRequest) is { } request)
            {
                if (parse.GetValue(device) is not { Length: > 0 } signer)
                    return context.Fail("A complete held rendering requires --device <id>.");
                if (parse.GetValue(ready) || parse.GetValue(all) || parse.GetResult(select) is { Implicit: false }
                    || parse.GetResult(skip) is { Implicit: false } || parse.GetResult(dismiss) is { Implicit: false }
                    || parse.GetResult(stake) is { Implicit: false } || parse.GetValue(from) is not null)
                    return context.Fail("Read a held rendering with --review-request and --device before choosing or signing any item.");
                return ReadHeldRendering(context, parse.GetValue(context.EstateOption)!, parse.GetValue(by), request, signer,
                    parse.GetValue(context.JsonOption));
            }
            if (parse.GetValue(device) is not null)
                return context.Fail("Use --device with --review-request to read a held rendering.");

            bool every = parse.GetValue(all);
            // From 0.9.7 (FIX-202): names are kept as typed and taken against the listing: an item's id, in any case; a work-order key, for
            // the one item about that work order; close:<key>, for its close item.
            string[] selected = parse.GetValue(select) ?? [];
            string[] skipped = parse.GetValue(skip) ?? [];
            string?[] dismissedRaw = parse.GetValue(dismiss) ?? [];
            var dismissed = new Dictionary<string, string>(StringComparer.Ordinal);
            var dismissals = new List<KeyValuePair<string, string>>();
            bool malformed = false, twice = false;
            foreach (string? raw in dismissedRaw)
            {
                int equals = raw?.IndexOf('=', StringComparison.Ordinal) ?? -1;
                bool complete = raw is not null && equals > 0 && !string.IsNullOrWhiteSpace(raw[(equals + 1)..]);
                malformed |= !complete;
                // A dismissal that names no item has none to carry into a printed command; one without a reason keeps its placeholder.
                string? item = equals > 0 ? raw![..equals] : equals < 0 && !string.IsNullOrWhiteSpace(raw) ? raw : null;
                if (item is null) continue;
                string reason = complete ? raw![(equals + 1)..] : "<your reason>";
                if (complete && !dismissed.TryAdd(item, reason)) twice = true;
                dismissals.Add(new(item, reason));
            }

            bool acting = every || selected.Length > 0 || dismissedRaw.Length > 0;
            string? actor = string.IsNullOrWhiteSpace(parse.GetValue(by)) ? null : parse.GetValue(by);
            string? saved = parse.GetValue(from);
            bool terminal = !Console.IsInputRedirected;
            bool json = parse.GetValue(context.JsonOption);
            string estate = parse.GetValue(context.EstateOption)!;
            // The command as asked, which each refusal corrects into the commands that would work (FIX-202).
            var asked = new OperatorActLine(OperatorCommandLines.Prefix(parse, context), actor, every, selected, skipped, dismissals,
                parse.GetResult(stake) is { Implicit: false } ? parse.GetValue(stake) : null, saved, json);
            string[] named = [.. selected, .. skipped, .. dismissed.Keys];
            // From the review of OPS-24: an act binds to a listing the operator read, a saved one (--from) or the one shown here and confirmed
            // in a terminal; never to a listing this command fetches and signs at once.
            bool confirm = acting && saved is null;
            string? refusal = !parse.GetValue(ready) ? "operator act needs --ready: it lists the operator items whose command is ready, and an act chooses only among them."
                : malformed ? "Dismiss a request as --dismiss <item id>=<your reason>."
                : twice ? "Dismiss each item once."
                : every && selected.Length > 0 ? "Use either --select or --all."
                : skipped.Length > 0 && !every ? "--skip leaves items waiting from --all; without --all, an unselected item waits."
                : named.Distinct(StringComparer.OrdinalIgnoreCase).Count() != named.Length ? "Name each item once, in one of --select, --skip or --dismiss."
                : !acting && saved is not null ? "Use --from with a choice."
                : acting && actor is null ? "An act requires --by <operator>, the operator acting on their own admitted device; without it the listing is the root operator's."
                : confirm && !terminal ? "An act signs the listing you read: save it, read it, and pass it with --from; or run the act in a terminal and confirm the listing it shows."
                : null;
            if (refusal is not null)
            {
                // From 0.9.7 (FIX-202): the refusal with the commands that would work, read from the estate's own listing so that they name the
                // real operator and the ids the names mean; where the estate cannot be read, the refusal alone.
                // Outside an estate, the refusal is the one error printed (FIX-202, round 2).
                if (!CommandContext.IsEstate(estate)) return context.Fail(refusal);
                bool shown = false;
                int code = context.WithApi(estate, api => { shown = true; return context.Fail(refusal + Commands(api, asked)); }, readOnly: true);
                return shown ? code : context.Fail(refusal);
            }

            return context.WithApi(estate, api =>
            {
                if (saved is not null)
                    return context.WithBody(saved, body => Run(body.Deserialize<OperatorActListResponse>(ProtocolJson.Options)
                        ?? throw new JsonException("Supply a saved operator act --ready listing.")));
                return Run(api.OperatorActItems(actor, heldCommands: true));

                int Run(OperatorActListResponse listing)
                {
                    if (!acting)
                    {
                        if (json) WriteJson(listing);
                        else
                        {
                            Show(context.Output, listing, null);
                            // From 0.9.7 (FIX-202): the items not offered, each with what holds it, and the exact commands that act on the listing.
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
                        // From 0.9.7 (FIX-202): a listing refused for a principal who is no operator names the root operator's command.
                        if (listing.Problem?.Code == "denied" && Commands(api, asked) is { Length: > 0 } hint) context.Error.WriteLine(hint.TrimStart('\n'));
                        return listing.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                    }

                    if (!listing.Ok)
                    {
                        int refused = Refused(listing.Problem!, true);
                        if (saved is null && listing.Problem?.Code == "denied" && Commands(api, asked) is { Length: > 0 } hint) context.Error.WriteLine(hint.TrimStart('\n'));
                        return refused;
                    }

                    if (listing.Items is null || listing.Items.Any(i => i?.Subject is null || i.Basis is null || i.Basis.Any(b => b is null))
                        || listing.Items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != listing.Items.Count || listing.By != actor)
                        return context.Fail("Supply an intact operator act --ready --json listing of --by's items." + Commands(api, asked, bind: true));

                    // From 0.9.7 (FIX-202): each name is taken against the listing read, and only when it accepts exactly one item, ready or held.
                    // What a refusal says of held items, and every command it prints, comes from the runtime's own listing, never a saved file.
                    OperatorActListResponse live = saved is null ? listing : api.OperatorActItems(actor, heldCommands: true);
                    IReadOnlyList<OperatorHeldItem> holding = live.Ok ? live.Held ?? [] : [];
                    (string Id, string? Key)[] offered = [.. listing.Items.Select(i => (i.Id, i.Key))];
                    var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
                    var unknown = new List<string>();
                    var ambiguous = new List<(string Name, string[] Ids)>();
                    foreach (string name in named)
                    {
                        string[] ids = OperatorCommandLines.Accepts(name, offered), held = OperatorCommandLines.Accepts(name, holding.Select(h => (h.Id, h.Key)));
                        if (ids.Length == 1 && held.Length == 0) resolved[name] = ids[0];
                        else if (ids.Length + held.Length > 1) ambiguous.Add((name, [.. ids, .. held]));
                        else unknown.Add(name);
                    }

                    if (ambiguous.Count > 0)
                        return Refused(new("refused", string.Join('\n', ambiguous.Select(a => $"{OperatorCommandLines.Plain(a.Name)} names more than one item: "
                            + string.Join(", ", a.Ids.Select(Describe)) + ". Name the one you mean.")) + " Nothing was written." + Commands(api, asked), []));
                    if (unknown.Count > 0)
                    {
                        (string Id, string? Key)[] readyIds = [.. (live.Ok ? live.Items : listing.Items).Select(i => (i.Id, i.Key))];
                        var text = new System.Text.StringBuilder();
                        foreach (string name in unknown)
                        {
                            OperatorHeldItem? held = holding.FirstOrDefault(h => OperatorCommandLines.Accepts(name, [(h.Id, h.Key)]).Length > 0);
                            string[] means = OperatorCommandLines.Means(name, readyIds);
                            text.Append(held is not null ? OperatorCommandLines.Holding(name, held)
                                : means.Length == 1 ? $"{OperatorCommandLines.Plain(name)} is not an item id here; {OperatorCommandLines.Plain(means[0])} is."
                                : $"{OperatorCommandLines.Plain(name)} is not in this listing of ready items, nor held in it.").Append('\n');
                        }

                        text.Append(readyIds.Length == 0 ? "No item is ready." : "Ready items: " + string.Join(", ", readyIds.Select(r => OperatorCommandLines.Plain(r.Id))) + ".");
                        return Refused(new("refused", text + " Nothing was written." + Commands(api, asked), []));
                    }

                    string[] chosen = [.. named.Select(n => resolved[n])];
                    if (chosen.Distinct(StringComparer.Ordinal).Count() != chosen.Length)
                        return context.Fail("Name each item once, in one of --select, --skip or --dismiss." + Commands(api, asked));
                    string[] selectedIds = [.. selected.Select(n => resolved[n])], skippedIds = [.. skipped.Select(n => resolved[n])];
                    Dictionary<string, string> dismissedIds = dismissed.ToDictionary(d => resolved[d.Key], d => d.Value, StringComparer.Ordinal);
                    if (dismissedIds.Keys.FirstOrDefault(id => !listing.Items.Single(i => i.Id == id).Dismissable) is string notRequest)
                        return Refused(new("refused", $"Item {OperatorCommandLines.Plain(notRequest)} is not a request; only a request is dismissed, and any other item is left waiting. Nothing was written."
                            + Commands(api, asked), []));
                    OperatorActChoice[] choices = [.. listing.Items.Select(i => dismissedIds.TryGetValue(i.Id, out string? reason) ? i.Choose("dismiss", reason)
                        : (every ? !skippedIds.Contains(i.Id, StringComparer.Ordinal) : selectedIds.Contains(i.Id, StringComparer.Ordinal)) ? i.Choose() : i.Choose("wait"))
                        .Where(c => every || c.Choice != "wait")];
                    if (saved is not null)
                    {
                        if (!live.Ok) return Refused(live.Problem!, true);
                        // A saved file supplies pins, not trusted prose: what each signature records must be the current words too.
                        foreach (OperatorActItem item in listing.Items.Where(i => choices.Any(c => c.Item == i.Id)))
                        {
                            OperatorActItem? actual = live.Items.SingleOrDefault(i => i.Id == item.Id);
                            if (actual is null || JsonSerializer.Serialize(item, ProtocolJson.Options) != JsonSerializer.Serialize(actual, ProtocolJson.Options))
                                return Refused(new("conflict", "The saved listing differs from the current ready items. Read operator act --ready again; nothing was written."
                                    + Commands(api, asked, bind: true), []));
                        }
                    }

                    // Keep machine output one JSON response; the reviewed act is still shown before signing on standard error.
                    TextWriter display = json ? context.Error : context.Output;
                    Show(display, listing, choices);
                    display.Flush();
                    if (confirm)
                    {
                        display.Write("Type yes to sign this act exactly as listed: ");
                        display.Flush();
                        if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.Ordinal))
                            return Refused(new("refused", "The act was not confirmed; nothing was signed. Run it again and type yes, or save the listing and act from it."
                                + Commands(api, asked, bind: true), []));
                    }
                    OperatorActResponse response = api.OperatorAct(new(actor!, choices, every, parse.GetValue(stake)!));
                    if (json) WriteJson(response);
                    else
                    {
                        if (response.Act is not null) context.Output.WriteLine($"Act {response.Act}: {response.Written.Count} {(response.Written.Count == 1 ? "record" : "records")}");
                        foreach (OperatorActReceipt receipt in response.Written)
                            context.Output.WriteLine($"{(receipt.Choice == "dismiss" ? "Dismissed" : "Signed")}: {receipt.Item} as {receipt.Record.Id} at {receipt.Record.Hash}");
                        if (response.Problem is not null) CommandContext.WriteRuntime(context.Error, response.Problem.Message);
                    }

                    // From 0.9.7 (FIX-202): an item that changed since the listing was read is read again; the refusal says exactly how.
                    if (response.Problem?.Code == "conflict" && response.Written.Count == 0 && Commands(api, asked, bind: true) is { Length: > 0 } again)
                        context.Error.WriteLine(again.TrimStart('\n'));
                    return response.Ok ? CommandContext.Clean : CommandContext.HasErrors;

                    // An item a name could mean, with its title and whether it is ready or held, escaped.
                    string Describe(string id) =>
                        live.Items?.FirstOrDefault(i => i.Id == id) is OperatorActItem item ? $"{OperatorCommandLines.Plain(id)} ({OperatorCommandLines.Plain(item.Title)}, ready)"
                        : holding.FirstOrDefault(h => h.Id == id) is OperatorHeldItem held ? $"{OperatorCommandLines.Plain(id)} ({OperatorCommandLines.Plain(held.Title)}, held: {OperatorCommandLines.Plain(held.Hold)})"
                        : OperatorCommandLines.Plain(id);
                }

                int Refused(Problem problem, bool fromRuntime = false)
                {
                    if (json) WriteJson(new OperatorActResponse(null, [], problem));
                    else if (fromRuntime) CommandContext.WriteRuntime(context.Error, problem.Message);
                    else context.Error.WriteLine(problem.Message);
                    return CommandContext.HasErrors;
                }

                void WriteJson<T>(T response) => context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
            }, readOnly: !acting);

            // From 0.9.7 (FIX-202): the commands that would carry out the request, built only from the runtime's own listing of the operator
            // named, or of the root operator when none is named or the one named is no operator, so that each names a real operator and ready ids.
            string Commands(IEstateApi api, OperatorActLine line, bool bind = false)
            {
                OperatorActListResponse live = api.OperatorActItems(actor);
                if (!live.Ok && actor is not null) live = api.OperatorActItems();
                if (!live.Ok || live.By is null) return string.Empty;
                // From the reviews of rounds 3 and 4: a name that means no ready item, or a skip or dismissal that means more than one, leaves
                // only the listing, and the refusal says which and why.
                (string[] none, string[] several) = line.UnresolvedNames(live.Items ?? []);
                string Names(string[] names) => string.Join(", ", names.Select(OperatorCommandLines.Plain));
                string[] why = [.. none.Length == 0 ? [] : new[] { "No ready item is named by " + Names(none) },
                    .. several.Length == 0 ? [] : new[] { $"{Names(several)} {(several.Length == 1 ? "names" : "each name")} more than one ready item, and a skip or a dismissal must name exactly one" }];
                return (why.Length == 0 ? string.Empty : "\n" + string.Join("; ", why) + ", so only the listing is printed and nothing is signed.")
                    + OperatorActLine.Run(line.Corrections(live.By, live.Items ?? []), terminal, bind);
            }
        });
    }

    /// <summary>The listing, or the reviewed act: each item with what its signature records, its exact subject and basis, and the choice made.</summary>
    internal static void Show(TextWriter output, OperatorActListResponse listing, IReadOnlyList<OperatorActChoice>? choices)
    {
        // From 0.9.7 (FIX-202): every word that comes from records, or from a saved listing, is shown with its control characters escaped.
        static string P(string? text) => OperatorCommandLines.Plain(text);
        IReadOnlyList<OperatorActItem> items = listing.Items ?? [];
        if (choices is null) output.WriteLine($"Ready for {P(listing.By)}: {items.Count} {(items.Count == 1 ? "item" : "items")}");
        else
        {
            int signing = choices.Count(c => c.Choice == "sign"), dismissing = choices.Count(c => c.Choice == "dismiss");
            output.WriteLine($"One act as {P(listing.By)} signs {signing} and dismisses {dismissing} of {items.Count} ready items; the rest wait, and nothing else is signed:");
        }

        foreach (OperatorActItem item in items)
        {
            string choice = choices?.FirstOrDefault(c => c.Item == item.Id)?.Choice ?? (choices is null ? string.Empty : "wait");
            output.WriteLine($"{P(item.Id)}  [{P(item.Kind)}] {P(item.Title)}{(choice.Length == 0 ? string.Empty : "  -> " + choice)}");
            output.WriteLine($"  Signs: {P(item.Records)}");
            output.WriteLine($"  Subject: {P(item.SubjectType)} {P(item.Subject.Id)} at {P(item.Subject.Hash)}");
            foreach (OperatorClosePin basis in item.Basis) output.WriteLine($"  Basis: {P(basis.Id)} at {P(basis.Hash)}");
            foreach (OperatorActReview review in item.Reviews ?? []) output.WriteLine($"  Review {P(review.Id)} at {P(review.Hash)} by {P(review.By)}: {P(review.Outcome)}, {P(review.Independence)}, of {P(review.SubjectHash)}");
            if (item.Recommendation is not null) output.WriteLine($"  Recommendation {P(item.RecommendationHash)}: {P(item.Recommendation)}");
            if (item.Dismissable) output.WriteLine("  May be dismissed with a reason.");
        }
    }
}
