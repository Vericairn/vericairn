// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    [Fact]
    public void KilledRemovalRequiresTheRecordedCloneBeforeCompleting()
    {
        string estate = CliHarness.TempDirectory("guard-killed-removal");
        using var probe = GuardProbe();
        try
        {
            string repository = Adopt(estate, probe.Repository);
            string hook = Hook(probe.Repository);
            WriteShellHook(hook, "exit 0");
            byte[] original = File.ReadAllBytes(hook);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", repository, "--keep-existing");
            string inventory = EstateLocations.ClonesPath(EstateId(estate));

            InterruptGuardChild(probe.Root, inventory, estate, repository, probe.Repository, "restored", nameof(GuardRemovalChild));

            Assert.Equal(original, File.ReadAllBytes(hook));
            Assert.False(File.Exists(hook + ".before-vericairn"));
            Assert.Contains("removal is pending", Assert.Single(Doctor(estate, "--repair-guard")).GetProperty("detail").GetString(),
                StringComparison.Ordinal);
            byte[] pendingInventory = File.ReadAllBytes(inventory);
            string moved = Path.Combine(probe.Root, "moved repository");
            Directory.Move(probe.Repository, moved);
            Assert.Equal("unavailable", Assert.Single(Doctor(estate)).GetProperty("state").GetString());
            CliHarness.Outcome refused = CliHarness.Run("--estate", estate, "changes", "guard", "--remove", probe.Repository);
            Assert.Equal(2, refused.Code);
            Assert.Contains(probe.Repository, refused.Err, StringComparison.Ordinal);
            Assert.Contains("must be present", refused.Err, StringComparison.Ordinal);
            Assert.Equal(pendingInventory, File.ReadAllBytes(inventory));
            Assert.Equal(original, File.ReadAllBytes(Hook(moved)));

            Directory.Move(moved, probe.Repository);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", probe.Repository, "--repository", repository);
            Assert.Empty(Doctor(estate));
            Assert.Equal(original, File.ReadAllBytes(hook));
            Assert.DoesNotContain("guard-removals", File.ReadAllText(inventory), StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(estate); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateMoveLeavesRemovalEvidenceUntilTheCheckoutIsRestored(bool administrationOnly)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("This exercises a POSIX rename while the restored hook is open.");
        string estate = CliHarness.TempDirectory("guard-late-removal");
        using var probe = GuardProbe();
        try
        {
            string repository = Adopt(estate, probe.Repository);
            string estateId = EstateId(estate);
            string inventoryPath = EstateLocations.ClonesPath(estateId);
            string hook = Hook(probe.Repository);
            byte[] original = WriteExistingHook(hook);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", probe.Repository, "--repository", repository, "--keep-existing");
            string live = administrationOnly ? Path.Combine(probe.Repository, ".git") : probe.Repository;
            string moved = Path.Combine(probe.Root, "moved directory");
            byte[]? pending = null;
            using (var inventory = RepositoryClones.OpenInventory(estateId))
            {
                RepositoryClones.KnownClone row = Assert.Single(inventory.RemovalRows());
                ProviderRefusedException failure = Assert.Throws<ProviderRefusedException>(() =>
                    GuardManagement.RemoveGuard(inventory, estate, repository, [row], () =>
                    {
                        Assert.Equal(original, File.ReadAllBytes(hook));
                        pending = File.ReadAllBytes(inventoryPath);
                        Directory.Move(live, moved);
                    }));
                Assert.Contains("stale or unreadable", failure.Message, StringComparison.Ordinal);
            }
            Assert.NotNull(pending);
            Assert.Equal(pending, File.ReadAllBytes(inventoryPath));
            Assert.True(Assert.Single(RepositoryClones.Known(estateId)).RemovalPending);
            Assert.Equal(original, File.ReadAllBytes(administrationOnly ? Path.Combine(moved, "hooks", "pre-push") : Hook(moved)));

            Directory.Move(moved, live);
            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", probe.Repository, "--repository", repository);
            Assert.Empty(RepositoryClones.Known(estateId));
            Assert.Equal(original, File.ReadAllBytes(hook));
        }
        finally { CliHarness.Delete(estate); }
    }

    [Fact]
    public void GuardRemovalChild()
    {
        GuardChild? child = ReadGuardChild();
        if (child is null) return;
        using var inventory = new RepositoryClones.Inventory(child.Inventory);
        RepositoryClones.KnownClone row = Assert.Single(inventory.RemovalRows());
        GuardManagement.RemoveGuard(inventory, child.Estate, child.Repository, [row], () => child.Checkpoint("restored"));
        Assert.Fail("The parent must terminate the child after restoration.");
    }
}
