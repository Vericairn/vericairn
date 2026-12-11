// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Types;

namespace Vericairn.Cli;

/// <summary>
/// From 0.9.6 (FIX-202, decision 01M9GCJGEW16P1KNNQYDB22HMY): the command lines operator act and operator close print, so that every
/// refusal names the exact command that would work, and a listing says how to act on it and why each held item is held.
/// </summary>
internal static class OperatorCommandLines
{
    /// <summary>The placeholder an exact command keeps for what only the operator can supply.</summary>
    internal const string Operator = "<operator-id>";

    /// <summary><c>vericairn</c>, with <c>--estate</c> when the command named an estate.</summary>
    internal static string Prefix(ParseResult parse, CommandContext context) =>
        parse.GetResult(context.EstateOption) is { Implicit: false } ? "vericairn --estate " + Quote(parse.GetValue(context.EstateOption)!) : "vericairn";

    /// <summary>
    /// A word quoted for a command line when it holds a space, a quote or a shell metacharacter. A placeholder for what only the operator
    /// can supply, such as <c>&lt;operator-id&gt;</c>, stays as written.
    /// </summary>
    internal static string Quote(string value) =>
        value.Length > 2 && value[0] == '<' && value[^1] == '>' && value[1..^1].All(c => char.IsAsciiLetterLower(c) || c == '-') ? value : ServingRuntime.Quote(value);

    /// <summary>
    /// The item id a name means: a work-order key, in any case and without a kind, names its close item, so <c>FIX-12</c> is
    /// <c>close:FIX-12</c>; any other name is kept as written.
    /// </summary>
    internal static string ItemId(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains(':', StringComparison.Ordinal)) return name ?? string.Empty;
        string key = name.ToUpperInvariant();
        return Patterns.WorkKey.IsMatch(key) ? "close:" + key : name;
    }

    /// <summary>The work-order key a name means for operator close: a key in any case, or the act's close item id <c>close:KEY</c>.</summary>
    internal static string StepKey(string name)
    {
        string key = name.StartsWith("close:", StringComparison.OrdinalIgnoreCase) ? name["close:".Length..] : name;
        return Patterns.WorkKey.IsMatch(key.ToUpperInvariant()) ? key.ToUpperInvariant() : key;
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

    /// <summary>What holds an item, as operator act and operator close list it apart from the ready ones.</summary>
    internal static void ShowHeld(TextWriter output, IReadOnlyList<OperatorHeldItem>? held, string heading)
    {
        if (held is not { Count: > 0 }) return;
        output.WriteLine($"{heading}: {held.Count} {(held.Count == 1 ? "item" : "items")} not offered until what holds {(held.Count == 1 ? "it" : "them")} clears");
        foreach (OperatorHeldItem item in held)
        {
            output.WriteLine($"{item.Id}  [{item.Kind}] {item.Title}  held: {item.Hold}");
            output.WriteLine($"  Subject: {item.SubjectType} {item.Subject.Id} at {item.Subject.Hash}");
            foreach (OperatorActReview review in item.Reviews ?? []) output.WriteLine($"  Held by review {review.Id} at {review.Hash} by {review.By}: {review.Outcome}, {review.Independence}, of {review.SubjectHash}");
            output.WriteLine($"  Why: {item.Reason}");
            output.WriteLine("  Clears: " + item.Clears.ReplaceLineEndings("\n").Replace("\n", "\n          ", StringComparison.Ordinal));
        }
    }

    /// <summary>Why each name is not a ready item: held, with what holds it; another item's id written differently; or in neither list.</summary>
    internal static string NotReady(IEnumerable<string> names, IReadOnlyList<OperatorHeldItem>? held, Func<OperatorHeldItem, string> heldId,
        Func<string, string?> like, string absent)
    {
        var text = new StringBuilder();
        foreach (string name in names)
        {
            OperatorHeldItem? holding = (held ?? []).FirstOrDefault(h => heldId(h) == name);
            text.Append(holding is not null ? $"{name} is held, not offered. {holding.Reason}\n{holding.Clears}"
                : like(name) is string other ? $"{name} is not an item id here; {other} is."
                : $"{name} {absent}").Append('\n');
        }

        return text.ToString();
    }
}

/// <summary>From 0.9.6 (FIX-202): an operator act's command line, rendered exactly, so that a refusal prints the one that would work.</summary>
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
    /// Every command that would carry out this request: each item named once (a dismissal before a skip before a selection), either
    /// <c>--all</c> or <c>--select</c>, <c>--skip</c> only with <c>--all</c>, <c>--from</c> only with a choice, and <c>--by</c> on an act,
    /// <paramref name="by"/> when the operator is known and a placeholder otherwise. Where the request can mean two things, both, the
    /// likelier first.
    /// </summary>
    public IReadOnlyList<OperatorActLine> Corrections(string? by = null)
    {
        KeyValuePair<string, string>[] dismiss = [.. Dismiss.DistinctBy(d => d.Key, StringComparer.Ordinal)];
        string[] skip = [.. Skip.Distinct(StringComparer.Ordinal).Where(s => !dismiss.Any(d => d.Key == s))];
        string[] select = [.. Select.Distinct(StringComparer.Ordinal).Where(s => !skip.Contains(s, StringComparer.Ordinal) && !dismiss.Any(d => d.Key == s))];
        IEnumerable<OperatorActLine> lines = [this with { Dismiss = dismiss, Skip = skip, Select = select }];
        if (All && select.Length > 0) lines = lines.SelectMany(l => new[] { l with { Select = [] }, l with { All = false, Skip = [] } });
        lines = lines.SelectMany(l => l.All || l.Skip.Count == 0 ? [l]
            : l.Select.Count > 0 ? new[] { l with { Skip = [] }, l with { All = true, Select = [] } } : [l with { All = true }, l with { Skip = [] }]);
        lines = lines.SelectMany(l => !l.Acting && l.From is not null ? new[] { l with { From = null }, l with { Select = ["<item>"] } } : [l]);
        return [.. lines.Select(l => l.Acting && l.By is null ? l with { By = by ?? OperatorCommandLines.Operator } : l)];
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

/// <summary>From 0.9.6 (FIX-202): an operator close command line, rendered exactly, so that a refusal prints the one that would work.</summary>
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

    /// <summary>Every command that would carry out this request: each key once, either <c>--all</c> or <c>--select</c>, <c>--from</c> only with a selection and <c>--by</c> with one.</summary>
    public IReadOnlyList<string> Corrections(string? by = null)
    {
        IEnumerable<OperatorCloseLine> lines = [this with { Select = [.. Select.Distinct(StringComparer.Ordinal)] }];
        if (All && Select.Count > 0) lines = lines.SelectMany(l => new[] { l with { Select = [] }, l with { All = false } });
        lines = lines.SelectMany(l => !l.Closing && l.From is not null ? new[] { l with { From = null }, l with { Select = ["<key>"] } } : [l]);
        return [.. lines.Select(l => (l.Closing && l.By is null ? l with { By = by ?? OperatorCommandLines.Operator } : l).ToString())];
    }

    /// <summary>The listing saved to the line's own file (or closing.json), then the selection from it.</summary>
    public string Rebind()
    {
        string file = From is null or "-" ? "closing.json" : From;
        return $"{Prefix} operator close --json > {OperatorCommandLines.Quote(file)}\nthen: {this with { From = file, Json = Json }}";
    }
}
