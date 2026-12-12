// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;

namespace Vericairn.Runtime.Tests;

public class FlowReviewTakeoverJourneyTests
{
    [Fact]
    [Trait("Journey", "J87")]
    public void ACommunitySponsorHandsALapsedReviewToAnAgentNamedByTheRoster()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        string sponsor = run.Estate.OperatorId;
        string replacement = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("principal", sponsor, RunEstate.Json("""
            {"kind":"agent","name":"Replacement Reviewer","roles":["reviewer"],"agent":{"vendor":"Anthropic","product":"Claude Code"}}
            """)))).Id;
        string device = RunEstate.Ok(run.Service.DeviceCreate(new DeviceCreateRequest(replacement, "Reviewer's fixture device", "file"))).Id;
        RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(device, sponsor, "The replacement signs its review.")));
        LapsedReview review = RunEstate.WithFixtureKeysOffWorker(() => LapseReview(run, replacement), run.OperatorDevice);

        TakeoverResponse taken = run.Service.WorkTakeover(new TakeoverRequest(review.Held.Id, sponsor, replacement) { Basis = review.Ask });
        AssertHandover(run, review, replacement, taken);

        string displaced = run.Estate.BuilderId;
        Assert.True(run.Service.PresenceHeartbeat(review.Lease.Lease).Ok);
        WriteOutcome late = run.Service.Result(new ResultRequest(review.Attempt, displaced, PolicyFixture.Element(PolicyFixture.ResultBody())));
        Assert.False(late.Ok);
        Assert.Contains("no longer holds its step", late.Problem!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Estate.Load().OfType("result"), result => result.Subject?.Id == review.Attempt);

        RunEstate.Ok(run.Service.Attempt(new AttemptRequest(taken.Assignment!.Id, replacement, "Review workspace", "Read the lyrics.")));
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("review", replacement,
            RunEstate.Json("""{"independence":"independent-agent","outcome":"pass","summary":"Read the exact lyrics.","findings":[]}"""),
            $"result:{review.Subject.Id}:{review.Subject.Hash}")));
        Assert.Equal("master", run.Service.GoalNext(review.Goal)!.Json.GetProperty("next").GetString());
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Journey", "J87")]
    public void ACommunitySponsorMayHandALapsedReviewToARosterNamedPersonOnly(bool directAssignment)
    {
        using var run = new RunEstate(recordFormat: 3);
        string sponsor = run.Estate.OperatorId;
        string replacement = Person(run, "Replacement Reviewer");
        string outsider = Person(run, "Other Writer");
        LapsedReview review = LapseReview(run, replacement, outsider);
        int assignments = run.Service.Records("assignment").Count;

        // The other writer is in the writing role and eligible to review independently, but the reviewer roster leaves them out.
        bool ok;
        string? message;
        if (directAssignment)
        {
            JsonObject body = JsonNode.Parse(review.Held.Body.GetRawText())!.AsObject();
            body.Remove("routedWith");
            body["contributor"] = outsider;
            body["basis"] = review.Ask;
            body["brief"]!["sources"]!.AsArray().Add(PolicyFixture.Ref(review.Held));
            RecordReference order = review.Held.Subject!;
            WriteOutcome refused = run.Service.NewRecord(new NewRecordRequest("assignment", sponsor, JsonSerializer.SerializeToElement(body),
                $"work-order:{order.Id}:{order.Hash}"));
            ok = refused.Ok;
            message = refused.Problem?.Message;
        }
        else
        {
            TakeoverResponse refused = run.Service.WorkTakeover(new TakeoverRequest(review.Held.Id, sponsor, outsider) { Basis = review.Ask });
            ok = refused.Ok;
            message = refused.Message;
        }

        Assert.False(ok, message);
        Assert.Contains("roster", message, StringComparison.Ordinal);
        Assert.Contains("reviewer", message, StringComparison.Ordinal);
        Assert.Equal(assignments, run.Service.Records("assignment").Count);
        AssertHolder(run, review.Goal, review.Held.Id, run.Estate.BuilderId);
        Assert.Null(run.Row(review.Run).Stop);

        TakeoverResponse taken = run.Service.WorkTakeover(new TakeoverRequest(review.Held.Id, sponsor, replacement) { Basis = review.Ask });
        AssertHandover(run, review, replacement, taken);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    [Fact]
    [Trait("Journey", "J87")]
    public void AReviewCanBeHandedOverWhileAnotherReviewerHoldsADifferentItemOfTheSameStep()
    {
        using var run = new RunEstate(recordFormat: 3);
        string sponsor = run.Estate.OperatorId;
        string replacement = Person(run, "Replacement Reviewer");
        string listener = Person(run, "Listener");
        LapsedReview review = LapseReview(run, replacement, listener: listener);

        GoalStepResponse other = run.Service.GoalStep(review.Goal, new GoalStepRequest(sponsor, run.Resource));
        Assert.True(other.Ok, other.Message);
        Assert.Equal(("ask", "draft review", listener), (other.Outcome, other.Step, other.Principal));
        AssertHolder(run, review.Goal, other.Assignment!.Id, listener, "listener");

        TakeoverResponse taken = run.Service.WorkTakeover(new TakeoverRequest(review.Held.Id, sponsor, replacement) { Basis = review.Ask });
        AssertHandover(run, review, replacement, taken);
        AssertHolder(run, review.Goal, other.Assignment.Id, listener, "listener");
        EstateModel model = run.Estate.Load();
        Assert.Equal(review.Held.Id, Routing.TakesOverFrom(model, model.ById[taken.Assignment!.Id])?.Id);
        Assert.Equal(0, run.Service.Check().Errors);
    }

    private static string Person(RunEstate run, string name) =>
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("principal", run.Estate.OperatorId, RunEstate.Json($$"""
            {"kind":"human","name":"{{name}}","roles":["operator"]}
            """)))).Id;

    private static LapsedReview LapseReview(RunEstate run, string replacement, string? otherWriter = null, string? listener = null)
    {
        string sponsor = run.Estate.OperatorId;
        string reviewer = run.Estate.BuilderId;
        RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("roster", sponsor, RunEstate.Json($$"""
            {"roles":[{"role":"reviewer","principals":["{{reviewer}}","{{replacement}}"]}],
             "limits":{"watch":{"reassignAfterSeconds":120} } }
            """))));
        JsonObject flow = FlowFixture.Song();
        if (listener is not null)
        {
            JsonObject notes = FlowFixture.FileItem("notes", "text/markdown");
            notes["review"] = new JsonObject { ["independence"] = "independent", ["role"] = "listener" };
            flow["steps"]![0]!["outputs"]!.AsArray().Add(notes);
        }

        string goal = FlowStepRoutingTests.Run(run, flow, change: body =>
        {
            body["plan"]!["flow"]!["options"] = new JsonObject { ["review"] = "independent", ["step.review-lyrics"] = "off" };
            body["roles"]![0] = otherWriter is null ? FlowFixture.Role("writer", sponsor) : FlowFixture.Role("writer", sponsor, otherWriter);
            if (listener is not null)
            {
                body["roles"]![2] = FlowFixture.Role("listener", listener);
            }

            body["roles"]!.AsArray().RemoveAt(1);
        });
        var clock = new SteppedClock(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        run.Service.EnableEvents(Path.Combine(run.Scratch, "live"), clock);

        GoalStepResponse writing = run.Service.GoalStep(goal, new GoalStepRequest(sponsor, run.Resource));
        Assert.Equal(("ask", "draft"), (writing.Outcome, writing.Step));
        RecordWritten lyrics = listener is null
            ? FlowStepRoutingTests.Done(run, writing.Assignment!.Id, ("lyrics", FlowFixture.Hash('a'), "text/markdown"), by: sponsor)
            : CompleteDraftWithNotes(run, writing.Assignment!.Id);
        string report = run.Report("reviewing");
        var command = new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("ack-stop", report) };
        GoalStepResponse reviewing = run.Service.GoalStep(goal, new GoalStepRequest(sponsor, run.Resource, command, WallMinutes: 30));
        Assert.True(reviewing.Ok, reviewing.Message);
        Assert.Equal(("run", "draft review", reviewer), (reviewing.Outcome, reviewing.Step, reviewing.Principal));
        RecordEnvelope held = run.Estate.Load().ById[reviewing.Assignment!.Id];
        string running = reviewing.Run!.Run;
        run.WaitUntil(() => run.Row(running).Observed && File.Exists(report));

        PresenceLease lease = run.Service.PresenceRegister(new PresenceRegisterRequest(reviewer, "the reviewer's session")).Lease!;
        RecordWritten attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(held.Id, reviewer, "Review workspace", "Read the lyrics.")));
        run.Service.SweepPresence();
        Assert.Contains(held.Id, Assert.Single(run.Service.Presence().Sessions).Holds);

        clock.Advance(TimeSpan.FromSeconds(91));
        run.Service.SweepPresence();
        Assert.Equal("lapsed", Assert.Single(run.Service.Presence().Sessions).State);
        AttentionNotice attention = Assert.Single(run.Service.AttentionGet(sponsor).Items, item => item.Kind == "incident" && item.SubjectId == held.Id);
        Assert.Contains("A local observation of this runtime", attention.Why, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Estate.Load().OfType("ask"), ask => ask.Subject?.Id == held.Id);

        clock.Advance(TimeSpan.FromSeconds(119));
        run.Service.SweepPresence();
        RecordEnvelope lapse = Assert.Single(run.Estate.Load().OfType("ask"), ask => ask.Subject?.Id == held.Id);
        Assert.Equal(sponsor, EstateModel.BodyString(lapse, "to"));
        Assert.Contains("Hand the step to another principal the roster names for its role", EstateModel.BodyString(lapse, "recommendation"), StringComparison.Ordinal);
        return new LapsedReview(goal, lyrics, held, running, lease, attempt.Id, lapse.Id);
    }

    private static RecordWritten CompleteDraftWithNotes(RunEstate run, string assignment)
    {
        string writer = run.Estate.OperatorId;
        RecordWritten attempt = RunEstate.Ok(run.Service.Attempt(new AttemptRequest(assignment, writer, "Song repository", "Write the lyrics and notes.")));
        return RunEstate.Ok(run.Service.Result(new ResultRequest(attempt.Id, writer, RunEstate.Json($$"""
            {"outcome":"completed","summary":"Wrote the lyrics and notes.","outputs":[
              {"name":"lyrics","hash":"{{FlowFixture.Hash('a')}}","mediaType":"text/markdown"},
              {"name":"notes","hash":"{{FlowFixture.Hash('b')}}","mediaType":"text/markdown"}
             ],"evidence":[],"checks":[],"limitations":[],"unresolvedEffects":[],"nextStep":"Hand the lyrics and notes on."}
            """))));
    }

    private static void AssertHandover(RunEstate run, LapsedReview review, string contributor, TakeoverResponse response)
    {
        Assert.True(response.Ok, response.Message + "\n" + string.Join("\n", response.Problem?.Findings.Select(f => f.Message) ?? []));
        RecordEnvelope assignment = run.Estate.Load().ById[response.Assignment!.Id];
        Assert.Equal((contributor, review.Ask), (EstateModel.BodyString(assignment, "contributor"), EstateModel.BodyString(assignment, "basis")));
        Assert.Equal(review.Held.Body.GetProperty("step").GetRawText(), assignment.Body.GetProperty("step").GetRawText());

        RunStopResponse stop = Assert.Single(response.Stops!);
        Assert.Equal(review.Run, stop.Run);
        Assert.True(stop.Ok, stop.Message);
        RunStop observed = run.Settled(review.Run).Stop!;
        Assert.Equal(run.Estate.OperatorId, observed.RequestedBy);
        Assert.NotNull(observed.ContainedAt);
        AssertHolder(run, review.Goal, assignment.Id, contributor);
    }

    private static void AssertHolder(RunEstate run, string goal, string assignment, string contributor, string role = "reviewer")
    {
        JsonElement review = Assert.Single(run.Service.GoalNext(goal)!.Json.GetProperty("steps").EnumerateArray(), step =>
            step.GetProperty("key").GetString() == "draft" && step.GetProperty("review").ValueKind == JsonValueKind.Object
            && step.GetProperty("review").GetProperty("role").GetString() == role);
        Assert.Equal((assignment, contributor), (review.GetProperty("assignment").GetProperty("id").GetString(), review.GetProperty("route").GetProperty("principal").GetString()));
    }

    private sealed record LapsedReview(string Goal, RecordWritten Subject, RecordEnvelope Held, string Run, PresenceLease Lease, string Attempt, string Ask);
}
