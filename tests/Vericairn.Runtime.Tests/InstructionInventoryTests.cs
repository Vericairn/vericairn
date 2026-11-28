// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class InstructionInventoryTests
{
    private const string Instruction = "Run the package tests.\n";

    [Fact]
    public void AnUnrelatedNonUtf8NameDoesNotHideTheInstructionInventory()
    {
        using var run = new RunEstate(recordFormat: 3);
        RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        string blob = RunEstate.Git(run.Clone, "rev-parse", "HEAD:README.md");
        // The index accepts Git's quoted octal spelling for a raw filename byte.
        AddIndexEntries(run, [$"100644 {blob}\t\"\\377unrelated.md\""]);
        CommitIndex(run);

        WorkspaceInstructions inventory = Inventory(run);
        Assert.Null(inventory.Problem);
        Assert.Equal(Instruction, System.Text.Encoding.UTF8.GetString(Assert.Single(inventory.Files).Value));
    }

    [Fact]
    public void ATreeWithTooManyEntriesNamesTheLimitAndAcceptsASmallerBase()
    {
        using var run = new RunEstate(recordFormat: 3);
        string baseCommit = RunEstate.Git(run.Clone, "rev-parse", "HEAD");
        string blob = RunEstate.Git(run.Clone, "rev-parse", "HEAD:README.md");
        AddIndexEntries(run, Enumerable.Range(0, 100_000).Select(index =>
            $"100644 {blob}\tfile-{index.ToString(CultureInfo.InvariantCulture)}"));
        CommitIndex(run);

        RunResponse refused = run.Start("generic", "generic", run.Report("large-tree"));
        Assert.Equal("operation.exposure-unknown", refused.Problem?.Code);
        Assert.Contains("100,000-entry tree limit", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Select a workspace base", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("review the named bytes", refused.Message, StringComparison.Ordinal);
        Assert.Null(Inventory(run, baseCommit).Problem);
        Assert.False(File.Exists(run.Report("large-tree")));
    }

    [Fact]
    public void TooManyInstructionFilesCanBeFixedByRemovingOne()
    {
        using var run = new RunEstate(recordFormat: 3);
        string blob = RunEstate.Git(run.Clone, "rev-parse", "HEAD:README.md");
        AddIndexEntries(run, Enumerable.Range(0, 129).Select(index =>
            $"100644 {blob}\tdir-{index.ToString(CultureInfo.InvariantCulture)}/AGENTS.md"));
        CommitIndex(run);

        WorkspaceInstructions inventory = Inventory(run);
        Assert.Contains("128-instruction-file limit", inventory.Problem, StringComparison.Ordinal);
        Assert.Contains("remove instruction files", inventory.Problem, StringComparison.Ordinal);
        AddIndexEntries(run, ["0 " + new string('0', blob.Length) + "\tdir-128/AGENTS.md"]);
        CommitIndex(run);
        WorkspaceInstructions repaired = Inventory(run);
        Assert.Null(repaired.Problem);
        Assert.Equal(128, repaired.Files.Count);
    }

    [Fact]
    public void ACaseCollisionNamesAFileAndAsksToRenameOrRemoveIt()
    {
        using var run = new RunEstate(recordFormat: 3);
        string blob = RunEstate.Git(run.Clone, "rev-parse", "HEAD:README.md");
        RunEstate.Git(run.Clone, "config", "core.ignorecase", "false");
        AddIndexEntries(run, [$"100644 {blob}\tsub/CLAUDE.md", $"100644 {blob}\tsub/claude.MD"]);
        CommitIndex(run);

        WorkspaceInstructions inventory = Inventory(run);
        Assert.Contains("\"sub/claude.MD\"", inventory.Problem, StringComparison.Ordinal);
        Assert.Contains("compared without case", inventory.Problem, StringComparison.Ordinal);
        Assert.Contains("Rename or remove a conflicting file", inventory.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\u212Ait/CLAUDE.md", "kit/claude.MD")]
    [InlineData("CAFÉ/AGENTS.md", "cafe\u0301/agent\u017F.MD")]
    [InlineData("Straße/GEMINI.md", "STRASSE/gemini.md")]
    public void UnicodeFoldedPathsCannotInventoryTwoInstructionsAtTheSameName(string first, string second)
    {
        using var run = new RunEstate(recordFormat: 3);
        string blob = RunEstate.Git(run.Clone, "rev-parse", "HEAD:README.md");
        RunEstate.Git(run.Clone, "config", "core.ignorecase", "false");
        AddIndexEntries(run, [$"100644 {blob}\t{first}", $"100644 {blob}\t{second}"]);
        CommitIndex(run);

        WorkspaceInstructions inventory = Inventory(run);
        Assert.Contains("collides with another instruction path", inventory.Problem, StringComparison.Ordinal);
        Assert.Empty(inventory.Files);
    }

    [Theory]
    [InlineData("AGENT\u017F.md")]
    [InlineData("deep/sample/Agent\u017F.OVERRIDE.MD")]
    [InlineData("guide/G\u1D31MINI.md")]
    [InlineData("cafe\u0301/AGENT\uFF33\uFF0EMD")]
    public void FoldedInstructionNamesNeedAnExactReviewBeforePreparation(string path)
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        RunEstate.Git(run.Clone, "config", "core.precomposeunicode", "false");
        string commit = RepositoryInstructionAdmissionTests.Commit(run, path, Instruction);

        WorkspaceInstructions inventory = Inventory(run);
        Assert.Null(inventory.Problem);
        Assert.Equal(path, Assert.Single(inventory.Files).Key);
        RunResponse refusal = RunEstate.WithFixtureKeysOffWorker(
            () => run.Start("generic", "generic", run.Report("folded-instruction")), run.OperatorDevice);
        Assert.Equal("operation.exposure", refusal.Problem?.Code);
        Assert.Contains(JsonSerializer.Serialize(path), refusal.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);

        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", path, commit,
            RepositoryInstructionAdmissionTests.Hash(Instruction));
        _ = RunEstate.WithFixtureKeysOffWorker(
            () => RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object())), run.OperatorDevice);
    }

    [Theory]
    [InlineData(1, 1_048_577)]
    [InlineData(9, 1_048_576)]
    public void AnOversizedInstructionInventoryCanBeFixedByShorteningTheFiles(int count, int size)
    {
        using var run = new RunEstate(recordFormat: 3);
        string data = Path.Combine(run.Scratch, "instruction-data");
        File.WriteAllBytes(data, new byte[size]);
        string blob = RunEstate.Git(run.Clone, "hash-object", "-w", data);
        string[] paths = Enumerable.Range(0, count).Select(index => $"dir-{index.ToString(CultureInfo.InvariantCulture)}/AGENTS.md").ToArray();
        AddIndexEntries(run, paths.Select(path => $"100644 {blob}\t{path}"));
        CommitIndex(run);

        WorkspaceInstructions inventory = Inventory(run);
        Assert.Contains(JsonSerializer.Serialize(paths[^1]), inventory.Problem, StringComparison.Ordinal);
        Assert.Contains("1 MiB", inventory.Problem, StringComparison.Ordinal);
        Assert.Contains("8 MiB", inventory.Problem, StringComparison.Ordinal);
        Assert.Contains("Shorten or remove", inventory.Problem, StringComparison.Ordinal);

        string shortened = RunEstate.Git(run.Clone, "rev-parse", "HEAD:README.md");
        AddIndexEntries(run, paths.Select(path => $"100644 {shortened}\t{path}"));
        CommitIndex(run);
        WorkspaceInstructions repaired = Inventory(run);
        Assert.Null(repaired.Problem);
        Assert.Equal(count, repaired.Files.Count);
    }

    [Fact]
    public void AnInstructionRefusalQuotesTheExactNestedPath()
    {
        using var run = new RunEstate(recordFormat: 3);
        const string path = "deep/sample \u202E/claude.MD";
        RepositoryInstructionAdmissionTests.Commit(run, path, Instruction);

        RunResponse refusal = run.Start("generic", "generic", run.Report("nested-path"));
        Assert.Equal("operation.exposure", refusal.Problem?.Code);
        string quoted = JsonSerializer.Serialize(path);
        Assert.Contains(quoted, refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(path, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(refusal.Problem!.Findings, finding => finding.Location.Contains(quoted, StringComparison.Ordinal));
    }

    [Fact]
    public void RemovingTheCheckoutConversionLetsTheSameReviewedBytesBePrepared()
    {
        using var run = new RunEstate(keepOperatorKey: true, recordFormat: 3);
        File.WriteAllText(Path.Combine(run.Clone, ".gitattributes"), "AGENTS.md text eol=crlf\n");
        RunEstate.Git(run.Clone, "add", ".gitattributes");
        string commit = RepositoryInstructionAdmissionTests.Commit(run, "AGENTS.md", Instruction);
        RepositoryInstructionAdmissionTests.WriteReview(run, run.Estate.OperatorId, "self", "AGENTS.md", commit, RepositoryInstructionAdmissionTests.Hash(Instruction));

        RunResponse refusal = RunEstate.WithFixtureKeysOffWorker(
            () => run.Start("generic", "generic", run.Report("converted-instructions")), run.OperatorDevice);
        Assert.Equal("operation.exposure-unknown", refusal.Problem?.Code);
        Assert.Contains("Remove any checkout conversion", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(".gitattributes", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("\"AGENTS.md\"", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(run.Service.Runs().Runs);
        Assert.False(File.Exists(run.Report("converted-instructions")));

        RepositoryInstructionAdmissionTests.Commit(run, ".gitattributes", "# Preserve the committed instruction bytes.\n");
        _ = RunEstate.WithFixtureKeysOffWorker(
            () => RunAdmissionServiceTests.Prepare(run, RunAdmissionServiceTests.Admission(run, new object())), run.OperatorDevice);
    }

    private static void AddIndexEntries(RunEstate run, IEnumerable<string> entries)
    {
        var start = new ProcessStartInfo("git")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            WorkingDirectory = run.Clone,
        };
        start.ArgumentList.Add("update-index");
        start.ArgumentList.Add("--index-info");
        using Process process = Process.Start(start)!;
        process.StandardInput.NewLine = "\n";
        foreach (string entry in entries) process.StandardInput.WriteLine(entry);
        process.StandardInput.Close();
        Assert.True(process.WaitForExit(TestTiming.HangTimeoutMilliseconds));
        Assert.True(process.ExitCode == 0, process.StandardError.ReadToEnd());
    }

    private static void CommitIndex(RunEstate run) => RunEstate.Git(run.Clone, "commit", "-qm", "Update the fixture tree");

    private static WorkspaceInstructions Inventory(RunEstate run, string? commit = null)
    {
        var provider = run.Service.Providers.Workspace("git")!;
        WorkspaceHistory history = commit is null ? provider.CheckCloneHistory(run.Clone) : provider.CheckCommitHistory(run.Clone, commit);
        Assert.Null(history.Problem);
        return history.ReadInstructionFiles!(history.Head!);
    }
}
