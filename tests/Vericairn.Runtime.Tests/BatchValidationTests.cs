// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class BatchValidationTests
{
    [Fact]
    public void ABackdatedPlacementInABatchKeepsItsAcceptance()
    {
        using var f = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords work = f.Add("FIRST");
        string author = f.Estate.OperatorId;
        var signer = new StoreSigner(new FileKeyStore(f.Api.Session.Home), f.Device!);
        f.Estate.SetClock(f.Estate.Load().Records.Max(record => record.AtTime).AddSeconds(3));
        RecordEnvelope accepted = f.Estate.Add("acceptance", author,
            """{"statement":"Accept the work order.","basis":[],"self":true}""", work.Order.Reference, signer: signer);
        JsonObject placement = PolicyFixture.Body(work.Order);
        placement["placement"] = new JsonObject { ["kind"] = "backlog", ["key"] = "next" };
        AuthoredRecord moved = RecordAuthor.Create(new("work-order", author, PolicyFixture.Element(placement),
            Supersedes: work.Order.Id, At: accepted.AtTime.AddSeconds(-1), Format: 3), signer);

        var stored = Store(f.Api, moved);

        Assert.Null(stored.Problem);
        Assert.Equal(moved.Envelope.Id, Assert.Single(stored.Written).Id);
        EstateModel model = f.Estate.Load();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings));
        Assert.Equal("accepted", EstateStatus.StatusOf(model, moved.Envelope));
    }

    [Fact]
    public void ABackdatedContentRevisionCannotEnterInABatchAfterItsAcceptanceWasReplaced()
    {
        using var f = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords first = f.Add("FIRST");
        OperatorCloseFixture.StepRecords second = f.Add("SECOND");
        string author = f.Estate.OperatorId;
        var signer = new StoreSigner(new FileKeyStore(f.Api.Session.Home), f.Device!);
        f.Estate.SetClock(f.Estate.Load().Records.Max(record => record.AtTime).AddSeconds(3));
        const string acceptanceBody = """{"statement":"Accept the work order.","basis":[],"self":true}""";
        RecordEnvelope accepted = f.Estate.Add("acceptance", author, acceptanceBody, first.Order.Reference, signer: signer);
        f.Estate.Add("acceptance", author, acceptanceBody, second.Order.Reference, supersedes: accepted.Id, signer: signer);
        EstateModel before = f.Estate.Load();
        Assert.False(before.IsCurrent(accepted));
        Assert.False(before.Findings.HasErrors, string.Join("\n", before.Findings));
        var revisionBody = PolicyFixture.Body(first.Order);
        revisionBody["title"] = "Expand the first work order";
        AuthoredRecord revision = RecordAuthor.Create(new("work-order", author, PolicyFixture.Element(revisionBody),
            Supersedes: first.Order.Id, At: accepted.AtTime.AddSeconds(-1), Format: 3), signer);
        AuthoredRecord person = RecordAuthor.Create(new("principal", author,
            RunEstate.Json("""{"kind":"human","name":"Another reviewer","roles":["contributor"]}"""), At: f.Estate.Clock.AddSeconds(1), Format: 3), signer);

        Problem refusal = Refusal(f.Api, person, revision);

        FindingDto finding = Assert.Single(refusal.Findings, finding => finding.Code == "work-order.revision-before-acceptance");
        Assert.Equal(revision.RelativePath, finding.Location);
        Assert.Contains(accepted.Id, finding.Message, StringComparison.Ordinal);
        Assert.Equal(before.Records.Select(record => record.Id), f.Estate.Load().Records.Select(record => record.Id));
    }

    [Fact]
    public void OneInvalidRecordDoesNotSkipIndependentSiblingChecks()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        string op = run.Estate.OperatorId;
        EstateModel model = run.Service.Session.Load();
        run.Estate.SetClock(model.Records.Max(record => record.AtTime));
        RecordEnvelope order = model.Current("work-order").Single();
        string digest = ContentHash.Sha256("an earlier rendering"u8);
        RecordEnvelope basis = run.Estate.Add("review", op, $$$"""
            {"independence":"self","outcome":"pass","summary":"Inspect the order.","findings":[],"renderedHash":"{{{digest}}}"}
            """, order.Reference, signer: presence);
        var signer = new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.OperatorDevice);
        RecordEnvelope migration = run.Estate.Add("migration", op, """
            {"fromPin":"release 0.9.4","toPin":"release 0.9.5","fromFormat":3,"toFormat":3,"migrations":[],"changes":[]}
            """, signer: signer);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", "Read the review instructions.\n");
        RecordEnvelope resource = model.ById[run.Resource];
        string root = resource.Body.GetProperty("location").GetProperty("rootCommit").GetString()!;
        string head = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        Assert.True(RepositoryBaselines.Remember(run.Service.Session.Manifest.Estate,
            new GitCommandAdapter().Inspect(run.Clone) with { Commit = root }));
        string empty = InstructionReviewUpgrade.EmptyText;
        const string destination = InstructionReviewUpgrade.Destination;
        string inventoryHash = RepositoryInstructionAdmissionTests.Hash(empty);
        AuthoredRecord inventory = Author(run, new("operator-request", op, RunEstate.Json($$$"""
            {"to":"{{{op}}}","askedBy":"{{{op}}}","action":"Review instruction files.","why":"Record the inventory.",
             "recommendation":"Check the committed inventory.","consequence":"Runs wait for reviews.","kind":"action",
             "destination":"{{{destination}}}","content":[{"kind":"text","hash":"{{{inventoryHash}}}","text":"{{{empty}}}"}]}
            """), migration.Reference));
        AuthoredRecord lateBaseline = Author(run, new("review", op, RunEstate.Json($$$"""
            {"independence":"self","outcome":"pass","summary":"Review the repository.","findings":[],
             "range":{"head":"{{{head}}}","root":"{{{root}}}"}}
            """), resource.Reference), presence);
        AuthoredRecord acceptance = Author(run, new("acceptance", op, RunEstate.Json($$$"""
            {"statement":"Accept the work.","self":true,"basis":["{{{basis.Id}}}"]}
            """), order.Reference));
        var (invalid, contentError) = InvalidPerson(run);
        string[] existing = [.. run.Service.Session.Load().Records.Select(record => record.Id)];

        Problem problem = Refusal(run.Service, invalid, acceptance, inventory, lateBaseline);

        Assert.Equal("rejected", problem.Code);
        Assert.Contains("Basis review", problem.Message, StringComparison.Ordinal);
        Assert.Contains(contentError, problem.Findings);
        Assert.Contains(problem.Findings, finding => finding.Code == "acceptance.cut-basis" && finding.Severity == "error"
            && finding.Location == acceptance.RelativePath + "#body.basis");
        Assert.Contains(problem.Findings, finding => finding.Code == "operator-request.instructions" && finding.Severity == "error"
            && finding.Location == inventory.RelativePath && finding.Message.Contains("disagrees with the committed", StringComparison.Ordinal));
        Assert.Contains(problem.Findings, finding => finding.Code == "review.range-baseline" && finding.Severity == "error"
            && finding.Location == lateBaseline.RelativePath);
        Assert.Equal(existing, run.Service.Session.Load().Records.Select(record => record.Id));
    }

    [Fact]
    public void AnEstatePathRefusalReportsTheInterruptedValidation()
    {
        using var run = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        const string location = "estate/manifest.json";
        run.Service.BeforeValidatingRecords = _ => throw new EstatePathRefusedException(location);
        AuthoredRecord first = Author(run, new("principal", run.Estate.OperatorId,
            RunEstate.Json("""{"kind":"human","name":"Words reviewer","roles":["contributor"]}""")));
        AuthoredRecord second = Author(run, new("principal", run.Estate.OperatorId,
            RunEstate.Json("""{"kind":"human","name":"Music reviewer","roles":["contributor"]}""")));

        Problem problem = Refusal(run.Service, first, second);

        Assert.Equal("refused", problem.Code);
        Assert.Contains(location, problem.Message, StringComparison.Ordinal);
        FindingDto finding = Assert.Single(problem.Findings);
        Assert.Equal(("error", "validation.interrupted", location), (finding.Severity, finding.Code, finding.Location));
        Assert.Contains("proposed", finding.Message, StringComparison.OrdinalIgnoreCase);
    }

    internal static AuthoredRecord Author(RunEstate run, RecordDraft draft, IRecordSigner? signer = null) =>
        RecordAuthor.Create(draft with
        {
            Format = 3,
            At = run.Service.Session.Load().Records.Max(record => record.AtTime).AddSeconds(1),
        }, signer ?? new StoreSigner(new FileKeyStore(run.Service.Session.Home), run.OperatorDevice));

    internal static (AuthoredRecord Record, FindingDto Error) InvalidPerson(RunEstate run)
    {
        string machinePath = string.Join('/', "", "Users", "example", "notes");
        AuthoredRecord record = Author(run, new("principal", run.Estate.OperatorId, RunEstate.Json($$$"""
            {"kind":"human","name":"Reads {{{machinePath}}}","roles":["contributor"]}
            """)));
        Finding expected = Assert.Single(EstateChecks.Content(record.RelativePath, record.Bytes),
            finding => finding.Code == "portability.absolute-path");
        return (record, new("error", expected.Code, expected.Location, expected.Message));
    }

    internal static Problem Refusal(EstateService service, params AuthoredRecord[] records)
    {
        var result = Store(service, records);
        Assert.Empty(result.Written);
        return Assert.IsType<Problem>(result.Problem);
    }

    private static (IReadOnlyList<RecordWritten> Written, Problem? Problem) Store(EstateService service, params AuthoredRecord[] records)
    {
        var access = (EstateRecordAccess)typeof(EstateService).GetField("recordAccess", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
        lock (access.Gate)
        {
            return access.StoreTogetherLocked(records, "Validate the proposed records before writing.", null);
        }
    }
}
