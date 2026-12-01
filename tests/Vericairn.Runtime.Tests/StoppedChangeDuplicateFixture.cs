// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>A real checked push exposed by its signer, with a duplicate request imported after the runtime's own request.</summary>
public sealed class StoppedChangeDuplicateFixture : IDisposable
{
    private readonly ChangesFlowTests.Fixture fixture = new();

    public StoppedChangeDuplicateFixture()
    {
        fixture.Grant();
        ChangeResponse stopped = Service.ChangesPush(fixture.Push with { By = fixture.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        var model = Service.Session.Load();
        RecordEnvelope operation = model.ById[stopped.Operation!.Id];
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), item => item.Subject == operation.Reference);
        fixture.Estate.SetClock(request.AtTime);
        Duplicate = fixture.Estate.Add("operator-request", request.By, request.Body.GetRawText(), operation.Reference);
        Resume = new(operation.Id, fixture.Estate.OperatorId) { Resume = true };
    }

    public EstateService Service => fixture.Service;
    public RecordEnvelope Duplicate { get; }
    public ChangesObserveRequest Resume { get; }
    public int Pushes => fixture.Adapter.Pushes;

    public void Dispose() => fixture.Dispose();
}
