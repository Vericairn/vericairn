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
internal static class CheckedChangeUpgrade
{
    internal const string Version = "0.9.6";
    internal const string Destination = "product checked-change declaration";
    internal const string RefusalCode = "product.changes-conversion";
    private const string ProductPinPrefix = "Product before checked-change conversion: ";

    internal static bool ReadsList(string? pin) => pin?.StartsWith("release ", StringComparison.Ordinal) == true
        && System.Version.TryParse(pin[8..].Split([' ', '-', '+'], 2)[0], out System.Version? release) && release >= new System.Version(0, 9, 6);

    internal static bool IsLegacy(JsonElement body) => ProductChanges.Read(body) is [{ IsLegacy: true }];

    internal static bool IsList(JsonElement body) => body.ValueKind == JsonValueKind.Object
        && body.TryGetProperty("changes", out JsonElement changes) && changes.ValueKind == JsonValueKind.Object
        && changes.TryGetProperty("repositories", out _);

    internal static string? RefuseWrite(EstateModel model, string author, JsonElement replacement, string? supersedes)
    {
        if (!ReadsList(model.Manifest?.Describe()))
            return model.Manifest?.Mode == "release" && IsList(replacement)
                ? $"Upgrade the estate to {Version} or later before writing list-form checked changes." : null;

        return RevisionProblem(model, author, model.ById.GetValueOrDefault(supersedes ?? ""), replacement,
            model.Current("product"), request => model.IsCurrent(request), record: null);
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
    internal static IEnumerable<string> MigrationProductPins(EstateModel model, string fromPin, string toPin)
    {
        if (ReadsList(fromPin) || !ReadsList(toPin)) return [];
        RecordEnvelope[] products = [.. model.OfType("product")];
        if (!products.Any(product => IsLegacy(product.Body))) return [];
        HashSet<string?> predecessors = products.Select(product => product.Supersedes).ToHashSet(StringComparer.Ordinal);
        return products.Where(product => !predecessors.Contains(product.Id)).Select(product => ProductPinPrefix + Pin(product));
    }

    private static IEnumerable<string> ProductPins(RecordEnvelope migration) =>
        migration.Body.TryGetProperty("changes", out JsonElement changes) && changes.ValueKind == JsonValueKind.Array
            ? changes.EnumerateArray().Where(change => change.ValueKind == JsonValueKind.String)
                .Select(change => change.GetString()!).Where(change => change.StartsWith(ProductPinPrefix, StringComparison.Ordinal))
                .Select(change => change[ProductPinPrefix.Length..])
            : [];

    private static bool EnablesLists(RecordEnvelope migration) =>
        ReadsList(EstateModel.BodyString(migration, "toPin")) && !ReadsList(EstateModel.BodyString(migration, "fromPin"));

    private static RecordEnvelope? ProductMigration(EstateModel model) =>
        model.OfType("migration").FirstOrDefault(migration => ProductPins(migration).Any());

    internal static void ValidateMigration(ValidationContext context)
    {
        if (context.CheckingBody) return;
        RecordEnvelope migration = context.Record;
        string[] pins = [.. ProductPins(migration)];
        if (pins.Length == 0) return;
        EstateModel model = context.Model;
        if (!EnablesLists(migration) || !SignatureChecks.IsAuthentic(model, migration)
            || pins.Distinct(StringComparer.Ordinal).Count() != pins.Length
            || pins.Any(pin => ResolvePin(model, pin) is not { Type: "product" })
            || model.OfType("migration").Any(other => other.Id != migration.Id && ProductPins(other).Any()))
            context.Error(RefusalCode, "The migration that enables checked-change lists signs one inventory of the exact product revisions it carried forward.");
    }

    internal static void ValidateProduct(ValidationContext context)
    {
        EstateModel model = context.Model;
        RecordEnvelope product = context.Record;
        if (context.CheckingBody) return;
        if (!ReadsList(model.Manifest?.Describe()))
        {
            if (model.Manifest?.Mode == "release" && IsList(product.Body))
                context.Error(RefusalCode, $"Upgrade the estate to {Version} or later before using list-form checked changes.");
            return;
        }
        RecordEnvelope? previous = context.Find(product.Supersedes);
        RecordEnvelope? migration = ProductMigration(model);
        HashSet<string> historical = new(StringComparer.Ordinal);
        if (migration is not null)
        {
            foreach (string pin in ProductPins(migration))
                if (ResolvePin(model, pin) is { Type: "product" } pinned)
                    historical.UnionWith(model.Chain(pinned));
            if (historical.Contains(product.Id)) return;
        }
        else
        {
            // A request written without a migration inventory still witnesses its exact predecessor and that record's ancestors.
            // A successor of that predecessor cannot claim that it preceded the migration.
            var requests = ValidRequests(model).ToArray();
            if (requests.Any(request => InHistory(request.Product, product))) return;
            bool convertsLegacy = previous is not null && IsLegacy(previous.Body);
            if (!convertsLegacy && !requests.Any(request => InHistory(product, request.Product))
                && !(IsLegacy(product.Body) && model.OfType("migration").Any(EnablesLists))) return;
        }

        // Exempt only history established above. The request's time is a lower bound for the conversion, never an exemption.
        RecordEnvelope[] earlier = [.. model.OfType("product").Where(candidate => historical.Contains(candidate.Id) || GoalRules.Before(candidate, product))];
        HashSet<string> earlierIds = earlier.Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        if (RevisionProblem(model, product.By, previous, product.Body,
            earlier.Where(candidate => !model.SupersededBy.TryGetValue(candidate.Id, out string? successor) || !earlierIds.Contains(successor)),
            request => GoalRules.Before(request, product), product) is string problem)
            context.Error(RefusalCode, problem);

        bool InHistory(RecordEnvelope head, RecordEnvelope ancestor) =>
            model.Chain(head).Contains(ancestor.Id, StringComparer.Ordinal);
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

        static bool SameWithout(JsonElement first, JsonElement second, params string[] ignore)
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
    }

    internal static bool IsRequest(RecordEnvelope request) => request.Type == "operator-request"
        && EstateModel.BodyString(request, "destination") == Destination;

    internal static bool Requests(EstateModel model, RecordEnvelope product) => model.Current("operator-request")
        .Any(request => RequestProduct(model, request) is { } pinned && pinned.Id == product.Id);

    internal static JsonElement RequestBody(string operatorId, RecordEnvelope migration, RecordEnvelope product) => JsonSerializer.SerializeToElement(new
    {
        to = operatorId,
        askedBy = migration.By,
        action = "Sign the conversion of the product's checked-change declaration.",
        why = "The installed release supports a list of checked-change declarations. The conversion carries forward each existing check and lets later product revisions use the list.",
        recommendation = "Copy the pinned product revision's body and replace its changes value with the draft here. Name the repository key and choose its role. Review the resulting body and sign it with the command below. Close this request after the conversion is recorded.",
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
        if (to is null || RequestProduct(model, request) is not { } product)
        {
            context.Error("operator-request.changes-conversion", "A conversion request follows the upgrade and pins the exact legacy product, its unchanged draft and the root operator who is asked to sign it.");
            return;
        }
        if (model.OfType("operator-request").Any(other => other.Id != request.Id && IsRequest(other) && ContentText(other, 1) == Pin(product)))
            context.Error("operator-request.changes-conversion", "This checked-change declaration already has a conversion request.");
    }

    private static IEnumerable<(RecordEnvelope Request, RecordEnvelope Product)> ValidRequests(EstateModel model) =>
        model.OfType("operator-request").Select(request => (Request: request, Product: RequestProduct(model, request)))
            .Where(item => item.Product is not null).Select(item => (item.Request, item.Product!));

    private static RecordEnvelope? RequestProduct(EstateModel model, RecordEnvelope request)
    {
        if (!IsRequest(request)) return null;
        string? to = EstateModel.BodyString(request, "to");
        RecordEnvelope? migration = ResolvePin(model, ContentText(request, 0));
        RecordEnvelope? product = ResolvePin(model, ContentText(request, 1));
        if (migration is not { Type: "migration" } || product is not { Type: "product" } || !IsLegacy(product.Body)
            || !ReadsList(EstateModel.BodyString(migration, "toPin")) || !GoalRules.Before(migration, request) || !GoalRules.Before(product, request)
            || request.Subject != Subject(model, migration) || to is null || to != model.RootOperator || request.By != migration.By
            || request.Supersedes is not null || !ReadsList(model.Manifest?.Describe()) || !SignatureChecks.IsAuthentic(model, request)
            || ProductMigration(model) is { } baseline && !ProductPins(baseline).Contains(Pin(product), StringComparer.Ordinal)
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
