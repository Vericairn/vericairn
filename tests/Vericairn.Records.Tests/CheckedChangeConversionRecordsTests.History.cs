// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed partial class CheckedChangeConversionRecordsTests
{
    [Fact]
    public void WithdrawingAStrayDoesNotInvalidateAChangeAlreadyRecordedAgainstIt()
    {
        using var f = new ConversionEstate();
        f.Request();
        RecordEnvelope conversion = f.Estate.Add("product", f.Estate.OperatorId, Converted(f.Previous).ToJsonString(),
            supersedes: f.Previous.Id, signer: f.OperatorSigner);
        DateTimeOffset afterConversion = f.Estate.Clock;

        // These signed records arrive from another machine that was still on 0.9.5.
        f.Estate.SetClock(f.Migration.AtTime.AddSeconds(-7));
        JsonObject edit = Copy(f.Previous.Body);
        edit["summary"] = "A product revision from a machine still on the earlier pin.";
        RecordEnvelope stray = f.Estate.Add("product", f.Estate.BuilderId, edit.ToJsonString(),
            supersedes: f.Previous.Id, signer: f.BuilderSigner);
        JsonNode changes = edit["changes"]!;
        RecordEnvelope repository = f.Estate.Load().ById[changes["repository"]!.GetValue<string>()];
        var operation = new JsonObject
        {
            ["provider"] = changes["provider"]!.DeepClone(),
            ["action"] = "change-open",
            ["identity"] = "opening-before-reconciliation",
            ["intent"] = "Open the legacy change for review.",
            ["status"] = "not-started",
            ["target"] = new JsonObject
            {
                ["head"] = new string('a', 40), ["branch"] = "work/legacy", ["target"] = changes["target"]!.DeepClone(),
                ["product"] = stray.Id, ["productHash"] = stray.ComputedHash,
                ["repository"] = repository.Id, ["repositoryHash"] = repository.ComputedHash, ["destination"] = "Example/code",
            },
            ["requiredChecks"] = changes["requiredChecks"]!.DeepClone(),
            ["evidence"] = new JsonArray(),
        };
        RecordEnvelope intent = f.Estate.Add("operation", f.Estate.OperatorId, operation.ToJsonString(), signer: f.OperatorSigner);
        operation["status"] = "dispatched";
        operation["dispatchedAt"] = RecordParser.FormatTimestamp(f.Estate.Clock.AddSeconds(1));
        RecordEnvelope dispatched = f.Estate.Add("operation", f.Estate.OperatorId, operation.ToJsonString(), supersedes: intent.Id,
            signer: f.OperatorSigner);
        operation["status"] = "observed-success";
        operation["observed"] = new JsonObject
        {
            ["summary"] = "The pull request was opened at the requested head.",
            ["at"] = RecordParser.FormatTimestamp(f.Estate.Clock.AddSeconds(1)),
        };
        RecordEnvelope observed = f.Estate.Add("operation", f.Estate.OperatorId, operation.ToJsonString(), supersedes: dispatched.Id,
            signer: f.OperatorSigner);

        f.Estate.SetClock(afterConversion);
        f.Estate.Add("reconciliation", f.Estate.OperatorId, JsonSerializer.Serialize(new
        {
            kept = conversion.Id,
            withdrawn = new[] { stray.Id },
            note = "Keep the signed conversion and withdraw the stray product revision.",
        }), f.Previous.Reference, signer: f.OperatorSigner);

        EstateModel model = f.Estate.Load();
        AssertValid(model);
        Assert.False(model.Counts(stray));
        Assert.Equal(conversion.Id, Assert.Single(model.Current("product")).Id);
        Assert.Equal(observed.Id, Assert.Single(model.Current("operation")).Id);
        Assert.True(SignatureChecks.IsAuthentic(model, observed));
    }
}
