// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Remote;

public sealed partial class RemoteViewModel
{
    private const string InterventionHandoff = " Inspect the current state and prepare a desktop handoff to Workbench if the intervention is still needed.";

    private async Task<RemoteInterventionReceipt?> SendSignedInterventionAsync(RemoteSigningReview signing, RemoteEstate estate, IEstateApi api,
        RemoteIntervention review, RemoteInterventionReceipt receipt, bool retry)
    {
        string principal = estate.Connection.Principal;
        if (!connections.HasPresenceKey(estate.Connection))
            return RefusedIntervention(receipt, "This phone holds no presence key for this connection. Add one with a new pairing code to sign here.", retry);
        if (review.ReviewedSubject is not { Hash: { } hash } subject)
            return RefusedIntervention(receipt, "This runtime did not provide the exact record revision for phone signing.", retry);

        NewRecordRequest request = review.Operation == PauseGoal
            ? InterventionRecords.Pause(principal, subject.Id, hash, review.Revision, receipt.Marker)
            : InterventionRecords.Stop(principal, review.Target, subject.Id, hash, receipt.Id, review.Operation == ContainRun,
                receipt.Marker, review.ExpectedStopReason);
        RecordPrepared? submitted = null;
        bool exact = false;
        bool received = false;
        bool storageFailed = false;
        bool unwithdrawn = false;
        RemoteInterventionReceipt? durable = null;
        RemoteInterventionReceipt? unsent = null;
        try
        {
            RuntimeConnection connection = estate.Connection;
            WriteOutcome written = await WriteWithSigningStatusAsync(signing, connection, request, prepared =>
            {
                exact = PreparedMatches(prepared, request);
                return exact && Selected == estate && intervention == review;
            }, prepared => Selected == estate && intervention == review, prepared =>
            {
                if (Selected != estate || intervention != review) return false;
                unsent = receipt;
                // The presence key has signed. Persist uncertainty before the signed request can leave the phone.
                var sending = receipt with
                {
                    State = "uncertain",
                    Observation = "The signed intervention's outcome is uncertain. Reconcile this original request before taking further action.",
                    Record = prepared.Id,
                    RecordHash = prepared.Hash,
                };
                try { connections.SaveIntervention(connection, sending); }
                catch (Exception exception) when (StorageFailure(exception))
                {
                    storageFailed = true;
                    return false;
                }
                receipt = sending;
                durable = sending;
                submitted = prepared;
                return true;
            }, prepared =>
            {
                // The review was revoked after the request was kept and before its signature was handed to the client: it never left.
                try { connections.SaveIntervention(connection, unsent!); }
                catch (Exception exception) when (StorageFailure(exception))
                {
                    unwithdrawn = true;
                    return;
                }
                receipt = unsent!;
                durable = null;
                submitted = null;
            }).ConfigureAwait(true);

            if (storageFailed)
            {
                if (Selected == estate) ShowInterventionStorageProblem();
                return null;
            }

            // Dispatch was stopped, so the runtime never received the request, but its kept receipt could not be returned to unsent: it
            // stays blocked as uncertain, with the storage problem and the reconcile instruction, never as refused.
            if (unwithdrawn)
                return receipt with
                {
                    State = "uncertain",
                    Observation = "The signature was discarded and nothing was sent, but this phone could not record that. The kept request stays blocked; reconcile it before taking further action.",
                };

            if (written.Written is null && written.Problem is { } refusal)
            {
                string message = !exact && refusal.Code == "declined"
                    ? "The prepared record did not match the exact reviewed intervention."
                    : refusal.Message + string.Concat(refusal.Findings.Select(finding => $"\n{finding.Code}: {finding.Message}"));
                if (!retry) return RefusedIntervention(receipt, message);

                // The prior plan can have arrived after the missing-record observation and won this request identity.
                RemoteInterventionReceipt observed = await ObserveInterventionAsync(api, principal, receipt with { State = "uncertain" }).ConfigureAwait(true);
                return observed.State == "not-delivered" ? observed with { Observation = message + InterventionHandoff } : observed;
            }
            if (submitted is null)
                return retry ? receipt : RefusedIntervention(receipt, "The signed intervention was not sent.");
            if (written.Written is null || written.Written.Id != submitted.Id || written.Written.Hash != submitted.Hash)
                return receipt with { State = "uncertain", Observation = "The runtime did not return the exact signed record. Reconcile the original request." };
            received = true;

            if (written.Problem is { } problem)
                return receipt with
                {
                    State = "uncertain",
                    Observation = problem.Message + InterventionHandoff,
                };

            // The signed record is a receipt. Read the goal's recorded status or the worker's observation before reporting an effect.
            return await ObserveInterventionAsync(api, principal, receipt).ConfigureAwait(true);
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            ClientFailure? failure = ClientFailure.FromException(exception);
            if (!retry && (submitted is null || !received && failure?.Code == "refused"))
                return RefusedIntervention(receipt, failure?.Message ?? "The exact intervention could not be prepared, signed or kept on this phone.");

            return receipt with
            {
                State = "uncertain",
                Observation = "The signed intervention's outcome is uncertain. Reconcile this original request before taking further action.",
            };
        }
        finally
        {
            // Publish the receipt already kept before dispatch even if saving a later observation fails.
            if (Selected == estate && durable is { } original)
            {
                Interventions = [.. Interventions.Where(item => item.Key != original.Key), original];
                SelectedIntervention = original;
            }
        }
    }

    private static RemoteInterventionReceipt RefusedIntervention(RemoteInterventionReceipt receipt, string message, bool retry = false) =>
        receipt with { State = retry ? receipt.State : "rejected", Observation = message + InterventionHandoff };
}
