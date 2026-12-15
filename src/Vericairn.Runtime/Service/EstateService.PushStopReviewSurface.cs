// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Requests = Vericairn.Records.Estate.OperatorRequests;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const int DesktopPushPreviewByteLimit = 512 * 1024;

    private sealed record PushStopRequest(RecordEnvelope Request, RecordEnvelope Operation);

    private static RecordEnvelope? PushStopFor(EstateModel model, RecordEnvelope request) =>
        request.Subject is { Type: "operation" } pin && model.ById.TryGetValue(pin.Id, out RecordEnvelope? operation)
            && operation.Reference == pin && CutRendering.StandalonePushStop(operation) ? operation : null;

    private static IEnumerable<PushStopRequest> PushStopRequests(EstateModel model, string by)
    {
        foreach (RecordEnvelope request in model.Current("operator-request"))
        {
            if (EstateModel.BodyString(request, "to") != by || !model.Counts(request) || PushStopFor(model, request) is not { } stop)
                continue;

            RecordEnvelope current = model.Latest(stop);
            if (EstateModel.BodyString(current, "status") is not ("not-started" or "known-failure")
                || EstateModel.BodyString(current, "dispatchedAt") is not null)
                continue;

            if (LatestChangeStop(model, BaseStopIdentity(stop), stop).Reference == stop.Reference)
                yield return new(request, stop);
        }
    }

    private OperatorHeldItem DescribePushStop(EstateModel model, string by, PushStopRequest stop)
    {
        (RecordEnvelope request, RecordEnvelope operation) = stop;
        JsonElement target = operation.Body.GetProperty("target");
        string title = $"Push {ChangeText(target, "head")} to {ChangeText(target, "destination")} ({ChangeText(target, "branch")})";
        string prefix = $"vericairn changes observe --operation {operation.Id} --by {by}";
        const string exposure = "The outward effect holds private material and reads outside text.";
        string reason;
        string next;
        string status;
        if (Requests.Closures(model, request).Any())
        {
            try
            {
                _ = RequireChangeStopApproval(model, operation, by);
                reason = exposure + " The exact approval is recorded. The push still needs a checked resume.";
                status = "push-resume";
                next = prefix + " --resume";
            }
            catch (ProviderRefusedException)
            {
                reason = exposure + " The request closed without a valid rendered approval.";
                status = "push-unavailable";
                next = prefix + " --cancel <reason>";
            }
        }
        else if (ChangeText(target, CutRendering.PushPayloadHash) is null)
        {
            reason = exposure + " The exact outgoing material was unavailable during preparation.";
            status = "push-unavailable";
            next = prefix + " --cancel <reason>";
        }
        else
        {
            reason = exposure + " The stopped operation pins the prepared outgoing payload for review.";
            status = "push-review";
            next = $"vericairn --embedded operator done {request.Id} --by {by} --expected {request.ComputedHash}";
        }
        return new("request:" + request.Id, "push-stop", null, title, request.Type, new(request.Id, request.ComputedHash), status,
            $"Operation {operation.Id} at {operation.ComputedHash}.\n{reason}", next, []);
    }

    private OperatorActListResponse OpenPushStopReview(EstateModel model, string by, string reviewRequest)
    {
        if (CloseModelProblem(model) is { } invalid) return new(by, [], invalid);
        PushStopRequest? stop = PushStopRequests(model, by).SingleOrDefault(candidate => candidate.Request.Id == reviewRequest);
        if (stop is null || Requests.Closures(model, stop.Request).Any())
            return new(by, [], new("refused", "The exact request is unavailable or is no longer awaiting the addressed operator's approval.", []));

        var draft = new RecordDraft("operator-request-close", by, JsonSerializer.SerializeToElement(new { outcome = "done" }), stop.Request.Reference);
        CutRendering? rendering = RenderCut(model, draft);
        if (rendering is null)
            return new(by, [], new("refused", "The complete outgoing push could not be rendered. It stays held.", []));
        if (Encoding.UTF8.GetByteCount(rendering.Document.GetRawText()) > DesktopPushPreviewByteLimit)
            return new(by, [], new("refused", "Workbench cannot show this complete rendering. Open the exact approval with operator done on the runtime's Mac.", []));

        return new(by, [])
        {
            ExactReview = new(new(stop.Request.Id, stop.Request.ComputedHash), new(stop.Operation.Id, stop.Operation.ComputedHash),
                rendering.Hash, rendering.Document),
        };
    }
}
