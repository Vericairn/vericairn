// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // Keep the signed verdict immutable. Re-evaluation can still halt a retry or a dispatch from a passing intent.
    private Problem? SetOutwardExposure(EstateModel model, string by, JsonObject body, RecordReference? subject, RecordEnvelope? prior = null,
        OutwardEffectInputs? inputs = null) => SetPreparedOutwardExposure(model, by, body, subject, prior, inputs, null);

    private Problem? SetPreparedOutwardExposure(EstateModel model, string by, JsonObject body, RecordReference? subject,
        RecordEnvelope? prior, OutwardEffectInputs? inputs, EffectReviewExposure? preparation)
    {
        if (prior is not null && prior.Body.TryGetProperty("exposure", out JsonElement recorded))
        {
            body["exposure"] = JsonNode.Parse(recorded.GetRawText());
            if (StopCode(recorded) is { } code) return OutwardStopProblem(recorded, code);
        }

        var draft = new RecordDraft("operation", by, Element(body), subject, prior?.Id);
        string? device;
        if (requestDevice.Value is { Closed: false, Signing: not null } requesting)
            device = requesting.Device;
        else
        {
            string? refusal = ResolveSigner(model, draft, out var signer, out Problem? presenceRefusal);
            if (refusal is not null) return presenceRefusal ?? new("refused", refusal, []);
            device = signer?.DeviceId;
        }

        var exposure = new RunExposure();
        if (inputs?.OperatorActionReview == true)
        {
            exposure.Send("outward effect", "change-push");
            exposure.Send("outward effect", "change-open");
            exposure.Send("outward effect", "change-merge");
        }
        else exposure.Send("outward effect", body["action"]!.GetValue<string>());
        var bound = runMcpTicket.Value is string ticket ? RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket) : null;
        ExposureOrigins origins = runAdmission.Origins(model);
        foreach (ExposureOrigins.Origin origin in origins.OfNote(by, device is null ? [] : [device], null, bound?.Binding.Run, writing: true))
            OutwardEffectInputs.ChargeRun(exposure, origin, "effect origin");
        if (inputs is not null || bound is not null)
            (inputs ?? new()).Charge(model, origins, exposure, !runAdmission.PublicEstate(model), bound?.Run);
        if (preparation is not null)
        {
            new OutwardEffectInputs { Records = preparation.Records }.Charge(model, origins, exposure, !runAdmission.PublicEstate(model), bound: null);
            foreach (EffectReviewObservation observation in preparation.Observations)
            {
                string name = EffectReviewText.Bounded(observation.Name);
                string source = EffectReviewText.Bounded(observation.Source);
                if (observation.State == EffectReviewExposureState.Absent)
                    exposure.Absent(observation.Kind == EffectReviewExposureKind.Holds ? "holds" : "reads", name, source);
                else if (observation.Kind == EffectReviewExposureKind.Holds)
                    exposure.Hold(name, source, unknown: observation.State != EffectReviewExposureState.Present);
                else exposure.Read(name, source, unknown: observation.State != EffectReviewExposureState.Present);
            }
        }
        if (bound is null && (McpActive || RunEnvironment.IsRunProcess))
        {
            exposure.Hold("unlaunched session", by, unknown: true);
            exposure.Read("unlaunched session", by, unknown: true);
        }

        if (inputs?.RangeReviewSource is { } range) exposure.Read("merge needs a range review", range);
        (JsonObject document, Problem? stop) = exposure.OutwardEffect(inputs?.RangeReviewSource is not null);
        if (session.Manifest.RecordFormat < 3)
            return stop is null ? null : new("refused", stop.Message + " Upgrade the estate to record the exposure stop and its request.", stop.Findings);
        if (prior is null) body["exposure"] = document;
        return stop;
    }

    private Problem HoldOutwardEffect(JsonObject intent)
    {
        const string code = "operation.exposure";
        if (session.Manifest.RecordFormat < 3)
            return new("refused", "The Domain Pack holds this effect. Upgrade the estate to record the held intent and its request.", []);
        JsonObject exposure = intent["exposure"]!.AsObject();
        exposure["verdict"] = "stop";
        exposure["code"] = code;
        intent["target"]!["effectReviewHold"] = "true";
        return OutwardStopProblem(Element(exposure), code, packHeld: true);
    }

    // A retry after an interrupted request write repairs the queue without creating another operation or dispatching.
    private Problem EnsureOutwardExposureRequest(RecordEnvelope operation, string destination) =>
        UnderWriteLock(() => EffectRequestDestination(operation) is null ? WriteOutwardExposureRequest(operation, destination)
            : CompleteHeldEffectRequest(session.Load(), operation), problem => problem);

    private Problem WriteOutwardExposureRequest(RecordEnvelope operation, string destination)
    {
        EstateModel model = session.Load();
        RecordEnvelope intent = model.ById[model.Chain(operation)[0]];
        JsonElement exposure = intent.Body.GetProperty("exposure");
        string code = StopCode(exposure)!;
        bool packHeld = RunExposure.Text(RunExposure.Child(intent.Body, "target"), "effectReviewHold") == "true";
        Problem stopped = OutwardStopProblem(exposure, code, packHeld);
        if (model.OfType("operator-request").Any(request => request.Supersedes is null && request.Subject == intent.Reference && model.Counts(request)))
            return stopped;

        destination = EffectRequestDestination(intent) ?? destination;
        if (OutwardRequestOperator(model) is not { } addressed)
            return new(code, stopped.Message + " A current human operator is needed to record its request.", []);

        string action = EstateModel.BodyString(intent, "action")!;
        bool operatorAction = OperatorReviewStop(intent);
        string review = operatorAction ? "the operator action's push, opening and merge" : $"the stopped {action} effect";
        string text = $"Review {review} at {intent.Reference}.";
        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            to = addressed,
            askedBy = intent.By,
            action = $"Review {review}",
            why = stopped.Message,
            recommendation = code == "operation.range-review"
                ? "Render and review the incoming commits by exact range before retrying the held merge."
                : "Inspect the exact operation and its exposure facts before deciding how to proceed.",
            consequence = packHeld ? "This outward effect stays held."
                : operatorAction ? "This operator action waits for a person to approve its exact head and effects." : "The outward effect waits for a person.",
            kind = "action",
            destination,
            content = new[] { new { kind = "text", hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)), text } },
        }, ProtocolJson.Options);
        ExpectPresence(intent.By, [new PresenceSignature("operator-request", intent.Id, "review the stopped " + action)],
            "the outward effect stopped and needs an operator request");
        WriteOutcome written = WriteLocked(new("operator-request", intent.By, body, intent.Reference), model);
        if (written.Ok) return stopped;
        string? explanation = written.Written is null && EffectRequestDestination(intent) is not null
            ? PendingEffectRequestMessage : written.Problem?.Message;
        return new(code, stopped.Message + " " + explanation, written.Problem?.Findings ?? []);
    }

    private static string? OutwardRequestOperator(EstateModel model) =>
        model.CurrentEstate is { } estate && EstateModel.BodyString(estate, "operator") is { } addressed
        && GoalRules.IsPerson(model, addressed) && model.HasRole(addressed, Roles.Operator) ? addressed : null;

    private static void RetainOutwardExposure(JsonElement earlier, JsonObject current)
    {
        JsonArray facts = current["facts"]!.AsArray();
        foreach (JsonElement fact in earlier.GetProperty("facts").EnumerateArray())
        {
            if (fact.GetProperty("state").ValueEquals("absent")) continue;
            JsonNode prior = JsonNode.Parse(fact.GetRawText())!;
            if (!facts.Any(value => JsonNode.DeepEquals(value, prior))) facts.Add(prior);
        }
        current["verdict"] = "stop";
        current["code"] ??= StopCode(earlier);
    }

    private static string OutwardStopMessage(string code) => code switch
    {
        "operation.range-review" => "The incoming commits need a range review before merging. Review the exact range and retry the merge.",
        _ => "The outward effect holds private material and reads outside text. It waits for a person to review the exact operation.",
    };

    private static Problem OutwardStopProblem(JsonElement exposure, string code, bool packHeld = false) => new(code,
        packHeld ? "The Domain Pack holds this outward effect." : OutwardStopMessage(code),
        [.. RunExposure.Items(RunExposure.Child(exposure, "facts")).Select(fact => new FindingDto("info", code,
            RunExposure.Text(fact, "source")!, $"{RunExposure.Text(fact, "kind")} {RunExposure.Text(fact, "name")}: {RunExposure.Text(fact, "state")}."))]);

    private static string? StopCode(JsonElement exposure) =>
        RunExposure.Text(exposure, "verdict") == "stop" ? RunExposure.Text(exposure, "code") ?? "operation.exposure" : null;
}
