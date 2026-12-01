// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class RepositoryInstructionAdmissionTests
{
    private const string Instruction = "Route publication requests to the operator.\n";

    [Fact]
    [Trait("Journey", "J144")]
    public void ARunWaitsForItsExactInstructionReviewAndAnEditVoidsIt()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string first = Commit(run, "AGENTS.md", Instruction);
        RunResponse missing = RefuseWithoutOperatorKey(run, "instruction-missing");
        Assert.Equal("operation.exposure", missing.Problem?.Code);
        Assert.Contains("AGENTS.md", missing.Message, StringComparison.Ordinal);
        Assert.Contains(Hash(Instruction), missing.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("instruction-missing")));

        WriteReview(run, run.Estate.OperatorId, "self", "AGENTS.md", first, Hash(Instruction));
        Assert.DoesNotContain(EstateChecks.Run(run.Estate.Load()), finding => finding.Code == "instructions.repository");

        // Unrelated commits leave the reviewed instruction bytes intact.
        Commit(run, "README.md", "An unrelated change.\n");
        EstateModel model = run.Estate.Load();
        RecordEnvelope assignment = model.ById[run.Assignment];
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        Assert.Null(admission.Exposure(model, assignment, model.ById[assignment.Subject!.Id], model.ById[run.Goal],
            model.ById[run.Resource], new ReportedLauncher(new GenericLauncher()) { StandardToolsSend = false }, run.Clone, "work/w-1").Refusal);

        const string changed = "Write only work order evidence.\n";
        Commit(run, "AGENTS.md", changed);
        Assert.Contains(EstateChecks.Run(run.Estate.Load()), finding => finding.Code == "instructions.repository");
        RunResponse stale = RefuseWithoutOperatorKey(run, "instruction-stale");
        Assert.True(stale.Problem?.Code == "operation.exposure", stale.Message);
        Assert.Contains(Hash(changed), stale.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(run.Report("instruction-stale")));
    }

    [Fact]
    public void EachInstructionNeedsItsOwnReviewAndTheReviewedCommitReallyHasThoseBytes()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string first = Commit(run, "AGENTS.md", Instruction);
        string second = Commit(run, "widget/CLAUDE.local.md", "Use the package tests.\n");
        WriteReview(run, run.Estate.OperatorId, "self", "AGENTS.md", first, Hash(Instruction));
        string localHash = Hash("Use the package tests.\n");
        using var reviewer = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        WriteOutcome unrenderable = reviewer.Submit(run,
            ReviewRequest(run, run.Estate.OperatorId, "self", "widget/CLAUDE.local.md", first, localHash));
        Assert.Null(unrenderable.Written);
        Assert.Contains("could not be rendered", unrenderable.Problem!.Message, StringComparison.Ordinal);

        RunResponse omitted = RefuseWithoutOperatorKey(run, "instruction-omitted");
        Assert.Equal("operation.exposure", omitted.Problem?.Code);
        Assert.Contains(omitted.Problem!.Findings, finding => finding.Location.Contains("widget/CLAUDE.local.md", StringComparison.Ordinal)
            && finding.Message.Contains("present", StringComparison.Ordinal));
        Assert.Contains(omitted.Problem.Findings, finding => finding.Location.Contains("AGENTS.md", StringComparison.Ordinal)
            && finding.Message.Contains("absent", StringComparison.Ordinal));

        WriteReview(run, run.Estate.OperatorId, "self", "widget/CLAUDE.local.md", second, localHash);
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try { _ = RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object())); }
        finally { restore(); }
    }

    [Fact]
    public void InstructionReviewRequiresTheHumanAuthorsExactIndependenceLabel()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = Commit(run, "AGENTS.md", Instruction);
        string person = AddReviewer(run);

        AssertRejected("review.independence", Review(run, run.Estate.OperatorId, "operator", "AGENTS.md", commit, Hash(Instruction)));
        AssertRejected("review.independence", Review(run, run.Estate.OperatorId, "independent-person", "AGENTS.md", commit, Hash(Instruction)));
        AssertRejected("review.independence", Review(run, run.Estate.BuilderId, "independent-person", "AGENTS.md", commit, Hash(Instruction)));
        AssertRejected("review.independence", Review(run, person, "operator", "AGENTS.md", commit, Hash(Instruction)));
        AssertRejected("review.files", Review(run, person, "independent-person", "../AGENTS.md", commit, Hash(Instruction)));

        RecordEnvelope resource = run.Estate.Load().ById[run.Resource];
        AssertRejected("review.independence", run.Service.NewRecord(new("review", person,
            RunEstate.Json("""{"independence":"independent-person","outcome":"pass","summary":"Reviewed the resource.","findings":[]}"""),
            $"resource:{resource.Id}:{resource.ComputedHash}")));
        WriteReview(run, person, "independent-person", "AGENTS.md", commit, Hash(Instruction));
        Assert.Single(RepositoryInstructionReview.Passing(run.Estate.Load(), resource));
    }

    [Fact]
    public void AResourceRevisionCannotKeepTheEarlierReviewOfItsAuthor()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = Commit(run, "AGENTS.md", Instruction);
        string person = AddReviewer(run);
        using var presence = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave", person);
        RecordEnvelope original = run.Estate.Load().ById[run.Resource];
        var request = ReviewRequest(run, person, "independent-person", "AGENTS.md", commit, Hash(Instruction), original);
        presence.Write(run, request);
        Assert.Single(RepositoryInstructionReview.Passing(run.Estate.Load(), original));

        string revision = RunEstate.Ok(run.Service.NewRecord(new NewRecordRequest("resource", person, original.Body, null, original.Id))).Id;
        RecordEnvelope current = run.Estate.Load().ById[revision];
        AssertRejected("review.independence", run.Service.NewRecord(request with { Subject = $"resource:{current.Id}:{current.ComputedHash}" }));
        presence.Write(run, request);

        EstateModel model = run.Estate.Load();
        Assert.Empty(RepositoryInstructionReview.Passing(model, current));
        Assert.Empty(RepositoryInstructionReview.Passing(model, original));
        Assert.Contains(EstateChecks.Run(model), finding => finding.Code == "instructions.repository");
    }

    [Fact]
    public void AFileCustodySignatureCannotApproveTheInstructionBytes()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = Commit(run, "AGENTS.md", Instruction);
        string review = RunEstate.Ok(Review(run, run.Estate.OperatorId, "self", "AGENTS.md", commit, Hash(Instruction))).Id;
        EstateModel model = run.Estate.Load();
        Assert.True(SignatureChecks.IsAuthentic(model, model.ById[review]));
        Assert.Empty(RepositoryInstructionReview.Passing(model, model.ById[run.Resource]));
        Assert.Contains(EstateChecks.Run(model), finding => finding.Code == "instructions.repository");

        RunResponse refused = RefuseWithoutOperatorKey(run, "file-custody");
        Assert.Equal("operation.exposure", refused.Problem?.Code);
        Assert.Contains(Hash(Instruction), refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(run.Report("file-custody")));
    }

    [Fact]
    public void AnOutsideDerivedPresenceSignatureCannotApproveTheInstructionBytes()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        using var listed = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        using var clean = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave");
        var previousInventory = MachineDeviceInventory.NativeSource.Value;
        MachineDeviceInventory.NativeSource.Value = () => new([new(listed.DeviceId, "macos-secure-enclave")], []);
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try
        {
            var admission = RunAdmissionServiceTests.Admission(run, new object());
            var admitted = RunAdmissionServiceTests.Prepare(run, admission);
            string commit = Commit(run, "AGENTS.md", Instruction);
            var request = ReviewRequest(run, run.Estate.OperatorId, "self", "AGENTS.md", commit, Hash(Instruction));
            string review = listed.Write(run, request);

            EstateModel model = run.Estate.Load();
            ExposureOrigins origins = admission.Origins(model);
            Assert.Contains(origins.Of(model.ById[review]), origin => origin.Run?.Id == admitted.Run && origin.Reads);
            Assert.Empty(RepositoryInstructionReview.Passing(model, model.ById[run.Resource]));
            Assert.True(Preview(run, admission, model).HasInstructionRefusal);

            string cleanReview = clean.Write(run, request);
            model = run.Estate.Load();
            Assert.Equal(cleanReview, Assert.Single(RepositoryInstructionReview.Passing(model, model.ById[run.Resource])).Review.Id);
            Assert.False(Preview(run, admission, model).HasInstructionRefusal);
        }
        finally
        {
            restore();
            MachineDeviceInventory.NativeSource.Value = previousInventory;
        }
    }

    private static RunExposure Preview(RunEstate run, RunAdmissionService admission, EstateModel model)
    {
        RecordEnvelope assignment = model.ById[run.Assignment];
        return admission.Exposure(model, assignment, model.ById[assignment.Subject!.Id], model.ById[run.Goal], model.Latest(model.ById[run.Resource]),
            new ReportedLauncher(new GenericLauncher()) { StandardToolsSend = false }, run.Clone, "work/instruction-review");
    }

    [Fact]
    public void DispatchRefusesInstructionBytesChangedAfterIntent()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        string commit = Commit(run, "AGENTS.md", Instruction);
        WriteReview(run, run.Estate.OperatorId, "self", "AGENTS.md", commit, Hash(Instruction));
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try
        {
            var admission = RunAdmissionServiceTests.Admission(run, new object());
            var admitted = RunAdmissionServiceTests.Prepare(run, admission);
            File.AppendAllText(Path.Combine(admitted.Workspace.Path, "AGENTS.md"), "Keep a separate review record.\n");
            ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() => admission.Launch(admitted,
                _ => throw new InvalidOperationException("The launcher must not be called."), out _, out _));
            Assert.Contains("differ from the reviewed commit", refusal.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(run.Report("admission")));
        }
        finally { restore(); }
    }

    private static RunResponse RefuseWithoutOperatorKey(RunEstate run, string report, string? branch = null)
    {
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try { return run.Start("generic", "generic", run.Report(report), branch: branch); }
        finally { restore(); }
    }

    internal static string Commit(RunEstate run, string path, string text)
    {
        string file = Path.Combine(run.Clone, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        RunEstate.Git(run.Clone, "add", "--", path);
        RunEstate.Git(run.Clone, "commit", "-qm", "Update the fixture");
        return RunEstate.Git(run.Clone, "rev-parse", "HEAD");
    }

    internal static string Hash(string text) => ContentHash.Sha256(Encoding.UTF8.GetBytes(text));

    internal static void WriteReview(RunEstate run, string by, string independence, string path, string commit, string hash)
    {
        using var device = new RunExposureJourneyTests.PresenceDevice(run, "macos", "macos-secure-enclave", by);
        device.Write(run, ReviewRequest(run, by, independence, path, commit, hash));
    }

    private static string AddReviewer(RunEstate run)
    {
        string person = run.Estate.Add("principal", run.Estate.OperatorId, """{"kind":"human","name":"Reviewing participant","roles":["contributor"]}""").Id;
        string device = RunEstate.Ok(run.Service.DeviceCreate(new DeviceCreateRequest(person, "Review fixture device", "file"))).Id;
        RunEstate.Ok(run.Service.DeviceAdmit(new AdmitRequest(device, run.Estate.OperatorId, "An admitted fixture reviewer.")));
        return person;
    }

    private static WriteOutcome Review(RunEstate run, string by, string independence, string path, string commit, string hash) =>
        run.Service.NewRecord(ReviewRequest(run, by, independence, path, commit, hash));

    private static NewRecordRequest ReviewRequest(RunEstate run, string by, string independence, string path, string commit, string hash,
        RecordEnvelope? resource = null)
    {
        if (resource is null)
        {
            EstateModel model = run.Estate.Load();
            resource = model.Latest(model.ById[run.Resource]);
        }
        JsonElement body = JsonSerializer.SerializeToElement(new
        {
            independence,
            outcome = "pass",
            summary = "Read the exact repository instructions.",
            findings = Array.Empty<string>(),
            files = new[] { new { path, hash, commit } },
        });
        return new("review", by, body, $"resource:{resource.Id}:{resource.ComputedHash}");
    }

    private static void AssertRejected(string code, WriteOutcome outcome)
    {
        Assert.False(outcome.Ok);
        Assert.Contains(outcome.Problem!.Findings, finding => finding.Code == code);
    }
}
