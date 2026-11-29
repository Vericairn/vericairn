// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class DeviceSigningTests
{
    [Fact]
    public void TheDeviceRequestCanUseLiveGoalControlsButCannotRecordAReviewedPause()
    {
        using var estate = new TestEstate(3);
        string person = estate.OperatorId;
        RecordEnvelope goal = estate.Add("goal", person,
            $$"""{"title":"Control a goal","objective":"Review progress","completion":[{"evidence":"review","check":"Inspect"}],"constraints":[],"kind":"finite","sponsor":"{{person}}","budget":{"wallMinutes":60,"attemptsPerStep":2},"plan":{"policy":"proposed-by-planner","approval":"sponsor-approves"},"inputs":[]}""");
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string requester = PairSigningDevice(estate, service, authority, evidence, key, "none");
        using var scope = service.ForDeviceRequest(requester, EncodedKey(key), "local-network");
        var action = new GoalActionRequest(person, "Control the goal.");
        Assert.True(service.GoalActivate(goal.Id, action).Ok);

        string pin = Assert.IsType<string>(service.Goal(goal.Id)?.ActiveStatusHash);
        AssertPresenceRefusal(service.GoalPause(goal.Id, action with { ExpectedActiveStatusHash = pin }).Problem, authority.Device);
        WriteOutcome paused = service.GoalPause(goal.Id, action);
        Assert.True(paused.Ok, paused.Problem?.Message);
        Assert.True(service.GoalResume(goal.Id, action).Ok);
        Assert.True(service.GoalStop(goal.Id, action).Ok);
    }
}
