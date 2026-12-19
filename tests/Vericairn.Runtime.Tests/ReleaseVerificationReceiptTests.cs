// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseVerificationReceiptTests
{
    [Theory]
    [InlineData(false, "could not confirm the run attempt")]
    [InlineData(true, "checkout")]
    public void AStoredReceiptWithoutProviderConfirmationLeavesReleaseCommitOpen(bool providerReportsAnotherCommit, string reason)
    {
        var (provider, hash) = GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true,
            available: providerReportsAnotherCommit, configureLiveRun: run => run["head_sha"] = new string('b', 40));
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: hash);
        using var runtime = new ReleaseVerificationRuntime(flow, provider);
        RecordEnvelope record = flow.VerifyCi(configure: body => body["environment"]!["runWorkflowHash"] = hash);
        runtime.Receipts.Remember(record.Reference, flow.Repository.Reference, flow.Run.Estate.Clock, record.Body);

        flow.Run.AssertValid();
        Assert.NotNull(runtime.Receipts.Matches(record));
        ReleaseCommitGoalNextTests.AssertUnconfirmed(runtime.Next(), record, reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APlantedPayloadOrReplayedStoreCannotQualifyOnAnotherRuntime(bool copyMembership)
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow, GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true).Provider);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());

        using var elsewhere = new ReleaseVerificationRuntime(flow, GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true, available: false).Provider);
        string payload = elsewhere.Receipts.ReceiptPath(observed.Reference);
        WorkerConfigurationStore.CreateOwnerDirectory(Path.GetDirectoryName(payload)!);
        WorkerConfigurationStore.CreateOwnerDirectory(elsewhere.Receipts.IndexPath);
        Copy(observer.Receipts.ReceiptPath(observed.Reference), payload);
        if (copyMembership)
        {
            Copy(Path.Combine(observer.Receipts.IndexPath, observed.Id), Path.Combine(elsewhere.Receipts.IndexPath, observed.Id));
        }

        Assert.Null(elsewhere.Receipts.Matches(observed));
        AssertOpenWithoutCheck(elsewhere);
    }

    [Fact]
    public void EditingAReceiptInvalidatesMembershipAndCannotReplaceProviderConfirmation()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow, GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true).Provider);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());

        string path = observer.Receipts.ReceiptPath(observed.Reference);
        byte[] original = File.ReadAllBytes(path);
        JsonObject edited = JsonNode.Parse(original)!.AsObject();
        edited["observedAt"] = observed.At;
        RewritePayload(path, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(edited));

        Assert.True(WorkerConfigurationStore.HasOwnerOnlyPermissions(path, isDirectory: false));
        Assert.Null(observer.Receipts.Matches(observed));
        observer.SetProvider(GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true, available: false).Provider);
        AssertOpenWithoutCheck(observer);
        observer.SetProvider(GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true).Provider);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());

        RewritePayload(path, original);
        Assert.NotNull(observer.Receipts.Matches(observed));
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());
    }

    [Fact]
    public void AnIndependentRecordIsOnlyARunPointerEvenWithACopiedReceipt()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow, GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true).Provider);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        RecordEnvelope authored = flow.Run.Add("verification", PolicyFixture.Body(observed), builder: true, subject: flow.Repository.Reference);
        Copy(observer.Receipts.ReceiptPath(observed.Reference), observer.Receipts.ReceiptPath(authored.Reference));
        Copy(Path.Combine(observer.Receipts.IndexPath, observed.Id), Path.Combine(observer.Receipts.IndexPath, authored.Id));

        flow.Run.AssertValid();
        Assert.Null(observer.Receipts.Matches(authored));
        var step = observer.Step();
        Assert.Equal("done", step.GetProperty("state").GetString());
        var check = Assert.Single(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
        Assert.Contains(check.GetProperty("carrier").GetProperty("id").GetString(), new[] { observed.Id, authored.Id });

        observer.SetProvider(GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch: true, available: false).Provider);
        AssertOpenWithoutCheck(observer);
    }

    private static void RewritePayload(string path, byte[] bytes)
    {
        // Keep the receipt's owner and permissions so the gate judges the changed bytes.
        using FileStream stream = File.Open(path, FileMode.Truncate, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    private static void Copy(string from, string to)
    {
        byte[] bytes = File.ReadAllBytes(from);
        using (FileStream stream = WorkerConfigurationStore.CreateOwnerFile(to))
        {
            stream.Write(bytes);
        }
        Assert.True(WorkerConfigurationStore.HasOwnerOnlyPermissions(to, isDirectory: false));
    }

    private static void AssertOpenWithoutCheck(ReleaseVerificationRuntime observer)
    {
        var step = observer.Step();
        Assert.NotEqual("done", step.GetProperty("state").GetString());
        Assert.NotEqual("failed", step.GetProperty("state").GetString());
        Assert.DoesNotContain(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
    }
}
