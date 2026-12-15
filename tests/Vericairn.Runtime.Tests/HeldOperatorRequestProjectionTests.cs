// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Runtime.Tests;

public sealed class HeldOperatorRequestProjectionTests
{
    [Fact]
    public void TheOperatorActionListShowsTheHeldRequestWithNoApproval()
    {
        using var fixture = new StoppedChangeFixture();
        OperatorActionsResponse actions = fixture.Service.OperatorActions();

        JsonElement item = Assert.Single(actions.Json.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "operator-request");
        Assert.Equal("operator-request:" + fixture.Request.Id, item.GetProperty("id").GetString());
        Assert.Empty(item.GetProperty("commands").EnumerateArray());
        AssertHeld(item, actions.Text);
    }

    [Fact]
    public void TheEstateStatusShowsTheHeldRequestWithNoApproval()
    {
        using var fixture = new StoppedChangeFixture();
        StatusResponse status = fixture.Service.Status();

        JsonElement item = Assert.Single(status.Json.GetProperty("operatorRequests").GetProperty("delivered").EnumerateArray());
        Assert.Equal(fixture.Request.Id, item.GetProperty("revision").GetString());
        AssertHeld(item, status.Text);
    }

    [Fact]
    public void TheOperatorRequestQueueShowsTheHeldRequestWithNoApproval()
    {
        using var fixture = new StoppedChangeFixture();
        OperatorRequestsResponse requests = fixture.Service.OperatorRequests();

        JsonElement item = Assert.Single(requests.Json.GetProperty("delivered").EnumerateArray());
        Assert.Equal(fixture.Request.Id, item.GetProperty("revision").GetString());
        AssertHeld(item, requests.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttentionUsesTheHeldDispositionForDeliveredAndQueuedRequests(bool queued)
    {
        using var fixture = new StoppedChangeFixture();
        if (queued) fixture.AddEarlierRequests();
        string by = fixture.Resume.By;
        string request = fixture.Request.Id;
        JsonElement item = Assert.Single(fixture.Service.OperatorRequests(by).Json.GetProperty(queued ? "queued" : "delivered").EnumerateArray(),
            item => item.GetProperty("revision").GetString() == request);
        string? reason = item.GetProperty("reason").GetString();
        string? next = item.TryGetProperty("nextStep", out JsonElement step) ? step.GetString() : null;
        CommunicationAttention projected = Assert.Single(CommunicationPresentation.Attention(fixture.Service, by), attention => attention.Record == request);
        AttentionNotice notice = Assert.Single(fixture.Service.AttentionGet(by).Items, attention => attention.SubjectId == request);

        Assert.Equal("held", projected.State);
        Assert.Equal("held", notice.State);
        Assert.Equal(reason, projected.Text);
        Assert.Equal(reason, notice.Why);
        Assert.False(string.IsNullOrWhiteSpace(next));
        Assert.Equal(next, projected.Command);
        Assert.Equal(next, notice.NextAction);
        Assert.Equal(fixture.Request.ComputedHash, notice.Target?.Hash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnAvailableSigningDeviceGetsTheHeldCancellationCommand(bool authenticated)
    {
        using var fixture = new StoppedChangeFixture();
        string by = fixture.Resume.By;
        string operation = fixture.Operation.Id;
        string request = fixture.Request.Id;
        if (!authenticated)
        {
            Assert.StartsWith("Use the addressed operator's admitted signing session", Assert.Single(fixture.Service.OperatorActItems(by).Held).Clears,
                StringComparison.Ordinal);
            return;
        }

        using var signer = fixture.DesktopSigner();
        const string reconcile = "Reconcile the open reading run";
        using (fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            Assert.EndsWith("--cancel <reason>", Assert.Single(fixture.Service.OperatorActItems(by).Held).Clears, StringComparison.Ordinal);
            fixture.AddLegacyReadingRun();

            OperatorActListResponse after = fixture.Service.OperatorActItems(by);
            Assert.True(after.Ok, after.Problem?.Message);
            OperatorHeldItem held = Assert.Single(after.Held);
            Assert.StartsWith(reconcile, held.Clears, StringComparison.Ordinal);
            Assert.DoesNotContain("--cancel", held.Clears, StringComparison.Ordinal);
            Assert.StartsWith(reconcile, Assert.Single(fixture.Service.AttentionGet(by).Items, item => item.SubjectId == request).NextAction,
                StringComparison.Ordinal);
            ChangeResponse refused = fixture.Service.ChangesObserve(new(operation, by) { Cancel = "The test no longer needs the effect." });
            Assert.False(refused.Ok);
            Assert.Contains("outside the open reading run", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnAuthenticatedDeviceWithoutAnAvailableAuthoringKeyGetsAWaitStep()
    {
        using var fixture = new StoppedChangeFixture();
        using var signer = fixture.DesktopSigner();
        fixture.Service.KeyStores = [];
        using (fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorHeldItem held = Assert.Single(fixture.Service.OperatorActItems(fixture.Resume.By).Held);
            Assert.StartsWith("Use the addressed operator's admitted signing session", held.Clears, StringComparison.Ordinal);
            Assert.DoesNotContain("--cancel", held.Clears, StringComparison.Ordinal);
        }
    }

    private static void AssertHeld(JsonElement item, string text)
    {
        Assert.Equal("held", item.GetProperty("state").GetString());
        Assert.Contains("0.9.8", item.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Contains("Held request", text, StringComparison.Ordinal);
        Assert.Contains("0.9.8", text, StringComparison.Ordinal);
        Assert.DoesNotContain("operator done", text, StringComparison.Ordinal);
        Assert.DoesNotContain("operator dismiss", text, StringComparison.Ordinal);
        Assert.DoesNotContain("--resume", text, StringComparison.Ordinal);
    }
}
