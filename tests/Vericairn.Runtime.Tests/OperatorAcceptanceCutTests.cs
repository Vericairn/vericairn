// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class OperatorAcceptanceCutTests
{
    [Theory]
    [InlineData(false, false, "ordinary")]
    [InlineData(true, false, "ordinary")]
    [InlineData(false, true, "ordinary")]
    [InlineData(true, true, "milestone")]
    public void AnOutsideResultSignsOnlyOnItsRenderedReview(bool act, bool laterReview, string kind)
    {
        using var fixture = new OperatorCloseFixture();
        var step = OutsideResult(fixture, kind);
        RecordEnvelope reviewer = AddReviewer(fixture);
        Review(fixture, step.Result, reviewer.Id, "independent-agent");
        RecordWritten cut = RenderReview(fixture, step.Result);
        OperatorActItem actItem = Assert.Single(fixture.Api.OperatorActItems().Items, item => item.Subject.Id == step.Result.Id);
        OperatorCloseItem closeItem = Assert.Single(fixture.Api.OperatorCloseCandidates().Items);
        var pin = new OperatorClosePin(cut.Id, cut.Hash);

        // A distinct passing review arrives after the exact choices have been saved.
        if (laterReview) Review(fixture, step.Result, AddReviewer(fixture).Id, "independent-agent");
        RecordWritten written;
        if (act)
        {
            OperatorActResponse response = fixture.Api.OperatorAct(new(fixture.Estate.OperatorId, [actItem.Choose()]),
                TestContext.Current.CancellationToken);
            Assert.True(response.Ok, response.Problem?.Message);
            written = Assert.Single(response.Written).Record;
        }
        else
        {
            OperatorCloseResponse response = fixture.Api.OperatorClose(new(fixture.Estate.OperatorId, [closeItem.ToSelection()]),
                TestContext.Current.CancellationToken);
            Assert.True(response.Ok, response.Problem?.Message);
            written = Assert.Single(response.Written);
        }

        Assert.Equal(pin, Assert.Single(actItem.Basis));
        Assert.Equal(pin, Assert.Single(closeItem.ToSelection().Reviews));
        RecordEnvelope acceptance = Assert.Single(fixture.Estate.Load().OfType("acceptance"));
        Assert.Equal(written.Id, acceptance.Id);
        Assert.Equal(step.Result.Reference, acceptance.Subject);
        Assert.Equal(cut.Id, Assert.Single(acceptance.Body.GetProperty("basis").EnumerateArray()).GetString());
        Assert.Equal(fixture.Device, Assert.Single(acceptance.Signatures).Device);
        Assert.Equal(0, fixture.Api.Validate().Errors);
        Assert.DoesNotContain(fixture.Api.OperatorActItems().Items, item => item.Subject.Id == step.Result.Id);
        Assert.Empty(fixture.Api.OperatorCloseCandidates().Items);
    }

    [Theory]
    [InlineData(false, "ordinary")]
    [InlineData(true, "ordinary")]
    [InlineData(false, "milestone")]
    public void AnOutsideResultWithOnlyUnrenderedOrUnobservedReviewsIsHeldAndCannotBeSigned(bool claimsRendering, string kind)
    {
        using var fixture = new OperatorCloseFixture();
        var step = OutsideResult(fixture, kind);
        RecordEnvelope review = Review(fixture, step.Result, AddReviewer(fixture).Id, "independent-agent");
        if (claimsRendering)
            Review(fixture, step.Result, fixture.Estate.OperatorId, "operator",
                ContentHash.Sha256("an unobserved rendering"u8));

        var pin = new OperatorClosePin(step.Result.Id, step.Result.ComputedHash);
        var basis = new OperatorClosePin(review.Id, review.ComputedHash);
        RefusesBoth(fixture, new("close:OUTSIDE-1", "sign", pin, [basis]),
            new("OUTSIDE-1", new(step.Order.Id, step.Order.ComputedHash), pin, [basis]));

        AssertHeld(fixture, step.Result);
    }

    [Fact]
    public void ReplacingTheRenderedReviewWithAnUnrenderedRevisionInvalidatesTheSavedBasis()
    {
        using var fixture = new OperatorCloseFixture();
        var step = OutsideResult(fixture, "ordinary");
        RecordWritten cut = RenderReview(fixture, step.Result);
        fixture.Estate.SetClock(fixture.Estate.Load().ById[cut.Id].AtTime);
        OperatorActItem actItem = Assert.Single(fixture.Api.OperatorActItems().Items);
        OperatorCloseItem closeItem = Assert.Single(fixture.Api.OperatorCloseCandidates().Items);
        fixture.Review(step.Result, supersedes: cut.Id);

        RefusesBoth(fixture, actItem.Choose(), closeItem.ToSelection());
        AssertHeld(fixture, step.Result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FindingsAndAMissingRenderedPassAreSeparateHoldConditions(bool renderFirst)
    {
        using var fixture = new OperatorCloseFixture();
        var step = OutsideResult(fixture, "ordinary");
        RecordEnvelope finding = Review(fixture, step.Result, AddReviewer(fixture).Id, "independent-agent", outcome: "findings");

        OperatorHeldItem hold = LiveHold();
        Assert.Equal("review", hold.Hold);
        Assert.Equal(finding.Id, Assert.Single(hold.Reviews).Id);
        Assert.Contains($"review {finding.Id} by {finding.By} has outcome findings.", hold.Reason, StringComparison.Ordinal);
        Assert.Contains("No current passing rendered review by an operator", hold.Reason, StringComparison.Ordinal);
        string pin = $"result:{step.Result.Id}:{step.Result.ComputedHash}";
        Assert.Contains("clears that review condition. Prepare the review body", hold.Clears, StringComparison.Ordinal);
        Assert.Contains($"--by {finding.By} --subject {pin} --supersedes {finding.Id} --expected {finding.ComputedHash}", hold.Clears, StringComparison.Ordinal);
        Assert.Contains("clears the rendered-review condition. Prepare the review body, choose an operator who can sign with verified presence", hold.Clears, StringComparison.Ordinal);
        Assert.Contains($"--by \"<operator-id>\" --subject {pin} --expected {step.Result.ComputedHash}", hold.Clears, StringComparison.Ordinal);

        if (renderFirst)
        {
            RecordWritten cut = RenderReview(fixture, step.Result);
            fixture.Estate.SetClock(fixture.Estate.Load().ById[cut.Id].AtTime);
            hold = LiveHold();
            Assert.Contains(finding.Id, hold.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain("rendered review", hold.Reason, StringComparison.OrdinalIgnoreCase);
            fixture.Revise(finding, "outcome", "pass");
        }
        else
        {
            fixture.Revise(finding, "outcome", "pass");
            hold = LiveHold();
            Assert.DoesNotContain(finding.Id, hold.Reason, StringComparison.Ordinal);
            Assert.Contains("rendered review", hold.Reason, StringComparison.OrdinalIgnoreCase);
            RenderReview(fixture, step.Result);
        }

        Assert.Empty(fixture.Api.OperatorCloseCandidates().Held);
        Assert.Empty(fixture.Api.OperatorActItems().Held);
        Assert.Equal(step.Result.Id, Assert.Single(fixture.Api.OperatorCloseCandidates().Items).Result.Id);
        Assert.Equal(step.Result.Id, Assert.Single(fixture.Api.OperatorActItems().Items).Subject.Id);

        OperatorHeldItem LiveHold()
        {
            OperatorCloseCandidatesResponse close = fixture.Api.OperatorCloseCandidates();
            OperatorActListResponse act = fixture.Api.OperatorActItems();
            Assert.True(close.Ok, close.Problem?.Message);
            Assert.True(act.Ok, act.Problem?.Message);
            Assert.Empty(close.Items);
            Assert.Empty(act.Items);
            OperatorHeldItem closeHold = Assert.Single(close.Held);
            OperatorHeldItem actHold = Assert.Single(act.Held);
            Assert.Equal((closeHold.Subject, closeHold.Hold, closeHold.Reason, closeHold.Clears),
                (actHold.Subject, actHold.Hold, actHold.Reason, actHold.Clears));
            return closeHold;
        }
    }

    private static OperatorCloseFixture.StepRecords OutsideResult(OperatorCloseFixture fixture, string kind)
    {
        var step = fixture.Add("OUTSIDE-1", kind: kind);
        // The runtime's local receipt marks the exact result as written by an unlaunched outside-reading session.
        fixture.Api.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(step.Result), "fixture");
        return step;
    }

    private static RecordEnvelope AddReviewer(OperatorCloseFixture fixture) => fixture.Estate.Add("principal", fixture.Estate.OperatorId,
        """{"kind":"agent","name":"Test Reviewer","roles":["reviewer"],"agent":{"vendor":"Example","product":"Example Reviewer"}}""");

    private static RecordEnvelope Review(OperatorCloseFixture fixture, RecordEnvelope result, string reviewer, string independence,
        string? renderedHash = null, string outcome = "pass")
    {
        var body = new Dictionary<string, object>
        {
            ["independence"] = independence,
            ["outcome"] = outcome,
            ["summary"] = "Reviewed the exact result.",
            ["findings"] = Array.Empty<string>(),
        };
        if (renderedHash is not null) body["renderedHash"] = renderedHash;
        return fixture.Estate.Add("review", reviewer, JsonSerializer.Serialize(body), result.Reference);
    }

    private static RecordWritten RenderReview(OperatorCloseFixture fixture, RecordEnvelope result)
    {
        using WritePresenceSigner desktop = PolicyCutFixture.Desktop(fixture.Estate, fixture.Api);
        fixture.Api.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(desktop.Device, device);
            Assert.Contains(result.ComputedHash, rendering, StringComparison.Ordinal);
            return true;
        };
        try
        {
            return RunEstate.Ok(fixture.Api.NewRecord(new("review", fixture.Estate.OperatorId,
                RunEstate.Json("""{"independence":"operator","outcome":"pass","summary":"Read the exact rendered result.","findings":[]}"""),
                $"result:{result.Id}:{result.ComputedHash}")));
        }
        finally
        {
            fixture.Api.RenderedCutReview = null;
        }
    }

    private static void RefusesBoth(OperatorCloseFixture fixture, OperatorActChoice choice, OperatorCloseSelection selection)
    {
        fixture.Api.BeforeSigningRecord = () => Assert.Fail("A missing or stale cut must refuse before signing.");
        OperatorActResponse act = fixture.Api.OperatorAct(new(fixture.Estate.OperatorId, [choice]), TestContext.Current.CancellationToken);
        Assert.Equal("conflict", act.Problem?.Code);
        Assert.Empty(act.Written);
        OperatorCloseResponse close = fixture.Api.OperatorClose(new(fixture.Estate.OperatorId, [selection]), TestContext.Current.CancellationToken);
        Assert.Equal("conflict", close.Problem?.Code);
        Assert.Empty(close.Written);
        Assert.Empty(fixture.Estate.Load().OfType("acceptance"));
    }

    private static void AssertHeld(OperatorCloseFixture fixture, RecordEnvelope result)
    {
        OperatorActListResponse act = fixture.Api.OperatorActItems();
        OperatorCloseCandidatesResponse close = fixture.Api.OperatorCloseCandidates();
        Assert.True(act.Ok, act.Problem?.Message);
        Assert.True(close.Ok, close.Problem?.Message);
        Assert.DoesNotContain(act.Items, item => item.Subject.Id == result.Id);
        Assert.Empty(close.Items);
        OperatorHeldItem actHold = Assert.Single(act.Held, item => item.Subject.Id == result.Id);
        OperatorHeldItem closeHold = Assert.Single(close.Held);
        Assert.Contains("rendered review", actHold.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(actHold.Reason, closeHold.Reason);
        Assert.Contains("Prepare the review body, choose an operator who can sign with verified presence and fill in this template. Run it from the estate root", closeHold.Clears, StringComparison.Ordinal);
        Assert.EndsWith($"vericairn --embedded records new review --by \"<operator-id>\" --subject result:{result.Id}:{result.ComputedHash} --expected {result.ComputedHash} --body \"<review.json>\"",
            closeHold.Clears, StringComparison.Ordinal);
        Assert.Equal(closeHold.Clears, actHold.Clears);
    }
}
