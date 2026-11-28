// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public sealed class RepositoryInstructionIndependenceTests
{
    private static readonly string[] ContributorRoles = ["contributor"];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AResourceAuthorRemainsIneligibleAfterAnAgentResavesIt(int authoredRevision)
    {
        using var fixture = new PolicyFixture();
        TestEstate estate = fixture.Estate;
        string author = Participant("Repository contributor");
        string independent = Participant("Instruction reviewer");
        StoreSigner authorSigner = fixture.AdmitSigner(author);
        StoreSigner independentSigner = fixture.AdmitSigner(independent);
        const string resourceBody = """
            {"kind":"repository","name":"Example repository","role":"Development","location":{"github":"Example/example"},"visibility":"private"}
            """;

        RecordEnvelope original = SaveResource(authoredRevision == 0);
        RecordEnvelope edited = SaveResource(authoredRevision == 1, original.Id);
        RecordEnvelope resaved = estate.Add("resource", estate.BuilderId, resourceBody, supersedes: edited.Id, signer: fixture.BuilderSigner);
        string reviewBody = JsonSerializer.Serialize(new
        {
            independence = "independent-person",
            outcome = "pass",
            summary = "Reviewed the exact instruction file.",
            findings = Array.Empty<string>(),
            files = new[] { new { path = "AGENTS.md", hash = ContentHash.Sha256(Encoding.UTF8.GetBytes("Use the package tests.")), commit = new string('a', 40) } },
        });
        RecordEnvelope ineligible = estate.Add("review", author, reviewBody, resaved.Reference, signer: authorSigner);
        RecordEnvelope eligible = estate.Add("review", independent, reviewBody, resaved.Reference, signer: independentSigner);

        EstateModel model = estate.Load();
        Assert.True(model.IsCurrent(resaved));
        Assert.Contains(model.Findings, finding => finding.Code == "review.independence" && finding.Location == ineligible.ExpectedPath);
        Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error && finding.Location == eligible.ExpectedPath);
        Assert.Equal(eligible.Id, Assert.Single(RepositoryInstructionReview.Passing(model, resaved, before: null, canCut: _ => true)).Review.Id);

        string Participant(string name) => estate.Add("principal", estate.OperatorId,
            JsonSerializer.Serialize(new { kind = "human", name, roles = ContributorRoles }), signer: fixture.OperatorSigner).Id;

        RecordEnvelope SaveResource(bool byAuthor, string? supersedes = null) => estate.Add("resource",
            byAuthor ? author : estate.OperatorId, resourceBody, supersedes: supersedes,
            signer: byAuthor ? authorSigner : fixture.OperatorSigner);
    }
}
