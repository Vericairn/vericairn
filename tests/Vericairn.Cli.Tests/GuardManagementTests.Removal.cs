// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    [Fact]
    public void KilledRemovalRequiresTheRecordedCloneBeforeCompleting()
    {
        string estate = CliHarness.TempDirectory("guard-killed-removal");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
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
