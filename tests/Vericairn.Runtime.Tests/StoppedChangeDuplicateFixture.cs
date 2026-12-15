// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>A checked push exposed by its signer with an operator request for the exact stop.</summary>
public sealed class StoppedChangeFixture : IDisposable
{
    private readonly ChangesFlowTests.Fixture fixture = new(renderAndHold: true);

    public StoppedChangeFixture(bool localDestination = false, int extraPayloadBytes = 0)
    {
        if (localDestination) fixture.Provider.Remote = Path.Combine(fixture.Estate.Root, "receiver.git");
        if (extraPayloadBytes > 0) fixture.Adapter.Outgoing += new string('x', extraPayloadBytes);
        fixture.Grant();
        Push = fixture.Push with { By = fixture.Estate.BuilderId };
        ChangeResponse stopped = Service.ChangesPush(Push);
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        var model = Service.Session.Load();
        Operation = model.ById[stopped.Operation!.Id];
        Request = Assert.Single(model.Current("operator-request"), item => item.Subject == Operation.Reference);
        Resume = new(Operation.Id, fixture.Estate.OperatorId) { Resume = true };
    }

    public EstateService Service => fixture.Service;
    public ChangesPushRequest Push { get; }
    public RecordEnvelope Operation { get; }
    public RecordEnvelope Request { get; }
    public ChangesObserveRequest Resume { get; }
    public int Pushes => fixture.Adapter.Pushes;

    public WritePresenceSigner DesktopSigner() => new(fixture.Estate, Service, "desktop", charterPresence: null);

    internal void AddEarlierRequests()
    {
        fixture.Estate.SetClock(Request.AtTime.AddMinutes(-1));
        string by = fixture.Estate.OperatorId;
        RecordEnvelope work = fixture.Estate.Add("work-order", by, HandoffTests.Order);
        for (int index = 1; index <= 3; index++)
        {
            string note = "Open the work order.";
            string hash = Vericairn.Records.Hashing.ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(note));
            fixture.Estate.Add("operator-request", fixture.Estate.BuilderId, $$"""
                {"to":"{{by}}","askedBy":"{{fixture.Estate.BuilderId}}","kind":"action","action":"Read item {{index}}.",
                 "recommendation":"Read the work order.","why":"Check the scope.","destination":"The test work order.","consequence":"The work waits.",
                 "content":[{"kind":"text","text":"{{note}}","hash":"{{hash}}"}]}
                """, work.Reference);
        }
    }

    internal void AddLegacyReadingRun()
    {
        string by = fixture.Estate.OperatorId;
        fixture.Estate.SetClock(Request.AtTime.AddSeconds(-5));
        RecordEnvelope order = fixture.Estate.Add("work-order", by, HandoffTests.Order);
        RecordEnvelope assignment = fixture.Estate.Add("assignment", by,
            $$$"""{"contributor":"{{{fixture.Estate.BuilderId}}}","brief":{{{RunEstate.Brief.Replace("path:widget/", "the work order", StringComparison.Ordinal)}}}}""",
            order.Reference);
        WriteOutcome opened = Service.NewRecord(new("operation", by, RunEstate.Json($$"""
            {"action":"agent-run","provider":"fixture","identity":"agent-run:reading-test","intent":"Record an open reading run.",
             "status":"not-started","evidence":[],"cap":{"wallMinutes":1},
             "target":{"assignment":"{{assignment.Id}}","principal":"{{fixture.Estate.BuilderId}}","workspace":"Fixture workspace"}
            }
            """), $"assignment:{assignment.Id}:{assignment.ComputedHash}"));
        Assert.True(opened.Ok, opened.Problem?.Message + " " + string.Join(" ", opened.Problem?.Findings.Select(finding => finding.Message) ?? []));
    }

    public void LoseReviewMaterial(bool corrupt)
    {
        string hash = Operation.Body.GetProperty("target").GetProperty("pushPayloadHash").GetString()!;
        string path = Path.Combine(Service.Session.Home, "estates", fixture.Estate.Estate.Id, "change-push-payloads", hash["sha256:".Length..]);
        Assert.True(File.Exists(path));
        if (corrupt) File.WriteAllText(path, "These are not the exact review bytes.");
        else File.Delete(path);
    }

    internal RecordEnvelope ImportDuplicateRequest()
    {
        fixture.Estate.SetClock(Request.AtTime);
        return fixture.Estate.Add("operator-request", Request.By, Request.Body.GetRawText(), Operation.Reference);
    }

    public void Dispose() => fixture.Dispose();
}

/// <summary>Imports a duplicate after the runtime's own request.</summary>
public sealed class StoppedChangeDuplicateFixture : IDisposable
{
    private readonly StoppedChangeFixture fixture = new();

    public StoppedChangeDuplicateFixture() => Duplicate = fixture.ImportDuplicateRequest();

    public EstateService Service => fixture.Service;
    public RecordEnvelope Duplicate { get; }
    public ChangesObserveRequest Resume => fixture.Resume;
    public int Pushes => fixture.Pushes;

    public void Dispose() => fixture.Dispose();
}
