// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Processes;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed partial class GuardManagementTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void DoctorReportsTheRegisteredAndDisplacedClonesAndNamesEveryCoverageGap()
    {
        string estate = CliHarness.TempDirectory("guard-inventory");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            int records = Directory.GetFiles(Path.Combine(estate, "records"), "*.json", SearchOption.AllDirectories).Length;
            string replacement = Path.Combine(probe.Root, "replacement clone");
            probe.Git("clone", "--no-hardlinks", "--", probe.Repository, replacement);

            string config = Path.Combine(probe.Repository, ".git", "config");
            byte[] configuration = File.ReadAllBytes(config);
            CliHarness.Ok("--estate", estate, "sources", "clone", probe.Repository, "--resource", resource);
            File.WriteAllText(Hook(replacement), "#!/bin/sh\nexit 0\n");
            Assert.Equal(2, CliHarness.Run("--estate", estate, "sources", "clone", replacement, "--resource", resource).Code);
            Assert.True(Finding([Assert.Single(Doctor(estate))], probe.Repository).GetProperty("registered").GetBoolean());
            File.Delete(Hook(replacement));
            CliHarness.Ok("--estate", estate, "sources", "clone", replacement, "--resource", resource);
            Assert.Equal(configuration, File.ReadAllBytes(config));
            JsonElement[] findings = Doctor(estate);
            Assert.Equal(2, findings.Length);
            Assert.True(Finding(findings, replacement).GetProperty("registered").GetBoolean());
            Assert.False(Finding(findings, probe.Repository).GetProperty("registered").GetBoolean());
            Assert.All(findings, finding => Assert.Equal("present", finding.GetProperty("state").GetString()));
            Assert.All(findings, finding => Assert.Equal(resource, finding.GetProperty("repository").GetString()));

            File.Delete(Hook(replacement));
            probe.Git("config", "core.hooksPath", Path.Combine(probe.Root, "elsewhere"));
            var displaced = Finding(Doctor(estate, "--repair-guard"), probe.Repository);
            Assert.Equal("missing", displaced.GetProperty("state").GetString());
            Assert.Contains("core.hooksPath", displaced.GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.Equal("missing", Finding(Doctor(estate, "--repair-guard"), replacement).GetProperty("state").GetString());

            CliHarness.Delete(replacement);
            Assert.Equal("unavailable", Finding(Doctor(estate), replacement).GetProperty("state").GetString());
            Assert.Contains("guard     warning unavailable", CliHarness.Ok("--estate", estate, "doctor").Out, StringComparison.Ordinal);
            Assert.Equal(records, Directory.GetFiles(Path.Combine(estate, "records"), "*.json", SearchOption.AllDirectories).Length);
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void AdditionalCloneMatchesTheRepositoryAndKeepExistingRestoresTheOriginalHook()
    {
        string estate = CliHarness.TempDirectory("guard-additional");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string additional = Path.Combine(probe.Root, "additional");
            probe.Git("clone", "--no-hardlinks", "--", probe.Repository, additional);
            string hook = Hook(additional);
            byte[] original = WriteExistingHook(hook);

            CliHarness.Outcome withoutKeep = CliHarness.Run("--estate", estate, "changes", "guard", "--install", additional, "--repository", resource);
            Assert.Equal(2, withoutKeep.Code);
            Assert.Contains("--keep-existing", withoutKeep.Err, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllBytes(hook));
            JsonElement installed = CliHarness.Ok("--estate", estate, "--json", "changes", "guard", "--install", additional, "--keep-existing").Json;
            Assert.Equal(resource, installed.GetProperty("repository").GetString());
            Assert.Equal(original, File.ReadAllBytes(hook + ".before-vericairn"));
            Assert.Equal("present", Finding(Doctor(estate), additional).GetProperty("state").GetString());

            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", additional);
            Assert.Equal(original, File.ReadAllBytes(hook));
            Assert.False(File.Exists(hook + ".before-vericairn"));
            Assert.Empty(Doctor(estate));

            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", additional, "--keep-existing");
            Assert.True(File.Exists(hook + ".before-vericairn"));
            CliHarness.Delete(additional);
            CliHarness.Outcome unknownOption = CliHarness.Run("--estate", estate, "changes", "guard", "--remove", additional, "--inventory-only");
            Assert.NotEqual(0, unknownOption.Code);
            Assert.DoesNotContain("--inventory-only", CliHarness.Ok("changes", "guard", "--help").Out, StringComparison.Ordinal);
            CliHarness.Outcome refused = CliHarness.Run("--estate", estate, "--json", "changes", "guard", "--remove", additional);
            Assert.Equal(2, refused.Code);
            JsonElement problem = refused.Json.GetProperty("problem");
            Assert.Equal("guard.unavailable", problem.GetProperty("code").GetString());
            string message = problem.GetProperty("message").GetString()!;
            Assert.Contains(additional, message, StringComparison.Ordinal);
            Assert.Contains("must be present at that root", message, StringComparison.Ordinal);
            JsonElement absent = Finding(Doctor(estate), additional);
            Assert.Equal("unavailable", absent.GetProperty("state").GetString());
            Assert.Contains("clone is absent", absent.GetProperty("detail").GetString(), StringComparison.Ordinal);

            probe.Git("checkout", "--orphan", "different-root");
            probe.Git("commit", "--allow-empty", "-qm", "Different root commit");
            CliHarness.Outcome mismatched = CliHarness.Run("--estate", estate, "--json", "changes", "guard", "--install", probe.Repository, "--repository", resource);
            Assert.Equal(2, mismatched.Code);
            Assert.Equal("guard.remote", mismatched.Json.GetProperty("problem").GetProperty("code").GetString());
            Assert.False(File.Exists(Hook(probe.Repository)));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void SourceCloneHelpStatesTheSavedHookName()
    {
        string help = CliHarness.Ok("sources", "clone", "--help").Out;
        Assert.Matches(@"The\s+hook\s+sees\s+the\s+saved\s+copy's\s+path\s+as\s+its\s+name\.", help);
    }

    [Theory]
    [InlineData("sources", "clone")]
    [InlineData("changes", "guard")]
    public void KeepExistingHelpNamesTheWindowsArgumentCasesAndUnixRecoveryRoots(string family, string command)
    {
        string help = System.Text.RegularExpressions.Regex.Replace(CliHarness.Ok(family, command, "--help").Out, @"\s+", " ");
        Assert.Contains("quoted argument after about 8,186 bytes with MSYS=glob or MSYS unset", help, StringComparison.Ordinal);
        Assert.Contains("bracket pattern matching a file with MSYS=glob or MSYS unset", help, StringComparison.Ordinal);
        Assert.Contains("embedded double quotes with doubled trailing backslashes with MSYS=noglob", help, StringComparison.Ordinal);
        Assert.Contains("These five cases pass the argument check.", help, StringComparison.Ordinal);
        Assert.Contains("With MSYS=glob or MSYS unset, a bracket pattern matching two or more files expands into extra arguments.",
            help, StringComparison.Ordinal);
        Assert.Contains("The guard refuses without running the kept hook. Rename the remote or set MSYS=noglob and retry.",
            help, StringComparison.Ordinal);
        Assert.Contains("the clone's hooks directory and the current temporary root", help, StringComparison.Ordinal);
        Assert.Contains("a different temporary root when that root is used again", help, StringComparison.Ordinal);
    }

    [Fact]
    public void TheInstalledCommandJudgesAndRunsTheSavedHookInAMovedClone()
    {
        const string remote = "https://example.invalid/owner/widget.git";
        string estate = CliHarness.TempDirectory("guard-chain");
        using var probe = GuardProbe();
        try
        {
            probe.Git("remote", "add", "origin", remote);
            string resource = Adopt(estate, probe.Repository);
            WriteExistingHook(Hook(probe.Repository), "printf 'remote=<%s> address=<%s>\\n' \"$1\" \"$2\"");
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource, "--keep-existing");
            string moved = Path.Combine(probe.Root, "moved clone");
            Directory.Move(probe.Repository, moved);
            string old = Hook(probe.Repository) + ".before-vericairn";
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            WriteShellHook(old, "printf 'old location\\n'\nexit 19");

            ProcessResult refused = Invoke("https://example.invalid/owner/other.git");
            Assert.NotEqual(0, refused.ExitCode);
            Assert.Contains("guard.remote", refused.StandardError, StringComparison.Ordinal);
            string savedOutput = $"remote=<origin> address=<{remote}>";
            Assert.DoesNotContain(savedOutput, refused.StandardError, StringComparison.Ordinal);

            ProcessResult allowed = Invoke(remote);
            Assert.True(allowed.ExitCode == 0, allowed.StandardError);
            Assert.Contains(savedOutput, allowed.StandardError, StringComparison.Ordinal);
            Assert.DoesNotContain("old location", allowed.StandardError, StringComparison.Ordinal);

            ProcessResult Invoke(string address)
            {
                var start = new ProcessStartInfo("git")
                {
                    UseShellExecute = false, WorkingDirectory = moved,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                RepositoryProgramProbe.Allowlist(start);
                start.Environment[Vericairn.Records.Signing.VericairnHome.EnvironmentVariable] =
                    Vericairn.Records.Signing.VericairnHome.Path();
                foreach (string argument in new[] { "hook", "run", "pre-push", "--", "origin", address })
                    start.ArgumentList.Add(argument);
                return BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            }
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void RemovalKeepsAnExistingCheckoutThatGitCannotReadInTheInventory()
    {
        string estate = CliHarness.TempDirectory("guard-unreadable");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource);
            string hook = Hook(probe.Repository);
            byte[] installed = File.ReadAllBytes(hook);
            string head = Path.Combine(probe.Repository, ".git", "HEAD");
            File.Move(head, head + ".saved");

            Assert.Equal("unavailable", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());
            RefusesRemoval(estate, probe.Repository, "stale or unreadable");
            Assert.Equal(installed, File.ReadAllBytes(hook));
            Assert.Equal("unavailable", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());

            File.Move(head + ".saved", head);
            Assert.Equal("present", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());
        }
        finally { CliHarness.Delete(estate); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APathOnlyRegistrationCanEnrollAtTheRecordedRoot(bool sources)
    {
        string estate = CliHarness.TempDirectory("guard-path-upgrade");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            RepositoryClones.Register(estateId, resource, probe.Repository);
            string inventory = EstateLocations.ClonesPath(estateId);
            byte[] before = File.ReadAllBytes(inventory);

            JsonElement finding = Finding(Doctor(estate, "--repair-guard"), probe.Repository);
            Assert.True(finding.GetProperty("registered").GetBoolean());
            Assert.Equal("missing", finding.GetProperty("state").GetString());
            Assert.Contains($"sources clone <recorded-path> --resource {resource}", finding.GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllBytes(inventory));
            Assert.False(File.Exists(Hook(probe.Repository)));

            string[] command = sources
                ? ["sources", "clone", probe.Repository, "--resource", resource]
                : ["changes", "guard", "--install", probe.Repository, "--repository", resource];
            CliHarness.Ok(["--estate", estate, .. command]);

            RepositoryClones.KnownClone enrolled = Assert.Single(RepositoryClones.Known(estateId));
            Assert.True(enrolled.Registered);
            Assert.Equal(resource, enrolled.Repository);
            Assert.NotNull(enrolled.Identity);
            Assert.Equal("present", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void APathOnlyRegistrationWithDifferentProvenanceStaysUnbound()
    {
        string estate = CliHarness.TempDirectory("guard-path-provenance");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            RepositoryClones.Register(estateId, resource, probe.Repository);
            string inventory = EstateLocations.ClonesPath(estateId);
            byte[] before = File.ReadAllBytes(inventory);
            probe.Git("checkout", "--orphan", "different-root");
            probe.Git("commit", "--allow-empty", "-qm", "Different root commit");

            CliHarness.Outcome result = CliHarness.Run("--estate", estate, "sources", "clone",
                probe.Repository, "--resource", resource);
            Assert.Equal(2, result.Code);
            Assert.Contains("root commit or remote differs", CliHarness.Unfold(result.Err), StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllBytes(inventory));
            Assert.False(File.Exists(Hook(probe.Repository)));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void AParentComponentCannotNormalizeARedirectedPathToAKnownClone()
    {
        string estate = CliHarness.TempDirectory("guard-parent-path");
        using var probe = GuardProbe();
        string displaced = Path.Combine(probe.Root, "displaced");
        string alias = Path.Combine(probe.Root, "redirect");
        try
        {
            string resource = Adopt(estate, probe.Repository);
            probe.Git("clone", "--no-hardlinks", "--", probe.Repository, displaced);
            CliHarness.Ok("--estate", estate, "sources", "clone", displaced, "--resource", resource);
            CliHarness.Ok("--estate", estate, "sources", "clone", probe.Repository, "--resource", resource);
            byte[] registeredHook = File.ReadAllBytes(Hook(probe.Repository));
            byte[] displacedHook = File.ReadAllBytes(Hook(displaced));
            string inventory = EstateLocations.ClonesPath(EstateId(estate));
            byte[] entries = File.ReadAllBytes(inventory);
            string target = Directory.CreateDirectory(Path.Combine(displaced, "nested")).FullName;
            EstateLinkJourneyTests.CreateDirectoryLink(alias, target);

            RefusesRemoval(estate, Path.Combine(alias, "..", Path.GetFileName(displaced)), "ambiguous components");
            Assert.Equal(registeredHook, File.ReadAllBytes(Hook(probe.Repository)));
            Assert.Equal(displacedHook, File.ReadAllBytes(Hook(displaced)));
            Assert.Equal(entries, File.ReadAllBytes(inventory));
        }
        finally
        {
            if (new DirectoryInfo(alias).LinkTarget is not null) Directory.Delete(alias);
            CliHarness.Delete(estate);
        }
    }

    [Fact]
    public void WindowsCaseSensitiveNamesHaveIndependentGuardInventoryRows()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("This exercises a Windows case-sensitive directory.");
        string estate = CliHarness.TempDirectory("guard-sensitive-path");
        using var probe = GuardProbe();
        try
        {
            string caseSensitive = Directory.CreateDirectory(Path.Combine(probe.Root, "sensitive")).FullName;
            var start = new ProcessStartInfo("fsutil")
            {
                WorkingDirectory = probe.Root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            const string unlistedMarker = "VERICAIRN_TEST_FSUTIL_UNLISTED";
            start.Environment[unlistedMarker] = "fixture";
            RepositoryProgramProbe.Allowlist(start);
            Assert.False(start.Environment.ContainsKey(unlistedMarker), "The helper retained an unlisted fixture marker.");
            foreach (string argument in new[] { "file", "setCaseSensitiveInfo", caseSensitive, "enable" })
                start.ArgumentList.Add(argument);
            ProcessResult flag = BoundedProcess.Run(start, TestTiming.HangTimeout,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(flag is { Outcome: ProcessOutcome.Exited, ExitCode: 0 },
                $"The case-sensitivity helper reported {flag.Outcome}/{flag.ExitCode}.");

            string resource = Adopt(estate, probe.Repository);
            string upper = Path.Combine(caseSensitive, "Clone");
            string lower = Path.Combine(caseSensitive, "clone");
            foreach (string path in new[] { upper, lower })
            {
                probe.Git("clone", "--no-hardlinks", "--", probe.Repository, path);
                CliHarness.Ok("--estate", estate, "changes", "guard", "--install", path, "--repository", resource);
            }
            Assert.Equal(2, Doctor(estate).Length);
            byte[] survivingHook = File.ReadAllBytes(Hook(lower));
            RefusesRemoval(estate, Path.Combine(caseSensitive, "CLONE"), "not known");
            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", upper, "--repository", resource);
            Assert.False(File.Exists(Hook(upper)));
            Assert.Equal(survivingHook, File.ReadAllBytes(Hook(lower)));
            Assert.Equal("clone", Path.GetFileName(Assert.Single(Doctor(estate)).GetProperty("path").GetString()));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void AFailedInventoryWriteAfterRestorationCanRetryOnlyForTheVerifiedHook()
    {
        string estate = CliHarness.TempDirectory("guard-remove-retry");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            string inventoryPath = EstateLocations.ClonesPath(estateId);
            string hook = Hook(probe.Repository);
            byte[] original = WriteExistingHook(hook);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource, "--keep-existing");
            using (var inventory = RepositoryClones.OpenInventory(estateId))
            {
                RepositoryClones.KnownClone row = Assert.Single(inventory.RemovalRows());
                Exception? failure;
                try
                {
                    failure = Record.Exception(() => GuardManagement.RemoveGuard(inventory, estate, resource, [row], () =>
                    {
                        Assert.Equal(original, File.ReadAllBytes(hook));
                        File.Move(inventoryPath, inventoryPath + ".held");
                        Directory.CreateDirectory(inventoryPath);
                    }));
                }
                finally
                {
                    if (File.Exists(inventoryPath + ".held"))
                    {
                        Directory.Delete(inventoryPath);
                        File.Move(inventoryPath + ".held", inventoryPath);
                    }
                }
                Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
            }

            byte[] pending = File.ReadAllBytes(inventoryPath);
            Assert.Contains("removal is pending", Assert.Single(Doctor(estate, "--repair-guard")).GetProperty("detail").GetString(),
                StringComparison.Ordinal);
            Assert.False(File.Exists(hook + ".before-vericairn"));
            File.Move(hook, hook + ".verified");
            File.Copy(hook + ".verified", hook);

            RefusesRemoval(estate, probe.Repository, "saved");
            Assert.Equal(pending, File.ReadAllBytes(inventoryPath));
            Assert.Equal(original, File.ReadAllBytes(hook));
            File.Move(hook + ".verified", hook, overwrite: true);

            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", probe.Repository, "--repository", resource);
            Assert.Empty(Doctor(estate));
            Assert.Equal(original, File.ReadAllBytes(hook));
            Assert.DoesNotContain("guard-removals", File.ReadAllText(inventoryPath), StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(estate); }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void RemovalOfAStaleRecordedPathLeavesTheReplacementAndBothInventoriesAlone(bool tracked, bool redirect)
    {
        string estate = CliHarness.TempDirectory("guard-path");
        using var probe = GuardProbe();
        string recorded = probe.Repository;
        string moved = Path.Combine(probe.Root, "moved");
        string replacement = Path.Combine(probe.Root, "replacement");
        try
        {
            string resource = Adopt(estate, recorded);
            probe.Git("clone", "--no-hardlinks", "--", recorded, replacement);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", recorded, "--repository", resource);
            if (tracked)
                CliHarness.Ok("--estate", estate, "changes", "guard", "--install", replacement, "--repository", resource);
            else
                File.Copy(Hook(recorded), Hook(replacement));

            string inventory = EstateLocations.ClonesPath(EstateId(estate));
            byte[] entries = File.ReadAllBytes(inventory);
            byte[] original = File.ReadAllBytes(Hook(recorded));
            byte[] other = File.ReadAllBytes(Hook(replacement));
            Directory.Move(recorded, moved);
            if (redirect)
                EstateLinkJourneyTests.CreateDirectoryLink(recorded, replacement);
            else
                Directory.Move(replacement, recorded);

            RefusesRemoval(estate, recorded, "stale or unreadable");
            CliHarness.Outcome enrollment = CliHarness.Run("--estate", estate, "changes", "guard", "--install", recorded, "--repository", resource);
            Assert.Equal(2, enrollment.Code);
            Assert.Contains("stale or unreadable", enrollment.Err, StringComparison.Ordinal);
            CliHarness.Outcome registration = CliHarness.Run("--estate", estate, "sources", "clone", recorded, "--resource", resource);
            Assert.Equal(2, registration.Code);
            Assert.Contains("stale or unreadable", registration.Err, StringComparison.Ordinal);
            JsonElement[] findings = Doctor(estate, "--repair-guard");
            Assert.Equal(tracked ? 2 : 1, findings.Length);
            Assert.Equal("unavailable", Finding(findings, recorded).GetProperty("state").GetString());
            Assert.Equal(original, File.ReadAllBytes(Hook(moved)));
            Assert.Equal(other, File.ReadAllBytes(Hook(redirect ? replacement : recorded)));
            Assert.Equal(entries, File.ReadAllBytes(inventory));
            if (tracked) Assert.Equal("present", Finding(findings, replacement).GetProperty("state").GetString());
        }
        finally
        {
            if (redirect && new DirectoryInfo(recorded).LinkTarget is not null) Directory.Delete(recorded);
            CliHarness.Delete(estate);
        }
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("install")]
    [InlineData("register")]
    public void AnUnrecordedDirectoryAliasCannotSelectAKnownCheckout(string action)
    {
        string estate = CliHarness.TempDirectory("guard-unknown-alias");
        using var probe = GuardProbe();
        string alias = Path.Combine(probe.Root, "unrecorded alias");
        try
        {
            string resource = Adopt(estate, probe.Repository);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource);
            byte[] installed = File.ReadAllBytes(Hook(probe.Repository));
            string inventory = EstateLocations.ClonesPath(EstateId(estate));
            byte[] entries = File.ReadAllBytes(inventory);
            EstateLinkJourneyTests.CreateDirectoryLink(alias, probe.Repository);

            string[] command = action switch
            {
                "remove" => ["changes", "guard", "--remove", alias, "--repository", resource],
                "install" => ["changes", "guard", "--install", alias, "--repository", resource],
                _ => ["sources", "clone", alias, "--resource", resource],
            };
            CliHarness.Outcome result = CliHarness.Run(["--estate", estate, .. command]);
            Assert.Equal(2, result.Code);
            if (action == "remove") Assert.Contains("not known", result.Err, StringComparison.Ordinal);
            Assert.Equal(installed, File.ReadAllBytes(Hook(probe.Repository)));
            Assert.Equal(entries, File.ReadAllBytes(inventory));
        }
        finally
        {
            if (new DirectoryInfo(alias).LinkTarget is not null) Directory.Delete(alias);
            CliHarness.Delete(estate);
        }
    }

    [Fact]
    public void DoctorAndRemovalRefuseAdministrationRedirectedIndependentlyOfTheCheckout()
    {
        string estate = CliHarness.TempDirectory("guard-admin-path");
        using var probe = GuardProbe();
        try
        {
            string recorded = probe.Repository;
            string resource = Adopt(estate, recorded);
            string replacement = Path.Combine(probe.Root, "other");
            probe.Git("clone", "--no-hardlinks", "--", recorded, replacement);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", recorded, "--repository", resource);
            byte[] prior = File.ReadAllBytes(Hook(recorded));
            File.Copy(Hook(recorded), Hook(replacement));

            string administration = Path.Combine(recorded, ".git");
            string moved = Path.Combine(recorded, "moved-admin");
            Directory.Move(administration, moved);
            File.WriteAllText(administration, "gitdir: ../other/.git\n");

            Assert.Equal("unavailable", Finding(Doctor(estate, "--repair-guard"), recorded).GetProperty("state").GetString());
            RefusesRemoval(estate, recorded, "stale or unreadable");
            Assert.Equal(prior, File.ReadAllBytes(Hook(replacement)));
            Assert.Equal(prior, File.ReadAllBytes(Path.Combine(moved, "hooks", "pre-push")));
            Assert.Single(Doctor(estate));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void RemovalPreservesTrackingAndTheSavedHookWhenTheShimIsMissing()
    {
        string estate = CliHarness.TempDirectory("guard-orphan");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string hook = Hook(probe.Repository);
            byte[] original = WriteExistingHook(hook);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource, "--keep-existing");
            File.Delete(hook);

            RefusesRemoval(estate, probe.Repository, "saved");
            Assert.Equal(original, File.ReadAllBytes(hook + ".before-vericairn"));
            Assert.False(File.Exists(hook));
            Assert.Equal("missing", Finding(Doctor(estate), probe.Repository).GetProperty("state").GetString());
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void AdditionalInstallLeavesTheOriginalHookAloneWhenTheInventoryCannotBeWritten()
    {
        string estate = CliHarness.TempDirectory("guard-inventory-unwritable");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string inventory = EstateLocations.ClonesPath(EstateId(estate));
            Directory.CreateDirectory(Path.GetDirectoryName(inventory)!);
            string hook = Hook(probe.Repository);
            byte[] original = WriteExistingHook(hook);

            using (File.Open(inventory + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                Assert.Equal(2, CliHarness.Run("--estate", estate, "changes", "guard", "--install", probe.Repository,
                    "--repository", resource, "--keep-existing").Code);

            Assert.Equal(original, File.ReadAllBytes(hook));
            Assert.False(File.Exists(hook + ".before-vericairn"));
            Assert.Empty(Doctor(estate));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void FailedAutomaticInstallKeepsThePreviousSourceRegistrationAndGuard()
    {
        string estate = CliHarness.TempDirectory("guard-install-unwritable");
        using var probe = GuardProbe();
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string replacement = Path.Combine(probe.Root, "replacement");
            probe.Git("clone", "--no-hardlinks", "--", probe.Repository, replacement);
            CliHarness.Ok("--estate", estate, "sources", "clone", probe.Repository, "--resource", resource);
            byte[] original = File.ReadAllBytes(Hook(probe.Repository));
            string hooks = Path.GetDirectoryName(Hook(replacement))!;
            CliHarness.Delete(hooks);
            File.WriteAllText(hooks, "This entry prevents creating the hooks directory.");

            Assert.Equal(2, CliHarness.Run("--estate", estate, "sources", "clone", replacement, "--resource", resource).Code);

            Assert.True(Finding(Doctor(estate), probe.Repository).GetProperty("registered").GetBoolean());
            Assert.Equal(original, File.ReadAllBytes(Hook(probe.Repository)));
            Assert.Equal("This entry prevents creating the hooks directory.", File.ReadAllText(hooks));
            Assert.False(File.Exists(Hook(replacement)));
        }
        finally { CliHarness.Delete(estate); }
    }

    private static void RefusesRemoval(string estate, string path, string detail)
    {
        CliHarness.Outcome result = CliHarness.Run("--estate", estate, "--json", "changes", "guard", "--remove", path);
        Assert.Equal(2, result.Code);
        JsonElement problem = result.Json.GetProperty("problem");
        Assert.Equal("guard.unavailable", problem.GetProperty("code").GetString());
        Assert.Contains(detail, problem.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    private static string EstateId(string root)
    {
        using EstateService reader = EstateService.OpenReadOnly(root);
        return reader.Health().Estate;
    }

    [Fact]
    public void MachineGlobalHooksPathShadowsTheGuardAndPreventsAnInstall()
    {
        string estate = CliHarness.TempDirectory("guard-global");
        using var probe = GuardProbe();
        const string variable = "GIT_CONFIG_GLOBAL";
        string? previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            string resource = Adopt(estate, probe.Repository);
            CliHarness.Ok("--estate", estate, "sources", "clone", probe.Repository, "--resource", resource);
            string installed = File.ReadAllText(Hook(probe.Repository));
            string settings = Path.Combine(probe.Root, "global-config");
            File.WriteAllText(settings, "[core]\n    hooksPath = elsewhere\n");
            Environment.SetEnvironmentVariable(variable, settings);

            JsonElement finding = Finding(Doctor(estate, "--repair-guard"), probe.Repository);
            Assert.Equal("missing", finding.GetProperty("state").GetString());
            Assert.Contains("core.hooksPath", finding.GetProperty("detail").GetString(), StringComparison.Ordinal);
            CliHarness.Outcome install = CliHarness.Run("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", resource);
            Assert.Equal(2, install.Code);
            Assert.Contains("core.hooksPath", install.Err, StringComparison.Ordinal);
            Assert.Equal(installed, File.ReadAllText(Hook(probe.Repository)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            CliHarness.Delete(estate);
        }
    }

    [Fact]
    public void DoctorNamesTheDeclaredOffStateAndItsReason()
    {
        CliHarness.EnsureHome();
        using var probe = GuardProbe();
        using var estate = new TestEstate(3);
        string repository = estate.Add("resource", estate.OperatorId, """
            {"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}
            """).Id;
        RepositoryClones.Register(estate.Estate.Id, repository, probe.Repository);
        const string reason = "The operator approved a temporary exception.";
        var signer = estate.AdmitFileSigner();
        string decision = estate.Add("decision", estate.OperatorId, $$"""
            {"title":"Guard decision","statement":"Approve the exception.","summary":"Temporary exception.","synthesis":"For this fixture.","effects":["Approve the guard relaxation."],"affects":[],"decidedBy":"{{estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":[]}
            """, signer: signer).Id;
        estate.Add("product", estate.OperatorId, $$"""
            {"name":"Widget","slug":"widget","summary":"A widget.",
             "editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"repositories":[{"key":"code","role":"code","provider":"github-pull-requests",
                "repository":"{{repository}}","target":"main","requiredChecks":[],
                "settings":{"requiresReader":true,"guard":{"state":"off"} },
                "relaxations":[{"setting":"guard.state","reason":"{{reason}}","decision":"{{decision}}"}]}]} }
            """, signer: signer);

        JsonElement finding = Finding(Doctor(estate.Root), probe.Repository);
        Assert.Equal("off", finding.GetProperty("state").GetString());
        Assert.Contains(reason, finding.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Contains("The hook is missing", finding.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("github", "example/fixture", "git@github.com:Example/Fixture.git", true)]
    [InlineData("github", "example/fixture", "https://github.com/example/other.git", false)]
    [InlineData("url", "https://example.invalid/git/fixture", "https://example.invalid/git/fixture", true)]
    [InlineData("url", "https://example.invalid/git/fixture", "https://example.invalid/git/other", false)]
    public void AResourceWithoutARootCommitMatchesItsRecordedRemote(string kind, string declared, string observed, bool expected)
    {
        JsonElement body = JsonSerializer.SerializeToElement(new { body = new { kind = "repository", location = new Dictionary<string, string> { [kind] = declared } } });
        var resource = new RecordResponse("records/resource/fixture", "repository", "resource", "hash", true, body);
        var observation = new RepositoryObservation(Commit, "main", observed, Commit, true, 0, 0, [], [], "2026-01-01T00:00:00Z");
        var registry = new ProviderRegistry();
        SoftwareGuardDestinations.Register(registry);
        Assert.Equal(expected, GuardManagement.Matches(registry, resource, observation));
    }

    [Fact]
    public void EnrollmentUsesAnIndependentlyRegisteredDestinationCapability()
    {
        JsonElement envelope = JsonSerializer.SerializeToElement(new
        {
            body = new { kind = "repository", location = new { url = "https://press.example.invalid/books/first" } },
        });
        var resource = new RecordResponse("records/resource/fixture", "repository", "resource", "hash", true, envelope);
        var observation = new RepositoryObservation(Commit, "main", "https://press.example.invalid/edition/first", Commit,
            true, 0, 0, [], [], "2026-01-01T00:00:00Z");
        var registry = new ProviderRegistry();
        SoftwareGuardDestinations.Register(registry);

        Assert.False(GuardManagement.Matches(registry, resource, observation));
        Assert.True(registry.RegisterIfAbsent(new EnrollmentBookDestination()));
        Assert.Null(registry.PullRequests("book-editions"));
        Assert.True(GuardManagement.Matches(registry, resource, observation));
        Assert.False(GuardManagement.Matches(registry, resource,
            observation with { Remote = "https://press.example.invalid/edition/other" }));
    }

    private sealed class EnrollmentBookDestination : IGuardDestinationProvider
    {
        public string Provider => "book-editions";

        public GuardDestination? Resolve(JsonElement location) => null;

        public bool LocationsMatch(JsonElement first, JsonElement second) => false;

        public bool MatchesSource(JsonElement location, string identity, string? address) => location.GetProperty("url").ValueEquals("https://press.example.invalid/books/first")
            && address == "https://press.example.invalid/edition/first";

        public string? MatchGuardAddress(string expectedAddress, string suppliedAddress) => null;
    }

    private static string Adopt(string root, string repository)
    {
        string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Guard", "--slug", "guard",
            "--purpose", "Guard tests.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit)
            .Json.GetProperty("operator").GetString()!;
        return CliHarness.Ok("--estate", root, "--json", "sources", "adopt", repository, "--by", op, "--name", "Fixture", "--role", "Guarded source")
            .Json.GetProperty("resource").GetProperty("id").GetString()!;
    }

    private static JsonElement[] Doctor(string estate, params string[] options)
        => CliHarness.Ok(["--estate", estate, "--json", "doctor", .. options]).Json.GetProperty("guard").EnumerateArray().ToArray();

    private static JsonElement Finding(JsonElement[] findings, string path)
        => Assert.Single(findings, f => string.Equals(Path.GetFileName(f.GetProperty("path").GetString()),
            Path.GetFileName(path), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    private static RepositoryProgramProbe GuardProbe()
    {
        // Keep macOS system aliases in the test inputs. Other redirected roots are intentionally refused.
        string temporary = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        string physical = WorkspacePaths.Canonical(temporary);
        if (OperatingSystem.IsMacOS() && RegularFileHandle.ResolveMacSystemAlias(temporary) == physical)
            physical = temporary;
        return new RepositoryProgramProbe(RepositoryProgramProbe.Hooks, physical);
    }

    private static string Hook(string path) => Path.Combine(path, ".git", "hooks", "pre-push");

    private static byte[] WriteExistingHook(string path, string shellBody = "exit 0")
    {
        if (OperatingSystem.IsWindows()) WriteShellHook(path, shellBody);
        else NativeSavedHookProbe.Write(path);
        return File.ReadAllBytes(path);
    }

    private static void WriteShellHook(string path, string body)
    {
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
