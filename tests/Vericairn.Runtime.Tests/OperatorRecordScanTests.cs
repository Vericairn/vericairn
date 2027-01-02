// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRoute;
using static Vericairn.Runtime.Tests.OperatorRecordSettingsRouteTests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// CODE-100: what the push of an operator's record would be refused for is said before its signature, as far as it is known then, and whoever
/// follows the words of a refusal comes to a completed record. The push asks for everything again.
/// </summary>
public sealed class OperatorRecordScanTests
{
    private const string Unscanned = "This repository is public, and no completed scan of its whole history is on record. ";
    private const string Workflow = ".github/workflows/build.yml";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnscannedPublicRepositoryIsNamedBeforeTheSignatureAndOneScanLeadsOn(bool landed)
    {
        using Env e = Ready();
        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.Record("First decision"));

        Assert.Equal("change.public-unscanned", refused.Problem?.Code);
        Assert.Equal($"Nothing was signed. {Unscanned}Run vericairn changes scan --history --repository estate --product {e.Product} --by {e.By}, "
            + "then run the same operator record command again. One completed scan is enough, whatever it finds.", refused.Message);
        Assert.Equal($"Run the scan that the message names, then vericairn operator record decision --by {e.By} --body -. The scan leaves a signed record in this clone. "
            + "It needs no commit of its own: this record's commit takes it along.", refused.NextStep);
        // Neither the commit of the scan's record nor its landing is needed. Both do no harm.
        string scan = e.ScanAsTold(refused.Message);
        if (landed)
        {
            e.CommitNew("work/scan", path => path == scan);
            Assert.True(e.LandHead("work/scan"));
        }

        OperatorRecordResponse completed = e.Record("First decision");

        AssertCompleted(completed);
        Assert.Equal(scan, e.Git("ls-tree", "-r", "--name-only", completed.Head!, "--", scan));
        Assert.Equal(!landed, e.Git("diff-tree", "--no-commit-id", "--name-only", "-r", completed.Head!).Contains(scan, StringComparison.Ordinal));
        // The commit goes into a public history. It names what it carries: no earlier action left a trail here.
        string subject = e.Git("log", "-1", "--format=%s", completed.Head!);
        Assert.Equal($"Record operator action {completed.Record!.Id}" + (landed ? "" : " and carry 1 earlier record"), subject.Trim());
        Assert.Equal(!landed, completed.NextStep?.Contains(" Its commit carried 1 earlier record that waited in this clone.", StringComparison.Ordinal));
        Assert.Equal(0, e.Service.Validate().Errors);
        AssertCompleted(e.Record("Second decision", updated: true));
    }

    // The states of an estate in a public repository that nobody has scanned, each to a completed record by the words of the refusals alone.
    [Theory]
    [InlineData("0.9.6")]
    [InlineData("the conversion waits")]
    [InlineData("the host requires the status, and the entry lacks it")]
    [InlineData("the entry has the status")]
    [InlineData("the entry relaxes the status")]
    public void OneRefusalBeforeASignatureLeadsToTheRecordThatCompletes(string state)
    {
        using var e = new Env(presence: true, isPublic: true) { Guarded = false };
        if (state != "0.9.6") e.Upgrade();
        if (state is not ("0.9.6" or "the conversion waits")) e.Convert();
        if (state.StartsWith("the entry", StringComparison.Ordinal))
        {
            e.NewProduct(e.Revision(state.Contains("has", StringComparison.Ordinal) ? "status" : "relax"));
            Assert.True(e.LandByHand("work/settings"));
        }
        if (state.Contains("requires", StringComparison.Ordinal) || state.Contains("has", StringComparison.Ordinal)) e.RequireStatus();
        e.Guarded = true;

        // Where the settings are refused, the push of their revision asks for the scan.
        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.Record("First decision"));
        if (refused.Problem?.Code == "change.public-unscanned") e.ScanAsTold(refused.Message);
        else e.Follow(refused);

        AssertCompleted(e.Record("First decision"));
        Assert.Equal(0, e.Service.Validate().Errors);
    }

    [Fact]
    public void AnIncompleteScanAdmitsNothingAndNoOtherChangePassesWithTheScansRecord()
    {
        using Env e = Ready();
        e.ScanCompletes = false;
        string incomplete = e.ScanAsTold(RefusedWithoutATrace(e, () => e.Record("First decision")).Message, completes: false);
        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.Record("First decision"));
        Assert.StartsWith("Nothing was signed. " + Unscanned, refused.Message, StringComparison.Ordinal);
        e.ScanCompletes = true;
        string complete = e.ScanAsTold(refused.Message);

        // A file, and a signed record of another kind.
        foreach (Func<string> other in new[] { () => e.Write("notes.txt", "A note.\n"), () => e.NewDecision("Another decision") })
        {
            string path = other(), before = e.Snapshot();
            OperatorRecordResponse stopped = e.Record("First decision");
            Assert.Equal((false, "The estate working tree holds other changes; settle them separately before resuming this action."), (stopped.Ok, stopped.Message));
            Assert.Equal((null, null), (stopped.Record, stopped.Head));
            Assert.Equal(before, e.Snapshot());
            e.Remove(path);
        }

        OperatorRecordResponse completed = e.Record("First decision");
        AssertCompleted(completed);
        string committed = e.Git("diff-tree", "--no-commit-id", "--name-only", "-r", completed.Head!);
        Assert.Contains(incomplete, committed, StringComparison.Ordinal);
        Assert.Contains(complete, committed, StringComparison.Ordinal);
    }

    // The guide's second route, for a host that already requires the status: the revision's own commit is reviewed and goes with the review.
    [Fact]
    public void TheReviewThatCarriesARevisionIsHeldForTheScanBeforeItsSignatureToo()
    {
        using var e = new Env(presence: true, isPublic: true) { Guarded = false };
        e.Upgrade();
        e.Convert();
        e.RequireStatus();
        string main = e.Git("rev-parse", "main");
        e.NewProduct(e.Revision("status"));
        string head = e.CommitNew("work/settings");

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.RecordRangeReview(main, head));
        Assert.StartsWith("Nothing was signed. " + Unscanned, refused.Message, StringComparison.Ordinal);
        string scan = e.ScanAsTold(refused.Message);

        OperatorRecordResponse completed = e.RecordRangeReview(main, head);
        AssertCompleted(completed);
        Assert.Contains(scan, e.Git("diff-tree", "--no-commit-id", "--name-only", "-r", completed.Head!), StringComparison.Ordinal);
        AssertCompleted(e.Record("First decision", updated: true));
    }

    // An action that an earlier version signed knew of no such scan. Here the one on record goes away between the signature and the push.
    [Fact]
    public void AnActionThatIsSignedAlreadyGoesOnBesideTheRecordOfTheScanThatItsPushAskedFor()
    {
        using Env e = Ready();
        string earlier = e.Scan();
        e.Ignore(earlier);
        int signed = 0;
        e.Service.BeforeSigningRecord = () =>
        {
            if (++signed == 2) e.Remove(earlier);
        };
        OperatorRecordResponse stopped = e.Record("First decision");
        e.Service.BeforeSigningRecord = null;

        Assert.Equal(("stopped", "change.public-unscanned"), (stopped.Status, stopped.Change?.Problem?.Code));
        Assert.NotNull(stopped.Head);
        Assert.Contains($"{Unscanned}Run vericairn changes scan --history --repository estate --product {e.Product} --by {e.By}, then run the same operator record command again. ",
            stopped.Message, StringComparison.Ordinal);
        Assert.Equal($"Run the scan that the message names, then vericairn operator record decision --by {e.By} --body - --reconciliation <explanation>. "
            + "The scan leaves a signed record in this clone. Leave it there: this action goes on beside it, and the next operator record takes it along.", stopped.NextStep);
        string scan = e.ScanAsTold(stopped.Message);

        // Nothing else passes beside it.
        string note = e.Write("notes.txt", "A note.\n");
        OperatorRecordResponse held = e.Record("First decision", "The scan ran.");
        Assert.Equal((false, "The estate working tree holds other changes; settle them separately before resuming this action."), (held.Ok, held.Message));
        e.Remove(note);

        OperatorRecordResponse completed = e.Record("First decision", "The scan ran.");
        AssertCompleted(completed);
        Assert.Equal((stopped.Record!.Id, stopped.Head), (completed.Record!.Id, completed.Head));
        Assert.Contains("?? " + scan, e.Git("status", "--porcelain=v1", "--untracked-files=all"), StringComparison.Ordinal);

        OperatorRecordResponse next = e.Record("Second decision", updated: true);
        AssertCompleted(next);
        Assert.Contains(scan, e.Git("diff-tree", "--no-commit-id", "--name-only", "-r", next.Head!), StringComparison.Ordinal);
        Assert.Equal(0, e.Service.Validate().Errors);
    }

    // The checked-out main holds a workflow that the target does not have. The policy comes before the scan, as at the push.
    [Fact]
    public void AWorkflowThatThePolicyRefusesIsNamedBeforeTheSignatureAndBeforeTheScan()
    {
        using Env e = Ready();
        string main = e.Git("rev-parse", "HEAD");
        CommitWorkflow(e);

        OperatorRecordResponse refused = RefusedWithoutATrace(e, () => e.Record("First decision"));

        Assert.Equal("change.workflow-policy", refused.Problem?.Code);
        Assert.StartsWith("Nothing was signed. ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("forbidden trigger", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(" The checked-out branch would bring it to main, which does not hold it.", refused.Message, StringComparison.Ordinal);
        Assert.Equal($"Correct the workflow on this branch, or take its commit off the branch, then vericairn operator record decision --by {e.By} --body -", refused.NextStep);

        e.Git("reset", "--hard", main);
        refused = RefusedWithoutATrace(e, () => e.Record("First decision"));
        Assert.Equal("change.public-unscanned", refused.Problem?.Code);
        e.ScanAsTold(refused.Message);
        AssertCompleted(e.Record("First decision"));
    }

    // The push judges only what it brings. A workflow that the target holds already is not this record's.
    [Fact]
    public void AWorkflowThatTheTargetHoldsHoldsNoRecord()
    {
        using Env e = Ready();
        CommitWorkflow(e);
        e.PushMainToTheHost();
        e.ScanAsTold(RefusedWithoutATrace(e, () => e.Record("First decision")).Message);

        AssertCompleted(e.Record("First decision"));
    }

    // An estate in a public repository with right settings, whose changes another machine landed before anybody scanned it.
    private static Env Ready()
    {
        var e = new Env(presence: true, isPublic: true) { Guarded = false };
        e.Upgrade();
        e.Convert();
        JsonObject body = e.Revision("relax");
        e.NewProduct(body);
        Assert.True(e.LandByHand("work/settings"));
        e.Guarded = true;
        return e;
    }

    private static void CommitWorkflow(Env e)
    {
        e.Write(".github/workflows/actions.allow", string.Empty);
        e.Write(Workflow, "on: pull_request_target\npermissions: {}\njobs: {}\n");
        e.Git("add", ".github");
        e.Git("commit", "-m", "Add a workflow that the policy refuses");
    }
}
