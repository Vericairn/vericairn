// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Tests;

/// <summary>A checked opening written in the shape used by the 0.9.5 runtime.</summary>
public static class LegacyChangeOperationFixture
{
    public static RecordEnvelope[] RecordOpening(TestEstate estate, RecordEnvelope product, RecordEnvelope repository, IRecordSigner signer)
    {
        const string action = "change-open";
        const string branch = "work/legacy";
        string head = new('a', 40);
        JsonElement changes = product.Body.GetProperty("changes");
        string provider = changes.GetProperty("provider").GetString()!;
        string destination = repository.Body.GetProperty("location").EnumerateObject().Single().Value.GetString()!;
        var target = new JsonObject
        {
            ["product"] = product.Id,
            ["productHash"] = product.ComputedHash,
            ["repository"] = repository.Id,
            ["repositoryHash"] = repository.ComputedHash,
            ["destination"] = destination,
            ["target"] = changes.GetProperty("target").GetString(),
            ["head"] = head,
            ["branch"] = branch,
        };
        var operation = new JsonObject
        {
            ["provider"] = provider,
            ["action"] = action,
            ["identity"] = $"{provider}:{repository.Id}:{action}:{branch}:{head}:{product.ComputedHash[7..]}",
            ["intent"] = $"{action} at the pinned head, with the declared repository and checks.",
            ["status"] = "not-started",
            ["target"] = target,
            ["requiredChecks"] = JsonNode.Parse(changes.GetProperty("requiredChecks").GetRawText()),
            ["evidence"] = new JsonArray(),
            ["exposure"] = JsonSerializer.SerializeToNode(new
            {
                verdict = "pass",
                facts = new[] { new { kind = "sends", name = "outward effect", source = action, state = "present", unprobed = false } },
            }),
        };
        // 0.9.5 uses product:<revision-id> as the subject on every stage, and the target carries its exact hash.
        var subject = new RecordReference("product", product.Id, null);
        RecordEnvelope intent = estate.Add("operation", estate.OperatorId, operation.ToJsonString(), subject, signer: signer);

        target["contentHash"] = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(new { Title = "Legacy change", Body = "Review legacy change." }));
        operation["status"] = "dispatched";
        operation["dispatchedAt"] = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1));
        RecordEnvelope dispatched = estate.Add("operation", estate.OperatorId, operation.ToJsonString(), subject, intent.Id, signer: signer);

        target["pullRequest"] = "1";
        operation["status"] = "observed-success";
        operation["observed"] = new JsonObject
        {
            ["summary"] = "The host confirmed the opened pull request at the requested head.",
            ["at"] = RecordParser.FormatTimestamp(estate.Clock.AddSeconds(1)),
        };
        RecordEnvelope observed = estate.Add("operation", estate.OperatorId, operation.ToJsonString(), subject, dispatched.Id, signer: signer);
        return [intent, dispatched, observed];
    }
}
