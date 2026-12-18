// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class OpenApiSchemaTests
{
    [Fact]
    public void EveryArraySchemaDefinesItems()
    {
        using JsonDocument document = JsonDocument.Parse(OpenApiDocument.Json);
        var missing = new List<string>();
        Visit(document.RootElement, "$");
        Assert.True(missing.Count == 0, "Array schemas without an items object:\n" + string.Join('\n', missing));

        void Visit(JsonElement value, string path)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                if (value.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String && type.ValueEquals("array")
                    && (!value.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Object))
                {
                    missing.Add(path);
                }

                foreach (JsonProperty property in value.EnumerateObject())
                    Visit(property.Value, $"{path}.{property.Name}");
            }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (JsonElement item in value.EnumerateArray())
                    Visit(item, $"{path}[{index++}]");
            }
        }
    }

    [Fact]
    public void StatusSchemaDescribesExistingRequestedProgressAndExposureRefusals()
    {
        using JsonDocument document = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement status = StatusSchema(document.RootElement).GetProperty("properties");
        Assert.Equal("#/components/schemas/RequestedProgress", status.GetProperty("requestedProgress").GetProperty("items").GetProperty("$ref").GetString());

        JsonElement refusal = status.GetProperty("exposureRefusals").GetProperty("items").GetProperty("properties");
        foreach (string field in new[] { "at", "code", "reason", "goal", "assignment", "step" })
            Assert.Equal("string", refusal.GetProperty(field).GetProperty("type").GetString());
        foreach (string field in new[] { "goal", "assignment", "step" })
            Assert.True(refusal.GetProperty(field).GetProperty("nullable").GetBoolean(), field);

        JsonElement facts = refusal.GetProperty("facts");
        Assert.Equal("array", facts.GetProperty("type").GetString());
        JsonElement fact = facts.GetProperty("items").GetProperty("properties");
        foreach (string field in new[] { "severity", "code", "location", "message" })
            Assert.Equal("string", fact.GetProperty(field).GetProperty("type").GetString());
    }

    [Fact]
    public void StatusSchemaAcceptsRequestedProgressWithNullAndPresentMembers()
    {
        using var fixture = new ProgressFixture();
        fixture.Set("brief", ProgressRequestTests.FullRequest);
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        service.WorkerOptions = WorkerOptions.Default with { Clock = new WorkerClock(fixture.Attempt.AtTime) };
        StatusResponse pending = service.Status();
        RequestedProgress row = Assert.Single(pending.RequestedProgress!);
        Assert.Equal("pending", row.Freshness);

        using JsonDocument document = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement root = document.RootElement;
        JsonElement schema = StatusSchema(root);
        JsonElement wire = JsonSerializer.SerializeToElement(pending, ProtocolJson.Options);
        JsonElement item = Assert.Single(wire.GetProperty("requestedProgress").EnumerateArray());
        foreach (string field in new[] { "run", "claim", "liveness", "problem" })
            Assert.Equal(JsonValueKind.Null, item.GetProperty(field).ValueKind);
        Assert.False(item.TryGetProperty("claimPin", out _));
        Assert.Empty(ShapeErrors(root, schema, wire, "$"));

        // A run may precede its attempt, and unresolved reporting has no selected request or source.
        Check(row with { Attempt = null, Request = null, Source = null, CadenceSeconds = null });

        // Exercise the serialized shape of every nullable member when supplied, including an unrecorded claim.
        var claim = new WorkProgressClaim(fixture.Attempt.Id, row.By, "review", "Reading the widget.", row.AsOf, false);
        RequestedProgress populated = row with
        {
            Run = "fixture-run",
            Claim = claim,
            Request = RunEstate.Json(ProgressRequestTests.FullRequest),
            CadenceSeconds = 600,
            Liveness = new RunLiveness(60, row.AsOf),
            Problem = "The reporting request needs a choice of goal.",
            ClaimPin = "fixture-pin",
        };
        Check(populated);
        Check(populated with { Claim = claim with { Completed = true, Record = "fixture-record" } });

        void Check(RequestedProgress progress)
        {
            JsonElement value = JsonSerializer.SerializeToElement(pending with { RequestedProgress = [progress] }, ProtocolJson.Options);
            Assert.Empty(ShapeErrors(root, schema, value, "$"));
        }
    }

    private static JsonElement StatusSchema(JsonElement root) => root.GetProperty("paths").GetProperty("/v1/status").GetProperty("get")
        .GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema");

    // Check the status instances against the generated schema's types, local references and required properties.
    private static IEnumerable<string> ShapeErrors(JsonElement root, JsonElement schema, JsonElement value, string path)
    {
        if (schema.TryGetProperty("$ref", out JsonElement reference))
        {
            JsonElement target = root;
            foreach (string part in reference.GetString()![2..].Split('/')) target = target.GetProperty(part);
            foreach (string error in ShapeErrors(root, target, value, path)) yield return error;
            yield break;
        }

        if (schema.TryGetProperty("type", out JsonElement type))
        {
            bool matches = type.GetString() switch
            {
                "array" => value.ValueKind == JsonValueKind.Array,
                "object" => value.ValueKind == JsonValueKind.Object,
                "string" => value.ValueKind == JsonValueKind.String,
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
                "boolean" => value.ValueKind is JsonValueKind.False or JsonValueKind.True,
                _ => throw new InvalidOperationException("Unexpected status schema type: " + type.GetString()),
            };
            if (value.ValueKind == JsonValueKind.Null && schema.TryGetProperty("nullable", out JsonElement nullable))
                matches = nullable.GetBoolean();
            if (!matches)
            {
                yield return $"{path} has {value.ValueKind} but its schema expects {type.GetString()}.";
                yield break;
            }
        }
        else if (value.ValueKind == JsonValueKind.Null && schema.TryGetProperty("nullable", out _))
        {
            yield return $"{path} has nullable without an explicit type.";
            yield break;
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out JsonElement required))
                foreach (JsonElement field in required.EnumerateArray())
                    if (!value.TryGetProperty(field.GetString()!, out _)) yield return $"{path}.{field.GetString()} is required.";
            if (schema.TryGetProperty("properties", out JsonElement properties))
                foreach (JsonProperty field in value.EnumerateObject())
                    if (properties.TryGetProperty(field.Name, out JsonElement property))
                        foreach (string error in ShapeErrors(root, property, field.Value, $"{path}.{field.Name}")) yield return error;
        }
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out JsonElement items))
        {
            int index = 0;
            foreach (JsonElement item in value.EnumerateArray())
                foreach (string error in ShapeErrors(root, items, item, $"{path}[{index++}]")) yield return error;
        }
    }
}
