// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>A flow whose decision step is waiting on its human approver.</summary>
public sealed class GoalDecisionPresenceFixture : IDisposable
{
    private readonly FlowFixture flow = new(flow: FlowFixture.Gate(),
        rolesOf: fixture => new JsonArray(FlowFixture.Role("writer", fixture.Estate.BuilderId), FlowFixture.Role("approver", fixture.Estate.OperatorId)),
        subject: fixture => new JsonObject { ["recording"] = new JsonObject { ["type"] = "work-order", ["id"] = fixture.Work.Id } });

    public GoalDecisionPresenceFixture(bool withOpenAttempt = false)
    {
        Evidence = flow.Result(flow.Assign("draft", flow.Estate.BuilderId), outputs: [("lyrics", FlowFixture.Hash('b'), null)]);
        RecordEnvelope assignment = flow.Assign("gate", flow.Estate.OperatorId);
        if (withOpenAttempt)
        {
            Attempt = flow.Add("attempt", new JsonObject
            {
                ["startedAt"] = RecordParser.FormatTimestamp(flow.Estate.Clock), ["workspace"] = "the run's decision",
                ["note"] = "Consider the paths.",
            }, subject: assignment.Reference);
        }
        Api = EstateService.Open(flow.Estate.Root);
        Api.KeyStores = [flow.Policies.OperatorSigner.Store];
    }

    public TestEstate Estate => flow.Estate;
    public RecordEnvelope Goal => flow.Goal;
    public RecordEnvelope Evidence { get; }
    public RecordEnvelope? Attempt { get; }
    public EstateService Api { get; }

    public void Dispose()
    {
        Api.Dispose();
        flow.Dispose();
    }
}
