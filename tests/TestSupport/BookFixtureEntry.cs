// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.BookFixture;

public static class BookFixtureEntry
{
    public static IEffectReviewProvider Create(bool holdPublication, Action? beforePrepare, bool renderOnly) =>
        new BookEffectReview
        {
            HoldPublication = holdPublication,
            RenderOnly = renderOnly,
            BeforePrepare = beforePrepare,
            Disposition = new("Paperback edition", "Publish the edition.", "Cancel the edition."),
        };

    public static (RecordEnvelope? Operation, Problem Problem) Hold(EstateService service, string by, IEffectReviewProvider pack,
        RecordReference charter, string manuscript, EffectReviewExposure? exposure, RecordEnvelope? replacing) =>
        BookEffectReview.Hold(service, by, pack.Action, new(charter, manuscript, exposure), replacing);

    public static string Observe(string home, string estate, RecordEnvelope dispatch) =>
        BookEffectReview.ObservePublication(home, estate, dispatch);

    public static void RegisterDistributorEvidence(ProviderRegistry providers, IEffectReviewProvider pack,
        Func<EffectAttemptEvidenceContext, EffectAttemptEvidence?> read)
    {
        providers.RegisterEffectAttemptEvidence(pack.Action, "book-distribution", context =>
            context.Attempt.Body.GetProperty("target").GetProperty("receiver").ValueEquals("paperback-catalog") ? read(context) : null);
    }

    public static WriteOutcome Revise(EstateService service, string by, RecordEnvelope previous, string status,
        RecordEnvelope? approval, string? receipt)
    {
        JsonObject body = JsonNode.Parse(previous.Body.GetRawText())!.AsObject();
        string now = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        body["status"] = status;
        if (status == "dispatched")
        {
            body["dispatchedAt"] = now;
            if (approval is not null)
                body["evidence"]!.AsArray().Add(new JsonObject
                {
                    ["summary"] = "The operator approved the exact paperback edition.",
                    ["location"] = approval.ExpectedPath,
                    ["hash"] = approval.ComputedHash,
                });
        }
        else if (status == "observed-success")
            body["observed"] = new JsonObject { ["at"] = now, ["summary"] = "The distributor confirmed publication.", ["reference"] = receipt };
        else if (status == "canceled")
            body["reconciliation"] = "The edition is no longer needed.";
        return service.NewRecord(new("operation", by, JsonSerializer.SerializeToElement(body), Supersedes: previous.Id));
    }
}
