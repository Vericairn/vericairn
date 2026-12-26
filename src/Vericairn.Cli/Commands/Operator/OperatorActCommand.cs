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
        : base("act", "With --ready, list every operator item whose command is ready (acceptances of reviewed results, answers with their recommendations, a goal's, a release candidate's or a milestone's acceptance, and request closes), each with what its signature records, and apart from them each item held back with the review or state that holds it. Choose with --all or --select, such as operator act --ready --by <operator-id> --select close:FIX-12, leave items waiting with --skip and dismiss a request with --dismiss. Close repository publications separately with operator done. Supply an observed --link for any other publication you close as done. Sign in one reviewed act on your own admitted device, with one presence check for each list of up to 16 exact records where presence sessions apply. A changed item refuses the whole act, and a refusal prints a corrected command or asks for the inputs needed to retry. Use --review-request and --device to read a complete held rendering over the signed local connection. Not exposed through MCP.")
    {
        var ready = new Option<bool>("--ready") { Description = "List, or act on, every operator item whose command is ready. Required." };
        var all = new Option<bool>("--all") { Description = "Sign every listed item except those skipped or dismissed; refuses if the list changes." };
        var select = new Option<string[]>("--select") { Description = "Item id to sign, as listed, such as close:FIX-12; a work-order key names the one item about that work order and is refused when it names more than one. Repeat to select more than one. Unselected items wait.", AllowMultipleArgumentsPerToken = true };
        var skip = new Option<string[]>("--skip") { Description = "With --all, item id to leave waiting; repeatable.", AllowMultipleArgumentsPerToken = true };
        var dismiss = new Option<string[]>("--dismiss") { Description = "A request to dismiss, as <item id>=<your reason>; repeatable. Only a request is dismissed." };
        var link = new Option<string[]>("--link") { Description = "Observed link for a publication request chosen to sign, as request:<id>=<observed link>. Repeat once per publication.", Arity = ArgumentArity.OneOrMore };
        var by = new Option<string?>("--by") { Description = "Operator acting on their own admitted device; required to act. The listing is theirs; without it, the root operator's." };
        var stake = new Option<string>("--stake") { Description = "Each answer's decision stake: low, medium, high or critical.", DefaultValueFactory = _ => "low" };
        stake.AcceptOnlyFromAmong("low", "medium", "high", "critical");
        var from = new Option<string?>("--from") { Description = "The saved operator act --ready --json listing you read, or '-' for standard input; the act signs only its exact pins. Required to act unless you confirm in a terminal." };
        var output = OperatorShellCommand.OutputOption();
        var replayItems = new Option<string?>(OperatorCommandLines.ReplayItemsOption) { Hidden = true };
        var reviewRequest = new Option<string?>("--review-request") { Description = "Read the complete canonical rendering of this current held request on the runtime's desktop." };
        var device = new Option<string?>("--device") { Description = "The addressed operator's admitted local device for --review-request." };
        foreach (Option option in new Option[] { ready, all, select, skip, dismiss, link, by, stake, from, reviewRequest, device, output, replayItems }) Options.Add(option);
        var encoding = OperatorShellCommand.AddEncodingOption(this, context.EstateOption, by, from, output, select, skip, dismiss, link);
        SetAction(parse =>
        {
            if (parse.GetValue(reviewRequest) is { } heldRequest)
            {
                if (parse.GetValue(device) is not { Length: > 0 } signer)
                    return context.Fail("A complete held rendering requires --device <id>.");
                if (parse.GetValue(ready) || parse.GetValue(all) || parse.GetResult(select) is { Implicit: false }
                    || parse.GetResult(skip) is { Implicit: false } || parse.GetResult(dismiss) is { Implicit: false }
                    || parse.GetResult(link) is { Implicit: false } || parse.GetResult(stake) is { Implicit: false } || parse.GetValue(from) is not null)
                    return context.Fail("Read a held rendering with --review-request and --device before choosing or signing any item.");
                return ReadHeldRendering(context, parse.GetValue(context.EstateOption)!, parse.GetValue(by), heldRequest, signer,
                    parse.GetValue(context.JsonOption));
            }
            if (parse.GetValue(device) is not null)
                return context.Fail("Use --device with --review-request to read a held rendering.");

            bool encoded = parse.GetValue(encoding);
            string? Decode(string? value) => OperatorShellCommand.Decode(value, encoded);
            bool every = parse.GetValue(all);
            // From 0.9.7 (FIX-202): names are kept as typed and taken against the listing: an item's id, in any case; a work-order key, for
            // the one item about that work order; close:<key>, for its close item.
            string[] selected = [.. (parse.GetValue(select) ?? []).Select(value => Decode(value)!)];
            string[] skipped = [.. (parse.GetValue(skip) ?? []).Select(value => Decode(value)!)];
            string?[] dismissedRaw = [.. (parse.GetValue(dismiss) ?? []).Select(Decode)];
            var dismissed = new Dictionary<string, string>(StringComparer.Ordinal);
            var dismissals = new List<KeyValuePair<string, string>>();
            var missingDismissalInput = new List<string>();
            bool twice = false;
            foreach (string? raw in dismissedRaw)
            {
                int equals = raw?.IndexOf('=', StringComparison.Ordinal) ?? -1;
                string? item = equals < 0 ? raw : raw![..equals];
                string? reason = equals < 0 ? null : raw![(equals + 1)..];
                if (string.IsNullOrWhiteSpace(item) || item == "<item id>")
                    missingDismissalInput.Add("Supply the request item id for each --dismiss entry that has none.");
                else if (string.IsNullOrWhiteSpace(reason) || reason == "<your reason>")
                    missingDismissalInput.Add($"Supply a dismissal reason for {OperatorCommandLines.Plain(item)}.");
                else
                {
                    if (!dismissed.TryAdd(item, reason)) twice = true;
                    dismissals.Add(new(item, reason));
                }
            }

            var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string value in parse.GetValue(link) ?? [])
            {
                string raw = Decode(value)!;
                int equals = raw.IndexOf('=', StringComparison.Ordinal);
                if (equals <= "request:".Length || !raw.StartsWith("request:", StringComparison.OrdinalIgnoreCase)
                    || !OperatorShellCommand.IsRepresentable(raw))
                    return context.Fail("Supply each --link as request:<id>=<observed link> using valid Unicode text.");
                string item = raw[..equals];
                if (!links.TryAdd(item, raw[(equals + 1)..]))
                    return context.Fail($"Supply --link for {OperatorCommandLines.Plain(item)} once.");
            }

            bool acting = every || selected.Length > 0 || dismissedRaw.Length > 0;
            string? actor = Decode(parse.GetValue(by));
            if (string.IsNullOrWhiteSpace(actor)) actor = null;
            string? saved = Decode(parse.GetValue(from));
            string? destination = Decode(parse.GetValue(output));
            string? expectedItems = parse.GetValue(replayItems);
            bool terminal = context.OperatorStandardInput is null && !Console.IsInputRedirected;
            bool json = parse.GetValue(context.JsonOption) || destination is not null;
            string estate = Decode(parse.GetValue(context.EstateOption))!;
            // Preserve the operator’s choice independently of the IDs used to validate it.
            var asked = new OperatorActLine(parse.GetResult(context.EstateOption) is { Implicit: false } ? estate : null,
                actor, every, selected, skipped, dismissals,
                parse.GetResult(stake) is { Implicit: false } ? parse.GetValue(stake) : null, saved, json, context.UseEmbedded,
                parse.GetResult(all)?.Tokens is [var allArgument] ? allArgument.Value : null,
                parse.GetResult(context.EmbeddedOption)?.Tokens is [var embeddedArgument] ? embeddedArgument.Value : null, expectedItems)
            { Links = [.. links] };
            string[] named = [.. selected, .. skipped, .. dismissed.Keys];
            // From the review of OPS-24: an act binds to a listing the operator read, a saved one (--from) or the one shown here and confirmed
            // in a terminal; never to a listing this command fetches and signs at once.
            bool confirm = acting && saved is null;
            string dismissalInput = OperatorCommandLines.DismissalInput(dismissals);
            bool usable = new[] { estate, actor, saved, destination }.OfType<string>().Concat(named).All(OperatorShellCommand.IsRepresentable);
            string? request = missingDismissalInput.Count > 0 ? string.Join(" ", missingDismissalInput.Distinct(StringComparer.Ordinal))
                    + " Provide each dismissal as its item id followed by an equals sign and the reason."
                : dismissalInput.Length > 0 ? dismissalInput
                : !usable ? "Supply the operator, item names and paths using valid Unicode text." : null;
            string? refusal = request ?? (destination is not null && acting ? "Use --out to save a listing before choosing items."
                : twice ? "Dismiss each item once."
                : every && selected.Length > 0 ? "Use either --select or --all."
                : skipped.Length > 0 && !every ? "--skip leaves items waiting from --all; without --all, an unselected item waits. Choose with --select or explicitly use --all."
                : named.Distinct(StringComparer.OrdinalIgnoreCase).Count() != named.Length ? "Name each item once, in one of --select, --skip or --dismiss."
                : !acting && links.Count > 0 ? "Use --link with --select or --all to close a publication request as done."
                : !acting && saved is not null ? "Use --from with a choice. Choose with --select, --all or --dismiss."
                : acting && actor is null ? "An act requires --by <operator>, the operator acting on their own admitted device; without it the listing is the root operator's."
                : null);
            if (request is not null && !usable) return context.Fail(request);
            if (request is null && !parse.GetValue(ready))
                return AdviseEarly("operator act needs --ready: it lists the operator items whose command is ready, and an act chooses only among them.",
                    canReplay: refusal is null && acting, addReady: true);
            if (refusal is not null) return AdviseEarly(refusal, canReplay: false);
            if (confirm && !terminal)
                return AdviseEarly("An act signs the listing you read: save it, read it, and pass it with --from; or run the act in a terminal and confirm the listing it shows.", canReplay: true);

            if (!acting && OperatorShellCommand.OutputRequest(destination) is string outputRequest)
                return context.Fail("Could not save the listing. " + outputRequest);

            return saved is null ? Execute(null)
                : OperatorCommandLines.WithListing<OperatorActListResponse>(context, estate, saved,
                    api => Guidance(api, unreadable: true), Execute);

            int AdviseEarly(string message, bool canReplay, bool addReady = false)
            {
                string? hint = null;
                if (CommandContext.IsEstate(estate))
                    context.WithApi(estate, api =>
                    {
                        hint = Guidance(api, allowReplay: canReplay, output: destination, addReady: addReady);
                        return CommandContext.Clean;
                    }, readOnly: true);
                hint ??= OperatorCommandLines.InputRequestWhenUnavailable<OperatorActListResponse>(saved, destination) is string input ? "\n" + input : null;
                return context.Fail(message + hint);
            }

            int Execute(OperatorActListResponse? input) => context.WithApi(estate, api =>
            {
                return Run(input ?? api.OperatorActItems(actor, heldCommands: true));

                int Run(OperatorActListResponse listing)
                {
                    if (!acting)
                    {
                        if (destination is not null && listing.Ok) return OperatorShellCommand.SaveListing(context, destination, listing);
                        if (json) WriteJson(listing);
                        else
                        {
                            Show(context.Output, listing, null);
                            OperatorCommandLines.ShowHeld(context.Output, listing.Held, "Held for " + listing.By);
                            if (listing.Ok)
                                context.Output.WriteLine(Guidance(api, live: listing).TrimStart('\n'));
                        }

                        if (listing.Problem is { } listingProblem)
                        {
                            if (json) CommandContext.WriteRuntime(context.Error, listingProblem.Message);
                            else context.ReportRuntimeProblem(listingProblem);
                        }
                        if (!listing.Ok) WriteGuidance(Guidance(api, live: listing));
                        return listing.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                    }

                    // Read the current listing and its held commands before interpreting the saved listing or names.
                    OperatorActListResponse live = saved is null ? listing : api.OperatorActItems(actor, heldCommands: true);
                    if (!live.Ok) return Refused(live.Problem!, true, Guidance(api, live: live));
                    if (!listing.Ok)
                        return Refused(listing.Problem ?? new("refused", "Supply an intact operator act listing.", []), true,
                            Guidance(api, live: live, request: OperatorCommandLines.EligibleSigner()));
                    if (!Intact(listing, actor))
                        return context.Fail("Supply an intact operator act --ready --json listing of --by's items."
                            + Guidance(api, live: live, unreadable: true));
                    IReadOnlyList<OperatorHeldItem> held = live.Held ?? [];
                    OperatorSelection original = Select(listing.Items, saved is null ? held : []);
                    OperatorSelection current = saved is null ? original : Select(live.Items, held);
                    string[] changes = OperatorCommandLines.SelectionChanges(every, original, current,
                        listing.Items, live.Items, held, i => i.Id, h => h.Id);
                    if (original.Problems.Count > 0 || current.Problems.Count > 0 || changes.Length > 0)
                    {
                        string readyItems = live.Items.Count == 0 ? "No item is ready."
                            : "Ready items: " + string.Join(", ", live.Items.Select(i => OperatorCommandLines.Plain(i.Id))) + ".";
                        return Refused(new("refused", readyItems + " Nothing was written.", []),
                            guidance: Guidance(api, listing, live));
                    }

                    if (OperatorCommandLines.PinsChanged(every, original.Names.Values, listing.Items, live.Items, i => i.Id))
                        return Refused(new("conflict", "The saved listing differs from the current ready items. Read operator act --ready again; nothing was written.", []),
                            guidance: Guidance(api, listing, live, allowReplay: true));

                    OperatorActChoice[] choices = Choose(listing.Items, original);
                    if (PublicationInput(listing.Items, choices) is string linkProblem)
                        return Refused(new("refused", linkProblem + " Nothing was written.", []),
                            guidance: Guidance(api, listing, live));

                    // Keep machine output one JSON response; the reviewed act is still shown before signing on standard error.
                    TextWriter display = json ? context.Error : context.Output;
                    Show(display, listing, choices);
                    display.Flush();
                    if (confirm)
                    {
                        display.Write("Type yes to sign this act exactly as listed: ");
                        display.Flush();
                        if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.Ordinal))
                            return Refused(new("refused", "The act was not confirmed; nothing was signed. Run it again and type yes, or save the listing and act from it.", []), guidance: Guidance(api, listing, allowReplay: true));
                    }
                    OperatorActResponse response = api.OperatorAct(new(actor!, choices, every, parse.GetValue(stake)!));
                    if (json) WriteJson(response);
                    else
                    {
                        if (response.Act is not null) context.Output.WriteLine($"Act {response.Act}: {response.Written.Count} {(response.Written.Count == 1 ? "record" : "records")}");
                        foreach (OperatorActReceipt receipt in response.Written)
                            context.Output.WriteLine($"{(receipt.Choice == "dismiss" ? "Dismissed" : "Signed")}: {receipt.Item} as {receipt.Record.Id} at {receipt.Record.Hash}");
                        if (response.Problem is { } writeProblem) context.ReportRuntimeProblem(writeProblem);
                    }

                    // From 0.9.7 (FIX-202): an item that changed since the listing was read is read again; the refusal says exactly how.
                    if (response.Problem is { } problem && response.Written.Count == 0)
                        WriteGuidance(Guidance(api, listing, allowReplay: problem.Code == "conflict",
                            request: problem.Code == "denied" || problem.Message.StartsWith("The operator needs their own admitted signing device", StringComparison.Ordinal)
                                ? OperatorCommandLines.EligibleSigner() : "Review the refusal before retrying."));
                    return response.Ok ? CommandContext.Clean : CommandContext.HasErrors;
                }

                int Refused(Problem problem, bool fromRuntime = false, string guidance = "")
                {
                    if (json) WriteJson(new OperatorActResponse(null, [], problem));
                    else if (fromRuntime) context.ReportRuntimeProblem(problem);
                    else context.Error.WriteLine(problem.Message);
                    WriteGuidance(guidance);
                    return CommandContext.HasErrors;
                }

                void WriteJson<T>(T response) => context.Output.WriteLine(JsonSerializer.Serialize(response, ProtocolJson.Options));
            }, readOnly: !acting);

            void WriteGuidance(string guidance)
            {
                if (guidance.Length > 0) context.Error.WriteLine(guidance.TrimStart('\n'));
            }

            static bool Intact(OperatorActListResponse listing, string? by) =>
                listing.Ok && listing.By == by && listing.Items is not null
                && listing.Items.All(i => i?.Subject is not null && !string.IsNullOrWhiteSpace(i.Id) && i.Basis is not null && i.Basis.All(b => b is not null))
                && listing.Items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() == listing.Items.Count;

            OperatorSelection Select(IReadOnlyList<OperatorActItem> items, IReadOnlyList<OperatorHeldItem> held)
            {
                OperatorSelection choice = OperatorCommandLines.SelectAct(named, dismissals, items, held);
                // A bare work-order key can refer to a different item by the time the printed save runs.
                if (expectedItems is not null && choice.Problems.Count == 0 && expectedItems != OperatorCommandLines.ReplayItems(choice))
                    return choice with { Problems = ["A work-order key now names a different item than it did when the replay was printed. Choose an exact item ID."] };
                return choice;
            }

            OperatorActChoice[] Choose(IReadOnlyList<OperatorActItem> items, OperatorSelection selection)
            {
                HashSet<string> selectedIds = selected.Select(n => selection.Names[n]).ToHashSet(StringComparer.Ordinal);
                HashSet<string> skippedIds = skipped.Select(n => selection.Names[n]).ToHashSet(StringComparer.Ordinal);
                Dictionary<string, string> dismissedIds = dismissed.ToDictionary(d => selection.Names[d.Key], d => d.Value, StringComparer.Ordinal);
                return [.. items.Select(ChoiceOf).Where(choice => every || choice.Choice != "wait")];

                OperatorActChoice ChoiceOf(OperatorActItem item)
                {
                    if (dismissedIds.TryGetValue(item.Id, out string? reason)) return item.Choose("dismiss", reason);
                    if (every ? skippedIds.Contains(item.Id) : !selectedIds.Contains(item.Id)) return item.Choose("wait");
                    return item.Choose() with { Link = links.GetValueOrDefault(item.Id) };
                }
            }

            string? PublicationInput(IReadOnlyList<OperatorActItem> items, IReadOnlyList<OperatorActChoice> choices)
            {
                HashSet<string> publications = items.Where(item => item.PublicationDestination is not null)
                    .Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
                OperatorActChoice[] signing = [.. choices.Where(choice => choice.Choice == "sign" && publications.Contains(choice.Item))];
                HashSet<string> signedIds = signing.Select(choice => choice.Item).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (links.Keys.FirstOrDefault(id => !signedIds.Contains(id)) is string unused)
                    return $"--link applies to publication requests chosen to sign. Check the item ID {OperatorCommandLines.Plain(unused)} and its choice.";
                if (signing.FirstOrDefault(choice => string.IsNullOrWhiteSpace(choice.Link)) is { } missing)
                    return $"Supply the observed link with --link {OperatorCommandLines.Plain(missing.Item)}=<observed link>.";
                return null;
            }

            string Guidance(IEstateApi api, OperatorActListResponse? source = null, OperatorActListResponse? live = null,
                bool allowReplay = false, string? request = null, string? output = null, bool unreadable = false, bool addReady = false)
            {
                live ??= api.OperatorActItems(actor, heldCommands: true);
                OperatorActLine line = asked;
                if (!live.Ok && actor is not null)
                {
                    live = api.OperatorActItems(principal: null, heldCommands: true);
                    request ??= OperatorCommandLines.EligibleSigner(live.Ok ? live.By : null);
                    allowReplay = false;
                    line = line with { By = live.By };
                }

                IReadOnlyList<OperatorActItem>? Read()
                {
                    if (source is null && saved == "-" && terminal) return null;
                    OperatorActListResponse original = source ?? OperatorCommandLines.ReadListing<OperatorActListResponse>(saved!, context.OperatorStandardInput);
                    return Intact(original, actor ?? live.By) ? original.Items : null;
                }

                OperatorSelection SelectForReplay(IReadOnlyList<OperatorActItem> items, IReadOnlyList<OperatorHeldItem> held)
                {
                    OperatorSelection selection = Select(items, held);
                    if (allowReplay && selection.Problems.Count == 0 && PublicationInput(items, Choose(items, selection)) is string linkProblem)
                        return selection with { Problems = [linkProblem] };
                    return selection;
                }

                string? ChangedLinkInputs(IReadOnlyList<OperatorActItem> before, IReadOnlyList<OperatorActItem> after) =>
                    OperatorCommandLines.PinsChanged(false, before.Select(i => i.Id).Where(links.ContainsKey), before, after, i => i.Id)
                        ? "Review the changed publication request and supply its observed link again." : null;

                return OperatorCommandLines.Replay(line, live.Ok ? live.Items : null, live.Held ?? [], "listing.json",
                    saved is not null || source is not null ? Read : null, SelectForReplay, i => i.Id, h => h.Id,
                    request, allowReplay, output, unreadable, addReady, links.Count == 0 ? null : ChangedLinkInputs).ToString();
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
            OperatorActChoice? selection = choices?.FirstOrDefault(c => c.Item == item.Id);
            string choice = selection?.Choice ?? (choices is null ? string.Empty : "wait");
            output.WriteLine($"{P(item.Id)}  [{P(item.Kind)}] {P(item.Title)}{(choice.Length == 0 ? string.Empty : "  -> " + choice)}");
            output.WriteLine($"  Signs: {P(item.Records)}");
            output.WriteLine($"  Subject: {P(item.SubjectType)} {P(item.Subject.Id)} at {P(item.Subject.Hash)}");
            foreach (OperatorClosePin basis in item.Basis) output.WriteLine($"  Basis: {P(basis.Id)} at {P(basis.Hash)}");
            foreach (OperatorActReview review in item.Reviews ?? []) output.WriteLine($"  Review {P(review.Id)} at {P(review.Hash)} by {P(review.By)}: {P(review.Outcome)}, {P(review.Independence)}, of {P(review.SubjectHash)}");
            if (item.Recommendation is not null) output.WriteLine($"  Recommendation {P(item.RecommendationHash)}: {P(item.Recommendation)}");
            foreach (string finding in item.SubjectEvidence ?? []) output.WriteLine($"  Pinned evidence: {P(finding)}");
            if (item.PublicationDestination is string destination)
            {
                output.WriteLine($"  Requested publication destination: {P(destination)}");
                if (selection?.Link is string observed)
                    output.WriteLine($"  Observed link: {DisplayText.SingleLinePreservingSpaces(observed)}");
                else if (choices is null)
                    output.WriteLine($"  To close as done, supply --link {P(item.Id)}=<observed link>.");
            }
            if (item.Dismissable) output.WriteLine("  May be dismissed with a reason.");
        }
    }
}
