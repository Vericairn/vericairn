// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Policies;

namespace Vericairn.Runtime.Tests;

public sealed class CommitMessageVersionTwoTests
{
    private const string Builder = "Signed-off-by: Estate Builder <builder@example.invalid>";
    private const string Reviewer = "Signed-off-by: Estate Reviewer <reviewer@example.invalid>";
    private const string Origin = "Reviewed-at: Example Estate";
    private const string Reason = "Stage the revised message rule during the approved transition.";
    private const string Code = "policy.commit-messages";
    private static readonly string[] WarningEffects = ["Set the term check to warn."];
    private static readonly string[] PublicationExcluded = ["publication"];

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"blockedTerms":"refuse"}""")]
    [InlineData("""{"blockedTerms":"warn"}""")]
    [InlineData("""{"blockedTerms":"warn","reason":" ","decision":"01M7XFNX3BZA9A4AZ60MCP8KA6"}""")]
    [InlineData("""{"blockedTerms":"warn","reason":"Approved transition.","decision":"invalid"}""")]
    [InlineData("""{"trailer":"Signed-off-by: Estate Builder"}""")]
    [InlineData("""{"trailer":[]}""")]
    [InlineData("""{"trailer":["Reviewed-by: A Person","Reviewed-by: A Person"]}""")]
    [InlineData("""{"trailer":["Reviewed-by: A Person\n"]}""")]
    [InlineData("""{"trailer":["Reviewed-by: A Person",3]}""")]
    [InlineData("""{"trailer":["Reviewed-by: A Person"],"reason":"A reason without warn."}""")]
    public void VersionTwoRejectsParametersOutsideItsClosedShape(string text)
    {
        using JsonDocument json = JsonDocument.Parse(text);
        Assert.NotNull(CommitMessages.Validate(json.RootElement, 2));
    }

    [Fact]
    public void WarnOnlyNeedsNoListAndReportsTheExactDecisionAndReason()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        RecordEnvelope decision = AddDecision(fixture.Estate, signing);
        RecordEnvelope policy = CommitMessageTests.Declare(fixture.Estate, signing, "message-warning",
            WarnRule(decision.Id));
        CommitMessages.Settings settings = CommitMessages.In(fixture.Estate.Load(), fixture.Estate.Clock);
        Assert.Equal(CommitMessages.Warn, settings.Level);
        Assert.Equal(new CommitMessages.WarningRelaxation(policy.Id, Reason, decision.Id), Assert.Single(settings.WarningRelaxations));
        Assert.False(settings.RequiresTrailers);

        Assert.Null(CommitMessages.Validate(JsonSerializer.SerializeToElement(new { blockedTerms = "warn" })));
        Assert.NotNull(CommitMessages.Validate(JsonSerializer.SerializeToElement(new { blockedTerms = "warn", reason = Reason, decision = decision.Id })));
        Assert.Contains(fixture.Service.PolicyKinds(), kind => kind.Kind == CommitMessages.Kind && kind.Version == 2);
        Assert.Contains(fixture.Service.Policy("message-warning")!.Findings, finding => finding.Kind == CommitMessages.Kind
            && finding.Version == 2 && finding.Verdict == "satisfied");
    }

    [Fact]
    public void LegacyWarnStillHasNoInventedReasonOrDecisionAndAnExplicitRefusalWins()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        RecordEnvelope legacy = CommitMessageTests.Declare(fixture.Estate, signing, "legacy-warning",
            CommitMessageTests.Rule("level", CommitMessages.Kind, new JsonObject { ["blockedTerms"] = "warn" }));
        CommitMessages.Settings settings = CommitMessages.In(fixture.Estate.Load(), fixture.Estate.Clock);
        Assert.Equal(CommitMessages.Warn, settings.Level);
        Assert.Equal(new CommitMessages.WarningRelaxation(legacy.Id, null, null), Assert.Single(settings.WarningRelaxations));

        RecordEnvelope decision = AddDecision(fixture.Estate, signing);
        CommitMessageTests.Declare(fixture.Estate, signing, "updated-warning", WarnRule(decision.Id));
        CommitMessageTests.Declare(fixture.Estate, signing, "strict-terms",
            CommitMessageTests.Rule("level", CommitMessages.Kind, new JsonObject { ["blockedTerms"] = "refuse" }));
        settings = CommitMessages.In(fixture.Estate.Load(), fixture.Estate.Clock);
        Assert.Equal(CommitMessages.Refuse, settings.Level);
        Assert.Empty(settings.WarningRelaxations);
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("principal")]
    [InlineData("later")]
    public void AWarningCannotRestOnAMissingWrongTypeOrLaterDecision(string reference)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        string id = reference == "principal" ? fixture.Estate.BuilderId : Ulid.NewUlid(fixture.Estate.Clock).Value;
        CommitMessageTests.RecordDeclaration(fixture.Estate, signing, "unproved-warning", WarnRule(id));
        if (reference == "later") AddDecision(fixture.Estate, signing, id);

        EstateModel model = fixture.Estate.Load();
        Assert.Contains(model.Findings, finding => finding.Code == Code
            && finding.Message.Contains("operator decision recorded before this policy", StringComparison.Ordinal));
        Assert.Equal(CommitMessages.Refuse, CommitMessages.In(model, fixture.Estate.Clock).Level);
    }

    [Fact]
    public void AWarningCannotRestOnADecisionRecordedByAnotherPrincipal()
    {
        using var fixture = new PolicyFixture();
        RecordEnvelope decision = fixture.Add("decision", fixture.DecisionBody(), builder: true);
        JsonObject policy = fixture.PolicyBody("unproved-warning", duty: false);
        policy["startsAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(2));
        policy["rules"] = new JsonArray(WarnRule(decision.Id));
        fixture.Policy(policy);

        EstateModel model = fixture.Estate.Load();
        Assert.Contains(model.Findings, finding => finding.Code == Code
            && finding.Message.Contains("operator decision recorded before this policy", StringComparison.Ordinal));
        Assert.Equal(CommitMessages.Refuse, CommitMessages.In(model, fixture.Estate.Clock).Level);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("unsigned-list")]
    [InlineData("later-signed-list")]
    public void AlternativeTrailersNeedAnEarlierOperatorSignedList(string state)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        if (state == "unsigned-list") DeclareList(fixture, null);
        CommitMessageTests.RecordDeclaration(fixture.Estate, signing, "trailers", AlternativeRule(Builder, Reviewer));
        if (state == "later-signed-list") DeclareList(fixture, signing);

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == Code
            && finding.Message.Contains("sign a list-form", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void AlternativeTrailersNeedTheRequiredReaderMarker(bool? mark)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        DeclareList(fixture, signing);
        JsonObject rule = AlternativeRule(Builder, Reviewer);
        if (mark is bool value) rule[CommitMessages.ReaderMarker] = value;
        else rule.Remove(CommitMessages.ReaderMarker);
        CommitMessageTests.RecordDeclaration(fixture.Estate, signing, "trailers", rule);

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == Code
            && finding.Location.EndsWith(".requiresReader", StringComparison.Ordinal));
    }

    [Fact]
    public void AReaderWithThePreviousClosedRuleShapeRejectsAlternativesAndAcceptsWarnOnly()
    {
        JsonObject alternatives = AlternativeRule(Builder, Reviewer);
        string decision = Ulid.NewUlid().Value;
        Assert.Contains(ReadPreviousRule(alternatives), finding => finding.Location.EndsWith(".requiresReader", StringComparison.Ordinal));
        Assert.False(ReadPreviousRule(WarnRule(decision)).HasErrors);
        Assert.Null(CommitMessages.Validate(JsonSerializer.SerializeToElement(alternatives["parameters"]), 2));

        static FindingList ReadPreviousRule(JsonObject rule)
        {
            var findings = new FindingList();
            var reader = new BodyReader(JsonSerializer.SerializeToElement(rule), "policy.rule", findings, 3);
            reader.Allow("key");
            reader.Allow("kind");
            reader.Allow("version");
            reader.Allow("parameters");
            reader.NoOtherKeys();
            return findings;
        }
    }

    [Fact]
    public void ARequiredAlternativeContainingABlockedTermIsRefusedWhenTheRuleIsRecorded()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        DeclareList(fixture, signing);
        CommitMessageTests.Declare(fixture.Estate, signing, "blocked-names",
            CommitMessageTests.Rule("terms", BlockedTerms.Kind, new JsonObject { ["terms"] = new JsonArray("Tern") }));
        CommitMessageTests.RecordDeclaration(fixture.Estate, signing, "trailers",
            AlternativeRule(Builder, "Signed-off-by: TERN services"));

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == Code
            && finding.Message.Contains("required trailer line carries a blocked term", StringComparison.Ordinal));
    }

    [Fact]
    public void EachCommitMayChooseItsOwnExactAlternativeAndLegacyRequirementsStillApply()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        DeclareList(fixture, signing);
        RecordEnvelope policy = CommitMessageTests.Declare(fixture.Estate, signing, "trailers", AlternativeRule(Builder, Reviewer));
        CommitMessageTests.Declare(fixture.Estate, signing, "origin",
            CommitMessageTests.Rule("trailer", CommitMessages.Kind, new JsonObject { ["trailer"] = Origin }));
        CommitMessages.Settings settings = CommitMessages.In(fixture.Estate.Load(), fixture.Estate.Clock);
        Assert.Equal([Origin, Builder], settings.RequiredTrailers.Select(line => line.Line));
        Assert.True(settings.RequiresTrailers);
        Assert.Null(CommitMessages.Check(settings, [("first", Message(Builder, Origin)), ("second", Message(Reviewer, Origin))]).Refusal);
        Assert.Equal(CommitMessages.Missing, CommitMessages.Check(settings, [("missing", Message(Reviewer))]).Refusal?.Kind);
        Assert.Equal(CommitMessages.Missing, CommitMessages.Check(settings, [("missing", Message(Origin))]).Refusal?.Kind);
        Assert.Equal(CommitMessages.Missing, CommitMessages.Check(settings, [("earlier", Message(Reviewer) + "\n\n" + Origin)]).Refusal?.Kind);

        foreach (string changed in new[] { Reviewer + " ", Reviewer.ToLowerInvariant(), "Signed-off-by : Someone Else" })
        {
            CommitMessages.Finding? refused = CommitMessages.Check(settings, [("altered", Message(Origin, Reviewer, changed))]).Refusal;
            Assert.Equal(new CommitMessages.Finding("altered", CommitMessages.Altered, policy.Id), refused);
        }
    }

    [Fact]
    public void RepositoryTrailerOverridesUseTheExactLineAndIdentifyTheDeclaration()
    {
        CommitMessages.Settings settings = CommitMessages.Settings.None.WithRepository(null, Reviewer, "code");
        Assert.Null(CommitMessages.Check(settings, [("exact", Message(Reviewer))]).Refusal);
        Assert.Equal(new CommitMessages.Finding("altered", CommitMessages.Altered, "code", Repository: true),
            CommitMessages.Check(settings, [("altered", Message(Reviewer + " "))]).Refusal);
    }

    private static string Message(params string[] trailers) => "Update the widget\n\n" + string.Join('\n', trailers);

    private static JsonObject WarnRule(string decision) => CommitMessageTests.Rule("level", CommitMessages.Kind,
        new JsonObject { ["blockedTerms"] = "warn", ["reason"] = Reason, ["decision"] = decision }, version: 2);

    private static JsonObject AlternativeRule(params string[] lines)
    {
        JsonObject rule = CommitMessageTests.Rule("trailer", CommitMessages.Kind,
            new JsonObject { ["trailer"] = new JsonArray(lines.Select(line => (JsonNode?)JsonValue.Create(line)).ToArray()) }, version: 2);
        rule[CommitMessages.ReaderMarker] = true;
        return rule;
    }

    private static RecordEnvelope AddDecision(TestEstate estate, CommitMessageTests.Signing signing, string? id = null) =>
        estate.Add("decision", estate.OperatorId, JsonSerializer.Serialize(new
        {
            title = "Commit-message transition",
            statement = "Apply the approved warning period.",
            summary = "Allow the approved term warning.",
            synthesis = "Temporary warnings allow a review.",
            effects = WarningEffects,
            affects = Array.Empty<string>(),
            decidedBy = estate.OperatorId,
            decidedAt = RecordParser.FormatTimestamp(estate.Clock),
            stake = "low",
            notAuthorized = PublicationExcluded,
        }), id: id, signer: signing.Signer);

    private static RecordEnvelope DeclareList(ChangesFlowTests.Fixture fixture, CommitMessageTests.Signing? signing)
    {
        JsonObject product = JsonNode.Parse(fixture.Estate.Load().ById[fixture.Product].Body.GetRawText())!.AsObject();
        product["changes"] = new JsonObject { ["repositories"] = new JsonArray(fixture.Entry("code")) };
        return fixture.Estate.Add("product", fixture.Estate.OperatorId, product.ToJsonString(), supersedes: fixture.Product, signer: signing?.Signer);
    }
}
