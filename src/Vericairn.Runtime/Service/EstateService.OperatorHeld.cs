// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Service;

/// <summary>
/// From 0.9.7 (FIX-202, decision 01M9GCJGEW16P1KNNQYDB22HMY): operator close and operator act --ready list apart each item they do not
/// offer, with the review or state that holds it and what clears it, so that a result held by a current review with outcome findings no
/// longer leaves the listing without a word. The rule is unchanged: an item is offered only when every current review of its exact subject
/// passes, at least one, and a result is completed. An outside-derived result also needs a rendered operator review.
/// </summary>
public sealed partial class EstateService
{
    /// <summary>
    /// A held item: <paramref name="hold"/> is <c>outcome</c>, <c>unreviewed</c> or <c>review</c>, <paramref name="reviews"/> the current
    /// reviews that do not pass, and <paramref name="accept"/> the item's own acceptance command from operator list, when it has one.
    /// <paramref name="needsRenderedReview"/> distinguishes a missing operator cut from an ordinary missing review.
    /// </summary>
    private static OperatorHeldItem HeldItem(string id, string kind, string? key, string title, RecordEnvelope subject, string hold,
        RecordEnvelope[] reviews, string? accept, bool needsRenderedReview = false)
    {
        string what = subject.Type switch { "release" => "release candidate", "work-order" => "milestone", _ => subject.Type };
        const string runFromEstateRoot = "Run it from the estate root — ";
        string pin = $"{subject.Type}:{subject.Id}:{subject.ComputedHash}";
        // A revision's expected hash is the hash of the review it supersedes, as records new checks it; a first review's is the subject's.
        string Revise(RecordEnvelope review) =>
            "Prepare the review body and replace the body path in this template. " + runFromEstateRoot
            + $"vericairn records new review --by {review.By} --subject {pin} --supersedes {review.Id} --expected {review.ComputedHash} --body \"<review.json>\"";
        string reason = hold switch
        {
            "outcome" => $"Its result {subject.Id} is {EstateModel.BodyString(subject, "outcome") ?? "not completed"}; only a completed result is offered.",
            "unreviewed" when needsRenderedReview => $"No current passing rendered review by an operator that the runtime can verify for this exact {what}.",
            "unreviewed" => $"No current review of this exact {what}; it is offered once it has one and every current review of it passes.",
            _ => $"Every current review of this exact {what} must pass, and {Describe(reviews)}.",
        };
        // Each way that clears it is a line of its own, with any command or template at the end.
        List<string> clears = hold switch
        {
            "outcome" => ["A completed result of a later attempt is offered once every current review of it passes."],
            "unreviewed" when needsRenderedReview =>
            [
                "A passing review of the runtime's rendering clears this hold. Prepare the review body, choose an operator who can sign with verified presence and fill in this template. " + runFromEstateRoot
                + $"vericairn --embedded records new review --by \"<operator-id>\" --subject {pin} --expected {subject.ComputedHash} --body \"<review.json>\"",
            ],
            "unreviewed" =>
            [
                "A passing review of it clears it. Prepare the review body, choose an eligible reviewer and fill in this template. " + runFromEstateRoot
                + $"vericairn records new review --by \"<reviewer-id>\" --subject {pin} --expected {subject.ComputedHash} --body \"<review.json>\"",
            ],
            _ when reviews.Length == 1 => [$"A passing revision of that review that supersedes it, with any remaining remarks as info findings, clears it. {Revise(reviews[0])}"],
            _ => [.. reviews.Select(r => $"A passing revision of review {r.Id} that supersedes it, with any remaining remarks as info findings, clears its hold. {Revise(r)}")],
        };
        if (hold == "review") clears.Add($"A corrected {what} that supersedes this one clears it too, once every current review of it passes.");
        if (accept is not null) clears.Add($"To accept it using its command from operator list, supply the acceptance body with your statement on standard input. {runFromEstateRoot}{accept}");
        return new(id, kind, key, title, subject.Type, new(subject.Id, subject.ComputedHash), hold, reason, string.Join('\n', clears), [.. reviews.Select(ReviewOf)]);

        static string Describe(RecordEnvelope[] reviews) => reviews.Length == 1
            ? $"review {reviews[0].Id} by {reviews[0].By} has outcome {EstateModel.BodyString(reviews[0], "outcome")}"
            : "reviews " + string.Join(", ", reviews.Select(r => $"{r.Id} by {r.By} ({EstateModel.BodyString(r, "outcome")})")) + " do not pass";
    }

    /// <summary>A current review as a listing shows it: who reviewed, its outcome and independence, and the exact subject hash it reviewed.</summary>
    private static OperatorActReview ReviewOf(RecordEnvelope review) => new(review.Id, review.ComputedHash, review.By,
        EstateModel.BodyString(review, "outcome") ?? "unknown", EstateModel.BodyString(review, "independence") ?? "unknown", review.Subject?.Hash ?? string.Empty);
}
