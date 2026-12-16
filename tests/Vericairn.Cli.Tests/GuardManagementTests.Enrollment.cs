// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

public sealed partial class GuardManagementTests
{
    private const string GuardChildReady = "VERICAIRN_TEST_GUARD_READY";
    private const string GuardChildInventory = "VERICAIRN_TEST_GUARD_INVENTORY";
    private const string GuardChildEstate = "VERICAIRN_TEST_GUARD_ESTATE";
    private const string GuardChildRepository = "VERICAIRN_TEST_GUARD_REPOSITORY";
    private const string GuardChildCheckout = "VERICAIRN_TEST_GUARD_CHECKOUT";
    private const string GuardChildStep = "VERICAIRN_TEST_GUARD_STEP";

    public static TheoryData<string, bool, bool> EnrollmentInterruptions()
    {
        var rows = new TheoryData<string, bool, bool>();
        foreach (string step in new[] { "inventory-pending", "staging", "stage-created", "stage-opened", "published" })
        foreach (bool source in new[] { false, true })
        foreach (bool aliased in new[] { false, true })
            rows.Add(step, source, aliased);
        return rows;
    }

    [Theory]
    [MemberData(nameof(EnrollmentInterruptions))]
    public void KilledFirstEnrollmentIsDiscoverableAsPendingAndCanBeRetried(string step, bool source, bool aliased)
    {
        string estate = CliHarness.TempDirectory("guard-enroll");
        using var probe = GuardProbe();
        string rootAlias = Path.Combine(estate, "checkout alias");
        try
        {
            string physicalRoot = WorkspacePaths.Canonical(probe.Root);
            if (aliased) EstateLinkJourneyTests.CreateDirectoryLink(rootAlias, physicalRoot);
            string expectedRoot = aliased ? rootAlias : physicalRoot;
            string fixtureRoot = aliased ? probe.Root : physicalRoot;
            string previous = Path.Combine(fixtureRoot, Path.GetFileName(probe.Repository));
            string resource = Adopt(estate, previous);
            CliHarness.Ok("--estate", estate, "sources", "clone", previous, "--resource", resource);
            string checkout = Path.Combine(fixtureRoot, "candidate");
            probe.Git("clone", "--no-hardlinks", "--", previous, checkout);
            string estateId = EstateId(estate);
            string hooks = Path.GetDirectoryName(Hook(checkout))!;
            string inventory = EstateLocations.ClonesPath(estateId);
            InterruptGuardChild(probe.Root, inventory, estate, resource, checkout, step,
                source ? nameof(FirstSourceEnrollmentChild) : nameof(FirstAdditionalEnrollmentChild));

            string original = WorkspacePaths.Canonical(Path.Combine(expectedRoot, Path.GetFileName(probe.Repository)));
            Assert.Equal(original, RepositoryClones.Find(estateId, resource));
            if (step == "inventory-pending")
            {
                byte[] originalInventory = File.ReadAllBytes(inventory);
                CliHarness.Outcome wrong = source
                    ? CliHarness.Run("--estate", estate, "changes", "guard", "--install", checkout, "--repository", resource)
                    : CliHarness.Run("--estate", estate, "sources", "clone", checkout, "--resource", resource);
                Assert.Equal(2, wrong.Code);
                Assert.Contains("a different guard enrollment is pending", wrong.Err, StringComparison.Ordinal);
                using (var pendingInventory = RepositoryClones.OpenInventory(estateId))
                {
                    var (location, _) = GuardManagement.LocateEnrollment(pendingInventory, checkout);
                    Assert.Throws<ProviderRefusedException>(() => GuardManagement.InstallGuard(pendingInventory, estate,
                        "other-repository", location, keepExisting: false, registration: null, publish: () => Assert.Fail("An unmatched resource reached publication.")));
                    Assert.Throws<ProviderRefusedException>(() => GuardManagement.InstallGuard(pendingInventory, estate,
                        resource, location, keepExisting: true, registration: source ? resource : null, publish: () => Assert.Fail("Unmatched consent reached publication.")));
                }
                Assert.Equal(originalInventory, File.ReadAllBytes(inventory));
            }
            Assert.True(Assert.Single(RepositoryClones.Known(estateId), row => !row.Registered).EnrollmentPending);
            Assert.Equal(step != "inventory-pending", File.Exists(Path.Combine(hooks, "pre-push.vericairn-staging")));
            Assert.Equal(step is "stage-opened" or "published", File.Exists(Path.Combine(hooks, "pre-push.vericairn-intent")));
            Assert.Equal(step == "published", File.Exists(Hook(checkout)));
            JsonElement pending = Finding(Doctor(estate, "--repair-guard"), checkout);
            Assert.Equal("missing", pending.GetProperty("state").GetString());
            Assert.Contains("enrollment is pending", pending.GetProperty("detail").GetString(), StringComparison.Ordinal);
            Assert.Equal(step == "published", File.Exists(Hook(checkout)));

            string expectedCheckout = Path.Combine(expectedRoot, Path.GetFileName(checkout));
            string[] RetryArgs(string path) => source
                ? ["--estate", estate, "sources", "clone", path, "--resource", resource]
                : ["--estate", estate, "changes", "guard", "--install", path, "--repository", resource];
            if (aliased)
            {
                byte[] pendingInventory = File.ReadAllBytes(inventory);
                Assert.Equal(2, CliHarness.Run(RetryArgs(expectedCheckout)).Code);
                Assert.Equal(pendingInventory, File.ReadAllBytes(inventory));
            }
            string verifiedCheckout = WorkspacePaths.Canonical(expectedCheckout);
            CliHarness.Ok(RetryArgs(checkout));

            Assert.Equal(source ? verifiedCheckout : original, RepositoryClones.Find(estateId, resource));
            Assert.All(RepositoryClones.Known(estateId), row => Assert.False(row.EnrollmentPending));
            Assert.All(Doctor(estate), row => Assert.Equal("present", row.GetProperty("state").GetString()));
            Assert.False(File.Exists(Path.Combine(hooks, "pre-push.vericairn-staging")));
            Assert.False(File.Exists(Path.Combine(hooks, "pre-push.vericairn-intent")));
        }
        finally
        {
            if (new DirectoryInfo(rootAlias).LinkTarget is not null) Directory.Delete(rootAlias);
            CliHarness.Delete(estate);
        }
    }

    [Fact]
    public void FirstSourceEnrollmentChild() => RunEnrollmentChild(source: true);

    [Fact]
    public void FirstAdditionalEnrollmentChild() => RunEnrollmentChild(source: false);

    private static void RunEnrollmentChild(bool source)
    {
        GuardChild? child = ReadGuardChild();
        if (child is null) return;
        using var inventory = new RepositoryClones.Inventory(child.Inventory);
        var (location, _) = GuardManagement.LocateEnrollment(inventory, child.Checkout);
        GuardManagement.InstallGuard(inventory, child.Estate, child.Repository, location, keepExisting: false,
            registration: source ? child.Repository : null, publish: () =>
            {
                if (source) inventory.Register(child.Repository, location.Root, child.Repository, location.Identity);
            }, checkpoint: child.Checkpoint);
        Assert.Fail("The enrollment did not stop at the checkpoint.");
    }

    private sealed record GuardChild(string Ready, string Inventory, string Estate, string Repository, string Checkout, string Step)
    {
        internal void Checkpoint(string step)
        {
            if (step != Step) return;
            File.WriteAllText(Ready, "ready");
            using var stopped = new ManualResetEventSlim();
            stopped.Wait(TimeSpan.FromMinutes(1));
            Assert.Fail("The parent did not terminate the child at the checkpoint.");
        }
    }

    private static GuardChild? ReadGuardChild()
        => Environment.GetEnvironmentVariable(GuardChildReady) is { } ready
            ? new(ready, Environment.GetEnvironmentVariable(GuardChildInventory)!, Environment.GetEnvironmentVariable(GuardChildEstate)!,
                Environment.GetEnvironmentVariable(GuardChildRepository)!, Environment.GetEnvironmentVariable(GuardChildCheckout)!,
                Environment.GetEnvironmentVariable(GuardChildStep)!)
            : null;

    private static void InterruptGuardChild(string scratchRoot, string inventoryPath, string estate, string repository,
        string checkout, string step, string childMethod)
    {
        string ready = Path.Combine(scratchRoot, "guard-checkpoint");
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        RepositoryProgramProbe.Allowlist(info);
        info.ArgumentList.Add(typeof(GuardManagementTests).Assembly.Location);
        info.ArgumentList.Add("--filter-method");
        info.ArgumentList.Add(typeof(GuardManagementTests).FullName + "." + childMethod);
        info.Environment[GuardChildReady] = ready;
        info.Environment[GuardChildInventory] = inventoryPath;
        info.Environment[GuardChildEstate] = estate;
        info.Environment[GuardChildRepository] = repository;
        info.Environment[GuardChildCheckout] = checkout;
        info.Environment[GuardChildStep] = step;
        using Process child = Process.Start(info)!;
        Task output = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        Task errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => File.Exists(ready) || child.HasExited, TimeSpan.FromSeconds(30)),
                "The guard child did not reach its checkpoint.");
            Assert.False(child.HasExited, "The guard child exited before its checkpoint.");
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            Assert.True(child.WaitForExit(10_000));
            Task.WhenAll(output, errors).GetAwaiter().GetResult();
        }
    }
}
