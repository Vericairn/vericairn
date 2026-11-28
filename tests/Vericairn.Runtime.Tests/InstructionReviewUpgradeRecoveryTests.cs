// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("upgrade")]
public sealed class InstructionReviewUpgradeRecoveryTests
{
    private const string Release = "0.9.5";

    [Fact]
    public void InitialUpgradeReturnsTheInstructionRequestSigningRefusal()
    {
        using var run = new RunEstate(recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Review the submission locally.\n");
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        Configure(run.Service, published, client);

        var (plan, problem) = run.Service.Upgrade(new(Release, run.Estate.OperatorId, false) { OneWay = true });

        Assert.Null(plan);
        AssertSigningRefusal(problem, run.Estate.OperatorId);
        EstateModel model = run.Estate.Load();
        Assert.Null(model.Manifest!.Release);
        Assert.Empty(model.OfType("migration"));
        Assert.Empty(model.OfType("operator-request"));
    }

    [Fact]
    public void ResumeRequiresTheMigrationAuthorsKeyAndWritesOneSignedRequestWithIt()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Review the submission locally.\n");
        using var published = new PublishedReleaseFixture(Release);
        using var client = new HttpClient(published);
        Configure(run.Service, published, client);

        run.Service.BeforeStoringTogether = record =>
        {
            if (InstructionReviewUpgrade.IsRequest(record.Envelope))
                throw new IOException("The test stops the upgrade batch before it stores the request.");
        };
        var (interrupted, interruption) = run.Service.Upgrade(new(Release, run.Estate.OperatorId, false) { OneWay = true });
        Assert.Null(interrupted);
        Assert.Equal("reconcile-required", interruption?.Code);
        EstateModel partial = run.Estate.Load();
        RecordEnvelope migration = Assert.Single(partial.OfType("migration"));
        Assert.Empty(partial.OfType("operator-request"));
        Assert.Contains(partial.Findings, finding => finding.Code == "upgrade.incomplete");
        Assert.Null(partial.Manifest!.Release);

        run.Reopen();
        Configure(run.Service, published, client);
        var resume = new UpgradeRequest(Release, run.Estate.BuilderId, false) { OneWay = true };
        var (refused, problem) = RunEstate.WithFixtureKeysOffWorker(() => run.Service.Upgrade(resume), run.OperatorDevice);
        Assert.Null(refused);
        AssertSigningRefusal(problem, migration.By);
        partial = run.Estate.Load();
        Assert.Empty(partial.OfType("operator-request"));
        Assert.Null(partial.Manifest!.Release);

        var (applied, retryProblem) = run.Service.Upgrade(resume);
        Assert.Null(retryProblem);
        Assert.True(applied!.Applied);
        Assert.Equal(migration.Id, applied.Migration!.Id);
        EstateModel model = run.Estate.Load();
        RecordEnvelope request = Assert.Single(model.OfType("operator-request"));
        Assert.Equal(migration.Reference, request.Subject);
        Assert.Equal(migration.By, request.By);
        Assert.Equal(run.OperatorDevice, Assert.Single(request.Signatures).Device);
        Assert.True(SignatureChecks.IsAuthentic(model, request));
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.NotNull(model.Manifest!.Release);

        var (repeated, repeatProblem) = run.Service.Upgrade(resume);
        Assert.Null(repeatProblem);
        Assert.False(repeated!.Applied);
        Assert.Equal(request.Id, Assert.Single(run.Estate.Load().OfType("operator-request")).Id);
    }

    private static void Configure(EstateService service, PublishedReleaseFixture published, HttpClient client)
    {
        service.Providers.VericairnReleases = new GitHubReleaseSource(client);
        service.DependencyBuild = published.Build;
        service.DependencyPlatform = "linux-x64";
    }

    private static void AssertSigningRefusal(Problem? problem, string author)
    {
        Assert.NotNull(problem);
        Assert.Equal("rejected", problem.Code);
        Assert.Contains(author, problem.Message, StringComparison.Ordinal);
        Assert.Contains("holds one of that author's admitted device keys", problem.Message, StringComparison.Ordinal);
        Assert.Equal("signature.required", Assert.Single(problem.Findings).Code);
    }
}
