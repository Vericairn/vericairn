// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

/// <summary>The forward conversion of a product's single checked-change declaration after its estate upgrades.</summary>
internal static partial class CheckedChangeUpgrade
{
    internal const string Version = "0.9.7";
    internal const string Destination = "product checked-change declaration";
    internal const string RefusalCode = "product.changes-conversion";
    internal const string InventoryRequired = "The checked-change product inventory is missing. Rerun estate upgrade for the installed release as the root operator before writing product revisions or running checked changes.";
    private const string ProductPinPrefix = "Product before checked-change conversion: ";
    private const string InventoryMarker = "Checked-change product inventory";
    private const string InventoryForPrefix = "Checked-change inventory for: ";

    internal static string? CheckedWriteProblem(EstateModel model) =>
        InventoryRecoveryCandidate(model) is not null ? InventoryRequired : null;

    internal static bool ReadsList(string? pin) => pin?.StartsWith("release ", StringComparison.Ordinal) == true
        && System.Version.TryParse(pin[8..].Split([' ', '-', '+'], 2)[0], out System.Version? release) && release >= new System.Version(0, 9, 7);

    internal static bool IsLegacy(JsonElement body) => ProductChanges.Read(body) is [{ IsLegacy: true }];

    internal static bool IsList(JsonElement body) => body.ValueKind == JsonValueKind.Object
        && body.TryGetProperty("changes", out JsonElement changes) && changes.ValueKind == JsonValueKind.Object
        && changes.TryGetProperty("repositories", out _);

    internal static string? RefuseWrite(EstateModel model, string author, JsonElement replacement, string? supersedes)
    {
        if (!ReadsList(model.Manifest?.Describe()))
            return model.Manifest?.Mode == "release" && IsList(replacement)
                ? $"Upgrade the estate to {Version} or later before writing list-form checked changes." : null;

        if (InventoryRecoveryCandidate(model) is not null) return InventoryRequired;
        RecordEnvelope? previous = model.ById.GetValueOrDefault(supersedes ?? "");
        if (previous is { Type: "product" } && (!model.Counts(previous) || model.IsWithdrawnProduct(previous))) return "A withdrawn product revision cannot be revised.";
        return RevisionProblem(model, author, previous, replacement,
            PendingConversions(model), request => model.IsCurrent(request), record: null);
    }

    internal static string? RefuseStore(EstateModel model, RecordEnvelope record)
    {
        if (RefuseWrite(model, record.By, record.Body, record.Supersedes) is string problem) return problem;
        if (!ReadsList(model.Manifest?.Describe()) || model.ById.GetValueOrDefault(record.Supersedes ?? "") is not { } previous
            || !IsLegacy(previous.Body)) return null;

        if (!SignatureChecks.IsAuthentic(model, record))
            return "The checked-change conversion requires the operator's admitted-device signature.";
        return ValidRequests(model).Any(request => request.Product.Id == previous.Id && GoalRules.Before(request.Request, record))
            ? null : "The signed checked-change conversion must follow the operator request it answers.";
    }

    // The first upgrade that enables lists records the product history already held, even if writing its requests is interrupted.
    // Use the existing migration changes field so older readers can still read the migration before the conversions are signed.
    internal static IEnumerable<string> MigrationProductPins(EstateModel model, string fromPin, string toPin) =>
        ReadsList(fromPin) || !ReadsList(toPin) ? [] : InventoryChanges(UpgradeProductHeads(model));

    internal static RecordEnvelope[] UpgradeProductHeads(EstateModel model) => ProductHeads(model, before: null);

    internal static RecordEnvelope[] RecoveryCandidates(EstateModel model, RecordEnvelope original, IReadOnlySet<string>? excluded = null,
        IReadOnlySet<string>? included = null) => ProductHeads(model, original, excluded, included);

    internal static RecordEnvelope[] HeldRecoveryHeads(EstateModel model, RecordEnvelope original) =>
        ProductHeads(model, original, allHeld: true);

    private static RecordEnvelope[] ProductHeads(EstateModel model, RecordEnvelope? before, IReadOnlySet<string>? excluded = null,
        IReadOnlySet<string>? included = null, bool allHeld = false)
    {
        HashSet<string> withdrawn = WithdrawnProductBranches(model, before);
        RecordEnvelope[] products = [.. model.OfType("product").Where(product => (allHeld || before is null || GoalRules.Before(product, before)
                || included?.Contains(product.Id) == true)
            && !withdrawn.Contains(product.Id) && !model.IsWithdrawnProduct(product) && excluded?.Contains(product.Id) != true
            && !(before is not null && product.Subject == before.Reference && product.Supersedes is { } parent
                && model.ById.GetValueOrDefault(parent) is { } head && IsSignedRecoveryRemoval(model, before, head, product)))];
        HashSet<string> predecessors = products.SelectMany(product => model.Chain(product).SkipLast(1)).ToHashSet(StringComparer.Ordinal);
        return [.. products.Where(product => !predecessors.Contains(product.Id)).OrderBy(product => product.Id, StringComparer.Ordinal)];
    }

    private static IEnumerable<string> InventoryChanges(IEnumerable<RecordEnvelope> heads) =>
        [InventoryMarker, .. heads.Select(product => ProductPinPrefix + Pin(product))];

    internal static JsonElement RecoveryBody(RecordEnvelope original, IEnumerable<RecordEnvelope> heads, IEnumerable<RecordEnvelope>? removals = null)
    {
        JsonObject body = JsonNode.Parse(original.Body.GetRawText())!.AsObject();
        body["changes"] = new JsonArray([.. InventoryChanges(heads).Append(InventoryForPrefix + Pin(original))
            .Concat(RecoveryRemovalPins(removals)).Select(change => (JsonNode)change)]);
        return JsonSerializer.SerializeToElement(body);
    }

    private static IEnumerable<string> Changes(RecordEnvelope record) => Changes(record.Body);

    private static IEnumerable<string> Changes(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("changes", out JsonElement changes) && changes.ValueKind == JsonValueKind.Array
            ? changes.EnumerateArray().Where(change => change.ValueKind == JsonValueKind.String)
                .Select(change => change.GetString()!)
            : [];

    private static IEnumerable<string> ProductPins(RecordEnvelope migration) => Changes(migration)
        .Where(change => change.StartsWith(ProductPinPrefix, StringComparison.Ordinal)).Select(change => change[ProductPinPrefix.Length..]);

    private static bool HasInventory(RecordEnvelope migration) => Changes(migration).Contains(InventoryMarker, StringComparer.Ordinal) || ProductPins(migration).Any();

    private static IEnumerable<string> RecoveryLinks(RecordEnvelope migration) => Changes(migration)
        .Where(change => change.StartsWith(InventoryForPrefix, StringComparison.Ordinal)).Select(change => change[InventoryForPrefix.Length..]);

    private static bool EnablesLists(RecordEnvelope migration) =>
        ReadsList(EstateModel.BodyString(migration, "toPin")) && !ReadsList(EstateModel.BodyString(migration, "fromPin"));

    internal static bool IsInventoryMigrationDraft(JsonElement body) =>
        ReadsList(MigrationPin(body, "toPin")) && !ReadsList(MigrationPin(body, "fromPin"))
        || Changes(body).Any(change => change == InventoryMarker || change.StartsWith(ProductPinPrefix, StringComparison.Ordinal)
            || change.StartsWith(InventoryForPrefix, StringComparison.Ordinal) || change.StartsWith(RemovalPinPrefix, StringComparison.Ordinal));

    private static string? MigrationPin(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out JsonElement pin) && pin.ValueKind == JsonValueKind.String
            ? pin.GetString() : null;

    internal static RecordEnvelope? OriginalInventoryMigration(EstateModel model)
    {
        RecordEnvelope[] recoveries = [.. model.OfType("migration").Where(migration => RecoveryLinks(migration).Any())];
        RecordEnvelope[] authorized = [.. EnablingMoves(model).Where(migration => IsRootSignedMigration(model, migration)
            || recoveries.Any(recovery => IsRecovery(model, migration, recovery)))];
        return authorized is [var original] ? original : null;
    }

    // A pre-existing 0.9.5 upgrade could use a principal other than the root. Until the root explicitly witnesses the
    // unique original's exact digest, this record can be shown for review but supplies no inventory or conversion authority.
    internal static RecordEnvelope? InventoryRecoveryCandidate(EstateModel model)
    {
        if (!ReadsList(model.Manifest?.Describe())) return null;
        if (OriginalInventoryMigration(model) is not null) return MissingInventoryMigration(model);
        IEnumerable<RecordEnvelope> held = model.Records.Where(record => record.Type == "migration" && model.ById.GetValueOrDefault(record.Id) == record);
        RecordEnvelope[] authentic = [.. EnablingMoves(model, held).Where(migration => SignatureChecks.IsAuthentic(model, migration))];
        return authentic is [var candidate] && !HasInventory(candidate) ? candidate : null;
    }

    internal static bool IsRootInventoryAuthor(EstateModel model, string? by, RecordEnvelope? record = null) =>
        by is not null && by == model.RootOperator && GoalRules.IsPerson(model, by)
        && (record is null ? model.HasRole(by, Roles.Operator) : model.HasRoleAt(by, Roles.Operator, record));

    private static bool IsRootSignedMigration(EstateModel model, RecordEnvelope migration) =>
        IsRootInventoryAuthor(model, migration.By, migration)
        && (model.IsUpgradePreviewDraft(migration) || SignatureChecks.IsAuthentic(model, migration));

    internal static HashSet<string> WithheldInventoryMigrations(EstateModel model)
    {
        RecordEnvelope? original = OriginalInventoryMigration(model);
        RecordEnvelope? inventory = InventoryMigration(model);
        return model.OfType("migration").Where(migration => IsInventoryMigrationDraft(migration.Body)
            && migration.Id != original?.Id && migration.Id != inventory?.Id).Select(migration => migration.Id).ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<RecordEnvelope> EnablingMoves(EstateModel model, IEnumerable<RecordEnvelope>? migrations = null)
    {
        if (model.Manifest is not { } manifest) return [];
        string pin = manifest.Describe();
        RecordEnvelope[] moves = [.. (migrations ?? model.OfType("migration")).Where(migration => migration.Supersedes is null
            && !RecoveryLinks(migration).Any())];
        if (!ReadsList(pin))
        {
            string exact = manifest.Mode == "source" ? $"source {manifest.Repository}@{manifest.Commit}" + EstateManifest.FollowingSuffix(manifest.Line, manifest.Channel) : pin;
            return moves.Where(migration => EnablesLists(migration) && EstateModel.BodyString(migration, "fromPin") is string from
                && (from == pin || from == exact));
        }

        // The installed release can name an exact observation. Later upgrades can point back to earlier pins, but none can
        // supply authority for the original move. Follow the links that count and use the root's signature or witness to
        // identify the enabling move. Neither the order of the files nor the dates they claim proves which move came first.
        var pins = new Queue<(string Pin, RecordReference? Release)>();
        var visited = new HashSet<(string Pin, RecordReference? Release)>();
        var originals = new Dictionary<string, RecordEnvelope>(StringComparer.Ordinal);
        pins.Enqueue((pin, manifest.Release));
        while (pins.TryDequeue(out var target))
        {
            if (!visited.Add(target)) continue;
            foreach (RecordEnvelope move in moves.Where(migration => EstateModel.BodyString(migration, "toPin") == target.Pin
                && (target.Release is null || migration.Subject == target.Release)))
            {
                if (EnablesLists(move)) originals.TryAdd(move.Id, move);
                else if (!IsInventoryMigrationDraft(move.Body) && EstateModel.BodyString(move, "fromPin") is string from
                    && ReadsList(from) && model.Counts(move))
                    pins.Enqueue((from, null));
            }
        }
        return originals.Values;
    }

    internal static RecordEnvelope? InventoryMigration(EstateModel model)
    {
        RecordEnvelope? original = OriginalInventoryMigration(model);
        if (original is null || HasInventory(original)) return original;
        return model.OfType("migration").Where(migration => IsRecovery(model, original, migration))
            .OrderBy(migration => migration.At, StringComparer.Ordinal).ThenBy(migration => migration.Id, StringComparer.Ordinal).FirstOrDefault() ?? original;
    }

    internal static RecordEnvelope? MissingInventoryMigration(EstateModel model) =>
        ReadsList(model.Manifest?.Describe()) && InventoryMigration(model) is { } migration && !HasInventory(migration) ? migration : null;

    private static bool IsRecovery(EstateModel model, RecordEnvelope original, RecordEnvelope recovery) =>
        !HasInventory(original) && RecoveryLinks(recovery).SequenceEqual([Pin(original)], StringComparer.Ordinal)
        && IsRootInventoryAuthor(model, recovery.By, recovery) && recovery.Supersedes is null && recovery.Subject == original.Subject
        && GoalRules.Before(original, recovery) && SameWithout(original.Body, recovery.Body, "changes") && SignatureChecks.IsAuthentic(model, original)
        && HasInventory(recovery) && SignatureChecks.IsAuthentic(model, recovery) && ValidPins(model, recovery)
        && ValidRecoveryRemovals(model, original, recovery, PinnedProducts(model, recovery));

    private static bool ValidPins(EstateModel model, RecordEnvelope migration)
    {
        string[] pins = [.. ProductPins(migration)];
        return Changes(migration).Count(change => change == InventoryMarker) == 1
            && pins.Distinct(StringComparer.Ordinal).Count() == pins.Length
            && pins.All(pin => ResolvePin(model, pin) is { Type: "product" });
    }

    private static RecordEnvelope[] InventoryHeads(EstateModel model) =>
        InventoryMigration(model) is { } migration ? PinnedProducts(model, migration) : [];

    private static RecordEnvelope[] PinnedProducts(EstateModel model, RecordEnvelope migration) =>
        [.. ProductPins(migration).Select(pin => ResolvePin(model, pin)).OfType<RecordEnvelope>()];

    internal static bool WasPinnedLegacyHead(EstateModel model, RecordEnvelope product) =>
        ReadsList(model.Manifest?.Describe()) && IsLegacy(product.Body) && InventoryHeads(model).Any(head => head.Id == product.Id);

    internal static bool IsPinnedLegacyHead(EstateModel model, RecordEnvelope product) =>
        WasPinnedLegacyHead(model, product) && !IsRecoveredRemoval(model, product);

    internal static IEnumerable<RecordEnvelope> PendingConversions(EstateModel model) =>
        InventoryMigration(model) is not null
            ? InventoryHeads(model).Where(head => IsLegacy(head.Body) && !model.IsWithdrawnProduct(head)
                && !model.OfType("product").Any(candidate => !model.IsWithdrawnProduct(candidate) && ProductSettled(model, head, candidate)))
            : model.Current("product").Where(product => IsLegacy(product.Body));

    internal static void ValidateMigration(ValidationContext context)
    {
        if (context.CheckingBody) return;
        RecordEnvelope migration = context.Record;
        EstateModel model = context.Model;
        if (RecoveryLinks(migration).Any())
        {
            if (!ReadsList(model.Manifest?.Describe()) || InventoryMigration(model)?.Id != migration.Id)
                context.Error(RefusalCode, "Only the root operator can sign one recovered inventory for the original checked-change migration.");
        }
        else if (IsInventoryMigrationDraft(migration.Body) && (OriginalInventoryMigration(model)?.Id != migration.Id
            || RemovalPins(migration).Any() || HasInventory(migration) && !ValidPins(model, migration)))
            context.Error(RefusalCode, "The migration that enables checked-change lists requires the root operator's signature or a signed recovery naming its exact digest, and can carry only one inventory of the exact product revisions.");
        else if (MissingInventoryMigration(model)?.Id == migration.Id)
            context.Warning(RefusalCode, InventoryRequired);
    }

    internal static void ValidateProduct(ValidationContext context)
    {
        EstateModel model = context.Model;
        RecordEnvelope product = context.Record;
        if (context.CheckingBody || model.IsWithdrawnProduct(product)) return;
        if (!ReadsList(model.Manifest?.Describe()))
        {
            if (model.Manifest?.Mode == "release" && IsList(product.Body))
                context.Error(RefusalCode, $"Upgrade the estate to {Version} or later before using list-form checked changes.");
            return;
        }
        RecordEnvelope? previous = context.Find(product.Supersedes);
        RecordEnvelope? migration = InventoryMigration(model);
        if (migration is not null ? !HasInventory(migration) : InventoryRecoveryCandidate(model) is not null)
        {
            // The old migration has no portable product basis. Until the operator records it, keep the single-form
            // history readable and refuse every product write and checked change at their admission boundaries.
            if (IsList(product.Body)) context.Error(RefusalCode, InventoryRequired);
            return;
        }

        HashSet<string> historical = new(StringComparer.Ordinal);
        if (migration is not null)
        {
            foreach (RecordEnvelope pinned in InventoryHeads(model)) historical.UnionWith(model.Chain(pinned));
            if (historical.Contains(product.Id) || IsRecoveryRemovalRevision(model, product)) return;
        }
        else if (previous is null || !IsLegacy(previous.Body)) return;

        IReadOnlyList<string> chain = model.Chain(product);
        // Supersession establishes order within a product line. Other lines carry no reference to its conversion.
        IEnumerable<RecordEnvelope> pending = InventoryHeads(model).Where(head => IsLegacy(head.Body)
            && !model.OfType("product").Any(candidate => !model.IsWithdrawnProduct(candidate)
                && (chain.Contains(candidate.Id, StringComparer.Ordinal) || GoalRules.Before(candidate, product))
                && ProductSettled(model, head, candidate)));
        if (RevisionProblem(model, product.By, previous, product.Body, pending, request => GoalRules.Before(request, product), product) is string problem)
            context.Error(RefusalCode, problem);
    }

    private static string? RevisionProblem(EstateModel model, string author, RecordEnvelope? previous, JsonElement replacement,
        IEnumerable<RecordEnvelope> products, Func<RecordEnvelope, bool> requestInEffect, RecordEnvelope? record)
    {
        if (IsLegacy(replacement))
            return "A new product revision must use the checked-change repository list. Convert the existing declaration first.";

        if (previous is { Type: "product" } && IsLegacy(previous.Body))
        {
            bool isOperator = record is null ? model.HasRole(author, Roles.Operator) : model.HasRoleAt(author, Roles.Operator, record);
            if (!isOperator || author != model.RootOperator || !GoalRules.IsPerson(model, author) || !IsConversion(previous.Body, replacement))
                return "The operator must first convert the checked-change declaration, preserving every field beside the new key and role.";
            if (!ValidRequests(model).Any(request => request.Product.Id == previous.Id && requestInEffect(request.Request)))
                return "Run estate upgrade for the installed release to prepare the operator request for this exact checked-change declaration.";
            return record is not null && (record.Signatures.Count == 0 || !SignatureChecks.IsAuthentic(model, record))
                ? "The checked-change conversion requires the operator's admitted-device signature." : null;
        }

        return products.Any(product => IsLegacy(product.Body))
            ? "The operator must finish the pending checked-change declaration conversions before other product revisions." : null;
    }

    private static bool IsConversion(JsonElement previous, JsonElement replacement)
    {
        if (ProductChanges.Read(replacement) is not [{ IsLegacy: false } entry]) return false;

        return SameWithout(previous, replacement, "changes") &&
            SameWithout(previous.GetProperty("changes"), entry.Entry, "key", "role");
    }

    private static bool SameWithout(JsonElement first, JsonElement second, params string[] ignore)
    {
        JsonObject a = JsonNode.Parse(first.GetRawText())!.AsObject();
        JsonObject b = JsonNode.Parse(second.GetRawText())!.AsObject();
        foreach (string field in ignore)
        {
            a.Remove(field);
            b.Remove(field);
        }
        return CanonicalJson.Serialize(JsonSerializer.SerializeToElement(a)) == CanonicalJson.Serialize(JsonSerializer.SerializeToElement(b));
    }

    private static bool IsSignedConversion(EstateModel model, RecordEnvelope previous, RecordEnvelope conversion) =>
        conversion.Type == "product" && conversion.Supersedes == previous.Id
        && RevisionProblem(model, conversion.By, previous, conversion.Body, [], request => GoalRules.Before(request, conversion), conversion) is null;

    internal static bool IsRequest(RecordEnvelope request) => request.Type == "operator-request"
        && EstateModel.BodyString(request, "destination") == Destination;

    internal static bool Requests(EstateModel model, RecordEnvelope product) => RequestFor(model, product) is not null;

    internal static RecordEnvelope? RequestFor(EstateModel model, RecordEnvelope product) => model.Current("operator-request")
        .FirstOrDefault(request => RequestProduct(model, request) is { } pinned && pinned.Id == product.Id);

    internal static JsonElement RequestBody(string operatorId, RecordEnvelope migration, RecordEnvelope product) => JsonSerializer.SerializeToElement(new
    {
        to = operatorId,
        askedBy = migration.By,
        action = "Sign the conversion of the product's checked-change declaration.",
        why = "The installed release supports a list of checked-change declarations. The conversion carries forward each existing check and lets later product revisions use the list.",
        recommendation = "Copy the pinned product revision's body and replace its changes value with the draft here. Name the repository key and choose its role. Review the resulting body and sign it with the command below. A list entry has stricter defaults: where the converted entry does not meet them, sign one more product revision in the same pull request, after every conversion, that meets or relaxes them (docs/changes.md#revise-the-product-that-holds-the-settings-097). Close this request after the conversion is recorded.",
        consequence = "Other product revisions wait for the operator's signed conversion. Checked changes continue to use the existing declaration while it waits.",
        kind = "action",
        destination = Destination,
        content = new[] { Item("text", Pin(migration)), Item("text", Pin(product)), Item("text", Draft(product)), Item("command", $"vericairn records new product --supersedes {product.Id} --by {operatorId} --body <product-body-file>") },
    });

    internal static RecordReference Subject(EstateModel model, RecordEnvelope migration) =>
        model.ById.GetValueOrDefault(EstateModel.BodyString(migration, "release") ?? "") is { Type: "release" } release
            ? release.Reference : migration.Reference;

    internal static void ValidateRequest(ValidationContext context, string? to)
    {
        EstateModel model = context.Model;
        RecordEnvelope request = context.Record;
        if (to is null || RequestProduct(model, request, allowUnconfirmed: true) is not { } product)
        {
            context.Error("operator-request.changes-conversion", "A conversion request follows the upgrade and pins the exact legacy product, its unchanged draft and the root operator who is asked to sign it.");
            return;
        }
        if (!IsPinnedLegacyHead(model, product))
        {
            if (MissingInventoryMigration(model) is not null) return;
            if (InventoryMigration(model) is { } recovered && RecoveryLinks(recovered).Contains(ContentText(request, 0), StringComparer.Ordinal))
                context.Warning("operator-request.changes-conversion", "The earlier request pins a product outside the recovered inventory and cannot authorize a conversion.");
            else
                context.Error("operator-request.changes-conversion", "The request must pin an exact legacy product from the checked-change inventory.");
            return;
        }
        if (ValidRequests(model).Any(other => other.Request.Id != request.Id && other.Product.Id == product.Id))
            context.Error("operator-request.changes-conversion", "This checked-change declaration already has a conversion request.");
    }

    private static IEnumerable<(RecordEnvelope Request, RecordEnvelope Product)> ValidRequests(EstateModel model) =>
        model.OfType("operator-request").Select(request => (Request: request, Product: RequestProduct(model, request)))
            .Where(item => item.Product is not null).Select(item => (item.Request, item.Product!));

    private static RecordEnvelope? RequestProduct(EstateModel model, RecordEnvelope request, bool allowUnconfirmed = false)
    {
        if (!IsRequest(request)) return null;
        string? to = EstateModel.BodyString(request, "to");
        RecordEnvelope? migration = ResolvePin(model, ContentText(request, 0));
        RecordEnvelope? product = ResolvePin(model, ContentText(request, 1));
        if (migration is not { Type: "migration" } || product is not { Type: "product" } || !IsLegacy(product.Body)
            || migration.Id != InventoryMigration(model)?.Id && migration.Id != OriginalInventoryMigration(model)?.Id
            || !ReadsList(EstateModel.BodyString(migration, "toPin")) || !GoalRules.Before(migration, request) || !GoalRules.Before(product, request)
            || request.Subject != Subject(model, migration) || to is null || to != model.RootOperator || request.By != migration.By
            || request.Supersedes is not null || !ReadsList(model.Manifest?.Describe()) || !SignatureChecks.IsAuthentic(model, request)
            || !allowUnconfirmed && !IsPinnedLegacyHead(model, product)
            || CanonicalJson.Serialize(request.Body) != CanonicalJson.Serialize(RequestBody(to, migration, product)))
            return null;
        return product;
    }

    private static string Draft(RecordEnvelope product)
    {
        JsonObject entry = JsonNode.Parse(product.Body.GetProperty("changes").GetRawText())!.AsObject();
        entry["key"] = ProductChanges.DefaultKey;
        entry["role"] = "other";
        return CanonicalJson.Serialize(JsonSerializer.SerializeToElement(new JsonObject { ["repositories"] = new JsonArray(entry) }));
    }

    private static object Item(string kind, string text) => new { kind, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)), text };

    private static string Pin(RecordEnvelope record) => $"{record.Type}:{record.Id}:{record.ComputedHash}";

    private static string? ContentText(RecordEnvelope record, int index) =>
        record.Body.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.Array && content.GetArrayLength() > index
        && content[index].ValueKind == JsonValueKind.Object && content[index].TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.String
            ? text.GetString() : null;

    private static RecordEnvelope? ResolvePin(EstateModel model, string? pin) =>
        pin?.Split(':', 3) is [_, string id, _] && model.ById.TryGetValue(id, out RecordEnvelope? record) && pin == Pin(record)
        && model.Counts(record) ? record : null;
}
