// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed class InstructionReviewRequestSignatureTests
{
    [Fact]
    public void AnUnsignedRevisionCannotReplaceTheMigrationAuthorsInventory()
    {
        using var f = new PolicyFixture();
        RecordEnvelope migration = f.Add("migration", new JsonObject
        {
            ["fromPin"] = f.Estate.Load().Manifest!.Describe(), ["toPin"] = "release 0.9.5",
            ["fromFormat"] = 3, ["toFormat"] = 3, ["migrations"] = new JsonArray(), ["changes"] = new JsonArray(),
        });
        JsonObject body = OperatorRequestTests.Body(f.Estate);
        body["askedBy"] = f.Estate.OperatorId;
        body["destination"] = InstructionReviewUpgrade.Destination;
        body["content"] = new JsonArray(new JsonObject
        {
            ["kind"] = "text", ["text"] = InstructionReviewUpgrade.EmptyText,
            ["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes(InstructionReviewUpgrade.EmptyText)),
        });
        RecordEnvelope first = f.Add("operator-request", body, subject: migration.Reference, sign: false);
        body["recommendation"] = "The inventory has been checked again.";
        RecordEnvelope unsigned = f.Add("operator-request", body, subject: migration.Reference, supersedes: first.Id, sign: false);
        EstateModel model = f.Estate.Load();

        Assert.Contains(model.Findings, finding => finding.Code == "signature.required" && finding.Location == unsigned.ExpectedPath);
        Assert.False(model.Counts(unsigned));
        Assert.Equal(first.Id, Assert.Single(model.Current("operator-request")).Id);
    }
}
