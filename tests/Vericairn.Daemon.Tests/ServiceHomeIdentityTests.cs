// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;

namespace Vericairn.Daemon.Tests;

[CollectionDefinition("service home identity", DisableParallelization = true)]
public sealed class ServiceHomeIdentityIsolation;

[Collection("service home identity")]
public sealed class ServiceHomeIdentityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectoryLinksGiveTheSameServiceLabelAndHomeComparison(bool createHomeAfterPlanning)
    {
        using var scratch = new Scratch();
        string realParent = Directory.CreateDirectory(Path.Combine(scratch.Path, "real parent")).FullName;
        string aliasParent = Path.Combine(scratch.Path, "alias parent");
        CreateDirectoryLink(aliasParent, realParent);
        string home = Path.Combine(realParent, "service home");
        string alias = Path.Combine(aliasParent, "service home");
        if (!createHomeAfterPlanning)
            Directory.CreateDirectory(home);

        string label = Plan(home).Label;
        AssertSameHome(home, alias, label);

        Directory.CreateDirectory(home);
        AssertSameHome(home, alias, label);
    }

    [Fact]
    public void TempAndPrivateTempGiveTheSameServiceLabelAndHomeComparison()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The system temp-directory alias is specific to macOS.");
        using var scratch = new Scratch("/private/tmp");
        string alias = scratch.Path["/private".Length..];
        Assert.True(Directory.Exists(alias));
        AssertSameHome(scratch.Path, alias, Plan(scratch.Path).Label);
    }

    [Theory]
    [InlineData("Service Home", "service home")]
    [InlineData("Caf\u00e9", "Cafe\u0301")]
    public void HomeLabelsAndComparisonsFollowTheVolumesSpellingRules(string first, string second)
    {
        using var scratch = new Scratch();
        string home = Directory.CreateDirectory(Path.Combine(scratch.Path, first)).FullName;
        string alternate = Path.Combine(scratch.Path, second);
        string label = Plan(home).Label;

        if (Directory.Exists(alternate))
        {
            AssertSameHome(home, alternate, label);
            return;
        }

        Directory.CreateDirectory(alternate);
        Assert.NotEqual(label, Plan(alternate).Label);
        Assert.False(VericairnHome.SamePath(home, alternate));
    }

    [Fact]
    public void PreparingTheFirstInstallCreatesTheHomeBeforeChoosingItsLabel()
    {
        using var scratch = new Scratch();
        using var estate = new TestEstate();
        string home = Path.Combine(scratch.Path, "New Home");
        string alias = Path.Combine(scratch.Path, "new home");
        string variable = VericairnHome.EnvironmentVariable;
        string? previous = Environment.GetEnvironmentVariable(variable);
        using IDisposable scope = DaemonTestHome.UseEnvironmentHome();
        try
        {
            Environment.SetEnvironmentVariable(variable, home);
            ServicePlan preview = ServiceInstaller.PlanHere(estate.Root);
            Assert.False(Directory.Exists(home));
            ServicePlan install = ServiceInstaller.PlanHereForInstall(estate.Root);
            Assert.Equal(preview.Label, install.Label);
            Assert.Null(preview.ServiceInvocation);
            Assert.True(Guid.TryParseExact(install.ServiceInvocation, "N", out _));
            Assert.Contains(ServiceInstaller.ServiceInvocationOption, install.UnitContent, StringComparison.Ordinal);
            Assert.Contains(install.ServiceInvocation!, install.UnitContent, StringComparison.Ordinal);
            Assert.True(Directory.Exists(home));

            if (Directory.Exists(alias))
            {
                Environment.SetEnvironmentVariable(variable, alias);
                ServicePlan retry = ServiceInstaller.PlanHereForInstall(estate.Root);
                Assert.Equal(preview.Label, retry.Label);
                Assert.NotEqual(install.ServiceInvocation, retry.ServiceInvocation);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("docs")]
    public void InvalidOperatingSystemProfileRefusesServicePlanningBeforeCreatingState(string profile)
    {
        using var scratch = new Scratch();
        using var estate = new TestEstate();
        Directory.CreateDirectory(Path.Combine(estate.Root, "docs"));
        string[] before = EstateTree(estate.Root);
        string home = Path.Combine(scratch.Path, "new home");
        string workingDirectory = Directory.GetCurrentDirectory();
        string variable = VericairnHome.EnvironmentVariable;
        string? previousHome = Environment.GetEnvironmentVariable(variable);
        var previousProfile = VericairnHome.ProfileLookup.Value;
        var previousXdg = VericairnHome.XdgConfigLookup.Value;
        using IDisposable scope = DaemonTestHome.UseEnvironmentHome();
        try
        {
            Directory.SetCurrentDirectory(estate.Root);
            VericairnHome.ProfileLookup.Value = _ => profile;
            VericairnHome.XdgConfigLookup.Value = () => null;
            Environment.SetEnvironmentVariable(variable, null);
            Assert.Null(ServiceInstaller.LegacyPlanHere(estate.Root));

            Environment.SetEnvironmentVariable(variable, home);
            var plan = Assert.Throws<IOException>(() => ServiceInstaller.PlanHere(estate.Root));
            Assert.Contains("absolute user profile directory", plan.Message, StringComparison.Ordinal);
            Assert.Contains("Fix your user profile settings", plan.Message, StringComparison.Ordinal);
            var install = Assert.Throws<IOException>(() => ServiceInstaller.PlanHereForInstall(estate.Root));
            Assert.Equal(plan.Message, install.Message);
            Assert.False(Directory.Exists(home));
            Assert.Equal(before, EstateTree(estate.Root));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previousHome);
            VericairnHome.ProfileLookup.Value = previousProfile;
            VericairnHome.XdgConfigLookup.Value = previousXdg;
            Directory.SetCurrentDirectory(workingDirectory);
        }
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(".config", false)]
    [InlineData("xdg", true)]
    public void LinuxServiceUsesAnAbsoluteXdgConfigHomeOrTheProfileDefault(string config, bool absolute)
    {
        using var scratch = new Scratch();
        using var estate = new TestEstate();
        string[] before = EstateTree(estate.Root);
        string profile = Path.Combine(scratch.Path, "profile");
        string home = Path.Combine(scratch.Path, "vericairn");
        string xdg = absolute ? Path.Combine(scratch.Path, config) : config;
        var previous = VericairnHome.XdgConfigLookup.Value;
        try
        {
            VericairnHome.XdgConfigLookup.Value = () => xdg;
            ServicePlan plan = ServiceInstaller.Plan("linux", estate.Root, estate.Estate.Id, ["vericairn"], profile, home, 1000);
            string configHome = absolute ? xdg : Path.Combine(profile, ".config");
            Assert.Equal(Path.Combine(configHome, "systemd", "user", plan.Label + ".service"), plan.UnitPath);

            ServiceInstaller.Install(plan, null, _ => new ServiceCommandResult(0));
            Assert.True(File.Exists(plan.UnitPath));
            Assert.Equal(before, EstateTree(estate.Root));
        }
        finally
        {
            VericairnHome.XdgConfigLookup.Value = previous;
        }
    }

    private static string[] EstateTree(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    private static ServicePlan Plan(string home) =>
        ServiceInstaller.Plan(VericairnHome.Platform(), home, "01ESTATE", ["vericairn"], home, home, 501);

    private static void AssertSameHome(string home, string alias, string expectedLabel)
    {
        Assert.Equal(expectedLabel, Plan(home).Label);
        Assert.Equal(expectedLabel, Plan(alias).Label);
        Assert.True(VericairnHome.SamePath(home, alias));
    }

    private static void CreateDirectoryLink(string alias, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(alias, target);
            return;
        }

        // A junction exercises directory aliases on Windows without needing symlink privileges.
        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            Arguments = "/d /v:off /c mklink /J \"%VERICAIRN_TEST_JUNCTION%\" \"%VERICAIRN_TEST_TARGET%\"",
        };
        start.Environment["VERICAIRN_TEST_JUNCTION"] = alias;
        start.Environment["VERICAIRN_TEST_TARGET"] = target;
        using Process process = Process.Start(start)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
    }

    private sealed class Scratch(string? parent = null) : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(parent ?? System.IO.Path.GetTempPath(),
            "vericairn-service-identity-" + Guid.NewGuid().ToString("N"))).FullName;

        public void Dispose() => TestDirectoryCleanup.Delete(Path);
    }
}
