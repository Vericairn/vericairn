// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.History;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;

namespace Vericairn.Records.Types;

/// <summary>What an attempt submits: a claim to inspect, never an accepted state.</summary>
public sealed class ResultType : IRecordType
{
    /// <summary>Allowed outcomes.</summary>
    public static readonly ImmutableArray<string> Outcomes = ["completed", "partial", "blocked", "abandoned"];

    /// <summary>Allowed check outcomes.</summary>
    public static readonly ImmutableArray<string> CheckOutcomes = ["passed", "failed", "skipped", "not-performed"];

    /// <summary>
    /// An output's location carries a URL scheme. From 0.9.2 the write boundary refuses a new result with this finding; a result
    /// already in the estate remains readable. Signed history can place it at or before the rule began.
    /// </summary>
    internal const string OutputSchemeCode = "result.output-scheme";

    /// <inheritdoc />
    public string Name => "result";

    /// <inheritdoc />
    public string Summary => "What an attempt submits: outcome, summary, outputs by hash, evidence, checks performed or not, limitations, unresolved external effects and the next permitted step. A claim to inspect; acceptance is a separate record pinned to this exact result.";

    /// <inheritdoc />
    public string? SubjectType => "attempt";

    /// <inheritdoc />
    public bool SubjectHashRequired => true;

    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("outcome", string.Join('|', Outcomes), true, "completed when the brief's outcome was produced; partial when usable work exists but the outcome was not reached; blocked or abandoned otherwise."),
        new("summary", "string", true, "What was done and what changed."),
        new("outputs", "object[]", true, "name, hash (sha256 of the bytes), optional bytes, mediaType and location (repository-relative; verified when the file is present); may be empty. From format 3 an optional section contains id and document (an exact living-document reference); hash and bytes then identify that section's payload."),
        new("evidence", "object[]", true, "summary, optional hash and location; may be empty."),
        new("checks", "object[]", true, "name, outcome (passed|failed|skipped|not-performed), summary; may be empty."),
        new("limitations", "string[]", true, "What the result does not establish; may be empty."),
        new("unresolvedEffects", "string[]", true, "External effects whose outcome is not known and must be reconciled before any retry; may be empty."),
        new("nextStep", "string", true, "The next permitted step for whoever continues, or 'none'."),
        new("provenance", "object", false, ProducedBy.Description, 3),
        new("progressClaim", "object", false, "The last agent claim retained as context: phase, note, at, optional typed progress and statusText. Never evidence of completion or acceptance.", 3),
        new("duties", "object[]", false, "Exact originating policy, rule, tagged occurrence, examined subject, scope, coverage and supporting proof bindings. This is a signed claim, not acceptance.", 3),
        new("change", "object", false, "From 0.9.4, the change the result names: repository (the identity of the estate or of a repository resource), base and head (40-hex commits) and target (the branch it integrates into). The runtime derives its changed paths from the registered clone, without rename detection; a missing commit makes them unavailable, never empty. Its assignment is released once the change is integrated. A reader lacking the field refuses the result.", 3),
        new("decision", "object", false, "From 0.9.4, the decision of a run's decision step, recorded by the principal holding its assignment: paths (the path or paths of the step's transition it takes), reasons, and evidence, each {type, id, hash} of an exact record. Only a completed result of an assignment of a decision step whose role decides its transition carries it; a decision the flow requires of a person, or one never delegated, is a person's. Distinct from the estate's decision records, and it performs nothing reserved. A reader lacking the field shows the record and reads the step undecided.", 3),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        DispatchAuthority.RefuseWork(context);
        BodyReader body = context.Body;
        DutyRecords.Results(context);
        string? outcome = body.Enum("outcome", true, Outcomes);
        body.Text("summary", true, 8000);
        bool failedCheck = false;
        List<string> schemes = [];
        foreach ((BodyReader output, int index) in (body.NestedArray("outputs", true, allowEmpty: true) ?? []).Select((o, i) => (o, i)))
        {
            output.Text("name", true, 300);
            string? hash = output.Hash("hash", true);
            long? bytes = output.Number("bytes", false, 0, 1L << 40);
            output.Text("mediaType", false, 100);
            string? location = output.Text("location", false, 500);
            bool section = TemplateRecords.Output(context, output, hash, bytes, location);
            output.NoOtherKeys();
            if (!section && VerifyOutput(context, output, hash, bytes, location) is string scheme) schemes.Add($"outputs[{index}] ({scheme})");
        }

        if (schemes.Count > 0)
        {
            string location = context.Location + "#body.outputs";
            string message = SchemeMessage(schemes);
            if (OutputRuleWitness(context.Model, context.Record) is { } witness)
            {
                context.Findings.Info(OutputSchemeCode, location, message +
                    $" Historical: checkpoint {witness.Result} witnessed these exact bytes no later than checkpoint {witness.Start}, the first to list migration {witness.Migration} to 0.9.2. A result written between that migration and that checkpoint reads the same, since no claimed time decides it.");
            }
            else
            {
                context.Findings.Warning(OutputSchemeCode, location, message);
            }
        }

        foreach (BodyReader evidence in body.NestedArray("evidence", true, allowEmpty: true) ?? [])
        {
            evidence.Text("summary", true, 2000);
            evidence.Hash("hash", false);
            evidence.Text("location", false, 500);
            evidence.NoOtherKeys();
        }

        foreach (BodyReader check in body.NestedArray("checks", true, allowEmpty: true) ?? [])
        {
            check.Text("name", true, 300);
            string? checkOutcome = check.Enum("outcome", true, CheckOutcomes);
            check.Text("summary", true, 2000);
            check.NoOtherKeys();
            failedCheck |= checkOutcome == "failed";
        }

        body.StringArray("limitations", true, allowEmpty: true, maxItemLength: 2000);
        body.StringArray("unresolvedEffects", true, allowEmpty: true, maxItemLength: 2000);
        body.Text("nextStep", true, 2000);
        if (body.Since(3, "progressClaim") && body.Nested("progressClaim", false) is BodyReader claim)
        {
            claim.Text("phase", true, 100, Patterns.Slug, "a stable lower-case phase name");
            claim.Text("note", true, 2000);
            claim.Timestamp("at", true);
            claim.Flag("completed", false);
            context.RequireReference("progressClaim.record", claim.Ulid("record", false), "work-progress");
            ProgressReporting.Claim(claim);
            claim.NoOtherKeys();
        }
        ProducedBy.Read(context, body);
        Change(context, body);
        FlowDecisions.Validate(context, body, outcome);
        body.NoOtherKeys();
        if (outcome == "completed" && failedCheck)
        {
            // The reviewer's acceptance answers the failed check, through its causal pin or its recorded order.
            RecordEnvelope? acceptance = AcceptanceAfter(context.Model, context.Record);
            if (acceptance is null)
            {
                context.Warning("result.checks", "The result claims completed while a check failed; the reviewer decides whether that is acceptable.");
            }
            else
            {
                string accepted = acceptance.Subject!.Id == context.Record.Id ? "this result" : $"its work order {EstateModel.BodyString(context.Model.ById[acceptance.Subject.Id], "key")}";
                bool self = acceptance.Body.TryGetProperty("self", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
                context.Findings.Info("result.checks-accepted", context.Location, $"The result claims completed while a check failed, and acceptance {acceptance.Id} accepts {accepted}; it is {(self ? "a self-acceptance" : "not a self-acceptance")}.");
            }
        }

        if (context.Principal(context.Record.By) is null)
        {
            context.Error("result.author", $"Submitting principal {context.Record.By} has no principal record.");
            return;
        }

        RecordEnvelope? attempt = context.Record.Subject is null ? null : context.Find(context.Record.Subject.Id);
        if (attempt is null || attempt.Type != "attempt")
        {
            return;
        }

        if (attempt.By != context.Record.By)
        {
            context.Error("result.contributor", $"A result is submitted by the principal that made the attempt ({attempt.By}), not by {context.Record.By}.");
        }

        if (context.Model.IsCurrent(context.Record) && context.Model.About(attempt.Id, Name).Any(other => context.Model.IsCurrent(other) && other.Id != context.Record.Id))
        {
            context.Error("result.duplicate", "Another current result exists for the same attempt; a corrected result supersedes the earlier one instead of standing beside it.");
        }
    }

    /// <summary>The longest target branch name a change names.</summary>
    internal const int MaxTargetLength = 200;

    /// <summary>
    /// From 0.9.4 (CODE-73; the estate's design/measured-work.md §§ 5 and 6), the optional change a result names, additive in format 3:
    /// the repository by its identity, the base and head commits and the target branch.
    /// </summary>
    private static void Change(ValidationContext context, BodyReader body)
    {
        if (!body.Since(3, "change") || body.Nested("change", false) is not BodyReader change)
        {
            return;
        }

        string? repository = change.Ulid("repository", true);
        if (repository is not null && !AssignmentOverlaps.IsRepository(context.Model, repository))
        {
            change.RelationshipError("result.change", "repository", "The repository is the identity of the estate or of a repository resource: the first record of its lineage.");
        }

        change.Text("base", true, 40, Patterns.Commit, "a 40-character lower-case hex commit id");
        change.Text("head", true, 40, Patterns.Commit, "a 40-character lower-case hex commit id");
        string? target = change.Text("target", true, MaxTargetLength);
        if (target is not null && !AssignmentOverlaps.IsBranch(target))
        {
            change.Error("result.change", "target", "The target is a branch name: no whitespace, control character, '..', '~', '^', ':', '?', '*', '[', '\\' or leading '-', and no leading, trailing or doubled slash.");
        }

        change.NoOtherKeys();
    }

    /// <summary>
    /// An exact hash pin establishes that the acceptance saw the result, regardless of clocks or identifier order. An acceptance
    /// of its work order instead uses recorded time with the identifier as a deterministic tie-break. The latest qualifying
    /// current acceptance is selected by that same deterministic ordering; null when there is none.
    /// </summary>
    private static RecordEnvelope? AcceptanceAfter(EstateModel model, RecordEnvelope result)
    {
        RecordEnvelope? order = WorkView.OrderOfResult(model, result);
        IReadOnlyList<string> orders = order is null ? [] : model.Chain(model.Latest(order));
        return model.Current("acceptance")
            .Where(a => a.Subject is { } subject &&
                ((subject.Id == result.Id && subject.Hash == result.ComputedHash) ||
                 (subject.Type == "work-order" && orders.Contains(subject.Id, StringComparer.Ordinal) &&
                  (string.CompareOrdinal(a.At, result.At) > 0 || (a.At == result.At && string.CompareOrdinal(a.Id, result.Id) > 0)))))
            .OrderBy(a => a.At, StringComparer.Ordinal).ThenBy(a => a.Id, StringComparer.Ordinal)
            .LastOrDefault();
    }

    /// <summary>
    /// The outputs of a result whose locations carry a URL scheme, as the one warning validation reports for them; null when none does.
    /// Section outputs are left to the section rule, which requires the declared document path.
    /// </summary>
    internal static Finding? OutputSchemeFinding(RecordEnvelope result, string location)
    {
        if (!result.Body.TryGetProperty("outputs", out JsonElement outputs) || outputs.ValueKind != JsonValueKind.Array) return null;
        List<string> schemes = [];
        int index = 0;
        foreach (JsonElement output in outputs.EnumerateArray())
        {
            if (output.ValueKind == JsonValueKind.Object && !output.TryGetProperty("section", out _) && output.TryGetProperty("location", out JsonElement path)
                && path.ValueKind == JsonValueKind.String && Scheme(path.GetString()!) is string scheme)
            {
                schemes.Add($"outputs[{index}] ({scheme})");
            }

            index++;
        }

        return schemes.Count == 0 ? null : new(Severity.Warning, OutputSchemeCode, location + "#body.outputs", SchemeMessage(schemes));
    }

    /// <summary>
    /// The exact result, and the migration that began the rule, must both be witnessed by the signed checkpoint graph, the result no
    /// later than the first checkpoint that lists the migration. No claimed record time decides it (decision 01M7NC0F35X707YE133WTPQ74M),
    /// so a result written between the migration and that checkpoint reads the same, and the finding says so.
    /// </summary>
    private static (string Result, string Migration, string Start)? OutputRuleWitness(EstateModel model, RecordEnvelope result)
    {
        const string pin = "release 0.9.2";
        HistoryState history = SignedHistory.Of(model);
        if (!history.InventoriesRead || !history.Listings.TryGetValue(result.Id, out IReadOnlyList<string>? resultListings))
            return null;

        // In an estate without checkpoints at upgrade, the adoption at this pin is the first signed inventory.
        RecordEnvelope[] migrations = [.. model.OfType("migration").Where(model.Counts)];
        foreach (RecordEnvelope migration in migrations.Where(m => EstateModel.BodyString(m, "toPin") == pin))
        {
            if (!history.Listings.TryGetValue(migration.Id, out IReadOnlyList<string>? migrationListings)) continue;
            foreach (string start in migrationListings)
            {
                if (EstateModel.BodyString(model.ById[start], "trigger") is not ("upgrade" or "adoption")) continue;
                var ancestors = new HashSet<string>(StringComparer.Ordinal);
                var pending = new Stack<string>(history.Predecessors.GetValueOrDefault(start) ?? []);
                while (pending.TryPop(out string? previous))
                    if (ancestors.Add(previous))
                        foreach (string id in history.Predecessors.GetValueOrDefault(previous) ?? []) pending.Push(id);

                if (migrationListings.Any(ancestors.Contains)) continue;
                ancestors.Add(start);
                if (migrations.Any(m => EstateModel.BodyString(m, "fromPin") == pin && EstateModel.BodyString(m, "toPin") != pin
                    && (history.Listings.GetValueOrDefault(m.Id) ?? []).Any(ancestors.Contains)))
                    continue;
                if (resultListings.FirstOrDefault(ancestors.Contains) is { } witnessed)
                    return (witnessed, migration.Id, start);
            }
        }

        return null;
    }

    /// <summary>The URL scheme a location begins with, colon included, such as https:; null for a path.</summary>
    private static string? Scheme(string location)
    {
        int colon = location.IndexOf(':', StringComparison.Ordinal);
        if (colon < 1 || !char.IsAsciiLetter(location[0])) return null;
        for (int i = 1; i < colon; i++)
        {
            char c = location[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.')) return null;
        }

        return location[..(colon + 1)];
    }

    private static string SchemeMessage(IReadOnlyList<string> schemes) =>
        $"Output locations carry a URL scheme: {string.Join(", ", schemes)}. An output's location is a repository-relative path; name an external reference in the result's evidence instead. From 0.9.2 a new result with such a location is refused; a result already in the estate keeps its reading.";

    /// <summary>Checks an output's location and the file at it; returns the URL scheme the location carries, which names no file, or null.</summary>
    private static string? VerifyOutput(ValidationContext context, BodyReader output, string? hash, long? bytes, string? location)
    {
        if (location is null)
        {
            return null;
        }

        if (Path.IsPathRooted(location) || location.Contains("..", StringComparison.Ordinal) || location.Contains('\\', StringComparison.Ordinal))
        {
            output.Error("result.output-path", "location", "Output locations are repository-relative paths with forward slashes.");
            return null;
        }

        if (Scheme(location) is string scheme)
        {
            return scheme;
        }

        if (context.CheckingBody) return null;

        // Retained results may spell a relative location with "./" or repeated separators.
        string relative = string.Join('/', location.Split('/').Where(part => part is not ("" or ".")));
        if (context.Model.Root.Length == 0 || !EstateFiles.IsSafeRelativePath(relative))
        {
            return null;
        }

        try
        {
            using FileStream? file = EstateFiles.TryOpen(context.Model.Root, relative, missingForDirectory: true);
            if (file is null || location.EndsWith('/') || location.EndsWith("/.", StringComparison.Ordinal)) return null;

            // A result names the exact bytes it produced. The path may legitimately change later (a manifest is re-pinned,
            // a document is revised), so drift is reported as information; the CLI refuses a mismatch at authoring time.
            if ((hash is not null && ContentHash.Sha256Stream(file) != hash) || (bytes is not null && file.Length != bytes.Value))
            {
                context.Findings.Info("result.output-changed", output.Location, $"The file at {location} no longer has the hash or size this result recorded; the result names the bytes it produced, not the path's current content.");
            }
        }
        catch (EstatePathRefusedException refused) when (EstateFiles.ReportInCloneLoadLink(context.Model.Root, refused, context.Findings))
        {
            // The linked path was reported without reading the bytes it names.
        }

        return null;
    }
}
