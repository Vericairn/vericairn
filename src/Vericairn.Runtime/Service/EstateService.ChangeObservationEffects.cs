// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private CheckedChangeObservation? PushObservation(ChangeClaim claim) =>
        Providers.CheckedChanges?.PushObservation?.Invoke(claim.Configuration.Declaration);

    private bool CanSendPushObservation(ChangeClaim claim, EstateModel model) =>
        model.ById.TryGetValue(claim.Written.Id, out var push)
        && ChangeText(push.Body.GetProperty("target"), "branch") != claim.Configuration.Target
        && PushCoverage.CompleteWhenObserved(model, push, claim.Configuration.Target, VerifyChangeHandoffs(model));

    private void RecordPushObservationRequest(ChangeClaim claim)
    {
        if (PushObservation(claim) is not { } request) return;
        lock (gate)
        {
            if (CanSendPushObservation(claim, session.Load())) AddChangeEvidence(claim, request.Evidence);
        }
    }

    private static void AddChangeEvidence(ChangeClaim claim, string summary)
    {
        JsonArray evidence = claim.Body["evidence"]!.AsArray();
        if (!evidence.Any(entry => entry?["summary"]?.GetValue<string>() == summary))
            evidence.Add(new JsonObject { ["summary"] = summary });
    }

    private string? SendObservedPushEffect(ChangeClaim claim)
    {
        if (PushObservation(claim) is not { } request || claim.Status != "observed-success") return null;
        lock (gate)
        {
            if (!CanSendPushObservation(claim, session.Load())) return null;
        }

        // The outward update has its own receipt. Holding it leaves the recorded push settled.
        if (ClientOperationActivity.StopRequested) return request.Warning;
        try
        {
            ExpectPresence(claim.By, ObservationPresence(OperationKey(EstateServiceValues.Element(claim.Body)), request.Kind),
                "the complete push is recorded, so the host can be updated at the exact head");
            PresenceEffectAhead();
            bool sent = ObserveChange(claim, request.Kind, observation =>
            {
                AddChangeEvidence(observation, request.Evidence);
                try
                {
                    lock (gate)
                    {
                        EstateModel model = session.Load();
                        RequireChangeAuthority(model, claim.By);
                        RequireCurrentChangeDeclaration(model, claim.Configuration);
                        if (!CanSendPushObservation(claim, model))
                            throw new ProviderRefusedException("The observed operation changed before its outward update.");
                        JsonObject intent = observation.Body.DeepClone().AsObject();
                        var exactEffect = new OutwardEffectInputs { Sends = [request.Kind] };
                        Problem? hold = SetOutwardExposure(model, claim.By, intent, model.ById[claim.Written.Id].Reference, inputs: exactEffect);
                        if (hold is not null)
                        {
                            AddChangeEvidence(observation, hold.Message);
                            observation.Body["target"]!["state"] = "unconfirmed";
                            observation.Body["target"]!["complete"] = "false";
                            return false;
                        }
                    }
                    request.Send(claim.Configuration.Provider, claim.Configuration.Destination, claim.Head);
                    AddChangeEvidence(observation, request.Confirmed);
                    observation.Body["target"]!["state"] = "set";
                    return true;
                }
                catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException
                    or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException)
                {
                    AddChangeEvidence(observation, request.Unconfirmed);
                    observation.Body["target"]!["state"] = "unconfirmed";
                    observation.Body["target"]!["complete"] = "false";
                    return false;
                }
            }, out _);
            return sent ? null : request.Warning;
        }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or ChangeWriteException
            or IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            return request.Warning;
        }
    }
}
