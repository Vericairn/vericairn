// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const int PreparedLimit = 256;
    private readonly ConcurrentDictionary<string, PreparedRecord> preparedRecords = new(StringComparer.Ordinal);

    /// <summary>How long a prepared record waits for its device's signature: room for the person to review it and answer a presence prompt.</summary>
    internal static TimeSpan PreparedLifetime { get; } = TimeSpan.FromMinutes(10);

    /// <summary>The clock prepared records lapse by; a test moves it.</summary>
    internal TimeProvider PreparedClock { get; set; } = TimeProvider.System;

    /// <inheritdoc />
    public RecordPrepareResponse PrepareRecord(NewRecordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (requestDevice.Value is not RequestDeviceScope device || device.Closed)
            return Unprepared("refused", "A record is prepared for the device whose request asks for it, so only a device-signed request can prepare one.");
        if (SuppliesPairingEvidence(request.Type, request.Body)) return Unprepared("refused", PairingEvidenceOnly);
        if (RecordTypeRegistry.Find(request.Type) is null) return Unprepared("refused", $"Unknown record type '{request.Type}'.");
        if (!Ulid.IsValid(request.By)) return Unprepared("refused", "The authoring principal must be a ULID.");
        if (request.At is not null || request.Id is not null) return Unprepared("refused", "The runtime fixes a prepared record's id and time.");
        RecordReference? subject = null;
        if (request.Subject is not null && !TryParseSubject(request.Subject, out subject)) return Unprepared("refused", "The subject must be type:id or type:id:hash.");

        DateTimeOffset now = PreparedClock.GetUtcNow();
        lock (gate)
        {
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is Problem denied) return new(false, Problem: denied);
            // From 0.9.4 (FIX-159): nothing is prepared for a device to sign while the estate leaves records unread.
            if (ActingRefusal.BeforeSigning(model, "preparing the " + request.Type + " record for device " + device.Device + " to sign") is Problem unread) return new(false, Problem: unread);
            if (Standing(model, device.Device) is not DeviceStanding standing || !string.Equals(standing.Principal, request.By, StringComparison.Ordinal))
                return Unprepared("denied", $"Device {device.Device} signs only its own principal's records.");
            if (ClosingRequired(model, request.Type, request.Body, subject, request.Supersedes) is { } closes) return Unprepared("refused", SignedElsewhereRefusal(closes));

            var draft = new RecordDraft(request.Type, request.By, request.Body, subject, request.Supersedes, now, Ulid.NewUlid(now).Value,
                Math.Min(model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat, RecordFormats.Current));
            if (InterventionRefusal(model, draft) is { } intervention) return new(false, Problem: intervention);
            (RecordPrepared? prepared, Problem? problem) = PrepareDraftLocked(model, device.Device, draft, now);
            return prepared is null ? new(false, Problem: problem) : new(true, prepared);
        }
    }

    /// <inheritdoc />
    public WriteOutcome NewSignedRecord(SignedRecordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (requestDevice.Value is not RequestDeviceScope device || device.Closed)
            return Refuse("Only the device that prepared a record signs it, so only a device-signed request can write one.");
        if (string.IsNullOrEmpty(request.Plan) || !preparedRecords.TryGetValue(request.Plan, out PreparedRecord? plan))
            return Refuse("No prepared record waits under this plan: it was written, lapsed or never made. Prepare it again.");
        if (!string.Equals(plan.Device, device.Device, StringComparison.Ordinal))
            return WriteOutcome.Fail(new Problem("denied", $"The plan was prepared for another device; device {device.Device} cannot sign it.", []));
        // Its own device uses a plan once, whatever happens next: a signature is never applied to a second write.
        if (!preparedRecords.TryRemove(new KeyValuePair<string, PreparedRecord>(request.Plan, plan)))
            return Refuse("No prepared record waits under this plan: it was written, lapsed or never made. Prepare it again.");
        if (plan.ExpiresAt <= PreparedClock.GetUtcNow()) return Refuse("The prepared record lapsed unsigned. Prepare it again.");

        lock (gate)
        {
            // Hold the working-tree writer lock through the last live pin check, write and stop publication. Another runtime
            // sharing this tree may have advanced the goal or run while this service waited to write.
            return IsReviewedIntervention(plan.Draft)
                ? UnderWriteLock(() => WritePreparedLocked(request, device, plan), WriteOutcome.Fail)
                : WritePreparedLocked(request, device, plan);
        }
    }

    private WriteOutcome WritePreparedLocked(SignedRecordRequest request, RequestDeviceScope device, PreparedRecord plan)
    {
        EstateModel model = session.Load();
        string signer = string.IsNullOrEmpty(request.Device) ? device.Device : request.Device;
        string key = device.PublicKey;
        if (!string.Equals(signer, device.Device, StringComparison.Ordinal))
        {
            // Another device signs only when it is its principal's, admitted now, and each of its signatures needs its owner's
            // presence: a phone's presence key, never a second unattended key standing in for the requesting one.
            if (Standing(model, device.Device) is not DeviceStanding requester || Standing(model, signer) is not DeviceStanding signing
                || signing.Admission != "admitted" || !string.Equals(signing.Principal, requester.Principal, StringComparison.Ordinal))
                return WriteOutcome.Fail(new Problem("denied", $"Device {signer} is not an admitted device of device {device.Device}'s principal, so it cannot sign this plan.", []));
            if (ReportedPresence(model, model.Latest(model.ById[signing.Identity])) != "required")
                return Refuse($"Device {signer} has no verified per-signature presence requirement, so it cannot sign a plan another device prepared.");
            // The record's signature names the device's identity, whichever of its record ids the request gave.
            signer = signing.Identity;
            key = signing.PublicKey;
        }

        if (IsReviewedIntervention(plan.Draft) &&
            (Standing(model, signer) is not { Admission: "admitted" } interventionSigner ||
             ReportedPresence(model, model.Latest(model.ById[interventionSigner.Identity])) != "required"))
            return Refuse("A reviewed intervention needs a signature from the person's admitted presence device.");

        if (string.IsNullOrEmpty(request.Signature) || !RecordSigning.Verify(key, RecordSigning.Digest(plan.Hash), request.Signature))
            return Refuse($"The signature does not verify with device {signer}'s key over the prepared record; nothing was written.");

        // The basis a decision states is observed again: the repository may have moved while the person reviewed and signed.
        if (DecisionBasisRefusal(plan.Draft) is string basis) return Refuse(basis + " Nothing was written.");

        if (InterventionRefusal(model, plan.Draft) is { } intervention)
            return WriteOutcome.Fail(intervention);

        // The signature fixes the record's time. A runtime clock correction can make that time future-dated while the device signs.
        if (plan.Draft.At is { } at && at.ToUnixTimeSeconds() > PreparedClock.GetUtcNow().ToUnixTimeSeconds())
            return Refuse("The runtime's clock moved behind the prepared record's time. Prepare the record again with the runtime's current time.");

        // The write rechecks the device under the gate, re-authors the same record and judges the estate with it, as every write does.
        WriteOutcome written = WriteLocked(plan.Draft, model, [new PresignedSigner(signer, plan.Hash, request.Signature)]);
        if (!written.Ok || ReadStopRecord(plan.Draft) is not { } stop) return written;

        // Publishing uses the same stop path, without waiting under this gate or asking a runtime-side signer to settle a run.
        RunStopResponse published = runDispatch.RunStop(stop.Run, stop.Request, waitForObservation: false);
        if (!published.Ok)
            return written with { Problem = new("reconcile-required", "The signed request was recorded, but its stop could not be confirmed. " + published.Message, []) };
        if (published.Stop?.Reason != stop.Request.Reason)
            return written with { Problem = new("reconcile-required", "Another request already holds the run's stop. Inspect the run's current stop.", []) };
        return written;
    }

    private static RecordPrepareResponse Unprepared(string code, string message) => new(false, Problem: new Problem(code, message, []));

    private sealed record PreparedRecord(string Device, RecordDraft Draft, string Hash, DateTimeOffset ExpiresAt);
}
