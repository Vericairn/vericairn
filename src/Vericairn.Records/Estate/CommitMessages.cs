// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>
/// The estate's check of the commit messages a checked push carries (CODE-81): every message, trailers included, is matched against
/// the estate's blocked terms (<see cref="BlockedTerms"/>), and a match refuses the push or, where an estate policy of
/// <see cref="Kind"/> sets <c>blockedTerms</c> to <c>warn</c>, warns. Every pushed commit carries an exact trailer for each
/// requirement. A checked merge matches the message of the merge commit it would create
/// against the same terms at the same level. A finding names the commit and the policy, never the matched text or the trailer, so
/// that the operation recording it never repeats a term.
/// </summary>
internal static partial class CommitMessages
{
    /// <summary>The estate-policy rule kind that configures the level and the required trailers.</summary>
    internal const string Kind = "vericairn.estate/commit-messages";

    internal const string ReaderMarker = "requiresReader";

    /// <summary>The level at which a blocked term in a commit message refuses: the default.</summary>
    internal const string Refuse = "refuse";

    /// <summary>The level at which a blocked term in a commit message is reported and the change goes ahead.</summary>
    internal const string Warn = "warn";

    /// <summary>The longest trailer line a policy may require.</summary>
    internal const int MaximumTrailer = 500;

    /// <summary>A finding for a blocked term in a message.</summary>
    internal const string Term = "blocked-term";

    /// <summary>A finding for a required trailer line a message lacks.</summary>
    internal const string Missing = "trailer-missing";

    /// <summary>A finding for a trailer of the required line's token whose text differs from it.</summary>
    internal const string Altered = "trailer-altered";

    /// <summary>One required trailer line and the identity of the policy that requires it.</summary>
    internal sealed record Trailer(string Line, string Policy, bool Repository = false)
    {
        internal string Token => Line[..Line.IndexOf(':', StringComparison.Ordinal)];
    }

    /// <summary>One blocked-terms list: the identity of the policy that declares it and its normalized terms.</summary>
    internal sealed record TermList(string Policy, ImmutableArray<string> Terms);

    /// <summary>One policy's alternative exact lines. A commit supplies any one.</summary>
    internal sealed record TrailerAlternatives(string Policy, ImmutableArray<string> Lines)
    {
        internal bool MatchesToken(string line) => Lines.Any(allowed => HasToken(line, allowed.AsSpan(0, allowed.IndexOf(':', StringComparison.Ordinal))));
    }

    /// <summary>Attribution for an estate policy whose warn level is effective.</summary>
    internal sealed record WarningRelaxation(string Policy, string? Reason, string? Decision);

    /// <summary>What the estate checks: the level for blocked terms, with the policies that set it, the lists, and the required trailers.</summary>
    internal sealed record Settings(string Level, ImmutableArray<string> LevelPolicies, ImmutableArray<TermList> Lists, ImmutableArray<Trailer> Trailers)
    {
        internal ImmutableArray<TrailerAlternatives> Alternatives { get; init; } = [];
        internal ImmutableArray<WarningRelaxation> WarningRelaxations { get; init; } = [];

        internal bool RequiresTrailers => !Trailers.IsEmpty || !Alternatives.IsEmpty;

        // A replacement leaves a single exact line to satisfy every estate trailer requirement.
        internal bool AcceptsSoleTrailer(string line) => Trailers.All(required => required.Line == line)
            && Alternatives.All(group => group.Lines.Contains(line, StringComparer.Ordinal));

        /// <summary>Whether there is anything to check: a blocked term or a required trailer.</summary>
        internal bool Checks => !Lists.IsEmpty || RequiresTrailers;

        /// <summary>Settings that check nothing.</summary>
        internal static Settings None { get; } = new(Refuse, [], [], []);

        /// <summary>Exact lines to add to an operator-generated commit, choosing one from each alternative group.</summary>
        internal ImmutableArray<Trailer> RequiredTrailers => SelectTrailers([]);

        /// <summary>Recover the declared exact lines used in the original message for a retained commit's metadata proof.</summary>
        internal ImmutableArray<Trailer> RetainedTrailers(string message) =>
            SelectTrailers(CommitMessages.Trailers(message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')));

        private ImmutableArray<Trailer> SelectTrailers(string[] retained)
        {
            IEnumerable<string> terms = Lists.SelectMany(list => list.Terms);
            return [.. Trailers, .. Alternatives.Select(group => new Trailer(
                group.Lines.FirstOrDefault(line => Trailers.Any(trailer => trailer.Line == line))
                ?? group.Lines.FirstOrDefault(line => retained.Contains(line, StringComparer.Ordinal))
                ?? group.Lines.FirstOrDefault(line => Level == Warn || !HoldsBlockedTerm(line, terms))
                ?? group.Lines[0], group.Policy))];
        }

        internal Settings WithRepository(string? level, string? trailer, string policy)
        {
            Settings effective = level is not null && level != Level
                ? this with { Level = level, LevelPolicies = [policy], WarningRelaxations = [] } : this;
            return trailer is null ? effective : effective with
            {
                Trailers = trailer == "none" ? [] : [new(trailer, policy, Repository: true)],
                Alternatives = [],
            };
        }
    }

    /// <summary>
    /// One finding about one message: its commit (or what names the message, for a merge commit not yet created), its kind and the
    /// identity of the policy whose term or trailer it concerns.
    /// </summary>
    internal sealed record Finding(string Commit, string Kind, string Policy, bool Repository = false);

    /// <summary>
    /// What the estate checks now: the lists of <see cref="BlockedTerms.Lists"/>, and from each current, active policy of the estate
    /// that has started and declares a well-formed <see cref="Kind"/> rule, its level and trailer. One policy at <c>refuse</c> outweighs
    /// any at <c>warn</c>; every required trailer is required.
    /// </summary>
    internal static Settings In(EstateModel model, DateTimeOffset now, IEnumerable<RecordEnvelope>? policySnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ImmutableArray<TermList> lists = [.. BlockedTerms.Lists(model, now, policySnapshot).Select(l => new TermList(model.Chain(l.Policy)[0], l.Terms))];
        var refusing = new List<string>();
        var warnings = new List<WarningRelaxation>();
        var trailers = new List<Trailer>();
        var alternatives = new List<TrailerAlternatives>();
        foreach (RecordEnvelope policy in (policySnapshot ?? model.Current("estate-policy")).OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            if (EstateModel.BodyString(policy, "state") != "active" || !AppliesToEstate(policy.Body)
                || EstateModel.BodyString(policy, "startsAt") is string starts
                    && DateTimeOffset.TryParse(starts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset start) && start > now) continue;
            string identity = model.Chain(policy)[0];
            foreach ((JsonElement rule, long version, JsonElement parameters) in Rules(policy.Body))
            {
                if (Validate(parameters, version) is not null || version == 2 && ValidateVersionTwoReader(rule, parameters) is not null) continue;
                if (parameters.TryGetProperty("blockedTerms", out JsonElement level))
                {
                    if (level.GetString() == Refuse) refusing.Add(identity);
                    else if (version == 1) warnings.Add(new(identity, null, null));
                    else if (ValidDecision(model, policy, Text(parameters, "decision")!))
                        warnings.Add(new(identity, Text(parameters, "reason"), Text(parameters, "decision")));
                }
                if (!parameters.TryGetProperty("trailer", out JsonElement line)) continue;
                if (version == 2)
                {
                    alternatives.Add(new(identity, [.. AlternativeLines(line)]));
                }
                else if (!trailers.Any(t => t.Line == line.GetString())) trailers.Add(new(line.GetString()!, identity));
            }
        }
        bool warned = warnings.Count > 0 && refusing.Count == 0;
        return new(warned ? Warn : Refuse, [.. (warned ? warnings.Select(w => w.Policy) : refusing).Distinct(StringComparer.Ordinal)], lists, [.. trailers])
        {
            Alternatives = [.. alternatives],
            WarningRelaxations = warned ? [.. warnings.Distinct()] : [],
        };
    }

    // A reader that understands list forms but lacks version 2 rejects this field on the closed rule object.
    // Warn-only rules omit it, so older readers can ignore their parameters and keep the stricter level.
    internal static string? ValidateVersionTwoReader(JsonElement rule, JsonElement parameters)
    {
        bool declared = rule.TryGetProperty(ReaderMarker, out JsonElement marker);
        if (parameters.TryGetProperty("trailer", out _))
            return marker.ValueKind == JsonValueKind.True ? null : "Set requiresReader to true on an alternative trailer rule.";
        return declared ? "Only an alternative trailer rule sets requiresReader." : null;
    }

    /// <summary>Why a rule's parameters are malformed, or null when they are well formed.</summary>
    internal static string? Validate(JsonElement parameters, long version = 1)
    {
        if (parameters.ValueKind != JsonValueKind.Object) return "Rule parameters must be an object.";
        if (version is not (1 or 2)) return "The exact rule kind version is not installed.";
        foreach (JsonProperty property in parameters.EnumerateObject())
        {
            if (property.Name is not ("blockedTerms" or "trailer") && !(version == 2 && property.Name is ("reason" or "decision")))
                return $"Unknown commit-messages parameter: {property.Name}.";
        }
        bool level = parameters.TryGetProperty("blockedTerms", out JsonElement value);
        bool trailer = parameters.TryGetProperty("trailer", out JsonElement line);
        if (!level && !trailer) return "A commit-messages rule sets blockedTerms, trailer or both.";
        if (version == 2)
        {
            if (level && (value.ValueKind != JsonValueKind.String || value.GetString() != Warn))
                return "Version 2 sets blockedTerms to warn only.";
            if (level && (Text(parameters, "reason") is not { Length: > 0 and <= 2000 } reason || string.IsNullOrWhiteSpace(reason)
                || !Ulid.IsValid(Text(parameters, "decision"))))
                return "A warn relaxation needs a reason of up to 2,000 characters and the id of the operator's decision.";
            if (!level && (parameters.TryGetProperty("reason", out _) || parameters.TryGetProperty("decision", out _)))
                return "A reason and decision accompany only a warn relaxation.";
            if (trailer && (line.ValueKind != JsonValueKind.Array || line.GetArrayLength() == 0
                || line.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String || !IsTrailerLine(item.GetString()!))
                || AlternativeLines(line).Distinct(StringComparer.Ordinal).Count() != line.GetArrayLength()))
                return $"Version 2 trailer is a non-empty array of distinct exact trailer lines of at most {MaximumTrailer} characters each.";
            return null;
        }
        if (level && (value.ValueKind != JsonValueKind.String || value.GetString() is not (Refuse or Warn)))
            return "blockedTerms is refuse or warn.";
        if (trailer && (line.ValueKind != JsonValueKind.String || !IsTrailerLine(line.GetString()!)))
            return $"trailer is one exact trailer line of at most {MaximumTrailer} characters, a token, a colon, a space and its value, such as \"Signed-off-by: A Person <person@example.org>\".";
        return null;
    }

    // A signed historical list-form record is enough to make older published readers reject the estate.
    private static bool SignedListPrecedes(EstateModel model, RecordEnvelope policy) => model.OfType("product").Any(product =>
        GoalRules.Before(product, policy) && CheckedChangeUpgrade.IsList(product.Body) && ProductChanges.Read(product.Body) is { Count: > 0 }
        && model.HasRoleAt(product.By, Roles.Operator, product) && SignatureChecks.IsAuthentic(model, product));

    internal static string? ValidateVersionTwoReferences(EstateModel model, RecordEnvelope policy, JsonElement parameters)
    {
        if (Text(parameters, "decision") is string decision && !ValidDecision(model, policy, decision))
            return "The warn relaxation must name an operator decision recorded before this policy.";
        if (!parameters.TryGetProperty("trailer", out JsonElement alternatives)) return null;
        if (!SignedListPrecedes(model, policy))
            return "Record and sign a list-form product checked-change declaration before requiring alternative trailers.";
        return ValidateTrailerTerms(model, policy, AlternativeLines(alternatives));
    }

    private static string? ValidateTrailerTerms(EstateModel model, RecordEnvelope policy, IEnumerable<string> trailers)
    {
        RecordEnvelope[] preceding = [.. model.OfType("estate-policy").Where(record => GoalRules.Before(record, policy)), policy];
        HashSet<string> superseded = preceding.Select(record => record.Supersedes).OfType<string>().ToHashSet(StringComparer.Ordinal);
        string[] terms = [.. BlockedTerms.Lists(model, policy.AtTime, preceding.Where(record => !superseded.Contains(record.Id))).SelectMany(list => list.Terms)];
        return trailers.Any(line => HoldsBlockedTerm(line, terms)) ? "A required trailer line carries a blocked term." : null;
    }

    internal static bool HoldsBlockedTerm(string line, IEnumerable<string> terms)
    {
        string text = BlockedTerms.Normalize(line);
        return terms.Any(term => BlockedTerms.Count(text, term) > 0);
    }

    private static bool ValidDecision(EstateModel model, RecordEnvelope policy, string id) =>
        model.ById.GetValueOrDefault(id) is { Type: "decision" } decision && model.Counts(decision)
        && DecisionType.OperatorRecordedBefore(model, decision, policy);

    /// <summary>
    /// The first finding that refuses the messages, if any, and every blocked-term finding the warn level lets through, commit by commit
    /// in the given order. A blocked term is found before a trailer; each exact required trailer line is exempt from the terms, since the
    /// estate requires its exact text.
    /// </summary>
    internal static (Finding? Refusal, IReadOnlyList<Finding> Warnings) Check(Settings settings, IEnumerable<(string Commit, string Message)> messages, bool trailers = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(messages);
        IEnumerable<string> terms = settings.Lists.SelectMany(list => list.Terms);
        IEnumerable<string> exactLines = settings.Alternatives.SelectMany(group => group.Lines)
            .Concat(settings.Trailers.Where(trailer => trailer.Repository).Select(trailer => trailer.Line));
        HashSet<string> exemptExactLines = exactLines.Where(line => !HoldsBlockedTerm(line, terms)).ToHashSet(StringComparer.Ordinal);
        HashSet<string> legacyLines = settings.Trailers.Where(trailer => !trailer.Repository).Select(trailer => trailer.Line).ToHashSet(StringComparer.Ordinal);
        HashSet<string> approvedLines = exactLines.Concat(legacyLines).ToHashSet(StringComparer.Ordinal);
        var warnings = new List<Finding>();
        foreach ((string commit, string message) in messages)
        {
            string[] lines = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            string text = BlockedTerms.Normalize(string.Join('\n', lines.Where(line => !legacyLines.Contains(line.TrimEnd()) && !exemptExactLines.Contains(line))));
            if (settings.Lists.FirstOrDefault(list => list.Terms.Any(term => BlockedTerms.Count(text, term) > 0)) is TermList matched)
            {
                Finding found = new(commit, Term, matched.Policy);
                if (settings.Level != Warn) return (found, warnings);
                warnings.Add(found);
            }
            if (!trailers) continue;
            string[] block = Trailers(lines);
            string[] trimmed = block.Select(line => line.TrimEnd()).ToArray();
            foreach (Trailer required in settings.Trailers)
            {
                if ((required.Repository ? block : trimmed).Contains(required.Line, StringComparer.Ordinal)) continue;
                bool altered = required.Repository ? block.Any(line => HasToken(line, required.Token))
                    : trimmed.Any(line => line.StartsWith(required.Token + ":", StringComparison.OrdinalIgnoreCase));
                return (new(commit, altered ? Altered : Missing, required.Policy, required.Repository), warnings);
            }
            foreach (TrailerAlternatives group in settings.Alternatives)
            {
                bool altered = block.Any(line => !approvedLines.Contains(line) && group.MatchesToken(line));
                if (altered || !group.Lines.Any(line => block.Contains(line, StringComparer.Ordinal)))
                    return (new(commit, altered ? Altered : Missing, group.Policy), warnings);
            }
        }
        return (null, warnings);
    }

    /// <summary>The sentence a finding states: it names the commit and the policy, never the term or the trailer.</summary>
    internal static string Describe(Finding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        string source = finding.Repository ? "repository declaration " + finding.Policy : "estate policy " + finding.Policy;
        return finding.Kind switch
        {
            Term => $"{finding.Commit} carries a term of the estate's blocked terms (estate policy {finding.Policy}) in its message, trailers included.",
            Altered => $"{finding.Commit} carries an altered form of the trailer line {source} requires on every pushed commit.",
            _ => $"{finding.Commit} lacks the trailer line {source} requires on every pushed commit, in its closing trailers.",
        };
    }

    // The message's trailers: the lines of its last paragraph, when it has more than its subject paragraph.
    private static string[] Trailers(string[] lines)
    {
        int end = lines.Length;
        while (end > 0 && string.IsNullOrWhiteSpace(lines[end - 1])) end--;
        int start = end;
        while (start > 0 && !string.IsNullOrWhiteSpace(lines[start - 1])) start--;
        bool subjectOnly = !lines.Take(start).Any(line => !string.IsNullOrWhiteSpace(line));
        return subjectOnly ? [] : lines[start..end];
    }

    private static bool AppliesToEstate(JsonElement body) =>
        body.TryGetProperty("appliesTo", out JsonElement selection) && selection.ValueKind == JsonValueKind.Object
        && selection.TryGetProperty("kind", out JsonElement kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == "estate";

    private static bool HasToken(string line, ReadOnlySpan<char> token)
    {
        int colon = line.IndexOf(':', StringComparison.Ordinal);
        return colon >= 0 && line.AsSpan(0, colon).Trim().Equals(token, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Text(JsonElement body, string key) =>
        body.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<string> AlternativeLines(JsonElement lines) => lines.EnumerateArray().Select(line => line.GetString()!);

    private static IEnumerable<(JsonElement Rule, long Version, JsonElement Parameters)> Rules(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("rules", out JsonElement rules) || rules.ValueKind != JsonValueKind.Array) yield break;
        foreach (JsonElement rule in rules.EnumerateArray())
        {
            if (rule.ValueKind == JsonValueKind.Object && rule.TryGetProperty("kind", out JsonElement kind) && kind.ValueKind == JsonValueKind.String
                && kind.GetString() == Kind && rule.TryGetProperty("version", out JsonElement version) && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt64(out long v) && v is 1 or 2 && rule.TryGetProperty("parameters", out JsonElement parameters)) yield return (rule, v, parameters);
        }
    }

    internal static bool IsTrailerLine(string line) => line.Length <= MaximumTrailer && TrailerLine().IsMatch(line);

    // A token of letters, digits and hyphens, a colon, one space and a value without control characters or surrounding whitespace.
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9-]*: [^\s\p{Cc}](?:[^\p{Cc}]*[^\s\p{Cc}])?\z")]
    private static partial Regex TrailerLine();
}
