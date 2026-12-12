// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubMergeRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARecordedLandingCanBeObservedWithoutReadingTheOldHeadsChecks(bool queued)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.Memory.QueueRequired = queued;
        f.Provider.AfterEffect = () => throw new IOException("The receipt was lost.");
        ChangeResponse prior = f.Service.ChangesMerge(f.Merge);
        Assert.Equal("uncertain", prior.Status);
        f.Reopen();
        List<string> requests = [];
        f.Provider.PullHost = LandingHost(requests, checksReadable: false);

        ChangeResponse found = f.Service.ChangesObserve(new(prior.Operation!.Id, f.Estate.OperatorId));

        Assert.True(found.Ok, found.Message);
        Assert.Equal((prior.Identity, "observed-success", "passed", Merged), (found.Identity, found.Status, found.CheckStatus, found.MergeCommit));
        Assert.Equal(Merged, f.Provider.ObservedTarget);
        Assert.Contains("view", requests);
        Assert.DoesNotContain(requests, route => route.Contains("/check-runs?", StringComparison.Ordinal));
        Assert.Equal(1, f.Provider.Memory.Effects);
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    [Fact]
    public void TheImmediateMergeReceiptDoesNotDependOnReadingTheOldHeadsChecks()
    {
        List<string> requests = [];
        ChangeReceipt receipt = LandingHost(requests, checksReadable: false).Merge("Example/widget", "1", Head);

        Assert.Equal(("1", Merged, "main"), (receipt.PullRequest, receipt.MergeCommit, receipt.Target));
        Assert.DoesNotContain(requests, route => route.Contains("/check-runs?", StringComparison.Ordinal));
    }

    [Fact]
    public void AnotherPullRequestCannotConfirmTheImmediateMergeReceipt()
    {
        ChangeReceipt receipt = LandingHost([], checksReadable: true, number: 2).Merge("Example/widget", "1", Head);

        Assert.Equal("1", receipt.PullRequest);
        Assert.Null(receipt.MergeCommit);
    }

    [Theory]
    [InlineData("release")]
    [InlineData("")]
    public void AnImmediateMergeAcknowledgementMustConfirmTheRequestedTarget(string acknowledgedTarget)
    {
        using var f = new Fixture();
        f.SeedPull();
        List<string> requests = [];
        f.Provider.PullHost = LandingHost(requests, checksReadable: true, acknowledging: true, target: acknowledgedTarget);

        ChangeResponse result = f.Service.ChangesMerge(f.Merge);

        Assert.False(result.Ok);
        Assert.Equal("uncertain", result.Status);
        Assert.NotNull(result.Operation);
        Assert.Null(result.MergeCommit);
        Assert.Null(f.Provider.ObservedTarget);
        Assert.False(f.Current("change-merge").Body.GetProperty("target").TryGetProperty("mergeCommit", out _));
        Assert.Single(requests, route => route.EndsWith("/merge", StringComparison.Ordinal));
        Assert.Single(requests, route => route.Contains("/check-runs?", StringComparison.Ordinal));

        ChangeResponse observed = f.Service.ChangesObserve(new(result.Operation.Id, f.Estate.OperatorId));

        Assert.False(observed.Ok);
        Assert.Equal(result.Identity, observed.Identity);
        Assert.Null(observed.MergeCommit);
        Assert.Null(f.Provider.ObservedTarget);
        Assert.Single(requests, route => route.EndsWith("/merge", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProviderWithoutATargetInItsReceiptNeedsAnExactLandingObservation(bool readable)
    {
        using var f = new Fixture();
        f.SeedPull();
        f.Provider.UseLegacyMergeReceipt = true;
        f.Provider.AfterEffect = () => f.Provider.ReadUnavailable = !readable;

        ChangeResponse result = f.Service.ChangesMerge(f.Merge);

        Assert.Equal(readable, result.Ok);
        Assert.Equal(readable ? "observed-success" : "uncertain", result.Status);
        Assert.Equal(readable ? Merged : null, result.MergeCommit);
        Assert.Equal(readable ? Merged : null, f.Provider.ObservedTarget);
        Assert.Equal(1, f.Provider.Memory.Effects);
    }

    private static GitHubPullRequestProvider LandingHost(List<string> requests, bool checksReadable, int number = 1,
        bool acknowledging = false, string target = "main") =>
        new(info =>
        {
            string route = info.ArgumentList[1];
            requests.Add(route);
            if (route.EndsWith("/merge", StringComparison.Ordinal))
                return new(ProcessOutcome.Exited, true, 0, "{}", string.Empty);
            bool dispatched = requests.Any(request => request.EndsWith("/merge", StringComparison.Ordinal));
            bool merged = !acknowledging || dispatched;
            if (route == "view")
                return new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(new
                {
                    number, headRefOid = Head, headRefName = "work/change", baseRefName = merged ? target : "main", state = merged ? "MERGED" : "OPEN",
                    mergeCommit = merged ? new { oid = Merged } : null, isCrossRepository = false,
                }), string.Empty);
            if (route.Contains("/check-runs?", StringComparison.Ordinal))
                return checksReadable && !(acknowledging && dispatched)
                    ? new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(new[]
                    {
                        new { total_count = Required.Length, check_runs = Required.Select(name => new { name, head_sha = Head, status = "completed", conclusion = "success" }) },
                    }), string.Empty)
                    : new(ProcessOutcome.Exited, true, 1, string.Empty, "Unavailable check inventory.");
            if (route.Contains("/status?", StringComparison.Ordinal))
                return new(ProcessOutcome.Exited, true, 0, JsonSerializer.Serialize(new[]
                {
                    new { total_count = 0, sha = Head, statuses = Array.Empty<object>() },
                }), string.Empty);
            throw new InvalidOperationException("Unexpected provider read.");
        });
}
