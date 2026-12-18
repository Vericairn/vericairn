// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    [Fact]
    public void ADisplacedInsideTreeRegistrationRecoversWithoutReplacingTheNewRegistration()
    {
        string estate = CliHarness.TempDirectory("guard-displaced-path");
        using var probe = GuardProbe();
        string path = Path.Combine(probe.Repository, "inside tree");
        string replacement = Path.Combine(probe.Root, "replacement");
        try
        {
            Directory.CreateDirectory(path);
            string resource = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            RepositoryClones.Register(estateId, resource, path);
            probe.Git("clone", "--no-hardlinks", "--", probe.Repository, replacement);
            CliHarness.Ok("--estate", estate, "sources", "clone", replacement, "--resource", resource);

            var finding = Finding(Doctor(estate, "--repair-guard"), path);
            Assert.Equal("missing", finding.GetProperty("state").GetString());
            Assert.False(finding.GetProperty("registered").GetBoolean());
            string? detail = finding.GetProperty("detail").GetString();
            Assert.Contains($"changes guard --install <recorded-path> --repository {resource}", detail, StringComparison.Ordinal);
            CliHarness.Ok(LegacyEnrollment(sources: false, estate, path, resource));

            Assert.Contains("including an inside-tree path", detail, StringComparison.Ordinal);
            Assert.Equal(WorkspacePaths.Canonical(replacement), RepositoryClones.Find(estateId, resource));
            var rows = RepositoryClones.Known(estateId);
            Assert.Equal(2, rows.Count);
            var recovered = Assert.Single(rows, row => !row.Registered);
            Assert.Equal(WorkspacePaths.Canonical(probe.Repository), recovered.Path);
            Assert.NotNull(recovered.Identity);
            Assert.All(Doctor(estate), guard => Assert.Equal("present", guard.GetProperty("state").GetString()));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Theory]
    [InlineData(true, "none")]
    [InlineData(false, "none")]
    [InlineData(true, "redirected")]
    [InlineData(false, "redirected")]
    [InlineData(true, "replaced")]
    [InlineData(false, "replaced")]
    [InlineData(true, "administration")]
    [InlineData(false, "administration")]
    public void AFormerInsideTreeRegistrationMigratesOnlyFromItsVerifiedCheckout(bool sources, string change)
    {
        string estate = CliHarness.TempDirectory("guard-inside-registration");
        using var probe = GuardProbe();
        string path = Path.Combine(probe.Repository, "inside tree");
        string parked = Path.Combine(probe.Root, "parked");
        try
        {
            Directory.CreateDirectory(path);
            string resource = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            RepositoryClones.Register(estateId, resource, path);
            string inventoryPath = EstateLocations.ClonesPath(estateId);
            byte[] before = File.ReadAllBytes(inventoryPath);
            var finding = Finding(Doctor(estate, "--repair-guard"), path);
            Assert.Equal("missing", finding.GetProperty("state").GetString());
            Assert.Contains($"sources clone <recorded-path> --resource {resource}", finding.GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllBytes(inventoryPath));
            string[] command = LegacyEnrollment(sources, estate, path, resource);

            if (change == "redirected")
            {
                Directory.Move(path, parked);
                EstateLinkJourneyTests.CreateDirectoryLink(path, parked);
                CheckRefusal("stale or unreadable");
                Directory.Delete(path);
                Directory.Move(parked, path);
            }
            else if (change == "replaced")
            {
                // Repopulate the recorded pathname with a repository of different provenance.
                Directory.Move(probe.Repository, parked);
                Directory.CreateDirectory(path);
                probe.Git("init", "-q", "-b", "main");
                probe.Git("config", "core.autocrlf", "false");
                probe.Git("commit", "--allow-empty", "-qm", "Different root commit");
                CheckRefusal(sources ? "root commit or remote differs" : "does not match a current repository");
                Directory.Move(probe.Repository, Path.Combine(probe.Root, "replacement"));
                Directory.Move(parked, probe.Repository);
            }
            else if (change == "administration")
            {
                string git = Path.Combine(probe.Repository, ".git");
                Directory.Move(git, parked);
                File.WriteAllText(git, "gitdir: " + parked + "\n");
                CheckRefusal("stale or unreadable");
                File.Delete(git);
                Directory.Move(parked, git);
            }

            CliHarness.Ok(command);
            var enrolled = Assert.Single(RepositoryClones.Known(estateId));
            Assert.True(enrolled.Registered);
            Assert.Equal(resource, enrolled.Repository);
            Assert.Equal(WorkspacePaths.Canonical(probe.Repository), enrolled.Path);
            Assert.NotNull(enrolled.Identity);
            Assert.Equal("present", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());

            void CheckRefusal(string reason)
            {
                CliHarness.Outcome refused = CliHarness.Run(command);
                Assert.Equal(2, refused.Code);
                Assert.Contains(reason, CliHarness.Unfold(refused.Err), StringComparison.Ordinal);
                Assert.Equal(before, File.ReadAllBytes(inventoryPath));
                Assert.False(File.Exists(Hook(probe.Repository)));
                Assert.False(File.Exists(Hook(parked)));
                Assert.False(File.Exists(Path.Combine(parked, "hooks", "pre-push")));
            }
        }
        finally
        {
            if (new DirectoryInfo(path).LinkTarget is not null) Directory.Delete(path);
            CliHarness.Delete(estate);
        }
    }

    private static string[] LegacyEnrollment(bool sources, string estate, string path, string resource)
        => sources ? ["--estate", estate, "sources", "clone", path, "--resource", resource]
            : ["--estate", estate, "changes", "guard", "--install", path, "--repository", resource];
}
