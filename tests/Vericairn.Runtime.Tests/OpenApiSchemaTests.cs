// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;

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
        JsonElement status = document.RootElement.GetProperty("paths").GetProperty("/v1/status").GetProperty("get")
            .GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json")
            .GetProperty("schema").GetProperty("properties");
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
}
