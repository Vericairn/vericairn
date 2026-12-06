// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

internal sealed partial class FakeConnections
{
    public Action? BeforeInterventionSignature { get; set; }
    public Action<RemoteInterventionReceipt>? BeforeSavingIntervention { get; set; }
    public Func<Func<WriteOutcome>, WriteOutcome>? DispatchSignedIntervention { get; set; }

    private WriteOutcome WriteSignedIntervention(RuntimeConnection connection, NewRecordRequest request,
        Func<RecordPrepared, bool> review, Func<RecordPrepared, bool> beforeSend)
    {
        BeforeApiCall?.Invoke(nameof(IEstateApi.PrepareRecordAsync));
        RecordPrepareResponse result;
        using (service.ForDeviceRequest(connection.Device, connection.DevicePublicKey))
            result = service.PrepareRecord(request with { SigningDevice = connection.PresenceDevice });
        if (result.Prepared is not { } prepared)
            return WriteOutcome.Fail(result.Problem ?? new("refused", "The runtime prepared no intervention.", []));
        if (!review(prepared))
            return WriteOutcome.Fail(new("declined", "The review declined the prepared intervention.", []));
        BeforeInterventionSignature?.Invoke();
        var signature = new StoreSigner(PresenceSigner ?? PresenceKeys, connection.PresenceDevice!).Sign(RecordSigning.Digest(prepared.Hash));
        if (!beforeSend(prepared))
            return WriteOutcome.Fail(new("declined", "The signature was discarded.", []));
        BeforeApiCall?.Invoke(nameof(IEstateApi.NewSignedRecordAsync));
        WriteOutcome written = DispatchSignedIntervention?.Invoke(Submit) ?? Submit();
        if (LoseRunStopResponse && request.Type == "run-stop-request") throw new HttpRequestException("The signed response was lost.");
        return written;

        WriteOutcome Submit()
        {
            using (service.ForDeviceRequest(connection.Device, connection.DevicePublicKey))
                return service.NewSignedRecord(new(prepared.Plan, signature.Signature) { Device = connection.PresenceDevice });
        }
    }
}
