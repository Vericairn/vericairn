// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[CollectionDefinition("platform home lookup", DisableParallelization = true)]
public sealed class PlatformHomeLookupTestGroup;

// The working directory and the test assembly's active home are process-wide.
[Collection("platform home lookup")]
public sealed class PlatformHomeLookupTests
{
    [Theory]
    [InlineData("")]
    [InlineData("relative-profile")]
    public void CheckAndStatusRefuseAnInvalidProfileWithoutAnExplicitHome(string profile)
    {
        using var estate = new TestEstate(recordFormat: 3);
        using var lookup = new ProfileInEstate(estate.Root, profile, activeHome: null);
        string[] before = EstateEntries();

        var check = Record.Exception(() => Check(estate.Root));
        var status = Record.Exception(() => Status(estate.Root));

        Assert.Equal(before, EstateEntries());
        Assert.Contains("Set VERICAIRN_HOME to an absolute directory outside the estate", Assert.IsType<IOException>(check).Message, StringComparison.Ordinal);
        Assert.Contains("Set VERICAIRN_HOME to an absolute directory outside the estate", Assert.IsType<IOException>(status).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative-profile")]
    public void ExplicitHomeAllowsReadsAndReportsTheMissingInventoryProfile(string profile)
    {
        using var estate = new TestEstate(recordFormat: 3);
        using var lookup = new ProfileInEstate(estate.Root, profile, TestHome.ClassHome());
        string[] before = EstateEntries();

        Check(estate.Root);
        Status(estate.Root);
        var refusal = Assert.Single(MachineDeviceInventory.Read().Refusals(estate.Load(), estate.BuilderId));

        Assert.Equal(before, EstateEntries());
        Assert.Contains("did not provide an absolute profile directory", refusal.Reason, StringComparison.Ordinal);
        Assert.Contains("Fix the profile", refusal.Reason, StringComparison.Ordinal);
        Assert.Contains("VERICAIRN_HOME", refusal.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(".config", false)]
    [InlineData("xdg", true)]
    public void LinuxUsesXdgOnlyWhenItIsAbsolute(string xdg, bool absolute)
    {
        using var estate = new TestEstate(recordFormat: 3);
        string profile = TestHome.ClassHome()!;
        string config = absolute ? Path.Combine(profile, xdg) : Path.Combine(profile, ".config");
        using var lookup = new ProfileInEstate(estate.Root, profile, activeHome: null, platform: "linux", xdg: absolute ? config : xdg);
        string[] before = EstateEntries();

        Check(estate.Root);
        Status(estate.Root);
        var inventory = MachineDeviceInventory.Read();

        Assert.Equal(before, EstateEntries());
        Assert.Equal(Path.Combine(config, "vericairn"), VericairnHome.Path());
        Assert.Empty(inventory.Refusals(estate.Load(), estate.BuilderId));
    }

    private static void Check(string root)
    {
        using var service = EstateService.OpenOneShot(root);
        Assert.Equal(0, service.Check().Errors);
    }

    private static void Status(string root)
    {
        using var service = EstateService.OpenOneShot(root);
        Assert.False(service.Status().HasErrors);
    }

    private static string[] EstateEntries() =>
        Directory.GetFileSystemEntries(".", "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    private sealed class ProfileInEstate : IDisposable
    {
        private readonly string currentDirectory = Directory.GetCurrentDirectory();
        private readonly string? home = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
        private readonly Func<string?>? scope = VericairnHome.Scope;
        private readonly Func<Environment.SpecialFolder, string>? profileLookup = VericairnHome.ProfileLookup.Value;
        private readonly Func<string?>? xdgLookup = VericairnHome.XdgConfigLookup.Value;
        private readonly string? statePlatform = VericairnHome.StatePlatformOverride.Value;
        private readonly Func<NativeDeviceInventory>? nativeSource = MachineDeviceInventory.NativeSource.Value;

        internal ProfileInEstate(string estate, string profile, string? activeHome, string? platform = null, string? xdg = null)
        {
            Directory.SetCurrentDirectory(estate);
            VericairnHome.Scope = null;
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, activeHome);
            VericairnHome.StatePlatformOverride.Value = platform;
            VericairnHome.ProfileLookup.Value = folder =>
            {
                Assert.Equal((platform ?? VericairnHome.Platform()) == "windows"
                    ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.UserProfile, folder);
                return profile;
            };
            VericairnHome.XdgConfigLookup.Value = () => xdg;
            MachineDeviceInventory.NativeSource.Value = () => new([], []);
        }

        public void Dispose()
        {
            MachineDeviceInventory.NativeSource.Value = nativeSource;
            VericairnHome.StatePlatformOverride.Value = statePlatform;
            VericairnHome.XdgConfigLookup.Value = xdgLookup;
            VericairnHome.ProfileLookup.Value = profileLookup;
            VericairnHome.Scope = scope;
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, home);
            Directory.SetCurrentDirectory(currentDirectory);
        }
    }
}
