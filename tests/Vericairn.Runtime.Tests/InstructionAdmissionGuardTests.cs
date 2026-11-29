// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class InstructionAdmissionGuardTests
{
    private const string Instructions = "Route publication requests to the operator.\n";

    [Fact]
    public void ACheckoutWithDifferentInstructionBytesRefusesBeforeSetupRuns()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        File.WriteAllText(Path.Combine(run.Clone, ".gitattributes"), "AGENTS.md text eol=crlf\n");
        RunEstate.Git(run.Clone, "add", ".gitattributes");
        CommitReview(run, "AGENTS.md");

        var store = new WorkerConfigurationStore();
        string setup = run.Report("setup-before-instruction-check");
        store.WriteSetup(null, run.Resource, new() { Command = FakeHarness.Command("generic", setup) });
        try
        {
            RunResponse response = StartWithoutOperatorKey(run);
            Assert.False(File.Exists(setup), "Setup observed a checkout whose instructions differed from the review.");
            AssertInstructionRefusal(run, response);
        }
        finally { store.ClearSetup(null, run.Resource); }
    }

    [Fact]
    public void SetupChangingInstructionsRefusesBeforeLauncherPreparation()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        CommitReview(run, "widget/AGENTS.md");
        bool prepared = false;
        run.Service.Providers.Register(new HookedLauncher(new ReportedLauncher(new GenericLauncher()), prepared: _ => prepared = true));
        var store = new WorkerConfigurationStore();
        string setup = run.Report("setup-instruction");
        store.WriteSetup(null, run.Resource, new() { Command = FakeHarness.Command("setup-instruction", setup) });
        try
        {
            RunResponse response = StartWithoutOperatorKey(run);
            Assert.True(File.Exists(setup));
            Assert.False(prepared, "The launcher observed instruction bytes written by setup.");
            AssertInstructionRefusal(run, response);
        }
        finally { store.ClearSetup(null, run.Resource); }
    }

    [Fact]
    public void InstructionChangeDuringLauncherPreparationRefusesBeforeIntent()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        CommitReview(run, "AGENTS.md");
        bool prepared = false;
        run.Service.Providers.Register(new HookedLauncher(new ReportedLauncher(new GenericLauncher()), prepared: context =>
        {
            File.AppendAllText(Path.Combine(context.Workspace, "AGENTS.md"), "Changed during launcher preparation.\n");
            prepared = true;
        }));
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        var request = new RunStartRequest(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("instructions")) });
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try
        {
            RunResponse? response = admission.Prepare(request, null, out var admitted, out var assignment, out _);
            Assert.True(prepared);
            Assert.Null(admitted);
            Assert.Null(assignment);
            AssertInstructionRefusal(run, Assert.IsType<RunResponse>(response));
        }
        finally { restore(); }
    }

    [Fact]
    public void MatchingInstructionBytesInAMultiplyLinkedFileRefuse()
    {
        using var run = new RunEstate(recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instructions);
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string root = Path.Combine(run.Scratch, "prepared");
        PreparedWorkspace workspace = provider.PrepareClean(run.Clone, "work/instructions", null, Path.Combine(root, "workspace"), root);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AGENTS.md"] = RepositoryInstructionAdmissionTests.Hash(Instructions),
        };
        Assert.Null(provider.CheckPreparedInstructions(workspace, expected));

        WorkspaceCleanupTests.HardLink(Path.Combine(run.Scratch, "other-name.md"), Path.Combine(workspace.Path, "AGENTS.md"));

        Assert.Throws<ProviderRefusedException>(() => provider.CheckPreparedInstructions(workspace, expected));
    }

    [Fact]
    public void AnUnreviewedFoldedSpellingAddedToThePreparedWorkspaceRefuses()
    {
        using var run = new RunEstate(recordFormat: 3);
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string root = Path.Combine(run.Scratch, "prepared");
        PreparedWorkspace workspace = provider.PrepareClean(run.Clone, "work/instructions", null, Path.Combine(root, "workspace"), root);
        string nested = Directory.CreateDirectory(Path.Combine(workspace.Path, "nested")).FullName;
        File.WriteAllText(Path.Combine(nested, "AGENT\u017F.md"), Instructions);

        string? problem = provider.CheckPreparedInstructions(workspace, new Dictionary<string, string>(StringComparer.Ordinal));
        Assert.Contains("instruction files differ from the reviewed commit", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstructionAliasKnownOnlyToTheVolumeRefuses(bool isLink)
    {
        // Simulate a volume table that maps one spelling the portable fold does not recognize.
        using var run = new RunEstate(recordFormat: 3);
        const string leaf = "AGENT\u0323S.md";
        Assert.False(RepositoryInstructionReview.IsInstruction(leaf));
        string clone = WorkspacePaths.Canonical(run.Clone);
        string canonical = Path.Combine(clone, "AGENTS.md");
        string stored = Path.Combine(clone, leaf);
        if (isLink)
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic-link creation requires a Windows privilege not granted by this fixture.");
            File.CreateSymbolicLink(stored, "README.md");
        }
        else
        {
            File.WriteAllText(stored, Instructions);
        }

        WorkspaceSnapshot observed = WorkspaceScopeAudit.CaptureLocal(clone, TestTiming.HangTimeout, includeGit: true,
            instructionLookup: path => path == canonical ? stored : path);

        Assert.Null(observed.Problem);
        Assert.Contains("at \"AGENTS.md\"", observed.InstructionProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void AVolumeAliasMustOpenTheSameFileAsThePortableSpelling()
    {
        using var run = new RunEstate(recordFormat: 3);
        const string leaf = "AGENT\u017F.md";
        Assert.Equal("AGENTS.md", RepositoryInstructionReview.CanonicalName(leaf));
        string clone = WorkspacePaths.Canonical(run.Clone);
        string canonical = Path.Combine(clone, "AGENTS.md");
        string stored = Path.Combine(clone, leaf);
        string substitute = Path.Combine(clone, "ordinary.md");
        // The substitute has exactly the reviewed bytes but is a different physical file.
        File.WriteAllText(stored, Instructions);
        File.WriteAllText(substitute, Instructions);

        WorkspaceSnapshot same = Observe(stored);
        Assert.Null(same.Problem);
        Assert.Null(same.InstructionProblem);

        WorkspaceSnapshot different = Observe(substitute);
        Assert.Null(different.Problem);
        Assert.Contains("at \"AGENTS.md\"", different.InstructionProblem, StringComparison.Ordinal);

        WorkspaceSnapshot Observe(string target) => WorkspaceScopeAudit.CaptureLocal(clone, TestTiming.HangTimeout, includeGit: true,
            instructionLookup: path => path == canonical ? target : path);
    }

    [Fact]
    public void AVolumeStoringADecomposedInstructionPathMatchesThePrecomposedCommit()
    {
        using var run = new RunEstate(recordFormat: 3);
        const string committed = "caf\u00E9/AGENTS.md";
        const string stored = "cafe\u0301/AGENTS.md";
        string head = RepositoryInstructionAdmissionTests.Commit(run, committed, Instructions);
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        WorkspaceHistory history = provider.CheckCommitHistory(run.Clone, head);
        WorkspaceInstructions inventory = history.ReadInstructionFiles!(head);
        Assert.Null(inventory.Problem);
        Assert.Equal(committed, Assert.Single(inventory.Files).Key);

        string hash = RepositoryInstructionAdmissionTests.Hash(Instructions);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal) { [committed] = hash };
        var observed = new WorkspaceSnapshot(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [stored] = "0:" + hash["sha256:".Length..],
        });

        Assert.Null(GitWorktreeWorkspaces.PreparedInstructionProblem(observed, expected));
    }

    [Theory]
    [InlineData("peer", "../work-a", "resolves outside the workspace")]
    [InlineData("a/b/peer", "../../../work-a", "resolves outside the workspace")]
    [InlineData("home", "home", "resolves outside the workspace")]
    [InlineData("workspaces", "workspaces", "resolves outside the workspace")]
    [InlineData("chain", "../chain", "resolves outside the workspace")]
    [InlineData("dangling", "../missing-directory", "has a target whose type or location could not be verified")]
    public void ACommittedDirectoryLinkOutsideTheWorkspaceRefusesDuringPreparation(string name, string target, string reason)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic-link creation requires a Windows privilege not granted by this fixture.");
        using var run = new RunEstate(recordFormat: 3);
        string parent = WorkspaceParent(run);
        string sibling = Directory.CreateDirectory(Path.Combine(parent, "work-a")).FullName;
        File.WriteAllText(Path.Combine(sibling, "CLAUDE.md"), Instructions);
        if (name == "chain") Directory.CreateSymbolicLink(Path.Combine(parent, "chain"), "work-a");
        string destination = target switch
        {
            "home" => VericairnHome.Path(),
            "workspaces" => parent,
            _ => target,
        };
        string link = Path.Combine(run.Clone, name);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateSymbolicLink(link, destination);
        RunEstate.Git(run.Clone, "add", name);
        RunEstate.Git(run.Clone, "commit", "-qm", "Link to a directory outside the workspace");

        RunResponse response = PrepareRefusal(run);

        Assert.Equal("operation.exposure-unknown", response.Problem?.Code);
        Assert.StartsWith($"The prepared workspace link {JsonSerializer.Serialize(name)} {reason}", response.Message, StringComparison.Ordinal);
        Assert.Contains("Correct any setup command that creates it", response.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
    }

    [Theory]
    [InlineData("python", false, null)]
    [InlineData("peer", true, "resolves outside the workspace to a directory")]
    [InlineData("AGENT\u017F.md", false, "uses a repository instruction-file name")]
    public void SetupCreatedLinksAreCheckedEvenInsideIgnoredDirectories(string leaf, bool directory, string? refusal)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The setup fixture uses POSIX ln.");
        const string interpreter = "/usr/bin/python3";
        Assert.SkipWhen(!directory && !File.Exists(interpreter), "The fixture needs the system Python path, without executing it.");
        using var run = new RunEstate(recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, ".venv/bin/.gitkeep", "");
        RepositoryInstructionAdmissionTests.Commit(run, ".gitignore", ".venv/\n");
        string link = ".venv/bin/" + leaf;
        string target = directory ? run.Scratch : interpreter;
        var store = new WorkerConfigurationStore();
        store.WriteSetup(null, run.Resource, new() { Command = ["/bin/ln", "-s", target, link] });
        try
        {
            string report = run.Report("venv");
            RunResponse response = run.Start("generic", "generic", report);

            if (refusal is not null)
            {
                Assert.Equal("operation.exposure-unknown", response.Problem?.Code);
                Assert.StartsWith($"The prepared workspace link {JsonSerializer.Serialize(link)} {refusal}", response.Message, StringComparison.Ordinal);
                Assert.Contains("Correct any setup command that creates it", response.Message, StringComparison.Ordinal);
                Assert.Empty(run.Service.Runs().Runs);
            }
            else
            {
                Assert.True(response.Ok, response.Message);
                Assert.Equal("observed-success", run.Settled(response.Run).Status);
                string workspace = FakeHarness.Reports(report)[^1]["directory"]!.GetValue<string>();
                Assert.Equal(interpreter, new FileInfo(Path.Combine(workspace, link)).LinkTarget);
            }
        }
        finally { store.ClearSetup(null, run.Resource); }
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("/usr/bin/python3")]
    public void ACommittedFileLinkWithAnOrdinaryNamePasses(string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic-link creation requires a Windows privilege not granted by this fixture.");
        Assert.SkipWhen(Path.IsPathFullyQualified(target) && !File.Exists(target), "The fixture needs the system Python path, without executing it.");
        using var run = new RunEstate(recordFormat: 3);
        Directory.CreateDirectory(Path.Combine(run.Clone, "tools", "bin"));
        const string link = "tools/bin/helper";
        File.CreateSymbolicLink(Path.Combine(run.Clone, link), Path.IsPathFullyQualified(target) ? target : "../../" + target);
        RunEstate.Git(run.Clone, "add", link);
        RunEstate.Git(run.Clone, "commit", "-qm", "Link to an ordinary file");
        var provider = new GitWorktreeWorkspaces(FakeHarness.ScopeCommand());
        string root = Path.Combine(run.Scratch, "prepared");
        PreparedWorkspace workspace = provider.PrepareClean(run.Clone, "work/instructions", null, Path.Combine(root, "workspace"), root);

        Assert.Null(provider.CheckPreparedInstructions(workspace, new Dictionary<string, string>(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void AnInstructionInAWorkspaceAncestorRefusesDuringPreparation(int parents)
    {
        using var run = new RunEstate(recordFormat: 3);
        var directory = new DirectoryInfo(WorkspaceParent(run));
        for (int i = 0; i < parents; i++) directory = directory.Parent!;
        directory.Create();
        string instruction = Path.Combine(WorkspacePaths.Canonical(directory.FullName), "CLAUDE.md");
        File.WriteAllText(instruction, Instructions);
        try
        {
            RunResponse response = PrepareRefusal(run);

            Assert.Equal("operation.exposure-unknown", response.Problem?.Code);
            Assert.Contains("workspace ancestor", response.Message, StringComparison.Ordinal);
            Assert.Contains(JsonSerializer.Serialize(instruction), response.Message, StringComparison.Ordinal);
            Assert.Empty(run.Service.Runs().Runs);
        }
        finally { File.Delete(instruction); }
    }

    private static string WorkspaceParent(RunEstate run) => Path.Combine(VericairnHome.Path(), "estates",
        run.Service.Session.Manifest.Estate, "workspaces");

    private static RunResponse PrepareRefusal(RunEstate run)
    {
        var admission = RunAdmissionServiceTests.Admission(run, new object());
        var request = new RunStartRequest(run.Assignment, "generic", run.Estate.BuilderId, run.Estate.OperatorId, run.Resource,
            Settings: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = FakeHarness.Setting("generic", run.Report("instructions")) });
        RunResponse? response = admission.Prepare(request, null, out var admitted, out _, out _);

        Assert.True(admitted is null, "An unreviewed path was admitted.");
        return Assert.IsType<RunResponse>(response);
    }

    [Fact]
    public void AnInstructionRefusalDoesNotReachALauncherThatCanProbeConfinement()
    {
        using var run = new RunEstate(recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instructions);
        var launcher = new ProbeableLauncher();
        run.Service.Providers.Register(launcher);

        RunResponse response = run.Start("generic", "generic", run.Report("instructions"));

        Assert.False(launcher.Verified);
        Assert.Equal("operation.exposure", response.Problem?.Code);
        Assert.Contains("AGENTS.md", response.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
    }

    [Fact]
    public void AFormatTwoEstateGetsAFormatThreeUpgradeRemedy()
    {
        using var run = new RunEstate(recordFormat: 2);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instructions);

        RunResponse response = run.Start("generic", "generic", run.Report("instructions"));

        Assert.Equal("operation.exposure", response.Problem?.Code);
        Assert.Contains("record format 3", response.Message, StringComparison.Ordinal);
        Assert.Contains("vericairn estate upgrade --to 0.9.5 --check", response.Message, StringComparison.Ordinal);
        Assert.Contains("--by <operator-id>", response.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
    }

    private static void CommitReview(RunEstate run, string path)
    {
        string commit = RepositoryInstructionAdmissionTests.Commit(run, path, Instructions);
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit,
            RepositoryInstructionAdmissionTests.Hash(Instructions));
    }

    private static RunResponse StartWithoutOperatorKey(RunEstate run)
    {
        Action restore = RunEstate.WithholdFixtureKeys(run.OperatorDevice);
        try { return run.Start("generic", "generic", run.Report("instructions")); }
        finally { restore(); }
    }

    private static void AssertInstructionRefusal(RunEstate run, RunResponse response)
    {
        Assert.Equal("operation.exposure-unknown", response.Problem?.Code);
        Assert.Contains("instruction files differ from the reviewed commit", response.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("instructions")));
    }

    private sealed class ProbeableLauncher : IAgentLauncher, IHarnessConfinementProbe
    {
        private readonly ReportedLauncher inner = new(new GenericLauncher());
        public string Launcher => inner.Launcher;
        public ProviderDescriptor Descriptor => inner.Descriptor;
        public RunCapabilities ExecutionCapabilities => inner.ExecutionCapabilities;
        public RunConfiguration Configuration => inner.Configuration;
        public bool? StandardToolsSend => false;
        public bool Verified { get; private set; }

        public string Verify(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> environment)
        {
            Verified = true;
            return "The instruction refusal should precede launcher verification.";
        }

        public IReadOnlyList<string> Command(LaunchContext context) => throw new InvalidOperationException();
        public ConfinementProbeReport? ObserveConfinement(LaunchContext prepared, ConfinementProbeChallenge challenge) => null;
    }
}
