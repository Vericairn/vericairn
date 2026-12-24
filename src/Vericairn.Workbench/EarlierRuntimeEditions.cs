// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;

namespace Vericairn.Workbench;

/// <summary>
/// The editions the records may have retired, read for an earlier format-3 Runtime that does not judge edition authority (FIX-201). It pairs
/// the fixed openings of the carriers' status notes. A Runtime that can judge the decision and its authors decides whether the pair
/// counts; until one does, the edition the pair names as retired stays on hold.
/// </summary>
internal sealed class EarlierRuntimeEditions
{
    private sealed record CarrierStatus(string State, string? Product, string Version, ReleaseEditionAuthority.Opening Opening);

    private readonly List<CarrierStatus> statuses = [];

    /// <summary>Reads the statuses and their carriers. A record that is missing leaves the authority unread, as a failed read does.</summary>
    internal static async Task<EarlierRuntimeEditions> ReadAsync(IEstateApi api, CancellationToken cancellationToken)
    {
        var editions = new EarlierRuntimeEditions();
        var plans = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (RecordResponse current in await api.RecordsAsync("work-status", cancellationToken).ConfigureAwait(true))
        {
            // A status keeps its authority when a later revision supersedes it, and the list holds current records alone.
            var read = new HashSet<string>(StringComparer.Ordinal);
            for (RecordResponse status = current; read.Add(status.Id);)
            {
                JsonElement body = Property(status.Envelope, "body");
                if (ReleaseEditionAuthority.ReadOpening(Text(body, "status"), Text(body, "note")) is { } opening
                    && Text(Property(status.Envelope, "subject"), "id") is string carrier)
                {
                    if (!plans.TryGetValue(carrier, out JsonElement plan))
                        plans[carrier] = plan = Property(Property((await Read(carrier).ConfigureAwait(true)).Envelope, "body"), "releasePlan");
                    if (Text(plan, "version") is string version)
                        editions.statuses.Add(new(Text(body, "status")!, Text(plan, "product"), version, opening));
                }

                if (Text(status.Envelope, "supersedes") is not string earlier) break;
                status = await Read(earlier).ConfigureAwait(true);
            }
        }

        return editions;

        async Task<RecordResponse> Read(string id) => await api.RecordAsync(id, cancellationToken).ConfigureAwait(true)
            ?? throw new InvalidOperationException($"The runtime did not supply record {id}.");
    }

    /// <summary>Whether two carriers' openings retire this version of the product under one decision.</summary>
    internal bool MayRetire(IReadOnlySet<string> products, string product, string version) => statuses.Any(retired =>
        retired.State == "retired" && retired.Version == version && CouldBeSameProduct(products, retired.Product, product)
        && statuses.Any(active => active.State == "active" && active.Version != version && active.Opening.Decision == retired.Opening.Decision
            && CouldBeSameProduct(products, active.Product, product)
            && retired.Opening.Names(active.Version) && active.Opening.Names(version)));

    /// <summary>Distinct current product records identify separate products. An older revision may belong to either product.</summary>
    internal static bool CouldBeSameProduct(IReadOnlySet<string> products, string? other, string product) =>
        other == product || other is null || !products.Contains(other) || !products.Contains(product);

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) ? value : default;

    private static string? Text(JsonElement parent, string name) =>
        Property(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
