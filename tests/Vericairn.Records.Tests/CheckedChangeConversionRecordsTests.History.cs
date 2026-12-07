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
        RecordEnvelope[] operations = LegacyChangeOperationFixture.RecordOpening(f.Estate, stray, repository, f.OperatorSigner);

        f.Estate.SetClock(afterConversion);
        f.Estate.Add("reconciliation", f.Estate.OperatorId, JsonSerializer.Serialize(new
        {
            kept = conversion.Id,
            withdrawn = new[] { stray.Id },
            note = "Keep the signed conversion and withdraw the stray product revision.",
        }), f.Previous.Reference, signer: f.OperatorSigner);

        EstateModel model = f.Estate.Load();
        AssertValid(model);
        Assert.True(model.Counts(stray));
        Assert.False(model.IsCurrent(stray));
        Assert.Equal(conversion.Id, Assert.Single(model.Current("product")).Id);
        Assert.Equal(operations[^1].Id, Assert.Single(model.Current("operation")).Id);
        Assert.All(operations, record =>
        {
            Assert.True(model.Counts(record));
            Assert.True(SignatureChecks.IsAuthentic(model, record));
        });
    }
}
