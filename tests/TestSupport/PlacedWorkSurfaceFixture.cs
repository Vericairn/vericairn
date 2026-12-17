// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.TestSupport;

/// <summary>A song release with two work orders placed in its recording's carrier.</summary>
internal sealed class PlacedWorkSurfaceFixture : IDisposable
{
    private const string Version = "1.0.0";

    public PlacedWorkSurfaceFixture()
    {
        JsonNode Predicate(string state, int? maximum)
        {
            var predicate = new JsonObject
            {
                ["type"] = "work-order", ["fields"] = new JsonObject { ["placement.carrier"] = "{subject.recording}" }, ["state"] = state,
            };
            if (maximum is int max) predicate["max"] = max;
            return predicate;
        }

        JsonObject flow = FlowFixture.Timed(null);
        flow["steps"] = new JsonArray(FlowFixture.Step("placed-work", "operation", "writer",
            done: new JsonArray(Predicate("accepted", null), Predicate("planned", 0))));
        Run = new FlowFixture(flow);
        RecordEnvelope product = Run.Add("product", JsonNode.Parse("""
            {"name":"Example Music","slug":"music","summary":"A recording.","editions":[{"name":"Album","slug":"album","summary":"The album."}],"surfaces":[{"name":"Audio","slug":"audio","summary":"Recorded audio."}]}
            """)!.AsObject());
        JsonObject carrier = PolicyFixture.Body(Run.Work);
        carrier["releasePlan"] = new JsonObject { ["product"] = product.Id, ["version"] = Version };
        Run.Add("work-order", carrier, supersedes: Run.Work.Id);
        Second = Place("ART-2", "Draw the cover");
        First = Place("SONG-2", "Mix the song");

        RecordEnvelope Place(string key, string title) => Run.Add("work-order", new JsonObject
        {
            ["key"] = key, ["title"] = title, ["kind"] = "ordinary", ["intent"] = title,
            ["scope"] = new JsonArray("the song"), ["exitQuestion"] = "Is it ready?", ["inputs"] = new JsonArray(), ["deliverables"] = new JsonArray(title),
            ["placement"] = new JsonObject { ["kind"] = "release", ["carrier"] = Run.Work.Id, ["product"] = product.Id, ["version"] = Version },
        });
    }

    public FlowFixture Run { get; }

    public RecordEnvelope First { get; }

    public RecordEnvelope Second { get; }

    public void Accept(RecordEnvelope order) =>
        Run.Add("acceptance", new JsonObject { ["statement"] = "Accepted the exact work order.", ["basis"] = new JsonArray(), ["self"] = true }, subject: order.Reference);

    public void Dispose() => Run.Dispose();
}
