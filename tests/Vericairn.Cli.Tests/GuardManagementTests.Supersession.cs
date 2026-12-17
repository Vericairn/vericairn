// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    [Theory]
    [InlineData("stage-opened", false)]
    [InlineData("published", true)]
    [InlineData("registered", false)]
    public void SupersededSourceEnrollmentResumesWithTheCurrentResourceAndOriginalConsent(string step, bool retryOriginalCommand)
    {
        string estate = CliHarness.TempDirectory("guard-source-revision");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            byte[] previous = InterruptSourceEnrollment(probe, estate, estateId, resource, step);
            string current = ReviseSourceResource(estate, probe.Root, resource);
            string inventoryPath = EstateLocations.ClonesPath(estateId);
            byte[] inventory = File.ReadAllBytes(inventoryPath);
            byte[] active = File.ReadAllBytes(Hook(probe.Repository));

            string? detail = Finding(Doctor(estate, "--repair-guard"), probe.Repository).GetProperty("detail").GetString();
            Assert.Contains($"--resource {current} --keep-existing", detail, StringComparison.Ordinal);
            Assert.DoesNotContain($"--resource {resource}", detail, StringComparison.Ordinal);
            if (step == "registered")
            {
                CliHarness.Outcome wrongRoute = CliHarness.Run("--estate", estate, "changes", "guard", "--install",
                    probe.Repository, "--repository", current, "--keep-existing");
                Assert.Equal(2, wrongRoute.Code);
                Assert.Contains("source enrollment is pending", wrongRoute.Err, StringComparison.Ordinal);
                Assert.Equal(inventory, File.ReadAllBytes(inventoryPath));
                Assert.Equal(active, File.ReadAllBytes(Hook(probe.Repository)));
            }
            CliHarness.Outcome withoutConsent = CliHarness.Run("--estate", estate, "sources", "clone", probe.Repository, "--resource", current);
            Assert.Equal(2, withoutConsent.Code);
            Assert.Contains("original consent", withoutConsent.Err, StringComparison.Ordinal);
            Assert.Equal(inventory, File.ReadAllBytes(inventoryPath));
            Assert.Equal(active, File.ReadAllBytes(Hook(probe.Repository)));

            string retryResource = retryOriginalCommand ? resource : current;
            var resumed = CliHarness.Ok("--estate", estate, "--json", "sources", "clone", probe.Repository, "--resource", retryResource, "--keep-existing");
            Assert.Equal(current, resumed.Json.GetProperty("resource").GetString());
            using (var verified = RepositoryClones.OpenInventory(estateId))
            {
                var (location, recorded) = GuardManagement.LocateEnrollment(verified, probe.Repository);
                Assert.Contains(recorded, row => row.Registered && row.Repository == current && row.Identity == location.Identity);
                Assert.DoesNotContain(recorded, row => row.EnrollmentPending);
            }
            Assert.Equal(previous, File.ReadAllBytes(Hook(probe.Repository) + ".before-vericairn"));
            Assert.False(File.Exists(Hook(probe.Repository) + ".vericairn-intent"));
            Assert.False(File.Exists(Hook(probe.Repository) + ".vericairn-staging"));
            Assert.Equal("present", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());
        }
        finally { CliHarness.Delete(estate); }
    }

    [Theory]
    [InlineData("stage-opened")]
    [InlineData("published")]
    public void SupersededSourceEnrollmentRequiresProvenanceBeforeResuming(string step)
    {
        string estate = CliHarness.TempDirectory("guard-source-provenance");
        using var probe = GuardProbe();
        try
        {
            string original = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            byte[] previous = InterruptSourceEnrollment(probe, estate, estateId, original, step);
            string wrong = ReviseSourceResource(estate, probe.Root, original, wrongProvenance: true);
            string inventoryPath = EstateLocations.ClonesPath(estateId);
            byte[] inventory = File.ReadAllBytes(inventoryPath);
            byte[] active = File.ReadAllBytes(Hook(probe.Repository));

            string? detail = Finding(Doctor(estate, "--repair-guard"), probe.Repository).GetProperty("detail").GetString();
            Assert.Contains("reconcile the current resource in the original lineage", detail, StringComparison.Ordinal);
            Assert.DoesNotContain("--resource", detail, StringComparison.Ordinal);
            CliHarness.Outcome refused = CliHarness.Run("--estate", estate, "sources", "clone", probe.Repository, "--resource", wrong, "--keep-existing");
            Assert.Equal(2, refused.Code);
            Assert.Contains("recorded provenance before resuming", refused.Err, StringComparison.Ordinal);
            Assert.Equal(inventory, File.ReadAllBytes(inventoryPath));
            Assert.Equal(active, File.ReadAllBytes(Hook(probe.Repository)));
            Assert.Null(RepositoryClones.Find(estateId, wrong));

            string restored = ReviseSourceResource(estate, probe.Root, wrong, restoreFrom: original);
            CliHarness.Ok("--estate", estate, "sources", "clone", probe.Repository, "--resource", restored, "--keep-existing");
            Assert.Equal(previous, File.ReadAllBytes(Hook(probe.Repository) + ".before-vericairn"));
            Assert.DoesNotContain(RepositoryClones.Known(estateId), row => row.EnrollmentPending);
            Assert.Equal("present", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());
        }
        finally { CliHarness.Delete(estate); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HistoricalPathOnlyRegistrationRequiresItsOwnProvenance(bool sources)
    {
        string estate = CliHarness.TempDirectory("guard-history-provenance");
        using var probe = GuardProbe();
        try
        {
            string original = Adopt(estate, probe.Repository);
            string historical = ReviseSourceResource(estate, probe.Root, original, wrongProvenance: true);
            string current = ReviseSourceResource(estate, probe.Root, historical, restoreFrom: original);
            string estateId = EstateId(estate);
            RepositoryClones.Register(estateId, historical, probe.Repository);
            RepositoryClones.Register(estateId, current, probe.Repository);
            string inventory = EstateLocations.ClonesPath(estateId);
            byte[] before = File.ReadAllBytes(inventory);

            string[] command = LegacyEnrollment(sources, estate, probe.Repository, current);
            CliHarness.Outcome refused = CliHarness.Run(command);
            Assert.Equal(2, refused.Code);
            Assert.Contains($"recorded provenance of resource {historical}", CliHarness.Unfold(refused.Err), StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllBytes(inventory));
            Assert.False(File.Exists(Hook(probe.Repository)));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void ADisplacedRegistrationRecoversOnlyWithItsExactHistoricalProvenance()
    {
        const string recordedAddress = "https://example.invalid/owner/recorded";
        string estate = CliHarness.TempDirectory("guard-displaced-provenance");
        using var probe = GuardProbe();
        string replacement = Path.Combine(probe.Root, "replacement");
        try
        {
            probe.Git("remote", "add", "origin", recordedAddress);
            string original = Adopt(estate, probe.Repository);
            string historical = ReviseSourceResource(estate, probe.Root, original, provenanceAddress: recordedAddress);
            string estateId = EstateId(estate);
            RepositoryClones.Register(estateId, historical, probe.Repository);
            probe.Git("clone", "--no-hardlinks", "--", probe.Repository, replacement);
            probe.Git("-C", replacement, "remote", "set-url", "origin", recordedAddress);
            CliHarness.Ok("--estate", estate, "sources", "clone", replacement, "--resource", historical);
            string current = ReviseSourceResource(estate, probe.Root, historical, restoreFrom: original);

            // The current and original revisions match the root commit. Only the displaced revision requires this remote.
            probe.Git("remote", "set-url", "origin", "https://example.invalid/owner/different");
            string inventory = EstateLocations.ClonesPath(estateId);
            byte[] before = File.ReadAllBytes(inventory);
            string? detail = Finding(Doctor(estate, "--repair-guard"), probe.Repository).GetProperty("detail").GetString();
            Assert.Contains($"changes guard --install <recorded-path> --repository {current}", detail, StringComparison.Ordinal);
            string[] command = LegacyEnrollment(sources: false, estate, probe.Repository, current);
            CliHarness.Outcome refused = CliHarness.Run(command);
            Assert.Equal(2, refused.Code);
            Assert.Contains($"recorded provenance of resource {historical}", CliHarness.Unfold(refused.Err), StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllBytes(inventory));
            Assert.False(File.Exists(Hook(probe.Repository)));

            probe.Git("remote", "set-url", "origin", recordedAddress);
            CliHarness.Ok(command);
            var rows = RepositoryClones.Known(estateId);
            Assert.Equal(2, rows.Count);
            Assert.Equal(WorkspacePaths.Canonical(replacement), Assert.Single(rows, row => row.Registered).Path);
            Assert.Equal(WorkspacePaths.Canonical(probe.Repository), Assert.Single(rows, row => !row.Registered).Path);
            Assert.All(Doctor(estate), finding => Assert.Equal("present", finding.GetProperty("state").GetString()));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void SupersededSourceEnrollmentWithoutItsReservationNamesVerifiedRecovery()
    {
        string estate = CliHarness.TempDirectory("guard-source-missing-reservation");
        using var probe = GuardProbe();
        try
        {
            string original = Adopt(estate, probe.Repository);
            string inventory = EstateLocations.ClonesPath(EstateId(estate));
            string hook = Hook(probe.Repository);
            WriteShellHook(hook, "exit 0");
            InterruptGuardChild(probe.Root, inventory, estate, original, probe.Repository, "registered",
                nameof(SourceEnrollmentWithoutReservationChild));
            string current = ReviseSourceResource(estate, probe.Root, original);

            byte[] active = File.ReadAllBytes(hook);
            byte[] registration = File.ReadAllBytes(inventory);
            var finding = Finding(Doctor(estate, "--repair-guard"), probe.Repository);
            Assert.Equal("missing", finding.GetProperty("state").GetString());
            string? detail = finding.GetProperty("detail").GetString();
            Assert.Contains("verify the checkout and Git administration", detail, StringComparison.Ordinal);
            Assert.Contains("the original consent before recovery", detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Rerun the same", detail, StringComparison.Ordinal);
            CliHarness.Outcome wrongRoute = CliHarness.Run("--estate", estate, "changes", "guard", "--install",
                probe.Repository, "--repository", current, "--keep-existing");
            Assert.Equal(2, wrongRoute.Code);
            Assert.Equal(active, File.ReadAllBytes(hook));
            Assert.Equal(registration, File.ReadAllBytes(inventory));
            Assert.Null(RepositoryClones.Find(EstateId(estate), current));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void SourceEnrollmentWithConsentChild() => RunSourceEnrollmentChild(retainPendingEnrollment: true);

    [Fact]
    public void SourceEnrollmentWithoutReservationChild() => RunSourceEnrollmentChild(retainPendingEnrollment: false);

    private static void RunSourceEnrollmentChild(bool retainPendingEnrollment)
    {
        GuardChild? child = ReadGuardChild();
        if (child is null) return;
        using var inventory = new RepositoryClones.Inventory(child.Inventory);
        var (location, _) = GuardManagement.LocateEnrollment(inventory, child.Checkout);
        GuardManagement.InstallGuard(inventory, child.Estate, child.Repository, location, keepExisting: true,
            registration: child.Repository, publish: () => inventory.Register(child.Repository, location.Root, child.Repository,
                location.Identity, retainPendingEnrollment: retainPendingEnrollment), checkpoint: child.Checkpoint);
        Assert.Fail("The enrollment did not stop at the checkpoint.");
    }

    private static byte[] InterruptSourceEnrollment(RepositoryProgramProbe probe, string estate, string estateId,
        string resource, string step)
    {
        WriteShellHook(Hook(probe.Repository), "exit 0");
        byte[] previous = File.ReadAllBytes(Hook(probe.Repository));
        InterruptGuardChild(probe.Root, EstateLocations.ClonesPath(estateId), estate, resource, probe.Repository, step,
            nameof(SourceEnrollmentWithConsentChild));
        Assert.Single(RepositoryClones.Known(estateId), row => row.PendingEnrollment is { KeepExisting: true });
        return previous;
    }

    private static string ReviseSourceResource(string estate, string scratch, string previous,
        bool wrongProvenance = false, string? restoreFrom = null, string? provenanceAddress = null)
    {
        RecordEnvelope basis;
        using (EstateService reader = EstateService.OpenReadOnly(estate))
            basis = reader.Session.Load().ById[restoreFrom ?? previous];
        var body = JsonNode.Parse(basis.Body.GetRawText())!.AsObject();
        body["notes"] = "Updated repository description.";
        if (wrongProvenance) body["location"] = new JsonObject { ["rootCommit"] = new string('a', 40) };
        if (provenanceAddress is not null) body["location"] = new JsonObject { ["url"] = provenanceAddress };
        string path = CliHarness.WriteJson(scratch, "source-revision.json", body.ToJsonString());
        return CliHarness.Ok("--estate", estate, "--json", "records", "new", "resource", "--by", basis.By,
            "--supersedes", previous, "--body", path).Id;
    }
}
