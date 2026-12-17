// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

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

    internal static T ReadListing<T>(string path) where T : class
    {
        using JsonDocument body = CommandContext.ReadBody(path);
        return body.RootElement.Deserialize<T>(ProtocolJson.Options)
            ?? throw new JsonException("Supply a saved operator listing.");
    }

    internal static bool ListingReadFailure(Exception exception) => exception is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or JsonException or CanonicalJsonException;

    internal static bool SameItem<T>(T saved, T current) =>
        JsonSerializer.Serialize(saved, ProtocolJson.Options) == JsonSerializer.Serialize(current, ProtocolJson.Options);

    internal static int WithListing<T>(CommandContext context, string estate, string path, Func<IEstateApi, string> refresh, Func<T, int> operation) where T : class
    {
        if (!CommandContext.IsEstate(estate)) return context.Fail(CommandContext.NotAnEstate(estate));
        T listing;
        try { listing = ReadListing<T>(path); }
        catch (Exception exception) when (ListingReadFailure(exception))
        {
            string hint = string.Empty;
            context.WithApi(estate, api => { hint = refresh(api); return CommandContext.Clean; }, readOnly: true);
            return context.Fail("Could not read the operator listing: " + Plain(exception.Message) + hint);
        }

        return operation(listing);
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
        + (root is null ? string.Empty : " The root operator can use --by " + Plain(root) + " from their own admitted device.");

    /// <summary>The only route from a refusal or listing example to a signing command.</summary>
    internal static OperatorReplayAdvice Replay<TLine, TItem>(
        TLine listing, IReadOnlyList<TItem>? live, string defaultFile, string? from,
        Func<IReadOnlyList<TItem>?>? readSource, Func<IReadOnlyList<TItem>, ResolvedReplay<TLine>>? resolve,
        Func<TLine, IReadOnlyList<TItem>, IReadOnlyList<TItem>, ReplayChange> compare,
        string? request = null, bool refresh = false, string? destination = null, bool bind = false)
        where TLine : IOperatorReplayLine<TLine>
    {
        if (resolve is null)
            return List(request, refresh, destination);
        if (live is null)
            return new(request ?? "Restore access to the estate and read the operator listing before retrying.", []);

        IReadOnlyList<TItem>? source;
        try { source = readSource is null ? live : readSource(); }
        catch (Exception exception) when (ListingReadFailure(exception)) { source = null; }
        if (source is null) return List(UnreadableListing(from), true);

        ResolvedReplay<TLine> resolved = resolve(source);
        if (!ReferenceEquals(source, live))
        {
            ResolvedReplay<TLine> current = resolve(live);
            if (resolved.Missing && !current.Missing && current.Lines.Count > 0) return Stale();
            if (resolved.Lines.Count > 0 && current.Lines.Count == 0) return List(current.Request, false);
        }
        if (resolved.Lines.Count == 0) return List(resolved.Request, false);

        var blocks = new List<string>();
        string? failure = null;
        foreach (TLine candidate in resolved.Lines)
        {
            if (!candidate.Signing)
            {
                Add(candidate.Shell());
                continue;
            }

            ReplayChange change = compare(candidate, source, live);
            if (change == ReplayChange.Membership) return Stale();
            TLine line = candidate;
            if (bind && line.From is null || refresh || line.From == "-" || change == ReplayChange.Pins)
            {
                string? file = line.From is not (null or "-") && listing.Shell().CanRefreshListing(line.From)
                    ? line.From : OperatorShellCommand.NewListingFile(defaultFile);
                if (file is null)
                {
                    failure ??= "Choose a writable filename for --out, then read the listing before retrying with --from.";
                    continue;
                }

                string? saveFailure = listing.Shell(file).TryRender(out string save);
                if (saveFailure is not null)
                {
                    failure ??= saveFailure;
                    continue;
                }

                line = line.WithSource(file);
                Add(line.Shell(), save);
            }
            else Add(line.Shell());
        }

        return blocks.Count == 0 ? List(failure ?? resolved.Request, false)
            : new(Join(resolved.Request, failure), blocks);

        void Add(OperatorShellCommand command, string? save = null)
        {
            string? reason = command.TryRender(out string line);
            if (reason is null) blocks.Add(save is null ? line : $"{save}\nthen: {line}");
            else failure ??= reason;
        }

        OperatorReplayAdvice Stale() => List(from is null
            ? "The ready items changed. Read a fresh listing and retry with --from pointing to its file."
            : "The saved listing has different ready items. Read a fresh listing and retry with --from pointing to its file.", true);

        OperatorReplayAdvice List(string? input, bool save, string? file = null)
        {
            if (file is not null && !OperatorShellCommand.CanSaveListing(file) && !listing.Shell().CanRefreshListing(file))
                return new("Choose a writable filename for --out.", []);
            if (live is null) return new(input, []);
            if (save && file is null)
            {
                file = OperatorShellCommand.NewListingFile(defaultFile);
                if (file is null) return new(Join(input, "Choose a writable filename for --out."), []);
            }

            string? reason = listing.Shell(file).TryRender(out string line);
            return reason is null ? new(input, [line]) : new(Join(input, reason), []);
        }

        static string? Join(string? first, string? second) => string.IsNullOrEmpty(first) ? second
            : string.IsNullOrEmpty(second) ? first : first + " " + second;
    }

    internal static ReplayChange CompareSelection<T>(bool all, IEnumerable<string> named,
        IReadOnlyList<T> source, IReadOnlyList<T> live, Func<T, string> id)
    {
        if (ReferenceEquals(source, live)) return ReplayChange.None;
        Dictionary<string, T> before = source.ToDictionary(id, StringComparer.Ordinal);
        Dictionary<string, T> current = live.ToDictionary(id, StringComparer.Ordinal);
        string[] chosen = [.. all ? before.Keys : named.Distinct(StringComparer.Ordinal)];
        if (chosen.Any(key => !before.ContainsKey(key) || !current.ContainsKey(key))
            || all && before.Count != current.Count)
            return ReplayChange.Membership;
        return chosen.Any(key => !SameItem(before[key], current[key])) ? ReplayChange.Pins : ReplayChange.None;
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
        }
    }

    /// <summary>A held item's reason and what clears it, each line escaped, for a refusal.</summary>
    internal static string Holding(string name, OperatorHeldItem held) =>
        $"{Plain(name)} is held, not offered{(name == held.Id ? string.Empty : " (" + Plain(held.Id) + ")")}. {Plain(held.Reason)}\n" + string.Join('\n', Lines(held.Clears));

    private static IEnumerable<string> Lines(string? text) => (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(Plain);
}

internal enum ReplayChange { None, Pins, Membership }

internal sealed record ResolvedReplay<TLine>(IReadOnlyList<TLine> Lines, string? Request = null, bool Missing = false);

internal sealed record OperatorReplayAdvice(string? Request, IReadOnlyList<string> Blocks)
{
    public override string ToString() => (string.IsNullOrEmpty(Request) ? string.Empty : "\n" + Request)
        + string.Concat(Blocks.Distinct(StringComparer.Ordinal).Select((block, i) => (i == 0 ? "\nRun: " : "\n or: ") + block));
}

internal interface IOperatorReplayLine<TLine>
{
    bool Signing { get; }
    string? From { get; }
    TLine WithSource(string file);
    OperatorShellCommand Shell(string? output = null);
}

/// <summary>From 0.9.7 (FIX-202): an operator act's command line, rendered exactly, so that a refusal prints the one that would work.</summary>
internal sealed record OperatorActLine(string? Estate, string? By, bool All, IReadOnlyList<string> Select, IReadOnlyList<string> Skip,
    IReadOnlyList<KeyValuePair<string, string>> Dismiss, string? Stake, string? From, bool Json, bool Embedded) : IOperatorReplayLine<OperatorActLine>
{
    /// <summary>Whether the line chooses anything, and so signs rather than lists.</summary>
    public bool Signing => All || Select.Count > 0 || Dismiss.Count > 0;

    public OperatorActLine WithSource(string file) => this with { From = file };

    public OperatorShellCommand Shell(string? output = null)
    {
        var line = new OperatorShellCommand(Estate, "act", Embedded);
        line.Add("--ready");
        line.Option("--by", By);
        line.Option("--from", From);
        if (All) line.Add("--all");
        foreach (string item in Select) line.Option("--select", item);
        foreach (string item in Skip) line.Option("--skip", item);
        foreach (KeyValuePair<string, string> dismissal in Dismiss) line.Option("--dismiss", dismissal.Key + "=" + dismissal.Value);
        line.Option("--stake", Stake);
        if (Json || output is not null) line.Add("--json");
        line.Option("--out", output);
        return line;
    }

    /// <summary>
    /// Every command that would carry out this request against the runtime's own ready items, as <paramref name="by"/>, the real operator:
    /// each name as the ready id it means, each item once (a dismissal before a skip before a selection), a dismissal of an item that is no
    /// request left waiting instead, either <c>--all</c> or <c>--select</c>, <c>--skip</c> only with <c>--all</c>, and <c>--from</c> only
    /// with a choice. The likelier command comes first. From the reviews of rounds 2 and 3: a command that signs is printed only when
    /// every name means exactly one ready item; a selection that could mean several gets one command for each, each signing one item the
    /// name named. Where any name means no ready item, or a skip or a dismissal could mean several, only the listing is printed, so that
    /// no printed command signs an item no one named, or one the operator meant to leave waiting.
    /// </summary>
    public ResolvedReplay<OperatorActLine> Corrections(string by, IReadOnlyList<OperatorActItem> ready, IReadOnlyList<OperatorHeldItem> held)
    {
        bool named = Select.Count > 0 || Skip.Count > 0 || Dismiss.Count > 0;
        HashSet<string> heldIds = [.. held.Select(i => i.Id)];
        (string Id, string? Key)[] items = [.. ready.Where(i => !heldIds.Contains(i.Id)).Select(i => (i.Id, i.Key)),
            .. held.Select(i => (i.Id, i.Key))];
        string[][] selects = [.. Select.Select(n => OperatorCommandLines.Means(n, items).Where(id => !heldIds.Contains(id)).ToArray())];
        string[][] skips = [.. Skip.Select(n => OperatorCommandLines.Means(n, items))];
        string[][] dismissals = [.. Dismiss.Select(d => OperatorCommandLines.Means(d.Key, items))];
        string[] waiting = [.. Skip, .. Dismiss.Select(d => d.Key)];
        string[][] waitingIds = [.. skips, .. dismissals];
        string[] none = [.. Select.Zip(selects).Where(p => p.Second.Length == 0).Select(p => p.First),
            .. waiting.Zip(waitingIds).Where(p => p.Second.Length == 0 || p.Second.All(heldIds.Contains)).Select(p => p.First)];
        string[] several = [.. waiting.Zip(waitingIds).Where(p => p.Second.Length > 1 && p.Second.Any(id => !heldIds.Contains(id))).Select(p => p.First)];
        static string Names(string[] names) => string.Join(", ", names.Distinct(StringComparer.Ordinal).Select(OperatorCommandLines.Plain));
        string[] why = [.. none.Length == 0 ? [] : new[] { "No ready item is named by " + Names(none) },
            .. several.Length == 0 ? [] : new[] { $"{Names(several)} {(several.Length == 1 ? "names" : "each name")} more than one ready item, and a skip or a dismissal must name exactly one" }];
        if (why.Length > 0)
            return new([], string.Join("; ", why) + ", so only the listing is printed and nothing is signed.", none.Length > 0);
        if (selects.Count(ids => ids.Length > 1) > 1)
            return new([], "Choose one exact item id for each ambiguous selection.");
        string input = OperatorCommandLines.DismissalInput(Dismiss, [.. dismissals.Select(ids => ids[0])]);
        if (input.Length > 0) return new([], input);
        if (dismissals.Any(ids => selects.Concat(skips).Any(other => other.Contains(ids[0], StringComparer.Ordinal)))
            || skips.Any(ids => selects.Any(other => other.Contains(ids[0], StringComparer.Ordinal))))
            return new([], "Choose whether to sign, skip, or dismiss each item and name it once.");
        IEnumerable<OperatorActLine> lines = [this with { By = by, Select = [], Skip = [], Dismiss = [] }];
        foreach (string[] ids in selects) lines = lines.SelectMany(l => ids.Select(id => l with { Select = [.. l.Select, id] }));
        foreach (string[] ids in skips) lines = lines.Select(l => l with { Skip = [.. l.Skip, ids[0]] });
        foreach ((string[] ids, string reason) in dismissals.Zip(Dismiss.Select(d => d.Value)))
            lines = lines.Select(l => ready.Single(i => i.Id == ids[0]).Dismissable
                ? l with { Dismiss = [.. l.Dismiss, new(ids[0], reason)] } : All ? l with { Skip = [.. l.Skip, ids[0]] } : l);
        return new([.. lines.SelectMany(l => l.Settled(ready, named))]);
    }

    /// <summary>The listing alone, as the operator named: what a refusal prints when a name means no one ready item.</summary>
    public OperatorActLine Unresolved(string? by) => this with { By = by, All = false, Select = [], Skip = [], Dismiss = [], Stake = null, From = null };

    // One resolved line made consistent, or the two it could mean. Where the operator named items and none is ready, only the listing:
    // never a command that signs an item no one named.
    private IEnumerable<OperatorActLine> Settled(IReadOnlyList<OperatorActItem> ready, bool named)
    {
        KeyValuePair<string, string>[] dismiss = [.. Dismiss.DistinctBy(d => d.Key, StringComparer.Ordinal)];
        string[] skip = [.. Skip.Distinct(StringComparer.Ordinal).Where(s => !dismiss.Any(d => d.Key == s))];
        string[] select = [.. Select.Distinct(StringComparer.Ordinal).Where(s => !skip.Contains(s, StringComparer.Ordinal) && !dismiss.Any(d => d.Key == s))];
        IEnumerable<OperatorActLine> lines = [this with { Dismiss = dismiss, Skip = skip, Select = select }];
        if (All && select.Length > 0) lines = lines.SelectMany(l => new[] { l with { Select = [] }, l with { All = false, Skip = [] } });
        lines = lines.SelectMany(l => l.All || l.Skip.Count == 0 ? [l]
            : l.Select.Count > 0 ? new[] { l with { Skip = [] }, l with { All = true, Select = [] } } : [l with { All = true }, l with { Skip = [] }]);
        // A saved listing without a choice: the listing alone, or, when no item was named at all, an act on its first ready item.
        lines = lines.SelectMany(l => l.Signing || l.From is null ? [l]
            : !named && ready.Count > 0 ? new[] { l with { From = null }, l with { Select = [ready[0].Id] } } : [l with { From = null }]);
        // A line left with nothing to sign is the listing.
        return lines.Select(l => l.Signing ? l : l with { From = null, Skip = [] });
    }

}

/// <summary>From 0.9.7 (FIX-202): an operator close command line, rendered exactly, so that a refusal prints the one that would work.</summary>
internal sealed record OperatorCloseLine(string? Estate, string? By, bool All, IReadOnlyList<string> Select, string? From, bool Json, bool Embedded) : IOperatorReplayLine<OperatorCloseLine>
{
    /// <summary>Whether the line selects anything, and so signs rather than lists.</summary>
    public bool Signing => All || Select.Count > 0;

    public OperatorCloseLine WithSource(string file) => this with { From = file };

    public OperatorShellCommand Shell(string? output = null)
    {
        var line = new OperatorShellCommand(Estate, "close", Embedded);
        line.Option("--from", From);
        if (All) line.Add("--all");
        foreach (string key in Select) line.Option("--select", key);
        if (Signing) line.Option("--by", By);
        if (Json || output is not null) line.Add("--json");
        line.Option("--out", output);
        return line;
    }

    /// <summary>
    /// Every command that would carry out this request against the runtime's own candidates, as <paramref name="by"/>, the real operator:
    /// each key once, either <c>--all</c> or <c>--select</c>, and <c>--from</c> only with a selection; where any key names no ready step,
    /// only the listing.
    /// </summary>
    public ResolvedReplay<OperatorCloseLine> Corrections(string by, IReadOnlyList<OperatorCloseItem> ready)
    {
        // From the review of round 3: a selection is printed only when every key names a ready step; otherwise only the listing.
        string?[] resolved = [.. Select.Select(k => ready.FirstOrDefault(i => i.Key == OperatorCommandLines.StepKey(k))?.Key)];
        string[] missing = [.. Select.Zip(resolved).Where(pair => pair.Second is null).Select(pair => pair.First).Distinct(StringComparer.Ordinal)];
        if (missing.Length > 0)
            return new([], "No ready step is named by " + string.Join(", ", missing.Select(OperatorCommandLines.Plain))
                + ", so only the listing is printed and nothing is closed.", true);
        string[] keys = [.. resolved.OfType<string>().Distinct(StringComparer.Ordinal)];
        IEnumerable<OperatorCloseLine> lines = [this with { By = by, Select = keys }];
        if (All && keys.Length > 0) lines = lines.SelectMany(l => new[] { l with { Select = [] }, l with { All = false } });
        lines = lines.SelectMany(l => l.Signing || l.From is null ? [l]
            : ready.Count > 0 ? new[] { l with { From = null }, l with { Select = [ready[0].Key] } } : [l with { From = null }]);
        return new([.. lines.Select(l => l.Signing ? l : l.Unselected)]);
    }

    /// <summary>The listing alone, as the operator asked for it.</summary>
    public OperatorCloseLine Unselected => this with { All = false, Select = [], From = null };
}
