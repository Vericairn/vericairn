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
