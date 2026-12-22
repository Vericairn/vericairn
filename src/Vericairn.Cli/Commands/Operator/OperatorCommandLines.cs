// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Types;
using Vericairn.Sdk;

namespace Vericairn.Cli;

/// <summary>
/// From 0.9.7 (FIX-202, decision 01M9GCJGEW16P1KNNQYDB22HMY): the command lines operator act and operator close print, so that every
/// refusal names the exact command that would work, and a listing says how to act on it and why each held item is held. A printed command
/// is built only from what was asked and the runtime's own listing, never from a saved listing's text, and names the real operator.
/// </summary>
internal static class OperatorCommandLines
{
    /// <summary>Text from outside the command line (a record's title, a held item's reason, a saved listing) with its control and format characters shown escaped.</summary>
    internal static string Plain(string? text) => PresenceNoticeReader.Sanitize(text);

    /// <summary>The work-order key a name means: a key in any case, alone or as <c>close:&lt;key&gt;</c>; null when it means none.</summary>
    internal static string? KeyOf(string name, out bool close)
    {
        close = name.StartsWith("close:", StringComparison.OrdinalIgnoreCase);
        string key = (close ? name["close:".Length..] : name).ToUpperInvariant();
        return !key.Contains(':', StringComparison.Ordinal) && Patterns.WorkKey.IsMatch(key) ? key : null;
    }

    internal const string ReplayItemsOption = "--replay-items";

    internal static bool IsWorkKeyAlias(string name) => KeyOf(name, out bool close) is not null && !close;

    internal static string ReplayItems(OperatorSelection selection) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            selection.Names.OrderBy(pair => pair.Key, StringComparer.Ordinal))));

    /// <summary>The work-order key a name means for operator close: a key in any case, or the act's close item id <c>close:&lt;key&gt;</c>.</summary>
    internal static string StepKey(string name) => KeyOf(name, out _) ?? name;

    /// <summary>
    /// The ids a name accepts among items given as (id, work-order key): the id itself, in any case; a key alone, every item about that work
    /// order (its close item, its milestone's acceptance, its milestone result's acceptance); <c>close:&lt;key&gt;</c>, only the close item.
    /// An act takes a name only when it accepts exactly one item, ready or held.
    /// </summary>
    internal static string[] Accepts(string name, IEnumerable<(string Id, string? Key)> items)
    {
        (string Id, string? Key)[] all = [.. items];
        if (all.Any(i => i.Id == name)) return [name];
        string? key = KeyOf(name, out bool close);
        if (key is not null)
            return [.. all.Where(i => i.Id == "close:" + key || (!close && string.Equals(i.Key, key, StringComparison.Ordinal))).Select(i => i.Id).Distinct(StringComparer.Ordinal)];
        return [.. all.Where(i => string.Equals(i.Id, name, StringComparison.OrdinalIgnoreCase)).Select(i => i.Id).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The ready ids a name could mean in a printed command: what it accepts, or else the one ready item whose id after its kind is the name,
    /// such as an ask's id for its answer.
    /// </summary>
    internal static string[] Means(string name, IReadOnlyList<(string Id, string? Key)> items)
    {
        string[] accepted = Accepts(name, items);
        if (accepted.Length > 0) return accepted;
        string[] suffix = [.. items.Select(i => i.Id).Where(i => string.Equals(i[(i.IndexOf(':', StringComparison.Ordinal) + 1)..], name, StringComparison.OrdinalIgnoreCase))];
        return suffix.Length == 1 ? suffix : [];
    }

    internal static T ReadListing<T>(string path, Func<byte[]>? standardInput = null) where T : class
    {
        using JsonDocument body = CommandContext.ReadBody(path, standardInput);
        return body.RootElement.Deserialize<T>(ProtocolJson.Options)
            ?? throw new JsonException("Supply a saved operator listing.");
    }

    internal static bool ListingReadFailure(Exception exception) => exception is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or JsonException or CanonicalJsonException;

    internal static bool SameItem<T>(T saved, T current) =>
        JsonSerializer.Serialize(saved, ProtocolJson.Options) == JsonSerializer.Serialize(current, ProtocolJson.Options);

    internal static int WithListing<T>(CommandContext context, string estate, string path, Func<IEstateApi, string> refresh, Func<T, int> operation) where T : class
    {
        T listing;
        try { listing = ReadListing<T>(path, context.OperatorStandardInput); }
        catch (Exception exception) when (ListingReadFailure(exception))
        {
            string? hint = null;
            if (CommandContext.IsEstate(estate))
                context.WithApi(estate, api => { hint = refresh(api); return CommandContext.Clean; }, readOnly: true);
            return context.Fail("Could not read the operator listing: " + Plain(exception.Message)
                + (string.IsNullOrWhiteSpace(hint) ? "\n" + UnreadableListing(path) : hint));
        }

        return operation(listing);
    }

    internal static string? InputRequestWhenUnavailable<T>(string? path, string? destination) where T : class
    {
        string? output = OperatorShellCommand.OutputRequest(destination);
        if (path is null) return output;
        if (path == "-") return Join(output, UnreadableListing(path));
        try { _ = ReadListing<T>(path); }
        catch (Exception exception) when (ListingReadFailure(exception)) { return Join(output, UnreadableListing(path)); }
        return output;
    }

    internal static string UnreadableListing(string? path) => path == "-"
        ? "Supply the exact original listing on standard input, or read a fresh listing and retry with --from pointing to its file."
        : "Supply a readable UTF-8 JSON listing with --from, or read a fresh listing and retry with its file.";

    internal static string DismissalInput(IReadOnlyList<KeyValuePair<string, string>> dismissals,
        IReadOnlyList<string>? ids = null)
    {
        var inputs = new List<string>();
        for (int i = 0; i < dismissals.Count; i++)
        {
            (string name, string reason) = dismissals[i];
            // OperatorRequestCloseType validates reason with BodyReader.Text's 4,000 UTF-16 code-unit limit.
            if (reason.Length > 4000)
                inputs.Add($"Supply a shorter dismissal reason for {Plain(name)} (1 to 4,000 UTF-16 code units).");
            else if (!OperatorShellCommand.IsRepresentable(reason))
                inputs.Add($"Supply a dismissal reason for {Plain(name)} using valid Unicode text.");
        }
        var groups = dismissals.Select((d, i) => (Id: ids?[i] ?? d.Key, d.Key, d.Value))
            .GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
            if (group.Select(d => d.Value).Distinct(StringComparer.Ordinal).Skip(1).Any()
                || group.Select(d => d.Key).Distinct(StringComparer.Ordinal).Skip(1).Any())
                inputs.Add($"Choose one dismissal reason and name {Plain(group.Key)} once with --dismiss.");
        return string.Join(" ", inputs.Distinct(StringComparer.Ordinal));
    }

    internal static string EligibleSigner(string? root = null) =>
        "Choose an eligible operator with --by who can sign on their own admitted device."
        + (root is null ? string.Empty : " The root operator is " + Plain(root) + ".");

    /// <summary>
    /// The only route to a printed operator command. A signing retry keeps the typed choice. It uses the original file when
    /// only --ready is missing and its pins still work, or a new file for a refresh of an explicit choice.
    /// </summary>
    internal static OperatorReplayAdvice Replay<TItem>(IOperatorReplayLine line, IReadOnlyList<TItem>? live,
        IReadOnlyList<OperatorHeldItem> held, string defaultFile, Func<IReadOnlyList<TItem>?>? readSource,
        Func<IReadOnlyList<TItem>, IReadOnlyList<OperatorHeldItem>, OperatorSelection> select,
        Func<TItem, string> id, Func<OperatorHeldItem, string?> heldId,
        string? request, bool allowReplay, string? destination, bool unreadable, bool addReady = false,
        Func<IReadOnlyList<TItem>, IReadOnlyList<TItem>, string?>? changedInputs = null)
    {
        IReadOnlyList<TItem>? source = live;
        if (readSource is not null && !unreadable)
        {
            try { source = readSource(); }
            catch (Exception exception) when (ListingReadFailure(exception)) { source = null; }
        }
        unreadable |= readSource is not null && source is null;
        if (live is null)
            return new(Join(request, unreadable ? UnreadableListing(line.From) : null,
                OperatorShellCommand.OutputRequest(destination), "Restore access to the estate and read the operator listing before retrying."));

        OperatorSelection current = select(live, held);
        OperatorSelection original = ReferenceEquals(source, live) || source is null ? current : select(source, []);
        string[] changes = source is null ? [] : SelectionChanges(line.All, original, current, source, live, held, id, heldId);
        string? refreshInput = source is null || ReferenceEquals(source, live) ? null : changedInputs?.Invoke(source, live);
        bool choose = current.Problems.Count > 0 || original.Problems.Count > 0 || changes.Length > 0 || refreshInput is not null;
        bool allPinsChanged = line.All && source is not null && PinsChanged(line.All, original.Names.Values, source, live, id);
        string? input = Join(request, refreshInput, unreadable ? UnreadableListing(line.From) : null,
            string.Join("\n", current.Problems.Concat(changes).Distinct(StringComparer.Ordinal)),
            line.All && source is not null ? ChangedEvidence(source, live, id) : null,
            line.All ? "--all acts on the items in the listing you read." : null,
            (line.All ? changes.Length > 0 || allPinsChanged : choose) ? "Choose again from the fresh listing." : null);
        bool signing = allowReplay && line.Signing && line.By is not null && destination is null && !unreadable && !choose;

        if (signing && addReady && line.From is string originalFile && originalFile != "-" && source is not null
            && !allPinsChanged && (line.All || !PinsChanged(false, original.Names.Values, source, live, id)))
        {
            string? problem = line.Reading(originalFile).TryRender(out string corrected);
            return problem is null ? new(input, corrected) : new(Join(input, problem));
        }

        // A change in the filesystem after printing can still refuse the save. The save itself never replaces a file.
        string? file = destination ?? OperatorShellCommand.NewListingFile(line.From is null or "-" ? defaultFile : line.From);
        if (file is null || (destination is not null && !OperatorShellCommand.CanSaveListing(file)))
            return new(Join(input, OperatorShellCommand.NewOutputRequest));

        string? failure = line.Listing(file).TryRender(out string save);
        if (failure is not null) return new(Join(input, failure));
        string? retry = null;
        // A later save can include items absent from the listing the operator read.
        if (signing && !line.All && line.Reading(file, original).TryRender(out retry) is string renderFailure)
        {
            input = Join(input, renderFailure);
            retry = null;
        }

        if (!OperatorShellCommand.ListingStillNew(file))
            return new(Join(input, OperatorShellCommand.NewOutputRequest));
        if (retry is not null)
            return new(Join(input, "Read the fresh listing before running the signing command."), save + "\nthen: " + retry);

        string? form = null;
        if ((line.All || !line.Signing || line.By is null) && line.ChoiceForm(file).TryRender(out string template) is null)
            form = line.ChoiceInstructions + "\nForm (replace both placeholders): " + template;
        return new(input, save, form);
    }

    private static string ChangedEvidence<T>(IReadOnlyList<T> source, IReadOnlyList<T> live, Func<T, string> id)
    {
        if (ReferenceEquals(source, live)) return string.Empty;
        Dictionary<string, T> before = source.ToDictionary(id, StringComparer.Ordinal);
        return string.Join("\n", live.Where(item => before.TryGetValue(id(item), out T? saved) && !SameItem(saved, item))
            .Select(item => $"{Plain(id(item))} has different evidence in the current listing."));
    }

    private static string? Join(params string?[] parts)
    {
        string joined = string.Join("\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal));
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>Look up the typed names against the exact items available. A saved item and its live hold are never used in the same lookup.</summary>
    internal static OperatorSelection SelectAct(IReadOnlyList<string> names, IReadOnlyList<KeyValuePair<string, string>> dismiss,
        IReadOnlyList<OperatorActItem> items, IReadOnlyList<OperatorHeldItem> held)
    {
        Dictionary<string, OperatorActItem> ready = items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        Dictionary<string, OperatorHeldItem> holding = held.ToDictionary(i => i.Id, StringComparer.Ordinal);
        (string Id, string? Key)[] offered = [.. items.Select(i => (i.Id, i.Key)), .. held.Select(i => (i.Id, i.Key))];
        HashSet<string> dismissals = [.. dismiss.Select(entry => entry.Key)];
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (string name in names)
        {
            string[] ids = Accepts(name, offered);
            if (ids is [string id] && ready.TryGetValue(id, out OperatorActItem? item))
            {
                if (dismissals.Contains(name) && !item.Dismissable)
                    problems.Add($"Item {Plain(id)} is not a request; only a request is dismissed.");
                else if (!found.TryAdd(name, id)) problems.Add("Name each item once, in one of --select, --skip or --dismiss.");
                continue;
            }

            if (ids.Length > 1)
                problems.Add($"{Plain(name)} names more than one item: {string.Join(", ", ids.Select(Describe))}. Name the one you mean.");
            if (ids.Length == 0)
            {
                string[] means = Means(name, offered);
                problems.Add(means.Length == 1 ? $"{Plain(name)} is not an item id here; {Plain(means[0])} is."
                    : $"{Plain(name)} is not in this listing of ready items, nor held in it.");
            }
            foreach (string heldKey in ids.Where(holding.ContainsKey)) problems.Add(Holding(name, holding[heldKey]));
        }
        if (dismiss.Count > 1)
        {
            // Exact IDs may help explain a duplicate even when one spelling is only a hint.
            string[] ids = [.. dismiss.Select(entry => found.TryGetValue(entry.Key, out string? id) ? id
                : Means(entry.Key, offered) is [string hint] ? hint : null).OfType<string>()];
            if (ids.Length == dismiss.Count)
            {
                string reasons = DismissalInput(dismiss, ids);
                if (reasons.Length > 0) problems.Add(reasons);
            }
        }
        if (found.Values.Distinct(StringComparer.Ordinal).Count() != found.Count)
            problems.Add("Name each item once, in one of --select, --skip or --dismiss.");
        return new(found, problems);

        string Describe(string id) => holding.TryGetValue(id, out OperatorHeldItem? item)
            ? $"{Plain(id)} ({Plain(item.Title)}, held: {Plain(item.Hold)})"
            : $"{Plain(id)} ({Plain(ready[id].Title)}, ready)";
    }

    internal static OperatorSelection SelectClose(IReadOnlyList<string> names, IReadOnlyList<OperatorCloseItem> items,
        IReadOnlyList<OperatorHeldItem> held)
    {
        HashSet<string> ready = [.. items.Select(i => i.Key)];
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (string name in names)
        {
            string key = StepKey(name);
            if (ready.Contains(key)) found.TryAdd(name, key);
            else if (held.FirstOrDefault(i => i.Key == key) is OperatorHeldItem item) problems.Add(Holding(name, item));
            else problems.Add($"{Plain(name)} is not a finished, reviewed and unaccepted step: no current work order has that key, it has no result yet, or its result is accepted.");
        }
        return new(found, problems);
    }

    internal static string[] SelectionChanges<T>(bool all, OperatorSelection original, OperatorSelection current,
        IReadOnlyList<T> source, IReadOnlyList<T> live, IReadOnlyList<OperatorHeldItem> held, Func<T, string> id,
        Func<OperatorHeldItem, string?> heldId)
    {
        if (ReferenceEquals(source, live)) return [];
        var changes = new List<string>();
        foreach ((string name, string key) in current.Names)
        {
            if (!original.Names.TryGetValue(name, out string? previous))
                changes.Add($"{Plain(name)} is ready now but missing or ineligible in the saved listing.");
            else if (previous != key)
                changes.Add($"{Plain(name)} named {Plain(previous)} in the saved listing and now names {Plain(key)}.");
        }
        foreach (string name in original.Names.Keys.Except(current.Names.Keys, StringComparer.Ordinal))
            changes.Add($"{Plain(name)} was offered for that choice in the saved listing and is no longer offered for it.");
        if (all)
        {
            HashSet<string> before = [.. source.Select(id)], now = [.. live.Select(id)];
            foreach (string added in now.Except(before)) changes.Add($"{Plain(added)} is newly ready.");
            foreach (string removed in before.Except(now))
            {
                OperatorHeldItem? item = held.FirstOrDefault(h => heldId(h) == removed);
                changes.Add(item is null ? $"{Plain(removed)} is no longer offered." : Holding(removed, item));
            }
        }
        return [.. changes];
    }

    internal static bool PinsChanged<T>(bool all, IEnumerable<string> named,
        IReadOnlyList<T> source, IReadOnlyList<T> live, Func<T, string> id)
    {
        if (ReferenceEquals(source, live)) return false;
        Dictionary<string, T> before = source.ToDictionary(id, StringComparer.Ordinal);
        Dictionary<string, T> current = live.ToDictionary(id, StringComparer.Ordinal);
        return (all ? before.Keys.AsEnumerable() : named).Any(key => !current.TryGetValue(key, out T? item) || !SameItem(before[key], item));
    }

    /// <summary>What holds an item, as operator act and operator close list it apart from the ready ones, every outside word escaped.</summary>
    internal static void ShowHeld(TextWriter output, IReadOnlyList<OperatorHeldItem>? held, string heading)
    {
        if (held is not { Count: > 0 }) return;
        output.WriteLine($"{Plain(heading)}: {held.Count} {(held.Count == 1 ? "item" : "items")} not offered until what holds {(held.Count == 1 ? "it" : "them")} clears");
        foreach (OperatorHeldItem item in held)
        {
            output.WriteLine($"{Plain(item.Id)}  [{Plain(item.Kind)}] {Plain(item.Title)}  held: {Plain(item.Hold)}");
            output.WriteLine($"  Subject: {Plain(item.SubjectType)} {Plain(item.Subject.Id)} at {Plain(item.Subject.Hash)}");
            foreach (OperatorActReview review in item.Reviews ?? [])
                output.WriteLine($"  Held by review {Plain(review.Id)} at {Plain(review.Hash)} by {Plain(review.By)}: {Plain(review.Outcome)}, {Plain(review.Independence)}, of {Plain(review.SubjectHash)}");
            output.WriteLine($"  Why: {Plain(item.Reason)}");
            output.WriteLine("  Clears: " + string.Join("\n          ", Lines(item.Clears)));
            if (item.RecoveryCommand is { } recover)
                output.WriteLine("  Recover: " + Plain(recover));
            if (item.CompleteReviewCommand is { } reviewCommand)
            {
                output.WriteLine("  Read the complete rendering on the runtime's desktop");
                output.WriteLine("    " + Plain(reviewCommand));
            }
        }
    }

    /// <summary>A held item's reason and what clears it, each line escaped, for a refusal.</summary>
    internal static string Holding(string name, OperatorHeldItem held) =>
        $"{Plain(name)} is held, not offered{(name == held.Id ? string.Empty : " (" + Plain(held.Id) + ")")}. {Plain(held.Reason)}\n"
        + string.Join('\n', Lines(held.Clears))
        + (held.CompleteReviewCommand is { } reviewCommand ? "\nRead the complete rendering on the runtime's desktop\n" + Plain(reviewCommand) : "");

    private static IEnumerable<string> Lines(string? text) => (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(Plain);
}

internal sealed record OperatorSelection(IReadOnlyDictionary<string, string> Names, IReadOnlyList<string> Problems);

internal sealed record OperatorReplayAdvice(string? Request, string? Command = null, string? Form = null)
{
    public override string ToString() => (string.IsNullOrEmpty(Request) ? string.Empty : "\n" + Request)
        + (Command is null ? string.Empty : "\nRun: " + Command)
        + (Form is null ? string.Empty : "\n" + Form);
}

internal interface IOperatorReplayLine
{
    string? By { get; }
    bool All { get; }
    bool Signing { get; }
    string? From { get; }
    OperatorShellCommand Listing(string file);
    OperatorShellCommand Reading(string file, OperatorSelection? refreshed = null);
    OperatorShellCommand ChoiceForm(string file);
    string ChoiceInstructions { get; }
}

internal sealed record OperatorActLine(string? Estate, string? By, bool All, IReadOnlyList<string> Select, IReadOnlyList<string> Skip,
    IReadOnlyList<KeyValuePair<string, string>> Dismiss, string? Stake, string? From, bool Json, bool Embedded, string? AllArgument,
    string? EmbeddedArgument, string? ExpectedItems = null) : IOperatorReplayLine
{
    internal IReadOnlyList<KeyValuePair<string, string>> Links { get; init; } = [];

    public bool Signing => All || Select.Count > 0 || Dismiss.Count > 0;

    public string ChoiceInstructions => "Read the saved listing. Use --select to act on listed items or --all to act on the entire listing. "
        + "With --all, use --skip to leave items waiting. To dismiss a request, use --dismiss with its item ID, an equals sign, and your reason. "
        + "For each publication request chosen to sign, use --link with its item ID, an equals sign, and your observed link.";

    public OperatorShellCommand Listing(string file) =>
        (this with { All = false, AllArgument = null, Select = [], Skip = [], Dismiss = [], Links = [], Stake = null, From = null, ExpectedItems = null }).Shell(file);

    public OperatorShellCommand Reading(string file, OperatorSelection? refreshed = null) =>
        (this with { From = file, ExpectedItems = refreshed is not null && Select.Any(OperatorCommandLines.IsWorkKeyAlias)
            ? OperatorCommandLines.ReplayItems(refreshed) : ExpectedItems }).Shell();

    public OperatorShellCommand ChoiceForm(string file) =>
        (this with { By = "<operator-id>", All = false, AllArgument = null, Select = ["<item-id>"], Skip = [], Dismiss = [], Links = [],
            Stake = null, From = file, Json = false, ExpectedItems = null }).Shell();

    private OperatorShellCommand Shell(string? output = null)
    {
        var line = new OperatorShellCommand(Estate, "act", Embedded, EmbeddedArgument);
        line.Add("--ready");
        line.Option("--by", By);
        line.Option("--from", From);
        if (AllArgument is not null) line.Option("--all", AllArgument);
        else if (All) line.Add("--all");
        foreach (string item in Select) line.Option("--select", item);
        foreach (string item in Skip) line.Option("--skip", item);
        foreach (KeyValuePair<string, string> dismissal in Dismiss) line.Option("--dismiss", dismissal.Key + "=" + dismissal.Value);
        foreach (KeyValuePair<string, string> link in Links) line.Option("--link", link.Key + "=" + link.Value);
        line.Option("--stake", Stake);
        line.Option(OperatorCommandLines.ReplayItemsOption, ExpectedItems);
        if (Json || output is not null) line.Add("--json");
        line.Option("--out", output);
        return line;
    }
}

internal sealed record OperatorCloseLine(string? Estate, string? By, bool All, IReadOnlyList<string> Select,
    string? From, bool Json, bool Embedded, string? AllArgument, string? EmbeddedArgument) : IOperatorReplayLine
{
    public bool Signing => All || Select.Count > 0;

    public OperatorShellCommand Listing(string file) => (this with { From = null, All = false, AllArgument = null, Select = [] }).Shell(file);

    public string ChoiceInstructions => "Read the saved listing. Use --select to close listed work orders or --all to close the entire listing.";

    public OperatorShellCommand Reading(string file, OperatorSelection? refreshed = null) => (this with { From = file }).Shell();

    public OperatorShellCommand ChoiceForm(string file) =>
        (this with { By = "<operator-id>", All = false, AllArgument = null, Select = ["<work-order-key>"], From = file, Json = false }).Shell();

    private OperatorShellCommand Shell(string? output = null)
    {
        var line = new OperatorShellCommand(Estate, "close", Embedded, EmbeddedArgument);
        line.Option("--from", From);
        if (AllArgument is not null) line.Option("--all", AllArgument);
        else if (All) line.Add("--all");
        foreach (string key in Select) line.Option("--select", key);
        if (Signing) line.Option("--by", By);
        if (Json || output is not null) line.Add("--json");
        line.Option("--out", output);
        return line;
    }
}
