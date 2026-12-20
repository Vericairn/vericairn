// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

internal static class ChangeOperationRules
{
    private static readonly string[] AuditMergePins = ["product", "productHash", "repository", "repositoryHash", "destination", "target", "head"];
    internal const string HistoryScan = "change-scan";
    internal const string ScanRepository = "scanRepository";
    internal const string ScanRepositoryHash = "scanRepositoryHash";

    internal static bool IsChange(RecordEnvelope record) => IsChangeAction(EstateModel.BodyString(record, "action"));

    internal static bool IsChangeAction(string? action) => action is
        "change-push" or "change-open" or "change-merge" or "change-observe" or HistoryScan;

    // An operator, or a holder of repository-write as its grant stood just before the record, read only from grants their authors may
    // write (EstateModel.Authority).
    internal static bool AuthorizedWhen(ValidationContext context) => context.HasRole(context.Record.By, Roles.Operator)
        || context.Model.ScopeBefore(context.Record.By, Scopes.RepositoryWrite, context.Record);

    internal static void Read(ValidationContext context)
    {
        BodyReader body = context.Body;
        string? action = EstateModel.BodyString(context.Record, "action");
        bool history = action == HistoryScan;
        IReadOnlyList<string>? required = body.Since(3, "requiredChecks") ? body.StringArray("requiredChecks", false, allowEmpty: true, maxItemLength: 200) : null;
        IReadOnlyList<BodyReader>? checks = body.Since(3, "checks") ? body.NestedArray("checks", false, allowEmpty: true) : null;
        foreach (BodyReader check in checks ?? [])
        {
            check.Text("name", true, 200);
            check.Text("head", true, 40, Patterns.Commit, "an exact commit");
            check.Enum("status", true, "queued", "in_progress", "completed", "unknown");
            check.Enum("conclusion", false, "success", "failure", "cancelled", "skipped", "neutral", "timed_out", "action_required", "stale", "startup_failure", "unknown");
            check.NoOtherKeys();
        }
        BodyReader? scan = body.Since(3, "scan") ? body.Nested("scan", false) : null;
        if (scan is not null)
        {
            scan.Text("tool", true, 100, Patterns.Slug, "a tool id");
            scan.Text("version", true, 100);
            if (history) scan.Hash("refsDigest", true);
            else scan.Text("range", true, 82);
            scan.Enum("verdict", true, "passed", "findings", "unavailable", "incomplete");
            scan.Number("findingCount", false, 0, int.MaxValue);
            scan.NoOtherKeys();
        }
        if (!IsChange(context.Record))
        {
            if (required is not null || checks is not null || scan is not null)
                context.BodyError("operation.change-evidence", "Checks and scans belong to repository change operations.");
            return;
        }

        if (context.Format < 3)
        {
            context.BodyError("operation.format", "Repository change operations belong to record format 3; an estate records them once it is upgraded to a release that writes that format.");
            return;
        }

        JsonElement target = context.Record.Body.TryGetProperty("target", out JsonElement namedTarget) && namedTarget.ValueKind == JsonValueKind.Object ? namedTarget : default;
        string? head = Text(target, "head");
        if (!history && (head is null || !Patterns.Commit.IsMatch(head)))
            context.BodyError("operation.change-head", "A repository operation pins its exact head.");
        string? productId = Text(target, "product");
        RecordEnvelope? product = context.Find(productId);
        if (product is not { Type: "product" } || product.ComputedHash != Text(target, "productHash"))
            context.Error("operation.change-product", "A repository operation pins the product declaration by id and hash.");
        else if (Declaration(product, target) is { } declaration)
        {
            if (declaration.Repository != Text(target, "repository") || declaration.Target != Text(target, "target")
                || declaration.Provider != EstateModel.BodyString(context.Record, "provider"))
                context.Error("operation.change-product", "The repository, target and provider must match the pinned declaration.");
            if (required is null || !declaration.RequiredChecks.SequenceEqual(required, StringComparer.Ordinal))
                context.Error("operation.change-checks", "Required checks must match the pinned declaration.");
        }
        else context.Error("operation.change-product", "The operation must match the named entry and canonical hash in its pinned product revision. Only a single-form declaration admits a historical operation without entry pins.");

        RecordEnvelope? repository = context.Find(Text(target, "repository"));
        if (repository is not { Type: "resource" } || repository.ComputedHash != Text(target, "repositoryHash")
            || history && EstateModel.BodyString(repository, "kind") != "repository"
            || !repository.Body.TryGetProperty("location", out JsonElement location) || location.ValueKind != JsonValueKind.Object
            || !location.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == Text(target, "destination")))
            context.Error("operation.change-repository", "A repository operation pins its repository and a destination declared by that resource.");

        string? status = EstateModel.BodyString(context.Record, "status");
        if (history)
        {
            ValidateHistoryScan(context, target, scan, checks, status);
            return;
        }

        if (Text(target, "observation") == "target-history") TargetAudit(context, target, repository, action, status);
        if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty("basis", out _))
            Basis(context, action, target);
        if (status == "canceled" && (!context.HasRole(context.Record.By, Roles.Operator)
            || string.IsNullOrWhiteSpace(EstateModel.BodyString(context.Record, "reconciliation"))))
            context.Error("operation.change-cancel", "Only the operator can cancel a repository intent, recording an explicit no-effect reconciliation.");
        if (status is "dispatched" or "observed-success")
        {
            if (action == "change-merge" && (!context.Record.Body.TryGetProperty("checks", out JsonElement inventory)
                || !PassingMergeChecks(head, required, inventory)))
                context.BodyError("operation.merge-checks", "A merge requires every declared check and every reported check to succeed at its exact head.");
            if (action == "change-push" && (scan is null || Text(scan.Element, "verdict") != "passed"
                || Text(scan.Element, "range") != Text(target, "base") + ".." + head
                || !scan.Element.TryGetProperty("findingCount", out JsonElement count) || !count.TryGetInt32(out int n) || n != 0))
                context.BodyError("operation.push-scan", "A push requires a successful zero-finding scan of exactly its range.");
        }

        if (context.Find(context.Record.Supersedes) is { } previous && IsChange(previous))
        {
            if (!previous.Body.TryGetProperty("target", out JsonElement oldTarget) || oldTarget.ValueKind != JsonValueKind.Object || target.ValueKind != JsonValueKind.Object) return;
            string? previousStatus = EstateModel.BodyString(previous, "status");
            bool retry = previousStatus is "known-failure" or "canceled"
                && status == "uncertain" && !string.IsNullOrWhiteSpace(EstateModel.BodyString(context.Record, "reconciliation"));
            foreach (JsonProperty fact in oldTarget.EnumerateObject())
            {
                if (retry && fact.Name is "base" or "remoteHead" or "targetHead") continue;
                if (!target.TryGetProperty(fact.Name, out JsonElement kept) || CanonicalJson.Serialize(kept) != CanonicalJson.Serialize(fact.Value))
                    context.Error("operation.change-target", "A repository operation keeps every pinned target fact; a different head needs a new intent.");
            }
            if (action is "change-push" or "change-merge" && previousStatus is "dispatched" or "uncertain" && !retry)
            {
                foreach (string field in new[] { "scan", "checks", "requiredChecks" })
                    if (previous.Body.TryGetProperty(field, out JsonElement old) && (!context.Record.Body.TryGetProperty(field, out JsonElement kept)
                        || CanonicalJson.Serialize(old) != CanonicalJson.Serialize(kept)
                        && !(field == "checks" && action == "change-merge" && previousStatus == "uncertain" && status == "observed-success"
                            && Text(target, "mergeCommit") is string mergeCommit && Patterns.Commit.IsMatch(mergeCommit)
                            && !PassingMergeChecks(head, required, old) && RestoresDispatchChecks(context.Model, previous, kept))))
                        context.Error("operation.change-evidence-kept", "A dispatched change retains the checks and scan on which it relied.");
            }
        }
    }

    private static void ValidateHistoryScan(ValidationContext context, JsonElement target, BodyReader? scan,
        IReadOnlyList<BodyReader>? checks, string? status)
    {
        if (context.Record.Supersedes is not null || status is not ("observed-success" or "known-failure")
            || target.ValueKind != JsonValueKind.Object || Text(target, "declaration") is null
            || target.EnumerateObject().Any(p => p.Name is not ("product" or "productHash" or "repository" or "repositoryHash"
                or "destination" or "target" or "declaration" or "declarationHash" or ScanRepository or ScanRepositoryHash))
            || checks is not null || context.Record.Body.TryGetProperty("dispatchedAt", out _)
            || context.Record.Body.TryGetProperty("evidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Array && evidence.GetArrayLength() != 0)
            context.BodyError("operation.history-scan", "A history scan is one settled observation of a pinned repository declaration.");

        if (target.ValueKind == JsonValueKind.Object
            && (target.TryGetProperty(ScanRepository, out _) || target.TryGetProperty(ScanRepositoryHash, out _))
            && (status != "observed-success" || context.Find(Text(target, ScanRepository)) is not { Type: "resource" } effective
                || effective.ComputedHash != Text(target, ScanRepositoryHash)
                || EstateModel.BodyString(effective, "kind") != "repository"
                || EstateModel.BodyString(effective, "visibility") == "public"
                || context.Find(Text(target, "repository")) is not { Type: "resource" } declared
                || !context.Model.Chain(effective).Contains(declared.Id)
                || !RepositoryPublication.SameLocation(declared, effective)))
            context.Error("operation.history-scan", "A publication scan pins the exact nonpublic revision of the declared repository at the same location.");

        if (scan is null)
        {
            context.BodyError("operation.history-scan", "A history scan records aggregate scanner evidence and the advertised refs digest.");
            return;
        }

        string? verdict = Text(scan.Element, "verdict");
        int? count = scan.Element.TryGetProperty("findingCount", out JsonElement total) && total.ValueKind == JsonValueKind.Number
            && total.TryGetInt32(out int parsed) ? parsed : null;
        if (status == "observed-success"
            ? verdict != "passed" || count != 0 || string.IsNullOrWhiteSpace(Text(scan.Element, "version")) || Text(scan.Element, "version") == "unknown"
            : verdict == "passed" || verdict == "findings" && count is not > 0)
            context.BodyError("operation.history-scan", "A successful history scan needs a known scanner version and a passing zero-finding verdict.");
    }

    internal static bool PassingMergeChecks(string? head, IReadOnlyList<string>? required, JsonElement checks) =>
        required is { Count: > 0 } && checks.ValueKind == JsonValueKind.Array
        && required.All(name => checks.EnumerateArray().Any(check => Text(check, "name") == name))
        && checks.EnumerateArray().All(check => Text(check, "head") == head && Text(check, "status") == "completed"
            && Text(check, "conclusion") == "success");

    internal static RecordEnvelope? LastMergeDispatch(EstateModel model, RecordEnvelope current) =>
        model.Chain(current).Reverse().Select(id => model.ById[id]).FirstOrDefault(revision =>
            EstateModel.BodyString(revision, "action") == "change-merge"
            && EstateModel.BodyString(revision, "status") == "dispatched"
            && EstateModel.BodyString(revision, "identity") == EstateModel.BodyString(current, "identity"));

    // An uncertain retry can contain observations that never admitted a dispatch. A confirmed landing can replace
    // those observations only with the exact checks recorded on the earlier dispatch.
    private static bool RestoresDispatchChecks(EstateModel model, RecordEnvelope previous, JsonElement restored) =>
        LastMergeDispatch(model, previous) is { } dispatch && dispatch.Body.TryGetProperty("checks", out JsonElement dispatched)
        && CanonicalJson.Serialize(dispatched) == CanonicalJson.Serialize(restored);

    // A group head may differ from the merge commit. Only a complete, separately dispatched
    // target-run observation of this exact merge can establish the group that landed it.
    internal static string? ObservedQueueGroup(EstateModel model, RecordEnvelope merge, RecordEnvelope run)
    {
        if (run.Type != "operation" || EstateModel.BodyString(run, "action") != "change-observe"
            || EstateModel.BodyString(run, "status") != "observed-success"
            || EstateModel.BodyString(run, "provider") != EstateModel.BodyString(merge, "provider")
            || run.Subject is not { Type: "operation" } subject || subject.Id != merge.Id
            || (subject.Hash is not null && subject.Hash != merge.ComputedHash)
            || !merge.Body.TryGetProperty("target", out JsonElement landed) || Text(landed, "mergeQueue") != "required"
            || Text(landed, "mergeCommit") is not { } commit || !Patterns.Commit.IsMatch(commit)
            || !run.Body.TryGetProperty("target", out JsonElement target) || Text(target, "operation") != merge.Id
            || Text(target, "observation") != "target-run" || Text(target, "mergeQueue") != "required"
            || Text(target, "complete") != "true" || Text(target, "mergeCommit") != commit
            || Text(target, "observedHead") != commit || Text(target, "observedTarget") != Text(landed, "target")
            || !AuditMergePins.All(fact => Text(target, fact) == Text(landed, fact))
            || Text(target, "queueGroup") is not { } group || !Patterns.Commit.IsMatch(group)
            || !model.Chain(run).Any(id => EstateModel.BodyString(model.ById[id], "status") == "dispatched")) return null;
        return group;
    }

    private static void TargetAudit(ValidationContext context, JsonElement target, RecordEnvelope? repository, string? action, string? status)
    {
        const string code = "operation.target-history";
        string? operation = Text(target, "operation");
        string? baseline = Text(target, "baseline");
        if (action != "change-observe" || (baseline is not null && !Patterns.Commit.IsMatch(baseline)))
            context.BodyError(code, "A target-history observation uses an exact starting commit.");
        if (operation is null)
        {
            const string prefix = "change-target-audit:";
            string? identity = EstateModel.BodyString(context.Record, "identity");
            if (context.Record.Subject is not { Type: "product" } product || product.Id != Text(target, "product")
                || baseline is null || baseline != Text(target, "head") || identity is null
                || !identity.StartsWith(prefix, StringComparison.Ordinal) || !Identity.Ulid.IsValid(identity[prefix.Length..]))
                context.BodyError(code, "An on-demand target audit pins the declared product and its exact baseline.");
        }
        else if (context.Record.Subject is not { Type: "operation" } subject || subject.Id != operation
            || context.Find(operation) is not { Type: "operation" } merge || EstateModel.BodyString(merge, "action") != "change-merge"
            || EstateModel.BodyString(merge, "status") != "observed-success" || !merge.Body.TryGetProperty("target", out JsonElement landed)
            || !AuditMergePins.All(fact => Text(landed, fact) == Text(target, fact)))
            context.BodyError(code, "An automatic target audit names its confirmed checked merge and keeps its pins.");
        else if (status == "observed-success" && !AuditEndsAtLanding(context, target, merge, landed))
            context.BodyError(code, "A completed automatic target audit ends at its merge commit or pins the exact target-run observation of its queue group.");

        string? observed = Text(target, "observedHead");
        string? through = Text(target, "through");
        if (status == "observed-success" && (baseline is null || observed is null || !Patterns.Commit.IsMatch(observed)
            || Text(target, "complete") != "true" || (operation is not null && through != observed)
            || !Count("commits", out int total) || !Count("matched", out int matched) || !Count("unmatched", out int unmatched)
            || !Count("queueWorkflowChanges", out int workflows) || total - matched != unmatched || workflows > total))
            context.BodyError(code, "A complete target audit records the exact observed range and consistent counts.");

        // Audits recorded before visibility revisions were pinned can omit both fields.
        if ((target.TryGetProperty("visibilityRepository", out _) || target.TryGetProperty("visibilityRepositoryHash", out _))
            && !AuditVisibilityMatches(context, target, repository))
            context.BodyError(code, "An audit's visibility comparison pins the exact resource revision that supplies its recorded visibility.");

        bool Count(string name, out int value) => int.TryParse(Text(target, name), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool AuditVisibilityMatches(ValidationContext context, JsonElement target, RecordEnvelope? repository) =>
        repository is { Type: "resource" }
        && context.Find(Text(target, "visibilityRepository")) is { Type: "resource" } effective
        && effective.ComputedHash == Text(target, "visibilityRepositoryHash")
        && context.Model.Counts(effective)
        && context.Model.Chain(effective).Contains(repository.Id) && RepositoryPublication.SameLocation(repository, effective)
        && EstateModel.BodyString(effective, "kind") == EstateModel.BodyString(repository, "kind")
        && EstateModel.BodyString(effective, "visibility") == Text(target, "recordedVisibility");

    private static bool AuditEndsAtLanding(ValidationContext context, JsonElement target, RecordEnvelope merge, JsonElement landed)
    {
        string? through = Text(target, "through");
        if (through is null || Text(landed, "mergeCommit") is not { } commit || !Patterns.Commit.IsMatch(commit)) return false;
        string? runId = Text(target, "targetRun");
        string? runHash = Text(target, "targetRunHash");
        if (through == commit) return runId is null && runHash is null;
        return context.Find(runId) is { } run && run.ComputedHash == runHash && GoalRules.Before(run, context.Record)
            && context.Model.Counts(run) && ObservedQueueGroup(context.Model, merge, run) == through;
    }

    private static ProductChangeDeclaration? Declaration(RecordEnvelope product, JsonElement target)
    {
        IReadOnlyList<ProductChangeDeclaration>? entries = ProductChanges.Read(product.Body);
        if (entries is null || target.ValueKind != JsonValueKind.Object) return null;
        bool hasKey = target.TryGetProperty("declaration", out _);
        bool hasHash = target.TryGetProperty("declarationHash", out _);
        if (!hasKey && !hasHash) return entries.SingleOrDefault(e => e.IsLegacy);
        string? key = Text(target, "declaration");
        string? hash = Text(target, "declarationHash");
        ProductChangeDeclaration? entry = entries.SingleOrDefault(e => e.Key == key);
        return entry is not null && entry.Hash == hash ? entry : null;
    }

    /// <summary>
    /// From 0.9.4 (FIX-154) a push records where its scan began, beside its base, from its dispatch on: <c>merge-base</c>, or the id of the
    /// observed checked push of the same repository, destination, branch and target that it continued, whose head is its base. Which pushes
    /// are complete is derived from these records by the runtime. Like every target fact other than a retry's base and heads, a recorded
    /// basis is never changed or dropped by a later revision, a retry's included, so a reader before 0.9.4, whose rule lets a retry change
    /// only <c>base</c>, <c>remoteHead</c> and <c>targetHead</c>, keeps it as one more target fact and ignores it; a push refused before
    /// its dispatch records none, so its retry may record one.
    /// </summary>
    private static void Basis(ValidationContext context, string? action, JsonElement target)
    {
        string? basis = Text(target, "basis");
        if (action != "change-push" || basis is null)
        {
            context.BodyError(BasisCode, "Only a checked push records a basis.");
            return;
        }
        if (basis == "merge-base") return;
        // A retry's revision before its dispatch keeps the basis without the base it finds again; the dispatch records both.
        string? scanBase = Text(target, "base");
        RecordEnvelope? continued = Identity.Ulid.IsValid(basis) ? context.Find(basis) : null;
        JsonElement other = continued is not null && continued.Body.TryGetProperty("target", out JsonElement found) ? found : default;
        if (continued is not { Type: "operation" } || EstateModel.BodyString(continued, "action") != "change-push"
            || EstateModel.BodyString(continued, "status") != "observed-success" || scanBase is not null && Text(other, "head") != scanBase
            || Text(other, "repository") != Text(target, "repository") || Text(other, "destination") != Text(target, "destination")
            || Text(other, "branch") != Text(target, "branch") || Text(other, "target") != Text(target, "target"))
            context.Error(BasisCode, "A push's basis is merge-base or the observed checked push of the same repository, branch and target whose head is its base.");
    }

    internal const string BasisCode = "operation.change-basis";

    private static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(key, out JsonElement text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}
