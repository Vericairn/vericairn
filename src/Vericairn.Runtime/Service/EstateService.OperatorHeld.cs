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
    /// <summary>Explain every outstanding condition, retaining the primary hold code in the listing.</summary>
    private static OperatorHeldItem HeldItem(string id, string kind, string? key, string title, RecordEnvelope subject,
        bool incomplete, bool unreviewed, RecordEnvelope[] failing, bool needsRenderedReview, string? accept = null)
    {
        const string runFromEstateRoot = "Run it from the estate root — ";
        string what = subject.Type switch { "release" => "release candidate", "work-order" => "milestone", _ => subject.Type };
        string pin = $"{subject.Type}:{subject.Id}:{subject.ComputedHash}";
        string hold = incomplete ? "outcome" : failing.Length > 0 ? "review" : "unreviewed";
        List<string> reasons = [];
        List<string> clears = [];
        if (incomplete)
        {
            reasons.Add($"Its result {subject.Id} is {EstateModel.BodyString(subject, "outcome") ?? "not completed"}; only a completed result is offered.");
            clears.Add("Provide a completed result for a later attempt. The runtime checks that result's review requirements before offering it.");
        }
        if (failing.Length > 0)
        {
            reasons.Add($"Every current review of this exact {what} must pass, and {Describe(failing)}.");
            if (failing.Length == 1 && !incomplete && !needsRenderedReview)
                clears.Add($"A passing revision of that review that supersedes it, with any remaining remarks as info findings, clears it. {Revise(failing[0])}");
            else
                clears.AddRange(failing.Select(review => $"A passing revision of review {review.Id} that supersedes it, with any remaining remarks as info findings, clears that review condition. {Revise(review)}"));

            clears.Add($"A corrected {what} can supersede this one. Meet all review requirements for the exact replacement.");
        }
        if (unreviewed)
        {
            reasons.Add(incomplete || needsRenderedReview
                ? $"No current review of this exact {what}. At least one current review is required."
                : $"No current review of this exact {what}; it is offered once it has one and every current review of it passes.");
            if (!needsRenderedReview)
            {
                string action = incomplete ? "A passing review of it clears the missing-review condition." : "A passing review of it clears it.";
                clears.Add(action + " Prepare the review body, choose an eligible reviewer and fill in this template. " + runFromEstateRoot
                    + $"vericairn records new review --by \"<reviewer-id>\" --subject {pin} --expected {subject.ComputedHash} --body \"<review.json>\"");
            }
        }
        if (needsRenderedReview)
        {
            reasons.Add($"No current passing rendered review by an operator that the runtime can verify for this exact {what}.");
            string action = unreviewed
                ? "A passing review of the runtime's rendering supplies the first current review and clears the rendered-review condition."
                : "A passing review of the runtime's rendering clears the rendered-review condition.";
            clears.Add(action + " Prepare the review body, choose an operator who can sign with verified presence and fill in this template. " + runFromEstateRoot
                + $"vericairn --embedded records new review --by \"<operator-id>\" --subject {pin} --expected {subject.ComputedHash} --body \"<review.json>\"");
        }
        if (accept is not null)
            clears.Add($"To accept it using its command from operator list, supply the acceptance body with your statement on standard input. {runFromEstateRoot}{accept}");

        return new(id, kind, key, title, subject.Type, new(subject.Id, subject.ComputedHash), hold, string.Join(' ', reasons),
            string.Join('\n', clears), [.. failing.Select(ReviewOf)]);

        // A revision's expected hash is the hash of the review it supersedes. A first review's is the subject's.
        string Revise(RecordEnvelope review) =>
            "Prepare the review body and replace the body path in this template. " + runFromEstateRoot
            + $"vericairn records new review --by {review.By} --subject {pin} --supersedes {review.Id} --expected {review.ComputedHash} --body \"<review.json>\"";

        static string Describe(RecordEnvelope[] reviews) => reviews.Length == 1
            ? $"review {reviews[0].Id} by {reviews[0].By} has outcome {EstateModel.BodyString(reviews[0], "outcome")}"
            : "reviews " + string.Join(", ", reviews.Select(r => $"{r.Id} by {r.By} ({EstateModel.BodyString(r, "outcome")})")) + " do not pass";
    }

    /// <summary>A current review as a listing shows it: who reviewed, its outcome and independence, and the exact subject hash it reviewed.</summary>
    private static OperatorActReview ReviewOf(RecordEnvelope review) => new(review.Id, review.ComputedHash, review.By,
        EstateModel.BodyString(review, "outcome") ?? "unknown", EstateModel.BodyString(review, "independence") ?? "unknown", review.Subject?.Hash ?? string.Empty);
}
