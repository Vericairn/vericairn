// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Estate;

internal static partial class CheckedChangeUpgrade
{
    private const string RemovalPinPrefix = "Checked-change recovery declaration removal: ";

    internal static JsonElement WithoutDeclaration(RecordEnvelope product)
    {
        JsonObject body = JsonNode.Parse(product.Body.GetRawText())!.AsObject();
        body.Remove("changes");
        return JsonSerializer.SerializeToElement(body);
    }

    private static IEnumerable<string> RecoveryRemovalPins(IEnumerable<RecordEnvelope>? removals) =>
        removals?.Select(removal => RemovalPinPrefix + Pin(removal)) ?? [];

    private static IEnumerable<string> RemovalPins(RecordEnvelope recovery) => Changes(recovery)
        .Where(change => change.StartsWith(RemovalPinPrefix, StringComparison.Ordinal)).Select(change => change[RemovalPinPrefix.Length..]);

    internal static bool IsRecoveryRemovalDraft(EstateModel model, RecordEnvelope original, RecordEnvelope head,
        string author, RecordReference? subject, JsonElement body) =>
        author == model.RootOperator && subject == original.Reference && IsLegacy(head.Body)
        && !body.TryGetProperty("changes", out _) && SameWithout(head.Body, body, "changes");

    internal static bool IsSignedRecoveryRemoval(EstateModel model, RecordEnvelope original, RecordEnvelope head, RecordEnvelope revision) =>
        revision.Type == "product" && revision.Supersedes == head.Id
        && IsRecoveryRemovalDraft(model, original, head, revision.By, revision.Subject, revision.Body)
        && model.HasRoleAt(revision.By, Roles.Operator, revision) && GoalRules.IsPerson(model, revision.By)
        && GoalRules.Before(original, revision) && SignatureChecks.IsAuthentic(model, revision);

    private static bool ValidRecoveryRemovals(EstateModel model, RecordEnvelope original, RecordEnvelope recovery, IReadOnlyList<RecordEnvelope> heads)
    {
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var byId = heads.ToDictionary(head => head.Id, StringComparer.Ordinal);
        var shared = model.CheckedRepositoryConflicts(heads).ToArray();
        foreach (string pin in RemovalPins(recovery))
        {
            if (ResolvePin(model, pin) is not { Supersedes: { } parent } revision || !byId.TryGetValue(parent, out RecordEnvelope? head)
                || !removed.Add(parent) || !IsSignedRecoveryRemoval(model, original, head, revision)
                || !GoalRules.Before(revision, recovery) || !shared.Any(group => group.Products.Any(product => product.Id == parent)))
                return false;
        }

        return shared.All(group => group.Products.Count(head => !removed.Contains(head.Id)) == 1);
    }

    private static bool IsRecoveredRemoval(EstateModel model, RecordEnvelope head) =>
        InventoryMigration(model) is { } inventory && RemovalPins(inventory).Any(pin => ResolvePin(model, pin)?.Supersedes == head.Id);

    internal static bool IsRecoveryRemovalRevision(EstateModel model, RecordEnvelope revision) =>
        revision.Subject is { Type: "migration" } && InventoryMigration(model) is { } inventory
        && RemovalPins(inventory).Contains(Pin(revision), StringComparer.Ordinal);

    private static bool ProductSettled(EstateModel model, RecordEnvelope head, RecordEnvelope revision) =>
        revision.Supersedes == head.Id && (IsRecoveryRemovalRevision(model, revision) || IsSignedConversion(model, head, revision));
}
