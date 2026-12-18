// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;

namespace Vericairn.Cli.Tests;

/// <summary>
/// sources inspect and sources adopt read a repository Vericairn did not create. Programs its own configuration names never run,
/// and the observation is the one taken before they were configured.
/// </summary>
[Collection("cli")]
public class SourceProgramIsolationTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Theory]
    [InlineData(RepositoryProgramProbe.Fsmonitor)]
    [InlineData(RepositoryProgramProbe.Filter)]
    [InlineData(RepositoryProgramProbe.Signature)]
    [InlineData(RepositoryProgramProbe.Hooks)]
    [InlineData(RepositoryProgramProbe.Pager)]
    public void InspectionAndAdoptionRunNoProgramTheRepositoryConfigurationNames(string kind)
    {
        string root = CliHarness.TempDirectory("isolation");
        using var probe = new RepositoryProgramProbe(kind);
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Isolation.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            JsonObject before = Observation(CliHarness.Ok("--json", "sources", "inspect", probe.Repository).Out);

            probe.Arm();
            JsonObject after = Observation(CliHarness.Ok("--json", "sources", "inspect", probe.Repository).Out);
            Assert.False(probe.Ran, $"sources inspect ran the program the repository's {kind} configuration names.");
            CliHarness.Outcome adopt = CliHarness.Ok("--estate", root, "--json", "sources", "adopt", probe.Repository, "--by", op, "--name", "Probe repository", "--role", "source of the probe");
            Assert.False(probe.Ran, $"sources adopt ran the program the repository's {kind} configuration names.");
            string resource = adopt.Json.GetProperty("resource").GetProperty("id").GetString()!;
            CliHarness.Ok("--estate", root, "--json", "sources", "observe", probe.Repository, "--resource", resource, "--by", op);
            Assert.False(probe.Ran, $"sources observe ran the program the repository's {kind} configuration names.");
            CliHarness.Outcome clone = CliHarness.Run("--estate", root, "--json", "sources", "clone", probe.Repository, "--resource", resource);
            if (kind == RepositoryProgramProbe.Hooks)
            {
                Assert.Equal(2, clone.Code);
                Assert.Contains("core.hooksPath", clone.Err, StringComparison.Ordinal);
            }
            else Assert.True(clone.Code == 0, clone.Err);
            Assert.False(probe.Ran, $"sources clone ran the program the repository's {kind} configuration names.");
            if (kind is RepositoryProgramProbe.Fsmonitor or RepositoryProgramProbe.Filter or RepositoryProgramProbe.Signature)
                Assert.True(probe.Control(), $"Plain git did not run the configured {kind} fixture program.");
            Assert.NotEmpty(after["ignoredConfiguration"]!.AsArray());
            Assert.NotEqual(before["configurationHash"]!.GetValue<string>(), after["configurationHash"]!.GetValue<string>());
            before.Remove("ignoredConfiguration");
            before.Remove("configurationHash");
            after.Remove("ignoredConfiguration");
            after.Remove("configurationHash");
            Assert.True(JsonNode.DeepEquals(before, after), $"{before.ToJsonString()}\n{after.ToJsonString()}");
            Assert.Equal(before["commit"]!.GetValue<string>(), adopt.Json.GetProperty("commit").GetString());
            Assert.False(adopt.Json.GetProperty("clean").GetBoolean());
            Assert.Equal((1, 1), (before["modified"]!.GetValue<int>(), before["untracked"]!.GetValue<int>()));

        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public void AWorkingTreeGitCannotReadIsRefusedAndNothingIsAdopted()
    {
        string root = CliHarness.TempDirectory("unreadable");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Fsmonitor);
        try
        {
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Isolation.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            File.WriteAllBytes(Path.Combine(probe.Repository, ".git", "index"), "DIRC"u8.ToArray());

            Assert.NotEqual(0, CliHarness.Run("--json", "sources", "inspect", probe.Repository).Code);
            CliHarness.Outcome adopt = CliHarness.Run("--estate", root, "--json", "sources", "adopt", probe.Repository, "--by", op, "--name", "Probe repository", "--role", "source of the probe");
            Assert.NotEqual(0, adopt.Code);
            Assert.Contains("could not read the working tree", adopt.Out + adopt.Err, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(root, "records", "resource")) && Directory.EnumerateFiles(Path.Combine(root, "records", "resource"), "*.json", SearchOption.AllDirectories).Any());
        }
        finally
        {
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public void RenderingAnExactCommitRangeUsesTheRegisteredCloneAndRunsNoConfiguredProgram()
    {
        string root = CliHarness.TempDirectory("range-rendering");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Filter);
        try
        {
            var initialized = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Range", "--slug", "range", "--purpose", "Review.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json;
            string op = initialized.GetProperty("operator").GetString()!;
            string @base = probe.Git("rev-parse", "HEAD");
            File.AppendAllText(Path.Combine(probe.Repository, "widget.dat"), "the exact review text\n");
            byte[] instructions = "Run the package tests.\n"u8.ToArray();
            const string instructionPath = "example \u202E/AGENTS.md";
            string instructionsFile = Path.Combine(probe.Repository, instructionPath);
            Directory.CreateDirectory(Path.GetDirectoryName(instructionsFile)!);
            File.WriteAllBytes(instructionsFile, instructions);
            probe.Git("add", "widget.dat", instructionPath);
            probe.Git("commit", "-qm", "Review this exact change");
            string head = probe.Git("rev-parse", "HEAD");
            var resource = CliHarness.Ok("--estate", root, "--json", "sources", "adopt", probe.Repository,
                "--by", op, "--name", "Widget", "--role", "Source to review").Json.GetProperty("resource");
            string id = resource.GetProperty("id").GetString()!;
            string hash = resource.GetProperty("hash").GetString()!;
            CliHarness.Ok("--estate", root, "sources", "clone", probe.Repository, "--resource", id);
            File.AppendAllText(Path.Combine(probe.Repository, "widget.dat"), "arrived after registration\n");
            probe.Git("add", "widget.dat");
            probe.Git("commit", "-qm", "A later change");
            string later = probe.Git("rev-parse", "HEAD");
            CliHarness.Ok("--estate", root, "sources", "clone", probe.Repository, "--resource", id);
            probe.Arm();
            int records = Directory.GetFiles(Path.Combine(root, "records"), "*.json", SearchOption.AllDirectories).Length;

            var result = CliHarness.Ok("--estate", root, "--json", "sources", "render-review", id, "--base", @base, "--head", head).Json;

            Assert.Equal($"resource:{id}:{hash}", result.GetProperty("subject").GetString());
            Assert.Equal(head, result.GetProperty("range").GetProperty("head").GetString());
            Assert.Equal(@base, result.GetProperty("range").GetProperty("base").GetString());
            Assert.StartsWith("sha256:", result.GetProperty("renderedHash").GetString(), StringComparison.Ordinal);
            Assert.Contains("+the exact review text", result.GetProperty("rendering").GetProperty("patch").GetString(), StringComparison.Ordinal);
            var files = CliHarness.Ok("--estate", root, "--json", "sources", "render-review", id, "--instructions", "--head", head).Json;
            Assert.Equal($"resource:{id}:{hash}", files.GetProperty("subject").GetString());
            var pin = Assert.Single(files.GetProperty("files").EnumerateArray());
            Assert.Equal(instructionPath, pin.GetProperty("path").GetString());
            Assert.Equal(head, pin.GetProperty("commit").GetString());
            Assert.Equal(ContentHash.Sha256(instructions), pin.GetProperty("hash").GetString());
            Assert.Equal(instructions, Assert.Single(files.GetProperty("rendering").EnumerateArray()).GetProperty("bytes").GetBytesFromBase64());
            string rendered = CliHarness.Ok("--estate", root, "sources", "render-review", id, "--instructions", "--head", head).Out;
            Assert.Contains(System.Text.Json.JsonSerializer.Serialize(instructionPath), rendered, StringComparison.Ordinal);
            Assert.DoesNotContain(instructionPath, rendered, StringComparison.Ordinal);
            var baseline = CliHarness.Ok("--estate", root, "--json", "sources", "render-review", id, "--head", head).Json;
            Assert.Equal(head, baseline.GetProperty("range").GetProperty("head").GetString());
            var refusal = CliHarness.Run("--estate", root, "sources", "render-review", id, "--head", later);
            Assert.NotEqual(0, refusal.Code);
            Assert.Contains("captured at registration or release adoption", refusal.Out + refusal.Err, StringComparison.Ordinal);
            Assert.Contains($"--head {head}", refusal.Err, StringComparison.Ordinal);

            string estate = initialized.GetProperty("estate").GetString()!;
            string captures = Path.Combine(VericairnHome.Path(), "estates", estate, "repository-baselines");
            File.WriteAllText(Assert.Single(Directory.GetFiles(captures)), $"{head}\u001b[31mtampered capture");
            var tampered = CliHarness.Run("--estate", root, "sources", "render-review", id, "--head", later);
            Assert.NotEqual(0, tampered.Code);
            Assert.Empty(tampered.Out);
            Assert.Contains("This machine has no readable baseline head", tampered.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("tampered capture", tampered.Err, StringComparison.Ordinal);
            Assert.False(probe.Ran);
            Assert.Equal(records, Directory.GetFiles(Path.Combine(root, "records"), "*.json", SearchOption.AllDirectories).Length);
        }
        finally { CliHarness.Delete(root); }
    }

    [Theory]
    [InlineData("inspect")]
    [InlineData("adopt")]
    [InlineData("observe")]
    [InlineData("clone")]
    public void SourcesRefuseAnOutsideGitDirectoryBeforeAnyEstateWrite(string command)
    {
        string root = CliHarness.TempDirectory("sources-boundary");
        string repository = CliHarness.TempDirectory("sources-repository");
        try
        {
            const string id = "01M00000000000000000000001";
            File.WriteAllText(Path.Combine(repository, ".git"), $"gitdir: {root}\n");
            string[] options = command switch
            {
                "adopt" => ["--by", id, "--name", "Example", "--role", "source"],
                "observe" => ["--resource", id, "--by", id],
                "clone" => ["--resource", id],
                _ => [],
            };

            CliHarness.Outcome result = CliHarness.Run(["--estate", root, "--json", "sources", command, repository, .. options]);
            Assert.NotEqual(0, result.Code);
            Assert.Contains("gitdir:", result.Err + result.Out, StringComparison.Ordinal);
            Assert.Contains("outside the selected operator boundary", result.Err + result.Out, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(root, "records")));
        }
        finally
        {
            CliHarness.Delete(root, repository);
        }
    }

    [Fact]
    public void CloneRejectsARegistrationThatLaterReadsCouldNotOpen()
    {
        string root = CliHarness.TempDirectory("sources-linked-estate");
        string boundary = CliHarness.TempDirectory("sources-linked-boundary");
        string repository = Directory.CreateDirectory(Path.Combine(boundary, "repository")).FullName;
        string linked = Path.Combine(boundary, "linked");
        try
        {
            ContextJourneyTests.Git(repository, "init", "-q", "--initial-branch=main");
            ContextJourneyTests.Git(repository, "config", "core.autocrlf", "false");
            ContextJourneyTests.Git(repository, "commit", "-qm", "Initial fixture", "--allow-empty");
            ContextJourneyTests.Git(repository, "worktree", "add", "--quiet", "--detach", linked);
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Isolation.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string resource = CliHarness.Ok("--estate", root, "--json", "sources", "adopt", repository, "--by", op,
                "--name", "Example source", "--role", "Source fixture").Json.GetProperty("resource").GetProperty("id").GetString()!;
            CliHarness.Ok("--json", "sources", "inspect", linked, "--boundary", boundary);

            CliHarness.Outcome result = CliHarness.Run("--estate", root, "--json", "sources", "clone", linked, "--resource", resource, "--boundary", boundary);

            Assert.NotEqual(0, result.Code);
            Assert.Contains("later reads use the repository root as their boundary", result.Err + result.Out, StringComparison.Ordinal);
        }
        finally
        {
            CliHarness.Delete(root, boundary);
        }
    }

    // The observation without the time it was taken.
    private static JsonObject Observation(string json)
    {
        JsonObject observation = JsonNode.Parse(json)!.AsObject();
        Assert.True(observation.Remove("asOf"), json);
        return observation;
    }
}
