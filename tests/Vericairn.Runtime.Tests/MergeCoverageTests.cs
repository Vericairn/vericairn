// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Hashing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class MergeCoverageTests
{
    [Fact]
    public void TheExactObservedTargetHeadProvesAnEmptyRangeWithoutWorkspaceHistory()
    {
        using var f = new Fixture();
        f.SeedPull();

        ChangeResponse merged = f.Service.ChangesMerge(f.Merge);

        Assert.True(merged.Ok, merged.Message);
        Assert.Equal("passed", merged.CheckStatus);
        Assert.Equal(Head, f.Provider.MergedHead);
        Assert.Equal(Merged, f.Provider.ObservedTarget);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingTargetHeadAndWorkspaceHistoryStopDirectAndQueuedMerges(bool queueRequired)
    {
        using var f = new Fixture(rangeEvidence: false);
        f.SeedPull();
        f.Provider.Memory.QueueRequired = queueRequired;

        ChangeResponse stopped = f.Service.ChangesMerge(f.Merge);

        Assert.False(stopped.Ok);
        Assert.Equal("operation.range-review", stopped.Problem?.Code);
        Assert.Equal("not-started", stopped.Status);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Null(f.Provider.MergedHead);
        Assert.Null(f.Provider.EnqueuedHead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectAndQueuedMergesWaitForAnExactRenderedReviewOfTheIncomingCommits(bool queueRequired)
    {
        using var f = new Fixture(visibility: "public");
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        string refs = ContentHash.Sha256("fixture advertised refs"u8);
        f.Adapter.HistorySnapshot = new(refs, new("scanner", "1.2.3", refs, "passed", 0), []);
        f.Adapter.ObservedHistory = refs;
        ChangeResponse scanned = f.Service.ChangesScan(new(f.Product, f.Estate.OperatorId));
        Assert.True(scanned.Ok, scanned.Message);
        var history = new MergeHistory();
        f.Service.Providers.Register(history);
        f.SeedPull();
        f.Provider.Memory.QueueRequired = queueRequired;
        f.Provider.Memory.Set("Example/widget", new("1", "work/change", "main", Head, "open", null, Checks(Head)) { TargetHead = Basis });

        ChangeResponse stopped = f.Service.ChangesMerge(f.Merge);
        Assert.False(stopped.Ok);
        Assert.Equal("operation.range-review", stopped.Problem?.Code);
        Assert.Equal("not-started", stopped.Status);
        Assert.Equal(0, f.Provider.Calls);
        Assert.Null(f.Provider.MergedHead);
        Assert.Null(f.Provider.EnqueuedHead);
        EstateModel model = f.Service.Session.Load();
        RecordEnvelope intent = model.ById[Assert.IsType<RecordWritten>(stopped.Operation).Id];
        Assert.Equal("change-merge", EstateModel.BodyString(intent, "action"));
        Assert.Equal("stop", intent.Body.GetProperty("exposure").GetProperty("verdict").GetString());
        JsonElement target = intent.Body.GetProperty("target");
        Assert.Equal(Head, target.GetProperty("head").GetString());
        Assert.Equal(Basis, target.GetProperty("targetHead").GetString());
        Assert.Equal(intent.Reference, Assert.Single(model.Current("operator-request")).Subject);

        RecordEnvelope repository = Assert.Single(model.Current("resource"));
        var range = new RepositoryReviewRange(Basis, Head, null, null);
        WorkspaceHistory incoming = history.CheckCommitHistory(f.Estate.Root, Head);
        string hash = Assert.IsType<string>(RepositoryCommitCoverage.RenderedHash(repository, range, incoming));
        RepositoryClones.Register(f.Estate.Estate.Id, repository.Id, f.Estate.Root);
        using var reviewer = new WritePresenceSigner(f.Estate, f.Service, "desktop", charterPresence: null);
        string? displayed = null;
        f.Service.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(reviewer.Device, device);
            displayed = rendering;
            return true;
        };

        RecordWritten initial = Review(f, repository, hash);
        Assert.NotNull(displayed);
        Assert.Equal(ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(displayed)),
            EstateModel.BodyString(f.Service.Session.Load().ById[initial.Id], "renderedHash"));
        history.Patch = "The exact patch as observed after the stale review.";
        var retry = f.Merge with { Reconciliation = "Retry after reviewing the incoming commits." };
        ChangeResponse stale = f.Service.ChangesMerge(retry);
        Assert.Equal(stopped.Operation, stale.Operation);
        Assert.Equal("operation.range-review", stale.Problem?.Code);
        Assert.Equal(0, f.Provider.Calls);

        string currentHash = Assert.IsType<string>(RepositoryCommitCoverage.RenderedHash(repository, range, incoming));
        Assert.NotEqual(hash, currentHash);
        Review(f, repository, currentHash);
        ChangeResponse allowed = f.Service.ChangesMerge(retry);
        Assert.Equal(1, f.Provider.Calls);
        Assert.NotEqual(stopped.Operation?.Id, allowed.Operation?.Id);
        if (queueRequired)
        {
            Assert.Equal(("dispatched", "queued"), (allowed.Status, allowed.CheckStatus));
            Assert.Equal(Head, f.Provider.EnqueuedHead);
            Assert.Null(f.Provider.MergedHead);
        }
        else
        {
            Assert.True(allowed.Ok, allowed.Message);
            Assert.Equal(Head, f.Provider.MergedHead);
            Assert.Null(f.Provider.EnqueuedHead);
        }
        Assert.Equal(0, f.Service.Validate().Errors);
    }

    private static RecordWritten Review(Fixture f, RecordEnvelope repository, string hash)
    {
        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            independence = "self",
            outcome = "pass",
            summary = "Reviewed the exact incoming commit patch.",
            findings = Array.Empty<object>(),
            range = new { @base = Basis, head = Head },
            renderedHash = hash,
        });
        WriteOutcome written = f.Service.NewRecord(new("review", f.Estate.OperatorId, body, $"resource:{repository.Id}:{repository.ComputedHash}"));
        return RunEstate.Ok(written);
    }

    private sealed class MergeHistory : IWorkspaceProvider
    {
        public ProviderDescriptor Descriptor { get; } = new("merge-history", IWorkspaceProvider.Contract, "implemented", [], []);

        internal string Patch { get; set; } = "The exact incoming commit patch.";

        public WorkspaceHistory CheckCommitHistory(string clone, string head) => new(head,
            head == Head ? [Head, Basis] : [Basis], [Basis], null)
        {
            Parents = head == Head ? new Dictionary<string, IReadOnlyList<string>> { [Head] = [Basis], [Basis] = [] }
                : new Dictionary<string, IReadOnlyList<string>> { [Basis] = [] },
            Remote = "https://github.com/Example/widget",
            RenderRange = (start, end) => start == Basis && end == Head ? Patch : null,
        };

        public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) =>
            throw new NotSupportedException();
    }
}
