// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <summary>Records a held intent and its exact review pins from the registered Domain Pack producer.</summary>
    /// <remarks>The intent must name the action and a stopping exposure verdict. A replacement must pin the original held operation.</remarks>
    public (RecordEnvelope? Operation, Problem Problem) RecordHeldEffect<TRequest>(string by, RecordReference? subject,
        JsonObject intent, string destination, TRequest request, RecordEnvelope? replacing = null)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (session.Manifest.RecordFormat < 3)
            return (null, new("refused", "Upgrade the estate to record the held intent and its request.", []));
        JsonObject draft = intent.DeepClone().AsObject();
        string? action = RunExposure.Text(EstateServiceValues.Element(draft), "action");
        if (action is null || Providers.EffectReview(action) is not IEffectReviewPreparer<TRequest> producer)
            return (null, new("refused", "Install the Domain Pack producer for this effect before recording the hold.", []));
        return RecordHeldEffectCore(by, subject, draft, destination,
            () => producer.Prepare(session.Home, session.Manifest.Estate, request), replacing);
    }

    internal static void PinEffectReview(JsonObject target, EffectReviewPreparation preparation)
    {
        target[EffectReviewPolicy.RequiredField] = "required";
        var accepted = new JsonObject();
        if (preparation.Pins is { } pins)
            foreach (var pin in pins)
            {
                if (target.ContainsKey(pin.Key) || ReservedEffectPin(pin.Key)) continue;
                accepted.Add(pin.Key, pin.Value?.DeepClone());
            }
        if (preparation.Problem is not null || accepted.Count == 0)
        {
            target[EffectReviewPolicy.UnavailableField] = "true";
            if (preparation.Problem is { } reason) target[EffectReviewPolicy.PreparationProblemField] = reason;
            return;
        }
        foreach (var pin in accepted) target.Add(pin.Key, pin.Value?.DeepClone());
        target[EffectReviewPolicy.PreparationHashField] = EffectPinsHash(accepted);
    }

    private static bool ReservedEffectPin(string field) =>
        field.StartsWith("effectReview", StringComparison.OrdinalIgnoreCase)
        || field is EffectReviewPolicy.PreparationHashField or EffectReviewPolicy.PredecessorField or EffectReviewPolicy.PredecessorHashField
            or EffectStopIdentity.LineageField or EffectStopIdentity.BaseIdentityField
        || field.StartsWith("operator", StringComparison.OrdinalIgnoreCase)
        || field is "identity" or "provider" or "action" or "intent" or "status" or "exposure" or "evidence"
            or "requiredChecks" or "dispatchedAt" or "observed" or "reconciliation";

    private static string EffectPinsHash(JsonObject pins) =>
        ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(pins)));

    private (RecordEnvelope? Operation, Problem Problem) RecordHeldEffectCore(string by, RecordReference? subject, JsonObject intent,
        string destination, Func<EffectReviewPreparation> prepare, RecordEnvelope? replacing = null, Action<EstateModel>? validate = null,
        RecordEnvelope? settledAttempt = null)
    {
        if (replacing is not null && settledAttempt is not null)
            throw new ArgumentException("A held effect either replaces an earlier hold or follows a settled attempt.", nameof(settledAttempt));

        if (replacing is not null)
        {
            lock (gate)
            {
                Problem? refusal = UnderWriteLock<Problem?>(() =>
                {
                    EstateModel model = session.Load();
                    validate?.Invoke(model);
                    if (HeldEffectReplacementProblem(model, replacing, by, subject, intent) is { } problem) return problem;

                    // Hide the old rendering before reading new material or invoking the signer. The marker
                    // survives process interruption and a rebuild of the local record index.
                    MarkEffectInvalidation(replacing);
                    return null;
                }, problem => problem);
                if (refusal is not null) return (null, refusal);
            }
        }

        EffectReviewPreparation preparation = prepare();
        JsonElement exposure = EstateServiceValues.Element(intent["exposure"]!.AsObject());
        if (StopCode(exposure) is null)
            throw new InvalidOperationException("A held effect must record a stopping verdict.");
        JsonObject target = intent["target"]!.AsObject();
        PinEffectReview(target, preparation);

        lock (gate)
        {
            return UnderWriteLock<(RecordEnvelope? Operation, Problem Problem)>(() =>
            {
                EstateModel model = session.Load();
                validate?.Invoke(model);
                if (replacing is not null)
                {
                    if (HeldEffectReplacementProblem(model, replacing, by, subject, intent) is { } problem) return (null, problem);
                    RecordEnvelope current = model.Latest(replacing);
                    if (!EffectReviewPolicy.ApprovalInvalidated(current)
                        && WriteEffectInvalidation(model, current, by).Problem is { } refused) return (null, refused);

                    EffectStopIdentity.PinReplacement(intent, replacing);
                    intent["evidence"]!.AsArray().Add(new JsonObject
                    {
                        ["summary"] = "A newly prepared effect replaces this exact held intent.",
                        ["hash"] = replacing.ComputedHash, ["location"] = replacing.ExpectedPath,
                    });
                    subject = replacing.Subject;
                    model = session.Load();
                }
                else if (settledAttempt is not null)
                {
                    if (!EffectStopIdentity.CanFollowSettlement(model, settledAttempt, subject, intent))
                        return (null, new("conflict", "The earlier attempt changed before recording the new hold. Reconcile the original operation.", []));
                    EffectStopIdentity.PinAfterSettlement(intent, model, settledAttempt);
                }
                else EffectStopIdentity.PinOriginal(target);

                WriteOutcome write = WriteLocked(new RecordDraft("operation", by, EstateServiceValues.Element(intent), subject), model);
                if (write.Written is not { } written) return (null, write.Problem!);
                RecordEnvelope operation = session.Load().ById[written.Id];
                return (operation, WriteOutwardExposureRequest(operation, destination));
            }, problem => (null, problem));
        }
    }

    private static Problem? HeldEffectReplacementProblem(EstateModel model, RecordEnvelope replacing, string by,
        RecordReference? subject, JsonObject intent)
    {
        if (!model.ById.TryGetValue(replacing.Id, out RecordEnvelope? original) || original.Reference != replacing.Reference
            || !model.Counts(original) || !OutwardExposure.IsStop(original) || !EffectStopIdentity.IsCurrentUndispatched(model, original)
            || replacing.Subject?.Type != subject?.Type || replacing.Subject?.Id != subject?.Id
            || EffectStopIdentity.Base(replacing) != intent["identity"]!.GetValue<string>()
            || EstateModel.BodyString(replacing, "provider") != intent["provider"]!.GetValue<string>()
            || EstateModel.BodyString(replacing, "action") != intent["action"]!.GetValue<string>())
            return new("conflict", "The exact held effect changed before replacement. Refresh the held items.", []);
        return replacing.By == by || model.HasRole(by, Roles.Operator) && GoalRules.IsPerson(model, by)
            ? null : new("refused", "Only the effect's author or an operator can replace the held intent.", []);
    }

    private WriteOutcome WriteEffectInvalidation(EstateModel model, RecordEnvelope current, string by)
    {
        JsonObject body = JsonNode.Parse(current.Body.GetRawText())!.AsObject();
        body["target"]![EffectReviewPolicy.InvalidatedField] = "true";
        body["status"] = "known-failure";
        body["observed"] = new JsonObject { ["summary"] = EffectReviewPolicy.InvalidatedMessage, ["at"] = Now() };
        return WriteLocked(new("operation", by, EstateServiceValues.Element(body), current.Subject, current.Id), model);
    }

    private string EffectInvalidationPath(RecordEnvelope stopped) =>
        Path.Combine(session.Home, "estates", session.Manifest.Estate, "held-effect-invalidations", stopped.ComputedHash["sha256:".Length..]);

    private void MarkEffectInvalidation(RecordEnvelope stopped)
    {
        string path = EffectInvalidationPath(stopped);
        OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, session.Home);
        if (File.Exists(path)) return;
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read, Options = FileOptions.WriteThrough,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;
        FileStream marker;
        try { marker = new FileStream(path, options); }
        catch (IOException) when (File.Exists(path)) { return; }
        using (marker)
        {
            marker.WriteByte(1);
            marker.Flush(flushToDisk: true);
        }
    }

    private bool EffectRenderingInvalidated(EstateModel model, RecordEnvelope stopped)
    {
        if (EffectReviewPolicy.ApprovalInvalidated(model.Latest(stopped))) return true;
        try
        {
            _ = File.GetAttributes(EffectInvalidationPath(stopped));
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // An unreadable invalidation boundary cannot establish that the old rendering is still current.
            return true;
        }
    }
}
