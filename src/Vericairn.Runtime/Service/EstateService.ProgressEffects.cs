// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Progress;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    internal JsonElement ProgressTargetSnapshot(EstateModel model, bool attention)
    {
        lock (gate)
        {
            ProgressResponse progress = SharedProgress(model);
            if (!attention) return progress.Json;
            JsonObject json = JsonNode.Parse(progress.Json.GetRawText())!.AsObject();
            json["attention"] = JsonSerializer.SerializeToNode(RequiredAttention(model, () => progress), ProtocolJson.Options);
            return Element(json);
        }
    }

    internal string ResolveProgressEffectCaller(string? by)
    {
        lock (gate) return ResolveProgressEffectCaller(session.Load(), by);
    }

    private string ResolveProgressEffectCaller(EstateModel model, string? by)
    {
        string caller;
        if (runMcpTicket.Value is string ticket)
            caller = RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket)?.Binding.Principal
                ?? throw new InvalidOperationException("The progress effect needs a current authenticated run binding.");
        else if (requestDevice.Value is { Closed: false })
        {
            if (RequestDeviceRefusal(model) is { } denied) throw new InvalidOperationException(denied.Message);
            caller = RequestPrincipal(model)!;
        }
        else
        {
            if (McpActive || RunEnvironment.IsRunProcess)
                throw new InvalidOperationException("The progress effect needs an authenticated run or device.");
            string[] signers = ProgressEffectSigners().Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (signers.Length != 1)
                throw new InvalidOperationException("The progress effect needs an authenticated device or a sole admitted local signing principal.");
            caller = signers[0];
        }
        if (by is not null && by != caller)
            throw new InvalidOperationException("The declared principal does not match the authenticated progress effect caller.");
        return caller;
    }

    private IEnumerable<string> ProgressEffectSigners() =>
        Devices().Where(device => device.HeldHere && device.Admission == "admitted" && device.Purpose != "run"
            && device.Profiles?.Contains("token", StringComparer.Ordinal) != true).Select(device => device.Principal);

    internal ProgressOutcome DispatchProgressEffect(string by, ProgressEffect effect, ProgressOutcome composed, Func<ProgressOutcome> dispatch)
    {
        string contentHash = ProgressEffectHash(effect.Text);
        string key = ProgressEffectHash(string.Join('\n', effect.Target, effect.Action, effect.Form, effect.Provider, effect.DestinationHash, contentHash, effect.CommentKey));
        string stoppedIdentity = "progress-target:" + key;
        string action = "progress-target-" + effect.Action;
        var body = new JsonObject
        {
            ["provider"] = effect.Provider,
            ["action"] = action,
            ["identity"] = stoppedIdentity,
            ["intent"] = $"Apply the composed {effect.Action} to progress target {effect.Target}.",
            ["target"] = new JsonObject
            {
                ["name"] = effect.Target,
                ["form"] = effect.Form,
                ["destinationHash"] = effect.DestinationHash,
                ["contentHash"] = contentHash,
            },
            ["status"] = "not-started",
            ["evidence"] = new JsonArray(),
        };
        if (effect.CommentKey is { } comment) body["target"]!["commentHash"] = ProgressEffectHash(comment);

        RecordReference subject;
        RecordWritten dispatched;
        lock (gate)
        {
            if (EnterWriteLock(out var writer) is { } conflict) return Refused(conflict);
            using var held = writer;
            EstateModel model = session.Load();
            try { by = ResolveProgressEffectCaller(model, by); }
            catch (InvalidOperationException refused) { return composed with { Action = "refused", Detail = refused.Message }; }
            if (model.CurrentEstate is not { } estate || model.RootOperator is not { } operatorId || !model.HasRole(operatorId, Roles.Operator))
                return composed with { Action = "refused", Detail = "The progress effect needs a current estate charter and root operator." };
            if (!ProgressEffectSigners().Contains(by, StringComparer.Ordinal))
                return composed with { Action = "refused", Detail = "The acting principal needs an admitted signing device held on this machine." };
            subject = estate.Reference;
            RecordEnvelope? stopped = model.OfType("operation").FirstOrDefault(record =>
                OutwardExposure.IsStop(record) && EstateModel.BodyString(record, "identity") == stoppedIdentity);
            if (stopped is not null) return Stop(stopped);

            Problem? exposure = SetOutwardExposure(model, by, body, subject, inputs: new() { Records = effect.Carried });
            if (exposure is not null && body["exposure"] is null) return Refused(exposure);
            // A target can need a fresh repair at the same destination and content after an external edit.
            if (exposure is null) body["identity"] = stoppedIdentity + ":" + Ulid.NewUlid().Value;
            WriteOutcome intent = WriteLocked(new("operation", by, Element(body), subject), model);
            if (!intent.Ok) return Refused(intent.Problem!);
            model = session.Load();
            if (exposure is not null) return Stop(model.ById[intent.Written!.Id]);

            body["status"] = "dispatched";
            body["dispatchedAt"] = Now();
            WriteOutcome admission = WriteLocked(new("operation", by, Element(body), subject, intent.Written!.Id), model);
            if (!admission.Ok) return Refused(admission.Problem!);
            dispatched = admission.Written!;
        }

        ProgressOutcome result = dispatch();
        (string status, string summary) = result.Action switch
        {
            "created" or "replaced" or "commented" => ("observed-success", "The progress adapter confirmed the effect."),
            "refused" => ("known-failure", "The progress adapter refused the effect."),
            _ => ("uncertain", "The progress adapter did not confirm the effect."),
        };
        body["status"] = status;
        body["observed"] = new JsonObject { ["summary"] = summary, ["at"] = Now() };
        lock (gate)
        {
            WriteOutcome receipt = WriteLocked(new("operation", by, Element(body), subject, dispatched.Id), session.Load());
            return receipt.Ok ? result : result with { Action = "uncertain",
                Detail = "The progress adapter returned, but the operation receipt could not be recorded. " + receipt.Problem?.Message };
        }

        ProgressOutcome Refused(Problem problem) => composed with { Action = "refused", Detail = problem.Message };
        ProgressOutcome Stop(RecordEnvelope operation) =>
            composed with { Action = "stopped", Detail = EnsureOutwardExposureRequest(operation, effect.Target).Message };
    }

    private static string ProgressEffectHash(string value) => ContentHash.Sha256(Encoding.UTF8.GetBytes(value));
}
