// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private CheckedChangeObservation? PushObservation(ChangeClaim claim) =>
        CheckedChangeFacade.ResolvePushObservation(Providers, claim.Configuration);

    private bool CanSendPushObservation(ChangeClaim claim, EstateModel model, bool retry = false)
    {
        if (!model.ById.TryGetValue(claim.Written.Id, out var push)
            || ChangeText(push.Body.GetProperty("target"), "branch") == claim.Configuration.Target) return false;
        Func<RecordEnvelope, bool> localHandoff = VerifyChangeHandoffs(model);
        // Only a retry that just matched the remote branch to the recorded head can use the signed proof.
        return PushCoverage.CompleteWhenObserved(model, push, claim.Configuration.Target,
            retry ? leg => localHandoff(leg) || PushCoverage.SignedDirectCompletion(model, leg) : localHandoff);
    }

    private void RecordPushObservationRequest(ChangeClaim claim)
    {
        if (PushObservation(claim) is not { } request) return;
        lock (gate)
        {
            if (CanSendPushObservation(claim, session.Load())) AddChangeEvidence(claim.Body, request.Evidence);
        }
    }

    private static void AddChangeEvidence(JsonObject body, string summary, string? location = null)
    {
        if (location is not null) location = location[..Math.Min(location.Length, 500)];
        JsonArray evidence = body["evidence"]!.AsArray();
        if (evidence.Any(entry => entry?["summary"]?.GetValue<string>() == summary && entry?["location"]?.GetValue<string>() == location)) return;
        var item = new JsonObject { ["summary"] = summary };
        if (location is not null) item["location"] = location;
        evidence.Add(item);
    }

    private string? SendObservedPushEffect(ChangeClaim claim, Func<bool>? confirmRemoteHead = null)
    {
        if (PushObservation(claim) is not { } request || claim.Status != "observed-success") return null;
        bool retry = confirmRemoteHead is not null;
        string missingProof = retry
            ? "The local handoff receipt and the signed operation chain do not establish the complete checked push."
            : "No local handoff receipt verifies every leg of the checked push.";
        lock (gate)
        {
            if (!CanSendPushObservation(claim, session.Load(), retry)) return Warn(missingProof);
        }

        // The outward update has its own receipt. Holding it leaves the recorded push settled.
        const string deadline = "The command's deadline passed before the host update was requested.";
        const string headUnconfirmed = "The remote branch head could not be confirmed at the push's recorded head before the host update.";
        if (ClientOperationActivity.StopRequested) return Warn(deadline);
        ChangeClaim? observation = null;
        bool checkingRemoteHead = false;
        try
        {
            ExpectPresence(claim.By, ObservationPresence(OperationKey(EstateServiceValues.Element(claim.Body)), request.Kind),
                "the complete push is recorded, so the host can be updated at the exact head");
            PresenceEffectAhead();
            JsonObject intent = ChangeObservationIntent(claim, request.Kind);
            AddChangeEvidence(intent, request.Evidence);
            lock (gate)
            {
                Problem? hold = CheckOutwardUpdate(session.Load(), intent, retry);
                if (hold is not null) MarkUnconfirmed(intent, HoldReason(hold));
                WriteOutcome written = NewRecord(new("operation", claim.By, EstateServiceValues.Element(intent), $"operation:{claim.Written.Id}"));
                if (!written.Ok) throw new ChangeWriteException(written.Problem!);
                if (hold is not null) return Warn(HoldReason(hold));
                observation = new(claim.Configuration, claim.By, intent, written.Written!);
                if (ClientOperationActivity.StopRequested)
                {
                    string reason = $"{deadline} Request the status again with {ObserveStep(claim)}.";
                    MarkUnconfirmed(observation.Body, reason);
                    ChangeResponse stopped = TryFinishChange(observation, "known-failure", reason);
                    return Warn(stopped.Status == "known-failure" ? reason : $"{deadline} The status settlement could not be recorded.");
                }
                DispatchChange(observation, checkDeclaration: false);
            }

            ClientOperationActivity.Report("updating the host (" + request.Kind + "), within its own bound");
            bool confirmedFromRecords = false;
            if (confirmRemoteHead is not null)
            {
                // Signing may have taken time. Reobserve the branch when the retry relies on portable records.
                lock (gate) checkingRemoteHead = !CanSendPushObservation(claim, session.Load());
                if (checkingRemoteHead)
                {
                    if (ClientOperationActivity.StopRequested) return FinishUnconfirmed(deadline);
                    confirmedFromRecords = confirmRemoteHead();
                    checkingRemoteHead = false;
                    if (!confirmedFromRecords) return FinishUnconfirmed(headUnconfirmed);
                }
            }
            Problem? changed;
            lock (gate)
            {
                // The intent's exposure is immutable. A fresh verdict can still stop the provider write.
                changed = CheckOutwardUpdate(session.Load(), intent.DeepClone().AsObject(), confirmedFromRecords);
            }
            if (changed is not null)
            {
                foreach (FindingDto fact in changed.Findings) AddChangeEvidence(observation.Body, fact.Message, fact.Location);
                return FinishUnconfirmed(HoldReason(changed));
            }
            if (ClientOperationActivity.StopRequested) return FinishUnconfirmed(deadline);

            request.Send(claim.Configuration.Provider, claim.Configuration.Destination, claim.Head);
            AddChangeEvidence(observation.Body, request.Confirmed);
            observation.Body["target"]!["state"] = "set";
            FinishChange(observation, "observed-success", "The outward update was confirmed.");
            return null;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or ChangeWriteException
            or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            return FinishUnconfirmed(checkingRemoteHead ? headUnconfirmed : request.Unconfirmed);
        }
        finally
        {
            observation?.InFlight?.Dispose();
        }

        Problem? CheckOutwardUpdate(EstateModel model, JsonObject intent, bool allowSignedCompletion)
        {
            RequireChangeAuthority(model, claim.By);
            RequireCurrentChangeDeclaration(model, claim.Configuration, keepAdmittedProvider: true);
            if (!CanSendPushObservation(claim, model, allowSignedCompletion)) return new("refused", missingProof, []);
            return SetOutwardExposure(model, claim.By, intent, model.ById[claim.Written.Id].Reference,
                inputs: new OutwardEffectInputs { Sends = [request.Kind] });
        }

        string FinishUnconfirmed(string reason)
        {
            if (observation is { Status: "dispatched" })
            {
                MarkUnconfirmed(observation.Body, reason);
                _ = TryFinishChange(observation, "uncertain", reason);
            }
            return Warn(reason);
        }

        string Warn(string reason) => request.Warning + " " + reason;

        static string HoldReason(Problem problem) => ChangeExposureProblem(problem)
            ? OutwardStopMessage + " Run changes observe on the original push from an authorized session that passes outward policy."
            : problem.Message;
    }

    private static void MarkUnconfirmed(JsonObject body, string reason)
    {
        AddChangeEvidence(body, reason);
        body["target"]!["state"] = "unconfirmed";
        body["target"]!["complete"] = "false";
    }
}
