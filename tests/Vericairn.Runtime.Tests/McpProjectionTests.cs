// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpProjectionTests
{
    [Fact]
    public void AProjectedBriefAndItsExposureEdgesCarryOnlyTheDeclaredMeasure()
    {
        const string privateText = "blue-sand producer explanation";
        var output = new JsonObject { ["name"] = "measurement", ["kind"] = "record", ["recordType"] = "observation", ["required"] = true };
        var predicate = new JsonObject { ["type"] = "observation", ["fields"] = new JsonObject { ["kind"] = "repository" } };
        JsonObject flow = FlowFixture.Timed(null, prepareOutputs: new JsonArray(output), prepareDone: new JsonArray(predicate));
        JsonObject input = FlowFixture.Input("counts", "prepare", "measurement");
        input["projection"] = "measure";
        input["measures"] = new JsonArray(new JsonObject { ["field"] = "passed", ["min"] = 0, ["max"] = 10 });
        flow["steps"]![1] = FlowFixture.Step("timed", "work", "writer", inputs: new JsonArray(input));
        using var fixture = new FlowFixture(flow, rolesOf: run => new JsonArray(FlowFixture.Role("writer", run.Estate.OperatorId)));
        RecordEnvelope measured = fixture.Add("observation", new JsonObject
        {
            ["kind"] = "repository", ["asOf"] = RecordParser.FormatTimestamp(fixture.Estate.Clock), ["summary"] = privateText,
            ["facts"] = new JsonObject { ["passed"] = 3, ["reason"] = privateText },
            ["limitations"] = new JsonArray(privateText),
        }, builder: true, subject: fixture.Estate.Estate.Reference);
        using EstateService service = EstateService.Open(fixture.Estate.Root);
        GoalStepResponse routed = service.GoalStep(fixture.Goal.Id, new(fixture.Estate.OperatorId));
        Assert.True(routed.Ok, routed.Message);
        EstateModel model = fixture.Estate.Load();
        RecordEnvelope assignment = model.ById[routed.Assignment!.Id];
        BriefResponse brief = Assert.IsType<BriefResponse>(service.BriefContext("SONG-1", assignment: assignment.Id));

        Assert.Null(brief.Problem);
        JsonElement projection = brief.Json.GetProperty("projections").GetProperty("counts");
        Assert.Equal(3, projection.GetProperty("values").GetProperty("passed").GetInt32());
        Assert.Equal(measured.ComputedHash, projection.GetProperty("contentHash").GetString());
        Assert.DoesNotContain(privateText, brief.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(measured.Id, brief.Json.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(assignment.Body.GetProperty("step").GetProperty("inputs").EnumerateArray(),
            item => item.GetProperty("projection").GetString() == "measure" && !item.TryGetProperty("id", out _));

        var exposure = new RunExposure();
        exposure.FromRecords(model, new ExposureOrigins(model, _ => null), false, false,
            assignment, model.ById[fixture.Work.Id], model.ById[fixture.Goal.Id], brief.Json);
        Assert.False(exposure.Reads);
    }
}
