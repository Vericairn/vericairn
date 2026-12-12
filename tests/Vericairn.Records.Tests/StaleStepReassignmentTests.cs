// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

/// <summary>
/// From 0.9.7 (FIX-207): a run's step whose input changed after use is reassigned by superseding its assignment with the new input
/// pinned, while a Reviewer's assignment names the step's earlier result. The review assignment stays valid, its review standing for the
/// result it names; the superseded assignment's attempts and results stay in the step's history and its authors; and the step reads its
/// current assignment's newest result. The sequence is 0.9.5's on December 11, 2026: the documentation set prepared again after its
/// release commit, and release-commit's manifest repinned.
/// </summary>
public class StaleStepReassignmentTests
{
    [Fact]
    public void ReleaseCommitIsReassignedWithItsManifestRepinnedWhileAReviewOfItsEarlierResultIsAssignedAndEndsInReview()
    {
        using var run = new ReleaseFlowFixture(options: new JsonObject { ["review"] = "independent" });
        run.Accept(run.First);
        run.Accept(run.Second);
        run.GuidesChecked();

        // The release manager prepares the set; the Reviewer passes its manifest and notes.
        RecordEnvelope docs = Assign(run, "docs-set");
        RecordEnvelope firstSet = Result(run, docs, ("manifest", '1', "application/json"), ("notes", '2', "text/markdown"));
        Pass(run, firstSet);
        Assert.Equal("done", run.State("docs-set"));

        // release-commit pins the set's manifest; its result is assigned to the Reviewer for its review before hand-off, and passed.
        RecordEnvelope merging = Assign(run, "release-commit", firstSet);
        RecordEnvelope firstCommit = Result(run, merging, ("frozen-index", '3', "application/json"));
        Assert.Equal("in-review", run.State("release-commit"));
        RecordEnvelope reviewing = ReviewAssignment(run, run.Reviewer, firstCommit, firstSet);
        run.AssertValid();
        RecordEnvelope passed = Pass(run, firstCommit);
        Assert.Equal("done", run.State("release-commit"));

        // The set is prepared again, from a reachable build commit, and passed again: release-commit's input changed after use.
        RecordEnvelope secondSet = Result(run, docs, ("manifest", '4', "application/json"), ("notes", '2', "text/markdown"));
        Pass(run, secondSet);
        Assert.Equal("done", run.State("docs-set"));
        FlowPosition.StepInstance stale = run.Step("release-commit");
        Assert.Equal("stale", stale.State);
        Assert.Contains(stale.Reasons, r => r.StartsWith("its input manifest changed after use: its brief pinned result " + firstSet.Id, StringComparison.Ordinal));

        // The release manager reassigns the step, superseding its assignment with the new manifest pinned. The Reviewer's assignment of
        // the earlier result stays valid: the result is of a revision in the step's assignment chain.
        RecordEnvelope repinned = Assign(run, "release-commit", secondSet, supersedes: merging.Id);
        run.AssertValid();
        EstateModel model = run.Estate.Load();
        Assert.True(model.IsCurrent(model.ById[reviewing.Id]));
        Assert.True(model.IsCurrent(model.ById[passed.Id]));
        FlowPosition.StepInstance reassigned = run.Step("release-commit");
        Assert.Equal("next", reassigned.State);
        Assert.Equal(repinned.Id, reassigned.Assignment!.Id);
        Assert.Null(reassigned.Result);
        Assert.All(reassigned.Inputs, i => Assert.Null(i.Change));

        // goal show still lists the superseded assignment's attempt and result.
        FlowPosition.AttemptState earlier = Assert.Single(reassigned.Attempts);
        Assert.Equal((merging.Id, firstCommit.Id), (earlier.Assignment.Id, earlier.Result!.Id));
        Assert.Contains($"attempt {earlier.Attempt.Id} under assignment {merging.Id}: completed (result {firstCommit.Id})", FlowPosition.RenderText(model, run.Position()), StringComparison.Ordinal);

        // The step is merged again under its current assignment, whose newest result it reads: in review, never stale. The earlier
        // review stands for the result it names, and the new index, made from the repinned manifest, awaits its own review.
        RecordEnvelope secondCommit = Result(run, repinned, ("frozen-index", '5', "application/json"));
        FlowPosition.StepInstance merged = run.Step("release-commit");
        Assert.Equal("in-review", merged.State);
        Assert.Equal(secondCommit.Id, merged.Result!.Id);
        Assert.Equal([(merging.Id, firstCommit.Id), (repinned.Id, secondCommit.Id)], merged.Attempts.Select(a => (a.Assignment.Id, a.Result!.Id)).ToArray());
        FlowPosition.ItemState index = Assert.Single(merged.Items);
        Assert.Equal("in-review", index.State);
        Assert.Contains("it awaits an independent review at its exact hash", index.Reasons);
        FlowPosition.PendingReview pending = Assert.Single(merged.Reviews);
        Assert.Equal(secondCommit.Id, pending.Subject.Id);
        Assert.Empty(pending.Assignments);
        run.AssertValid();
    }

    [Fact]
    public void ASupersededStepAssignmentsAuthorsStayAuthorsAndNeverReviewTheStepsLaterResult()
    {
        using var run = new ReleaseFlowFixture(options: new JsonObject { ["review"] = "independent" });
        run.Accept(run.First);
        run.Accept(run.Second);
        run.GuidesChecked();
        RecordEnvelope docs = Assign(run, "docs-set");
        RecordEnvelope set = Result(run, docs, ("manifest", '1', "application/json"), ("notes", '2', "text/markdown"));
        Pass(run, set);

        // Another agent carries release-commit first and records its result; the release manager then takes the step back by superseding
        // that assignment, and merges again.
        string other = run.Add("principal", JsonNode.Parse("""{"kind":"agent","name":"Second Agent","roles":["reviewer"],"agent":{"vendor":"Another","product":"Another Agent"}}""")!.AsObject()).Id;
        RecordEnvelope first = Assign(run, "release-commit", set, contributor: other);
        RecordEnvelope earlier = Result(run, first, ("frozen-index", '3', "application/json"), by: other);
        RecordEnvelope taken = Assign(run, "release-commit", set, supersedes: first.Id);
        RecordEnvelope later = Result(run, taken, ("frozen-index", '5', "application/json"));
        run.AssertValid();

        // The other agent authored the step's work under the superseded assignment: it stays an author at the record, and is refused as
        // the reviewer of the later result. The Reviewer authored none of it, and is assigned the review.
        RecordEnvelope own = ReviewAssignment(run, other, later, set);
        Assert.Contains(Errors(run, own), f => f.Code == "assignment.review" && f.Message.Contains("it authored the step's work", StringComparison.Ordinal));
        RecordEnvelope reviewing = ReviewAssignment(run, run.Reviewer, later, set);
        Assert.Empty(Errors(run, reviewing));

        // And in the position: the step reads its current assignment's result, lists both attempts and counts the other agent among the
        // authors of the review it waits on.
        FlowPosition.StepInstance merged = run.Step("release-commit");
        Assert.Equal(("in-review", later.Id), (merged.State, merged.Result!.Id));
        Assert.Equal([(first.Id, earlier.Id), (taken.Id, later.Id)], merged.Attempts.Select(a => (a.Assignment.Id, a.Result!.Id)).ToArray());
        FlowPosition.PendingReview pending = Assert.Single(merged.Reviews);
        Assert.Contains(other, pending.Authors);
        Assert.Equal(reviewing.Id, pending.Assignments[^1].Id);
    }

    [Fact]
    public void AReviewAssignmentStatedBeforeTheRevisionWhoseResultItNamesIsRefused()
    {
        // The review's subject and the authors it is judged against come from the same revisions, those recorded before it: a review
        // assignment stated earlier than the revision that carries its subject names no result of the step's work as it then stood, and
        // so never escapes that revision's authors, here the reviewer itself.
        using var run = new ReleaseFlowFixture(options: new JsonObject { ["review"] = "independent" });
        RecordEnvelope set = SetReviewed(run);
        string other = Agent(run);
        RecordEnvelope first = Assign(run, "release-commit", set);
        Result(run, first, ("frozen-index", '3', "application/json"));
        DateTimeOffset merged = run.Estate.Clock;
        run.Estate.SetClock(merged.AddSeconds(30));
        RecordEnvelope taken = Assign(run, "release-commit", set, supersedes: first.Id, contributor: other);
        RecordEnvelope later = Result(run, taken, ("frozen-index", '5', "application/json"), by: other);
        DateTimeOffset resume = run.Estate.Clock;
        run.Estate.SetClock(merged.AddSeconds(4));
        RecordEnvelope early = ReviewAssignment(run, other, later, set);
        run.Estate.SetClock(resume);
        Assert.True(GoalRules.Before(early, taken));
        Assert.Contains(Errors(run, early), f => f.Code == "assignment.review" && f.Message.EndsWith($"result {later.Id} is neither.", StringComparison.Ordinal));
    }

    [Fact]
    public void ADecisionUnderASupersededRevisionCountsForNothingAndTheCurrentRevisionsDecisionStands()
    {
        // The position reads a decision step's decisions from its current assignments only, as the record rules for a later decision do:
        // the gate's decider decides again under the revision that superseded the assignment, and that decision is the one taken.
        using var run = new FlowFixture(FlowFixture.Gate(), subject: f => new JsonObject { ["recording"] = new JsonObject { ["type"] = "work-order", ["id"] = f.Work.Id } },
            rolesOf: f => new JsonArray(FlowFixture.Role("writer", f.Estate.BuilderId), FlowFixture.Role("approver", f.Estate.OperatorId)));
        run.Result(run.Assign("draft", run.Estate.BuilderId), "completed", ("lyrics", FlowFixture.Hash('a'), null));
        RecordEnvelope first = run.Assign("gate", run.Estate.OperatorId);
        RecordEnvelope ship = run.Decide(first, ["ship"], "Ship it.");
        Assert.Equal(ship.Id, run.Step("gate").Decision!.Record!.Id);

        RecordEnvelope second = run.Add("assignment", FlowFixture.AssignmentBody("gate", run.Estate.OperatorId), subject: run.Work.Reference, supersedes: first.Id);
        RecordEnvelope drop = run.Decide(second, ["drop"], "Shelve it.");
        Assert.Empty(run.Estate.Load().Findings.Where(f => f.Severity == Severity.Error).Select(f => f.ToString()));
        FlowPosition.StepInstance gate = run.Step("gate");
        Assert.Equal(("done", "taken", drop.Id), (gate.State, gate.Decision!.State, gate.Decision.Record!.Id));
        Assert.Equal(["drop"], gate.Decision.Paths);
        Assert.Equal("off", run.Step("release").State);

        // The superseded revision's decision stays readable among the step's attempts.
        Assert.Equal([(first.Id, ship.Id), (second.Id, drop.Id)], gate.Attempts.Select(a => (a.Assignment.Id, a.Result!.Id)).ToArray());
    }

    [Fact]
    public void AReviewStepsSupersededContributorNeitherClosesItNorJudgesTheStepItReviews()
    {
        // A review step taken from one principal by superseding its assignment admits only the current contributor and the role's
        // principals: the earlier contributor's pass closes nothing, and its failure takes no failure route.
        using var run = new FlowFixture();
        RecordEnvelope lyrics = run.Result(run.Assign("draft", run.Estate.BuilderId), "completed", ("lyrics", FlowFixture.Hash('a'), "text/markdown"));
        string outsider = run.Add("principal", JsonNode.Parse("""{"kind":"agent","name":"Outside Agent","roles":["contributor"],"agent":{"vendor":"Another","product":"Another Agent"}}""")!.AsObject()).Id;
        RecordEnvelope first = run.Assign("review-lyrics", outsider);
        run.Add("assignment", FlowFixture.AssignmentBody("review-lyrics", run.Estate.OperatorId), subject: run.Work.Reference, supersedes: first.Id);

        Verdict(run, lyrics, outsider, "pass");
        FlowPosition.StepInstance review = run.Step("review-lyrics");
        Assert.NotEqual("done", review.State);
        Assert.Null(review.Review);

        Verdict(run, lyrics, outsider, "fail");
        Assert.Null(run.Step("draft").Failed);
        Assert.Empty(run.Estate.Load().Findings.Where(f => f.Severity == Severity.Error).Select(f => f.ToString()));
    }

    [Fact]
    public void APassOfASupersededRevisionsResultNeverSatisfiesTheCurrentResultsItemAtTheSameHash()
    {
        // Item versions are read from the step's current assignments: the index merged again from the repinned manifest is reviewed
        // afresh even when its bytes match the earlier result's, which the Reviewer passed.
        using var run = new ReleaseFlowFixture(options: new JsonObject { ["review"] = "independent" });
        RecordEnvelope docs = Assign(run, "docs-set");
        RecordEnvelope firstSet = Result(run, docs, ("manifest", '1', "application/json"), ("notes", '2', "text/markdown"));
        Pass(run, firstSet);
        RecordEnvelope merging = Assign(run, "release-commit", firstSet);
        Pass(run, Result(run, merging, ("frozen-index", '3', "application/json")));
        RecordEnvelope secondSet = Result(run, docs, ("manifest", '4', "application/json"), ("notes", '2', "text/markdown"));
        Pass(run, secondSet);
        Assert.Equal("stale", run.State("release-commit"));

        RecordEnvelope repinned = Assign(run, "release-commit", secondSet, supersedes: merging.Id);
        RecordEnvelope again = Result(run, repinned, ("frozen-index", '3', "application/json"));
        FlowPosition.StepInstance merged = run.Step("release-commit");
        Assert.Equal(("in-review", again.Id), (merged.State, merged.Result!.Id));
        Assert.Equal("in-review", Assert.Single(merged.Items).State);
        Assert.Equal(again.Id, Assert.Single(merged.Reviews).Subject.Id);
        run.AssertValid();
    }

    [Fact]
    public void AFailedResultUnderASupersededRevisionNeverCountsTowardConsecutiveFailures()
    {
        JsonObject flow = FlowFixture.Song();
        JsonObject notes = FlowFixture.Step("notes", "work", "writer", optional: "on");
        notes["after"] = new JsonArray();
        flow["steps"]!.AsArray().Add(notes);
        using var run = new FlowFixture(flow, run: false);
        JsonObject body = run.GoalBody(new JsonObject { ["step.review-lyrics"] = "off" });
        body["limits"] = new JsonObject { ["consecutiveFailures"] = 2 };
        RecordEnvelope goal = run.Add("goal", body);
        run.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activated for the test." }, subject: goal.Reference);

        // The draft's abandoned result is under a revision the writer's assignment superseded; the notes' blocked result is one failure.
        RecordEnvelope drafting = run.Assign("draft", run.Estate.BuilderId);
        run.Result(drafting, "abandoned");
        run.Add("assignment", FlowFixture.AssignmentBody("draft", run.Estate.BuilderId), subject: run.Work.Reference, supersedes: drafting.Id);
        run.Result(run.Assign("notes", run.Estate.BuilderId), "blocked");
        FlowPosition.Position position = FlowPosition.Derive(run.Estate.Load(), goal, run.Estate.Clock);
        Assert.Empty(position.RunAttention);
        Assert.Null(Assert.Single(position.Steps, s => s.Name == "draft").Failed);
    }

    [Fact]
    public void AReviewOfAResultUnderAPlainPredecessorOfTheStepAssignmentStaysValid()
    {
        // A step's assignment chain is every revision of its current assignment, whatever an earlier revision names, as before 0.9.7: a
        // plain assignment of the work order recorded before the run, then superseded by the step's assignment, carries the step's work.
        using var run = new FlowFixture(run: false);
        JsonObject plain = FlowFixture.AssignmentBody("draft", run.Estate.BuilderId);
        plain.Remove("step");
        RecordEnvelope before = run.Add("assignment", plain, subject: run.Work.Reference);
        RecordEnvelope lyrics = run.Result(before, "completed", ("lyrics", FlowFixture.Hash('a'), "text/markdown"));
        RecordEnvelope goal = run.Add("goal", run.GoalBody(new JsonObject { ["review"] = "independent", ["step.review-lyrics"] = "off" }));
        run.Add("goal-status", new JsonObject { ["status"] = "active", ["note"] = "Activated for the test." }, subject: goal.Reference);
        RecordEnvelope taken = run.Add("assignment", FlowFixture.AssignmentBody("draft", run.Estate.BuilderId), subject: run.Work.Reference, supersedes: before.Id);

        RecordEnvelope reviewing = run.Add("assignment", new JsonObject
        {
            ["contributor"] = run.Estate.OperatorId,
            ["step"] = new JsonObject
            {
                ["key"] = "draft",
                ["review"] = new JsonObject { ["items"] = new JsonArray("lyrics"), ["subject"] = new JsonObject { ["type"] = lyrics.Type, ["id"] = lyrics.Id, ["hash"] = lyrics.ComputedHash } },
            },
            ["brief"] = FlowFixture.AssignmentBody("draft", run.Estate.OperatorId)["brief"]!.DeepClone(),
        }, subject: run.Work.Reference);
        EstateModel model = run.Estate.Load();
        Assert.DoesNotContain(model.Findings, f => f.Severity == Severity.Error && f.Location.StartsWith(reviewing.ExpectedPath, StringComparison.Ordinal));
        Assert.Empty(model.Findings.Where(f => f.Severity == Severity.Error).Select(f => f.ToString()));
        FlowPosition.StepInstance draft = Assert.Single(FlowPosition.Derive(model, goal, run.Estate.Clock).Steps, s => s.Name == "draft");
        Assert.Equal(taken.Id, draft.Assignment!.Id);
        Assert.Equal([before.Id], draft.Attempts.Select(a => a.Assignment.Id).ToArray());
    }

    /// <summary>The placed work accepted, the guides checked and the set prepared and passed by the Reviewer: the result that carries its manifest.</summary>
    private static RecordEnvelope SetReviewed(ReleaseFlowFixture run)
    {
        run.Accept(run.First);
        run.Accept(run.Second);
        run.GuidesChecked();
        RecordEnvelope set = Result(run, Assign(run, "docs-set"), ("manifest", '1', "application/json"), ("notes", '2', "text/markdown"));
        Pass(run, set);
        return set;
    }

    /// <summary>Another agent principal, on another harness than the builder's, named in the reviewer role.</summary>
    private static string Agent(ReleaseFlowFixture run) =>
        run.Add("principal", JsonNode.Parse("""{"kind":"agent","name":"Second Agent","roles":["reviewer"],"agent":{"vendor":"Another","product":"Another Agent"}}""")!.AsObject()).Id;

    /// <summary>An agent's review of a result with an outcome, signed as that agent.</summary>
    private static void Verdict(FlowFixture run, RecordEnvelope result, string reviewer, string outcome) =>
        run.Estate.Add("review", reviewer, new JsonObject { ["independence"] = "independent-agent", ["outcome"] = outcome, ["summary"] = "Reviewed it.", ["findings"] = new JsonArray() }.ToJsonString(), result.Reference);

    /// <summary>An assignment of a step to the builder, or another contributor, pinning the set's manifest when given, as a revision when it supersedes one.</summary>
    private static RecordEnvelope Assign(ReleaseFlowFixture run, string step, RecordEnvelope? manifest = null, string? supersedes = null, string? contributor = null)
    {
        var named = new JsonObject { ["key"] = step };
        if (manifest is not null)
        {
            named["inputs"] = new JsonArray(Pin(manifest));
        }

        return run.Add("assignment", new JsonObject { ["contributor"] = contributor ?? run.Estate.BuilderId, ["step"] = named, ["brief"] = Brief("Carry step " + step + ".") },
            subject: run.Carrier.Reference, supersedes: supersedes);
    }

    /// <summary>The Reviewer's, or another principal's, assignment of release-commit's review before hand-off of its frozen index in an exact result.</summary>
    private static RecordEnvelope ReviewAssignment(ReleaseFlowFixture run, string reviewer, RecordEnvelope result, RecordEnvelope manifest) => run.Add("assignment", new JsonObject
    {
        ["contributor"] = reviewer,
        ["step"] = new JsonObject
        {
            ["key"] = "release-commit", ["inputs"] = new JsonArray(Pin(manifest)),
            ["review"] = new JsonObject { ["items"] = new JsonArray("frozen-index"), ["subject"] = new JsonObject { ["type"] = result.Type, ["id"] = result.Id, ["hash"] = result.ComputedHash } },
        },
        ["brief"] = Brief("Review the frozen index at the release commit."),
    }, subject: run.Carrier.Reference);

    /// <summary>An attempt on an assignment and its completed result naming its outputs, by the builder or another principal.</summary>
    private static RecordEnvelope Result(ReleaseFlowFixture run, RecordEnvelope assignment, (string Name, char Hash, string MediaType) output, string? by = null) =>
        Result(run, assignment, [output], by);

    private static RecordEnvelope Result(ReleaseFlowFixture run, RecordEnvelope assignment, (string Name, char Hash, string MediaType) first, (string Name, char Hash, string MediaType) second) =>
        Result(run, assignment, [first, second], null);

    private static RecordEnvelope Result(ReleaseFlowFixture run, RecordEnvelope assignment, (string Name, char Hash, string MediaType)[] outputs, string? by)
    {
        var attempt = new JsonObject { ["startedAt"] = RecordParser.FormatTimestamp(run.Estate.Clock), ["workspace"] = "the product's repository, a work branch", ["note"] = "Carry the step." };
        RecordEnvelope started = by is null ? run.Add("attempt", attempt, builder: true, subject: assignment.Reference) : run.Estate.Add("attempt", by, attempt.ToJsonString(), assignment.Reference);
        var result = new JsonObject
        {
            ["outcome"] = "completed", ["summary"] = "Carried the step.",
            ["outputs"] = new JsonArray(outputs.Select(o => (JsonNode)new JsonObject { ["name"] = o.Name, ["hash"] = ReleaseFlowFixture.Hash(o.Hash), ["mediaType"] = o.MediaType }).ToArray()),
            ["evidence"] = new JsonArray(), ["checks"] = new JsonArray(), ["limitations"] = new JsonArray(), ["unresolvedEffects"] = new JsonArray(), ["nextStep"] = "Hand it on.",
        };
        return by is null ? run.Add("result", result, builder: true, subject: started.Reference) : run.Estate.Add("result", by, result.ToJsonString(), started.Reference);
    }

    /// <summary>The Reviewer's pass of an exact result, which hands its items on.</summary>
    private static RecordEnvelope Pass(ReleaseFlowFixture run, RecordEnvelope result) =>
        run.ByReviewer("review", new JsonObject { ["independence"] = "independent-agent", ["outcome"] = "pass", ["summary"] = "Reviewed the items.", ["findings"] = new JsonArray() }, result.Reference);

    private static JsonObject Pin(RecordEnvelope manifest) =>
        new() { ["name"] = "manifest", ["type"] = manifest.Type, ["id"] = manifest.Id, ["hash"] = manifest.ComputedHash };

    private static JsonObject Brief(string outcome) => new()
    {
        ["outcome"] = outcome, ["sources"] = new JsonArray(), ["permittedChanges"] = new JsonArray("fixture"), ["prohibitedEffects"] = new JsonArray("publication"),
        ["workspace"] = new JsonArray("the product's repository, a work branch"), ["limits"] = new JsonArray(), ["expectedOutputs"] = new JsonArray("the step's outputs"),
        ["reviewCriteria"] = new JsonArray("the outputs exist"), ["recovery"] = "Carry it again.",
    };

    private static List<Finding> Errors(ReleaseFlowFixture run, RecordEnvelope record) =>
        run.Estate.Load().Findings.Where(f => f.Severity == Severity.Error && f.Location.StartsWith(record.ExpectedPath, StringComparison.Ordinal)).ToList();
}
