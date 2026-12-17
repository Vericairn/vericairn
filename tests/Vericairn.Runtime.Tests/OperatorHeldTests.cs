// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-202 (0.9.7): operator close and operator act --ready list apart each item they do not offer, with the review or state that holds
/// it and what clears it, so that a result held by a current review with outcome findings no longer leaves the listing without a word. The
/// rule is unchanged: a held item is never offered, and choosing it still refuses the whole act.
/// </summary>
public sealed class OperatorHeldTests
{
    [Fact]
    public void CloseListsEachHeldStepApartWithTheReviewOrStateThatHoldsItAndWhatClearsIt()
    {
        using var f = new OperatorCloseFixture(device: false);
        f.Add("STEP-1");
        var findings = f.Add("FINDINGS", reviewOutcome: "findings");
        var failed = f.Add("FAILED", reviewOutcome: "fail");
        var beside = f.Add("BESIDE");
        RecordEnvelope besideFail = f.Review(beside.Result, "fail", self: true);
        var partial = f.Add("PARTIAL", outcome: "partial");
        var unreviewed = f.Add("UNREVIEWED");
        // The only review of UNREVIEWED is of an earlier revision of its result, so its exact result has none.
        RecordEnvelope corrected = f.Result(unreviewed.Attempt, supersedes: unreviewed.Result.Id);
        var accepted = f.Add("ACCEPTED", reviewOutcome: "findings");
        f.Accept(accepted.Result);
        int count = f.Estate.Load().Records.Count;

        OperatorCloseCandidatesResponse listed = f.Api.OperatorCloseCandidates();

        Assert.True(listed.Ok, listed.Problem?.Message);
        Assert.Equal(["STEP-1"], listed.Items.Select(i => i.Key));
        Assert.Equal(["BESIDE", "FAILED", "FINDINGS", "PARTIAL", "UNREVIEWED"], listed.Held.Select(h => h.Key));
        Assert.Equal(["close:BESIDE", "close:FAILED", "close:FINDINGS", "close:PARTIAL", "close:UNREVIEWED"], listed.Held.Select(h => h.Id));
        Assert.Equal(["review", "review", "review", "outcome", "unreviewed"], listed.Held.Select(h => h.Hold));
        Assert.All(listed.Held, h => Assert.Equal(("close", "result"), (h.Kind, h.SubjectType)));

        OperatorHeldItem held = listed.Held.Single(h => h.Key == "FINDINGS");
        string result = $"result:{findings.Result.Id}:{findings.Result.ComputedHash}";
        Assert.Equal(new(findings.Result.Id, findings.Result.ComputedHash), held.Subject);
        OperatorActReview review = Assert.Single(held.Reviews);
        Assert.Equal((findings.Review.Id, findings.Review.ComputedHash, findings.Review.By, "findings", findings.Result.ComputedHash), (review.Id, review.Hash, review.By, review.Outcome, review.SubjectHash));
        Assert.Equal($"Every current review of this exact result must pass, and review {findings.Review.Id} by {findings.Review.By} has outcome findings.", held.Reason);
        // The revision template tells the current reviewer which input to supply and retains both exact pins.
        Assert.Equal("A passing revision of that review that supersedes it, with any remaining remarks as info findings, clears it. "
            + "Prepare the review body and replace the body path in this template. Run it from the estate root — "
            + $"vericairn records new review --by {findings.Review.By} --subject {result} --supersedes {findings.Review.Id} --expected {findings.Review.ComputedHash} --body \"<review.json>\"\n"
            + "A corrected result that supersedes this one clears it too, once every current review of it passes.", held.Clears);
        // Only the review that does not pass holds a step; a passing one beside it is not named.
        Assert.Equal([besideFail.Id], listed.Held.Single(h => h.Key == "BESIDE").Reviews.Select(r => r.Id));
        Assert.Equal([failed.Review.Id], listed.Held.Single(h => h.Key == "FAILED").Reviews.Select(r => r.Id));
        OperatorHeldItem notCompleted = listed.Held.Single(h => h.Key == "PARTIAL");
        Assert.Equal($"Its result {partial.Result.Id} is partial; only a completed result is offered.", notCompleted.Reason);
        Assert.Empty(notCompleted.Reviews);
        OperatorHeldItem waiting = listed.Held.Single(h => h.Key == "UNREVIEWED");
        Assert.Equal(new(corrected.Id, corrected.ComputedHash), waiting.Subject);
        Assert.Equal("A passing review of it clears it. Prepare the review body, choose an eligible reviewer and fill in this template. Run it from the estate root — "
            + $"vericairn records new review --by \"<reviewer-id>\" --subject result:{corrected.Id}:{corrected.ComputedHash} --expected {corrected.ComputedHash} --body \"<review.json>\"", waiting.Clears);
        // Listing signs nothing, and the response carries the held steps through JSON.
        Assert.Equal(count, f.Estate.Load().Records.Count);
        OperatorCloseCandidatesResponse copy = JsonSerializer.Deserialize<OperatorCloseCandidatesResponse>(JsonSerializer.Serialize(listed, ProtocolJson.Options), ProtocolJson.Options)!;
        Assert.Equal(JsonSerializer.Serialize(listed, ProtocolJson.Options), JsonSerializer.Serialize(copy, ProtocolJson.Options));
    }

    [Theory]
    [InlineData("passing-revision")]
    [InlineData("corrected-result")]
    public void APassingRevisionOfTheHoldingReviewClearsItAndACorrectedResultWaitsForItsOwnReview(string correction)
    {
        using var f = new OperatorCloseFixture(device: false);
        var step = f.Add("FINDINGS", reviewOutcome: "findings");
        Assert.Equal("review", Assert.Single(f.Api.OperatorCloseCandidates().Held).Hold);
        // A further passing review beside the one with findings does not clear it: every current review must pass.
        f.Review(step.Result, self: true);
        Assert.Empty(f.Api.OperatorCloseCandidates().Items);

        if (correction == "passing-revision")
        {
            f.Review(step.Result, "pass", supersedes: step.Review.Id);
            OperatorCloseCandidatesResponse cleared = f.Api.OperatorCloseCandidates();
            Assert.Equal("FINDINGS", Assert.Single(cleared.Items).Key);
            Assert.Empty(cleared.Held);
            Assert.Equal(["close:FINDINGS"], f.Api.OperatorActItems(f.Estate.OperatorId).Items.Select(i => i.Id));
        }
        else
        {
            RecordEnvelope result = f.Result(step.Attempt, supersedes: step.Result.Id);
            OperatorHeldItem held = Assert.Single(f.Api.OperatorCloseCandidates().Held);
            Assert.Equal(("unreviewed", result.Id), (held.Hold, held.Subject.Id));
            f.Review(result);
            Assert.Equal("FINDINGS", Assert.Single(f.Api.OperatorCloseCandidates().Items).Key);
        }
    }

    [Fact]
    public void TheActListsHeldStepsAndHeldCandidatesApartAndNeverOffersThem()
    {
        using var f = new OperatorCloseFixture();
        f.Add("STEP-1");
        var findings = f.Add("FINDINGS", reviewOutcome: "findings");
        // A milestone's result held by its failed review is listed once, as the step operator close holds.
        var milestone = f.Add("MS-1", kind: "milestone", reviewOutcome: "fail");
        RecordEnvelope product = f.Estate.Add("product", f.Estate.OperatorId, """{"name":"Example","slug":"example","summary":"A product.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""");
        RecordEnvelope candidate = f.Estate.Add("release", f.Estate.OperatorId, $$"""{"version":"1.0.0","status":"candidate","repository":"Example/example","commit":"{{new string('1', 40)}}","artifacts":[{"name":"example.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],"recordFormat":{"reads":[1,2,3],"writes":3},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}""", product.Reference);
        RecordEnvelope candidateReview = f.Estate.Add("review", f.Estate.BuilderId, JsonSerializer.Serialize(new { independence = "independent-agent", outcome = "findings", summary = "Inspected the exact candidate.", findings = Array.Empty<string>() }), candidate.Reference);

        OperatorActListResponse listed = f.Api.OperatorActItems(f.Estate.OperatorId);

        Assert.True(listed.Ok, listed.Problem?.Message);
        Assert.Equal(["close:STEP-1"], listed.Items.Select(i => i.Id));
        Assert.Equal(["close:FINDINGS", "close:MS-1", "release-acceptance:" + candidate.Id], listed.Held.Select(h => h.Id));
        Assert.DoesNotContain(listed.Held, h => h.Subject.Id == milestone.Result.Id && h.Kind != "close");
        Assert.Equal(f.Api.OperatorCloseCandidates().Held.Select(h => JsonSerializer.Serialize(h, ProtocolJson.Options)),
            listed.Held.Where(h => h.Kind == "close").Select(h => JsonSerializer.Serialize(h, ProtocolJson.Options)));
        OperatorHeldItem release = listed.Held[2];
        Assert.Equal(("release-acceptance", (string?)null, "release", "review"), (release.Kind, release.Key, release.SubjectType, release.Hold));
        Assert.Equal([candidateReview.Id], release.Reviews.Select(r => r.Id));
        Assert.Contains($"Every current review of this exact release candidate must pass, and review {candidateReview.Id} by {f.Estate.BuilderId} has outcome findings.", release.Reason, StringComparison.Ordinal);
        // A revision's expected hash is the hash of the review it supersedes, which records new checks.
        Assert.Contains($"--subject release:{candidate.Id}:{candidate.ComputedHash} --supersedes {candidateReview.Id} --expected {candidateReview.ComputedHash} --body \"<review.json>\"", release.Clears, StringComparison.Ordinal);
        // The candidate's own acceptance command from operator list stays its way to be accepted.
        Assert.EndsWith($"\nTo accept it using its command from operator list, supply the acceptance body with your statement on standard input. Run it from the estate root — vericairn records new acceptance --by {f.Estate.OperatorId} --subject release:{candidate.Id}:{candidate.ComputedHash} --body -", release.Clears, StringComparison.Ordinal);
        // Each item names the work-order key it is about, a step's or a milestone's; a release candidate has none.
        Assert.Equal("STEP-1", listed.Items[0].Key);
        Assert.Equal(["FINDINGS", "MS-1", null], listed.Held.Select(h => h.Key));

        // A held item is never signed: a choice crafted for it refuses the whole act.
        OperatorHeldItem step = listed.Held[0];
        OperatorActResponse refused = f.Api.OperatorAct(new(f.Estate.OperatorId,
            [new OperatorActChoice(step.Id, "sign", step.Subject, [new(findings.Review.Id, findings.Review.ComputedHash)])]), TestContext.Current.CancellationToken);
        Assert.Equal("conflict", refused.Problem?.Code);
        Assert.Empty(f.Estate.Load().OfType("acceptance"));
    }
}
