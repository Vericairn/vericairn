// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Tests;

/// <summary>A signed exposure-stop intent and its operator request, usable across the record, runtime and Remote tests.</summary>
public static class ExposureStopFixture
{
    public const string Reason = "The push carries outside text and private material.";

    public static JsonObject Operation(string verdict = "stop")
    {
        var exposure = new JsonObject
        {
            ["verdict"] = verdict,
            ["facts"] = new JsonArray(
                Fact("holds", "private paths", "present"),
                Fact("reads", "uncovered workspace commits", verdict == "stop" ? "present" : "absent"),
                Fact("sends", "push", "present")),
        };
        if (verdict == "stop") exposure["code"] = "operation.exposure";
        return new()
        {
            ["action"] = "push", ["provider"] = "git", ["identity"] = "fixture:push",
            ["intent"] = "Push the test changes.", ["target"] = new JsonObject { ["branch"] = "main" },
            ["status"] = "not-started", ["exposure"] = exposure, ["evidence"] = new JsonArray(),
        };

        static JsonObject Fact(string kind, string name, string state) =>
            new() { ["kind"] = kind, ["name"] = name, ["state"] = state, ["source"] = "fixture repository" };
    }

    public static JsonObject Request(TestEstate estate)
    {
        const string content = "Exact draft.";
        return new()
        {
            ["to"] = estate.OperatorId, ["askedBy"] = estate.OperatorId,
            ["action"] = "Review the push.", ["why"] = Reason, ["recommendation"] = "Review the exact changes.",
            ["consequence"] = "The push waits.", ["destination"] = "fixture repository", ["kind"] = "action",
            ["content"] = new JsonArray(new JsonObject
            {
                ["kind"] = "text", ["text"] = content, ["hash"] = ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(content)),
            }),
        };
    }

    public static RecordEnvelope ImportDuplicate(TestEstate estate, RecordEnvelope operation)
    {
        estate.SetClock(operation.AtTime.AddMonths(1));
        return estate.Add(operation.Type, operation.By, operation.Body.GetRawText(),
            operation.Subject, operation.Supersedes, id: operation.Id);
    }

    public static RecordEnvelope ImportCancellation(TestEstate estate, RecordEnvelope operation, IRecordSigner signer)
    {
        JsonObject body = JsonNode.Parse(operation.Body.GetRawText())!.AsObject();
        body["status"] = "canceled";
        body["reconciliation"] = "The cancellation claims the effect was never sent.";
        return estate.Add("operation", estate.OperatorId, body.ToJsonString(), operation.Subject, operation.Id, signer: signer);
    }

    public static (RecordEnvelope Operation, RecordEnvelope Request) Record(PolicyFixture fixture)
    {
        RecordEnvelope operation = fixture.Add("operation", Operation());
        RecordEnvelope request = fixture.Add("operator-request", Request(fixture.Estate), subject: operation.Reference);
        var findings = fixture.Estate.Load().Findings;
        Assert.False(findings.HasErrors, string.Join('\n', findings));
        return (operation, request);
    }
}
