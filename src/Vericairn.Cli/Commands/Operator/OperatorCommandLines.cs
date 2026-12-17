// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Types;
using Vericairn.Sdk;

namespace Vericairn.Cli;

/// <summary>
/// From 0.9.7 (FIX-202, decision 01M9GCJGEW16P1KNNQYDB22HMY): the command lines operator act and operator close print, so that every
/// refusal names the exact command that would work, and a listing says how to act on it and why each held item is held. A printed command
/// is built only from what was asked and the runtime's own listing, never from a saved listing's text, and names the real operator.
/// </summary>
internal static partial class OperatorCommandLines
{
    /// <summary>
    /// <c>vericairn</c>, with <c>--estate</c> when the command named an estate. A trailing separator is left off the folder, since Windows
    /// PowerShell 5.1 hands a quoted word that ends in a backslash to a program with its closing quote escaped.
    /// </summary>
    internal static string Prefix(ParseResult parse, CommandContext context) =>
        parse.GetResult(context.EstateOption) is { Implicit: false }
            ? "vericairn --estate " + Quote(Path.TrimEndingDirectorySeparator(parse.GetValue(context.EstateOption)!)) : "vericairn";

    /// <summary>
    /// A word as the operator's shell reads it back exactly: on Windows, PowerShell (5.1 or 7), which the install guide and the operator
    /// guide name as the shell for Vericairn there; elsewhere, a POSIX shell.
    /// </summary>
    internal static string Quote(string value) => OperatingSystem.IsWindows() ? QuotePowerShell(value) : QuotePosix(value);

    /// <summary>
    /// A word as a POSIX shell reads it back exactly: as written when it holds only safe characters, otherwise in single quotes, inside
    /// which nothing expands, not <c>$</c>, the backtick, the backslash or an interactive shell's history <c>!</c>; a single quote is written
    /// <c>'\''</c>. A control or format character, such as a bidirectional override, cannot be shown safely, so it is shown escaped. A
    /// placeholder for what only the operator can supply, such as <c>&lt;your reason&gt;</c> inside a dismissal, is quoted with the rest.
    /// </summary>
    internal static string QuotePosix(string value)
    {
        if (value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '=' or '@' or '%' or '+' or ',')) return value;
        return Quoted(value, rune => rune.Value == '\'' ? "'\\''" : null);
    }

    /// <summary>
    /// From 0.9.7 (FIX-202, the merge queue's Windows run): a word as PowerShell 5.1 and 7 read it back exactly in argument mode. As written
    /// when it holds only letters, digits, <c>-</c>, <c>_</c>, <c>.</c>, <c>/</c>, <c>\</c>, <c>:</c> and <c>=</c>, none of which PowerShell
    /// treats specially there, so a Windows path keeps its backslashes, and is not a number PowerShell would convert, such as <c>1e5</c>
    /// or <c>10MB</c>. Otherwise in single quotes, inside which nothing expands, not <c>$</c>, the backtick or a double quote, and the
    /// backslash is an ordinary character; a single quote, and each typographic single quote PowerShell also reads as one, is written
    /// twice. A control or format character is shown escaped, as <see cref="QuotePosix"/> shows it.
    /// </summary>
    internal static string QuotePowerShell(string value)
    {
        if (value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or '\\' or ':' or '=')
            && !PowerShellNumber().IsMatch(value)) return value;
        return Quoted(value, rune => rune.Value is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B' ? rune.ToString() + rune.ToString() : null);
    }

    // A word in single quotes, each rune as written unless the shell's own rule writes it otherwise; control and format characters escaped.
    private static string Quoted(string value, Func<Rune, string?> written)
    {
        var quoted = new StringBuilder("'");
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (written(rune) is string special) quoted.Append(special);
            else if (Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
                quoted.Append(PresenceNoticeReader.Sanitize(rune.ToString()));
            else quoted.Append(rune.ToString());
        }

        return quoted.Append('\'').ToString();
    }

    // A bare word PowerShell's argument mode would read as a number: decimal, hexadecimal or with an exponent, a type suffix or a
    // multiplier such as KB or MB.
    [System.Text.RegularExpressions.GeneratedRegex(@"^[+-]?(0x[0-9a-f]+|[0-9]+(\.[0-9]*)?(e[+-]?[0-9]+)?|\.[0-9]+(e[+-]?[0-9]+)?)[a-z]{0,4}$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex PowerShellNumber();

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

    /// <summary>
    /// The commands that would work, one block for each alternative: <c>Run:</c> before the first and <c>or:</c> before the others. A block
    /// of two lines saves a listing first, then acts <c>--from</c> it.
    /// </summary>
    internal static string Run(IEnumerable<string> blocks)
    {
        var text = new StringBuilder();
        foreach (string block in blocks.Distinct(StringComparer.Ordinal)) text.Append(text.Length == 0 ? "\nRun: " : "\n or: ").Append(block);
        return text.ToString();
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

/// <summary>From 0.9.7 (FIX-202): an operator act's command line, rendered exactly, so that a refusal prints the one that would work.</summary>
internal sealed record OperatorActLine(string Prefix, string? By, bool All, IReadOnlyList<string> Select, IReadOnlyList<string> Skip,
    IReadOnlyList<KeyValuePair<string, string>> Dismiss, string? Stake, string? From, bool Json)
{
    /// <summary>Whether the line chooses anything, and so signs rather than lists.</summary>
    public bool Acting => All || Select.Count > 0 || Dismiss.Count > 0;

    /// <summary>The same operator's listing, saved as the act reads it.</summary>
    public string Listing => $"{Prefix} operator act --ready{(By is null ? string.Empty : " --by " + OperatorCommandLines.Quote(By))} --json";

    /// <inheritdoc />
    public override string ToString()
    {
        var words = new List<string> { Prefix, "operator", "act", "--ready" };
        if (By is not null) words.AddRange(["--by", OperatorCommandLines.Quote(By)]);
        if (From is not null) words.AddRange(["--from", OperatorCommandLines.Quote(From)]);
        if (All) words.Add("--all");
        foreach (string item in Select) words.AddRange(["--select", OperatorCommandLines.Quote(item)]);
        foreach (string item in Skip) words.AddRange(["--skip", OperatorCommandLines.Quote(item)]);
        foreach (KeyValuePair<string, string> dismissal in Dismiss) words.AddRange(["--dismiss", OperatorCommandLines.Quote(dismissal.Key + "=" + dismissal.Value)]);
        if (Stake is not null) words.AddRange(["--stake", Stake]);
        if (Json) words.Add("--json");
        return string.Join(' ', words);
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
    public IReadOnlyList<OperatorActLine> Corrections(string by, IReadOnlyList<OperatorActItem> ready)
    {
        bool named = Select.Count > 0 || Skip.Count > 0 || Dismiss.Count > 0;
        (string Id, string? Key)[] items = [.. ready.Select(i => (i.Id, i.Key))];
        string[][] selects = [.. Select.Select(n => OperatorCommandLines.Means(n, items))];
        string[][] skips = [.. Skip.Select(n => OperatorCommandLines.Means(n, items))];
        string[][] dismissals = [.. Dismiss.Select(d => OperatorCommandLines.Means(d.Key, items))];
        if (selects.Any(ids => ids.Length == 0) || skips.Any(ids => ids.Length != 1) || dismissals.Any(ids => ids.Length != 1)) return [Unresolved(by)];
        IEnumerable<OperatorActLine> lines = [this with { By = by, Select = [], Skip = [], Dismiss = [] }];
        foreach (string[] ids in selects) lines = lines.SelectMany(l => ids.Select(id => l with { Select = [.. l.Select, id] }));
        foreach (string[] ids in skips) lines = lines.Select(l => l with { Skip = [.. l.Skip, ids[0]] });
        foreach ((string[] ids, string reason) in dismissals.Zip(Dismiss.Select(d => d.Value)))
            lines = lines.Select(l => ready.Single(i => i.Id == ids[0]).Dismissable
                ? l with { Dismiss = [.. l.Dismiss, new(ids[0], reason)] } : All ? l with { Skip = [.. l.Skip, ids[0]] } : l);
        return [.. lines.SelectMany(l => l.Settled(ready, named))];
    }

    /// <summary>
    /// The names, as typed, that leave only the listing: those that mean no ready item, and the skips and dismissals that could mean more
    /// than one.
    /// </summary>
    public (string[] None, string[] Several) UnresolvedNames(IReadOnlyList<OperatorActItem> ready)
    {
        (string Id, string? Key)[] items = [.. ready.Select(i => (i.Id, i.Key))];
        string[] waiting = [.. Skip.Concat(Dismiss.Select(d => d.Key))];
        return ([.. Select.Concat(waiting).Where(n => OperatorCommandLines.Means(n, items).Length == 0).Distinct(StringComparer.Ordinal)],
            [.. waiting.Where(n => OperatorCommandLines.Means(n, items).Length > 1).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>The listing alone, as the operator named: what a refusal prints when a name means no one ready item.</summary>
    public OperatorActLine Unresolved(string by) => this with { By = by, All = false, Select = [], Skip = [], Dismiss = [], Stake = null, From = null };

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
        lines = lines.SelectMany(l => l.Acting || l.From is null ? [l]
            : !named && ready.Count > 0 ? new[] { l with { From = null }, l with { Select = [ready[0].Id] } } : [l with { From = null }]);
        // A line left with nothing to sign is the listing.
        return lines.Select(l => l.Acting ? l : l with { From = null, Skip = [] });
    }

    /// <summary>
    /// The blocks <see cref="OperatorCommandLines.Run"/> prints for these lines. An act without <c>--from</c> where there is no terminal to
    /// confirm it, or where <paramref name="bind"/> asks, saves the listing to the line's own saved file (or listing.json) and acts from it.
    /// </summary>
    public static string Run(IEnumerable<OperatorActLine> lines, bool terminal, bool bind = false) => OperatorCommandLines.Run(lines.Select(l =>
    {
        if (!l.Acting || (l.From is not null && !bind) || (terminal && !bind)) return l.ToString();
        string file = l.From is null or "-" ? "listing.json" : l.From;
        return $"{l.Listing} > {OperatorCommandLines.Quote(file)}\nthen: {l with { From = file }}";
    }));
}

/// <summary>From 0.9.7 (FIX-202): an operator close command line, rendered exactly, so that a refusal prints the one that would work.</summary>
internal sealed record OperatorCloseLine(string Prefix, string? By, bool All, IReadOnlyList<string> Select, string? From, bool Json)
{
    /// <summary>Whether the line selects anything, and so signs rather than lists.</summary>
    public bool Closing => All || Select.Count > 0;

    /// <inheritdoc />
    public override string ToString()
    {
        var words = new List<string> { Prefix, "operator", "close" };
        if (From is not null) words.AddRange(["--from", OperatorCommandLines.Quote(From)]);
        if (All) words.Add("--all");
        foreach (string key in Select) words.AddRange(["--select", OperatorCommandLines.Quote(key)]);
        if (By is not null && Closing) words.AddRange(["--by", OperatorCommandLines.Quote(By)]);
        if (Json) words.Add("--json");
        return string.Join(' ', words);
    }

    /// <summary>
    /// Every command that would carry out this request against the runtime's own candidates, as <paramref name="by"/>, the real operator:
    /// each key once, either <c>--all</c> or <c>--select</c>, and <c>--from</c> only with a selection; where any key names no ready step,
    /// only the listing.
    /// </summary>
    public IReadOnlyList<string> Corrections(string by, IReadOnlyList<OperatorCloseItem> ready)
    {
        // From the review of round 3: a selection is printed only when every key names a ready step; otherwise only the listing.
        string?[] resolved = [.. Select.Select(k => ready.FirstOrDefault(i => i.Key == OperatorCommandLines.StepKey(k))?.Key)];
        if (resolved.Any(k => k is null)) return [Listing];
        string[] keys = [.. resolved.OfType<string>().Distinct(StringComparer.Ordinal)];
        IEnumerable<OperatorCloseLine> lines = [this with { By = by, Select = keys }];
        if (All && keys.Length > 0) lines = lines.SelectMany(l => new[] { l with { Select = [] }, l with { All = false } });
        lines = lines.SelectMany(l => l.Closing || l.From is null ? [l]
            : ready.Count > 0 ? new[] { l with { From = null }, l with { Select = [ready[0].Key] } } : [l with { From = null }]);
        return [.. lines.Select(l => (l.Closing ? l : l with { From = null }).ToString())];
    }

    /// <summary>The listing alone, as the operator asked for it.</summary>
    public string Listing => (this with { All = false, Select = [], From = null }).ToString();

    /// <summary>The listing saved to the line's own file (or closing.json), then the selection from it.</summary>
    public string Rebind()
    {
        string file = From is null or "-" ? "closing.json" : From;
        return $"{Prefix} operator close --json > {OperatorCommandLines.Quote(file)}\nthen: {this with { From = file }}";
    }
}
