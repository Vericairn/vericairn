// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseVerificationReceiptTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APlantedPayloadOrReplayedStoreCannotQualifyOnAnotherRuntime(bool copyMembership)
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());

        using var elsewhere = new ReleaseVerificationRuntime(flow);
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
    public void EditingAReceiptInvalidatesItsMembership()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());

        string path = observer.Receipts.ReceiptPath(observed.Reference);
        byte[] original = File.ReadAllBytes(path);
        JsonObject edited = JsonNode.Parse(original)!.AsObject();
        edited["observedAt"] = observed.At;
        OwnerOnlyState.WriteAllBytes(path, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(edited));

        Assert.Null(observer.Receipts.Matches(observed));
        AssertOpenWithoutCheck(observer);

        OwnerOnlyState.WriteAllBytes(path, original);
        Assert.Equal("done", observer.Step().GetProperty("state").GetString());
    }

    [Fact]
    public void AReceiptCopiedFromAnotherRecordCannotQualifyTheNewRecord()
    {
        using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: GitHubVerificationCheckoutTests.ContractHash);
        using var observer = new ReleaseVerificationRuntime(flow);
        RecordEnvelope observed = GitHubVerificationCheckoutTests.ObserveDispatch(flow, observer.Receipts);
        RecordEnvelope authored = flow.Run.Add("verification", PolicyFixture.Body(observed), builder: true, subject: flow.Repository.Reference);
        Copy(observer.Receipts.ReceiptPath(observed.Reference), observer.Receipts.ReceiptPath(authored.Reference));
        Copy(Path.Combine(observer.Receipts.IndexPath, observed.Id), Path.Combine(observer.Receipts.IndexPath, authored.Id));

        flow.Run.AssertValid();
        Assert.Null(observer.Receipts.Matches(authored));
        var step = observer.Step();
        Assert.Equal("done", step.GetProperty("state").GetString());
        var check = Assert.Single(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
        Assert.Equal(observed.Id, check.GetProperty("carrier").GetProperty("id").GetString());

        File.Delete(observer.Receipts.ReceiptPath(observed.Reference));
        AssertOpenWithoutCheck(observer);
    }

    private static void Copy(string from, string to) => OwnerOnlyState.WriteAllBytes(to, File.ReadAllBytes(from));

    private static void AssertOpenWithoutCheck(ReleaseVerificationRuntime observer)
    {
        var step = observer.Step();
        Assert.NotEqual("done", step.GetProperty("state").GetString());
        Assert.DoesNotContain(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
    }
}
