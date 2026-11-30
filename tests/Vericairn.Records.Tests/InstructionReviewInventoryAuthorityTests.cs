// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public sealed class InstructionReviewInventoryAuthorityTests
{
    [Fact]
    public void AnInventoryRevisionWithOnlyFileCustodyDoesNotReplaceTheCurrentRequest()
    {
        using var fixture = new PolicyFixture();
        string commit = new('c', 40);
        RecordEnvelope repository = fixture.Estate.Add("resource", fixture.Estate.OperatorId,
            $$"""{"kind":"repository","name":"Widget","role":"Local source.","location":{"rootCommit":"{{commit}}"},"visibility":"private"}""",
            signer: fixture.OperatorSigner);
        RecordEnvelope migration = fixture.Add("migration", new JsonObject
        {
            ["fromPin"] = fixture.Estate.Load().Manifest!.Describe(), ["toPin"] = "release 0.9.5",
            ["fromFormat"] = 3, ["toFormat"] = 3, ["migrations"] = new JsonArray(), ["changes"] = new JsonArray(),
        });
        JsonObject body = OperatorRequestTests.Body(fixture.Estate);
        body["askedBy"] = migration.By;
        body["destination"] = InstructionReviewUpgrade.Destination;
        body["content"] = Content(InstructionReviewUpgrade.Text(new(repository.Reference,
            new RepositoryInstructionReview("AGENTS.md", ContentHash.Sha256("Local instructions."u8), commit))));
        RecordEnvelope first = fixture.Add("operator-request", body, subject: migration.Reference);
        body["content"] = Content(InstructionReviewUpgrade.EmptyText);
        RecordEnvelope revised = fixture.Add("operator-request", body, subject: migration.Reference, supersedes: first.Id);
        EstateModel model = fixture.Estate.Load();

        Assert.True(SignatureChecks.IsAuthentic(model, revised));
        Assert.Contains(model.Findings, finding => finding.Code == "operator-request.inventory-presence" && finding.Location == revised.ExpectedPath);
        Assert.False(model.Counts(revised));
        Assert.Equal(first.Id, Assert.Single(OperatorRequests.Open(model)).Id);
    }

    private static JsonArray Content(string text) => new(new JsonObject
    {
        ["kind"] = "text", ["text"] = text, ["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)),
    });
}
