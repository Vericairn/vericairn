// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

internal static class PolicyCutFixture
{
    internal static RecordWritten Approve(TestEstate estate, EstateService api, JsonObject definition, JsonObject decision,
        string? at = null, WritePresenceSigner? desktop = null)
    {
        Assert.Equal(PolicyRequirements.DefinitionHash(PolicyFixture.Element(definition)),
            api.Session.Objects.Put(CanonicalJson.SerializeUtf8(PolicyFixture.Element(definition))));
        using WritePresenceSigner? enrolled = desktop is null ? Desktop(estate, api) : null;
        WritePresenceSigner presence = desktop ?? enrolled!;
        Func<string, string, bool>? previous = api.RenderedCutReview;
        api.RenderedCutReview = (device, rendering) =>
        {
            Assert.Equal(presence.Device, device);
            Assert.Contains(definition["key"]!.GetValue<string>(), rendering, StringComparison.Ordinal);
            return true;
        };
        try
        {
            return RunEstate.Ok(api.NewRecord(new("decision", estate.OperatorId, PolicyFixture.Element(decision), At: at)));
        }
        finally
        {
            api.RenderedCutReview = previous;
        }
    }

    internal static WritePresenceSigner Desktop(TestEstate estate, EstateService api)
    {
        DateTimeOffset clock = estate.Clock;
        estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(-3));
        try { return new WritePresenceSigner(estate, api, "desktop", charterPresence: null); }
        finally { estate.SetClock(clock); }
    }

    internal static JsonObject Decision(PolicyFixture fixture, JsonObject definition)
    {
        JsonObject decision = fixture.DecisionBody();
        decision["policies"] = new JsonArray(new JsonObject
        {
            ["key"] = "definition", ["action"] = "declare", ["policy"] = definition["key"]!.GetValue<string>(),
            ["change"] = "Approve this exact body.", ["definitionHash"] = PolicyRequirements.DefinitionHash(PolicyFixture.Element(definition)),
        });
        return decision;
    }
}
