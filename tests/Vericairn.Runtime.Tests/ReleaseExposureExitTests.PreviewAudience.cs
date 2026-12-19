// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public void LocalExactReleasePreviewRequiresTheAddressedOperatorsDevice()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        RecordEnvelope request = fixture.RequestFor(stop);
        string pairedBuilder = RunEstate.Ok(fixture.Service.DeviceCreate(new(fixture.Run.Estate.BuilderId,
            "Paired builder", "file", ["local-network"]))).Id;
        RunEstate.Ok(fixture.Service.DeviceAdmit(new(pairedBuilder, fixture.Operator, "The builder can read on the local network.")));
        int records = fixture.Service.Session.Read().Records.Count;
        ReleaseObserveRequest preview = fixture.Observe with { PreviewRecovery = true };

        ReleaseResponse unsigned;
        ReleaseResponse authorized;
        using (fixture.Service.ForLocalSocketRequest())
        {
            unsigned = fixture.Service.ReleaseObserve(preview);
            var operatorDevice = fixture.Service.Standing(fixture.Run.OperatorDevice)!;
            using (fixture.Service.ForDeviceRequest(operatorDevice.Identity, operatorDevice.PublicKey))
                authorized = fixture.Service.ReleaseObserve(preview);
        }

        ReleaseResponse other;
        var otherDevice = fixture.Service.Standing(pairedBuilder)!;
        using (fixture.Service.ForDeviceRequest(otherDevice.Identity, otherDevice.PublicKey, "local-network"))
            other = fixture.Service.ReleaseObserve(preview);

        Assert.True(authorized.Ok, authorized.Message);
        ReleaseRecovery opened = Assert.IsType<ReleaseRecovery>(authorized.Recovery);
        Assert.Equal(request.Id, opened.Request);
        Assert.Equal(request.ComputedHash, opened.RequestHash);
        Assert.Contains(stop.ComputedHash, opened.Rendering!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Null(other.Recovery?.Rendering);
        Assert.Equal("denied", unsigned.Problem?.Code);
        Assert.Equal(stop.Id, unsigned.Recovery?.StopOperation);
        Assert.Null(unsigned.Recovery?.Rendering);
        Assert.Equal(records, fixture.Service.Session.Read().Records.Count);
        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.Equal(0, fixture.Provider.DraftReads);
        Assert.Equal(0, fixture.Provider.RecoveryReads);
    }
}
