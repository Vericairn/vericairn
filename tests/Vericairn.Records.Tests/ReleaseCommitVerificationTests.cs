// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;

namespace Vericairn.Records.Tests;

public sealed class ReleaseCommitVerificationTests
{
    private const string Step = "release-commit";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAdmittedAuthorCannotClaimTheReleaseWasObserved(bool declareCi)
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCi);
        _ = declareCi ? flow.VerifyCi() : flow.VerifyLocal();

        flow.Run.AssertValid();
        AssertOpen(flow);
    }

    [Fact]
    public void FrozenIndexAloneLeavesReleaseCommitOpen()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.Run.AssertValid();
        AssertOpen(flow);
    }

    [Fact]
    public void TheReleaseGateDoesNotCountAPullRequestRunsHeadAsItsCheckout()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyCi(configure: body => body["environment"]!["runEvent"] = "pull_request");

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void TheReleaseGateWaitsForAReviewedGitHubWorkflowContract()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: null);
        flow.VerifyCi();

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void TheReleaseGateWaitsForDeclaredRequiredJobs()
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCiJobs: false);
        flow.VerifyCi();

        flow.Run.AssertValid();
        FlowPosition.StepInstance step = AssertOpen(flow, testDeclaration: true);
        Assert.Contains(step.Reasons, reason => reason.Contains("required job names", StringComparison.Ordinal));
    }

    [Fact]
    public void TheReleaseGateExplainsAnUnsupportedCiDeclaration()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciMethod: "gitlab-ci");

        flow.Run.AssertValid();
        FlowPosition.StepInstance step = AssertOpen(flow, testDeclaration: true);
        Assert.Contains(step.Reasons, reason => reason.Contains("gitlab-ci", StringComparison.Ordinal)
            && reason.Contains("Declare a GitHub Actions workflow", StringComparison.Ordinal)
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal));
        Assert.Null(step.Failed);
    }

    [Theory]
    [InlineData("failed", true, ReleaseCommitVerificationFixture.CiWorkflow)]
    [InlineData("unknown", true, ReleaseCommitVerificationFixture.CiWorkflow)]
    [InlineData("passed", false, ReleaseCommitVerificationFixture.CiWorkflow)]
    [InlineData("passed", true, "98765")]
    public void ReleaseCommitRejectsResultsFromTheWrongRun(string outcome, bool exactCommit, string workflow)
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyCi(outcome, exactCommit ? ReleaseCommitVerificationFixture.Commit : ReleaseFlowFixture.Commit, workflow);

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void PassingCiInAnotherRepositoryLeavesReleaseCommitOpen()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyCi(destination: "https://github.com/example/other");

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void ALocalVerificationCannotUseTheDeclaredDigestToClaimAnotherCommand()
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCi: false);
        RecordEnvelope mismatch = flow.VerifyLocal(body => body["command"] = "dotnet build");

        flow.Run.AssertValid();
        FlowPosition.StepInstance step = AssertOpen(flow, testDeclaration: true);
        Assert.DoesNotContain(step.Reasons, reason => reason.Contains(mismatch.Id, StringComparison.Ordinal));
    }

    [Fact]
    public void ALocalVerificationMustHaveTheDeclaredArgumentBoundaries()
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCi: false);
        RecordEnvelope mismatch = flow.VerifyLocal(body => body["commandArguments"] = new JsonArray(ReleaseCommitVerificationFixture.LocalCommand));

        flow.Run.AssertValid();
        FlowPosition.StepInstance step = AssertOpen(flow, testDeclaration: true);
        Assert.DoesNotContain(step.Reasons, reason => reason.Contains(mismatch.Id, StringComparison.Ordinal));
    }

    [Fact]
    public void AnAgentAttestationCannotStandInForAProviderRunReport()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyCi(configure: body =>
        {
            body["evidenceClass"] = "attestation";
            body["observer"] = "agent";
            body["evidence"] = new JsonArray();
        });

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Theory]
    [InlineData("runId", "43")]
    [InlineData("runWorkflow", "98765")]
    [InlineData("runHead", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
    [InlineData("runUrl", "https://github.com/example/other/actions/runs/42")]
    [InlineData("runStatus", "in_progress")]
    [InlineData("runConclusion", "failure")]
    [InlineData("runAttempt", "0")]
    [InlineData("runWorkflowHash", "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void AProviderRunReportMustAgreeWithTheDeclaredCheckAndVerification(string field, string value)
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyCi(configure: body => body["environment"]![field] = value);

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void ProviderReportMustHandOnTheObservedRun()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyCi(configure: body => body["evidence"] = new JsonArray());

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void PassingCiOfThePreviousRepositoryRevisionLeavesReleaseCommitOpen()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        JsonObject repository = PolicyFixture.Body(flow.Repository);
        repository["role"] = "Revised release source role.";
        flow.Run.Add("resource", repository, supersedes: flow.Repository.Id);
        flow.VerifyCi();

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void PassingCiOfAnUnspecifiedReleaseCommitLeavesTheStepOpen()
    {
        using var flow = new ReleaseCommitVerificationFixture(nameCommit: false);
        flow.VerifyCi();

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void PassingLocalCheckLeavesReleaseCommitOpenWhenCiIsDeclared()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyLocal();

        flow.Run.AssertValid();
        AssertOpen(flow, testDeclaration: true);
    }

    [Fact]
    public void ADeclaredLocalVerificationWaitsForAnObserverOrCi()
    {
        using var flow = new ReleaseCommitVerificationFixture(declareCi: false);
        RecordEnvelope local = flow.VerifyLocal();

        flow.Run.AssertValid();
        FlowPosition.StepInstance step = AssertOpen(flow, testDeclaration: true);
        Assert.Contains(step.Reasons, reason => reason.Contains("enrolled observer (CODE-217, 0.9.8) or a declared CI", StringComparison.Ordinal)
            && reason.Contains(local.Id, StringComparison.Ordinal)
            && reason.Contains(ReleaseCommitVerificationFixture.Commit, StringComparison.Ordinal));
        Assert.Null(step.Failed);
    }

    [Fact]
    public void TheStepAndOutputShareOneConfirmationOfTheExactReport()
    {
        using var flow = new ReleaseCommitVerificationFixture();
        flow.VerifyCi(commit: ReleaseFlowFixture.Commit);
        RecordEnvelope passing = flow.VerifyCi();
        flow.Run.AssertValid();
        EstateModel model = flow.Run.Estate.Load();
        var requests = new List<string>();
        bool canConfirm = true;
        model.MatchExternalEvidence = (matcher, record, declaration, _) =>
        {
            Assert.Equal(SoftwareReleaseVerification.CiEvidenceMatcher, matcher);
            Assert.Equal(ReleaseCommitVerificationFixture.CiWorkflow, declaration.GetProperty("workflow").GetString());
            Assert.Equal("ci-gate", Assert.Single(declaration.GetProperty("requiredJobs").EnumerateArray()).GetString());
            requests.Add(record.Id);
            return canConfirm ? new(record.AtTime) : new(null, "The provider is unavailable.");
        };

        FlowPosition.StepInstance step = Evaluate(flow, model);
        Assert.Equal(passing.Id, Assert.Single(requests));
        Assert.Equal("done", step.State);
        Assert.Equal(passing.Id, Assert.Single(step.Outputs, output => output.Name == "check").Carrier.Id);

        canConfirm = false;
        requests.Clear();
        FlowPosition.StepInstance waiting = Evaluate(flow, model);
        Assert.Equal(passing.Id, Assert.Single(requests));
        Assert.NotEqual("done", waiting.State);
        Assert.Null(waiting.Failed);
        Assert.Contains(waiting.Reasons, reason => reason.Contains("The provider is unavailable.", StringComparison.Ordinal));
    }

    [Fact]
    public void FrozenIndexAloneStillCompletesReleaseCommitWhenPinnedToTheOriginalFlow()
    {
        using var flow = new ReleaseCommitVerificationFixture(legacy: true, nameCommit: false);

        flow.Run.AssertValid();
        FlowPosition.StepInstance step = flow.Run.Step(Step);
        Assert.Equal("done", step.State);
        Assert.Equal("frozen-index", Assert.Single(step.Outputs).Name);
    }

    [Fact]
    public void TheOriginalReleaseFlowStillResolvesByItsPublishedHash()
    {
        using var estate = new TestEstate(3);
        var original = new TemplatePin(SoftwareFlows.Release, "1.0.0", "sha256:cbfa443ffc197d9112f4249d0ac20adceb76a2da2746f3d2b1c9a410d10e8390");

        Assert.Equal(original.Hash, TemplateCatalog.Resolve(estate.Load(), original).Hash);
    }

    [Fact]
    public void AnOrdinaryPredicateStillComparesLiteralTextThatResemblesAProviderValue()
    {
        JsonObject template = JsonNode.Parse(StarterFlows.Definitions.Single().Content.GetRawText())!.AsObject();
        JsonNode predicate = JsonNode.Parse("""{"type":"result","fields":{"summary":"{value.commit}"}}""")!;
        template["steps"]![0]!["done"] = new JsonArray(predicate);

        Assert.Empty(TemplateDefinition.Validate(JsonSerializer.SerializeToElement(template)));
        JsonElement bound = FlowRuns.Bind(JsonSerializer.SerializeToElement(predicate),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["value.commit"] = ReleaseCommitVerificationFixture.Commit });
        Assert.Equal("{value.commit}", bound.GetProperty("fields").GetProperty("summary").GetString());
    }

    private static FlowPosition.StepInstance AssertOpen(ReleaseCommitVerificationFixture flow, bool testDeclaration = false)
    {
        EstateModel model = flow.Run.Estate.Load();
        // Exercise the declaration independently of the runtime's provider adapter.
        if (testDeclaration) model.MatchExternalEvidence = (_, record, _, _) => new(record.AtTime);
        FlowPosition.StepInstance step = Evaluate(flow, model);
        Assert.NotEqual("done", step.State);
        Assert.DoesNotContain(step.Outputs, o => o.Kind == "verification");
        return step;
    }

    private static FlowPosition.StepInstance Evaluate(ReleaseCommitVerificationFixture flow, EstateModel model) =>
        Assert.Single(FlowPosition.Derive(model, flow.Run.Goal, flow.Run.Estate.Clock).Steps, step => step.Name == Step);
}
