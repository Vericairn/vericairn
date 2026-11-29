// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class OpenPairedEstateTests(HeadlessFixture fixture)
{
    [Fact]
    public async Task OpensThroughTheKeptPairingAndUsesItsAdmittedPrincipal()
    {
        TestPrerequisites.RequireLocalIpc();
        TestPrerequisites.RequireLoopback();
        TestPrerequisites.RequireTlsCertificates();
        CancellationToken stop = TestContext.Current.CancellationToken;
        using var estate = new TestEstate(recordFormat: 2);
        string home = Seed.Temp("wb-paired-runtime");
        var keys = new FileKeyStore(home);
        await using DaemonHost daemon = await DaemonHost.StartAsync(estate.Root,
            options: new DaemonOptions { LocalNetwork = new IPEndPoint(IPAddress.Loopback, 0), IdentityStore = keys },
            cancellationToken: stop);
        using var admin = new VericairnClient(daemon.Endpoint);
        WriteOutcome device = admin.DeviceCreate(new DeviceCreateRequest(estate.OperatorId, "Operator fixture", "file"));
        Assert.True(device.Ok, device.Problem?.Message);
        WriteOutcome admitted = admin.DeviceAdmit(new AdmitRequest(device.Written!.Id, estate.OperatorId, "First fixture authority."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        (PairingIssued? code, Problem? problem) = admin.IssuePairing(new PairingIssueRequest(estate.BuilderId, estate.OperatorId));
        Assert.True(code is not null, problem?.Message);
        var store = new RuntimeConnections(home, keys);
        RuntimeConnection target = await store.AddAsync(code.Address, code.Code, new PairingOptions("Workbench fixture"), stop);

        var manager = new FakeRuntimeManager();
        using var shell = new ShellViewModel(_ => throw new InvalidOperationException("Do not open a local runtime."), manager,
            new Preferences(Seed.Temp("wb-open-paired-preferences")), new ReleaseUpdates(new RecordedReleaseSource(null)), store);
        await fixture.UiAsync(() => shell.OpenPairedEstateAsync(target.Id, stop));

        Assert.True(shell.HasEstate, shell.Status);
        Assert.Equal("Test Estate", shell.EstateName);
        Assert.Equal(estate.BuilderId, shell.ActingPrincipalId);
        Assert.Equal("current · direct", shell.RuntimeLabel);
        Assert.False(shell.CanManageRuntime);
        Assert.Empty(manager.Calls);
    }
}
