// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Hashing;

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

            Assert.True(JsonNode.DeepEquals(before, after), $"{before.ToJsonString()}\n{after.ToJsonString()}");
            Assert.Equal(before["commit"]!.GetValue<string>(), adopt.Json.GetProperty("commit").GetString());
            Assert.False(adopt.Json.GetProperty("clean").GetBoolean());
            Assert.Equal((1, 1), (before["modified"]!.GetValue<int>(), before["untracked"]!.GetValue<int>()));

            if (probe.Control() is bool armed) Assert.True(armed, $"Plain git did not run the {kind} program; the probe proves nothing.");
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
            Assert.Contains("could not read the working tree", adopt.Out + adopt.Err, StringComparison.Ordinal);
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
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Range", "--slug", "range", "--purpose", "Review.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string @base = probe.Git("rev-parse", "HEAD");
            File.AppendAllText(Path.Combine(probe.Repository, "widget.dat"), "the exact review text\n");
            byte[] instructions = "Run the package tests.\n"u8.ToArray();
            File.WriteAllBytes(Path.Combine(probe.Repository, "AGENTS.md"), instructions);
            probe.Git("add", "widget.dat", "AGENTS.md");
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
            Assert.Equal("AGENTS.md", pin.GetProperty("path").GetString());
            Assert.Equal(head, pin.GetProperty("commit").GetString());
            Assert.Equal(ContentHash.Sha256(instructions), pin.GetProperty("hash").GetString());
            Assert.Equal(instructions, Assert.Single(files.GetProperty("rendering").EnumerateArray()).GetProperty("bytes").GetBytesFromBase64());
            var baseline = CliHarness.Ok("--estate", root, "--json", "sources", "render-review", id, "--head", head).Json;
            Assert.Equal(head, baseline.GetProperty("range").GetProperty("head").GetString());
            var refusal = CliHarness.Run("--estate", root, "sources", "render-review", id, "--head", later);
            Assert.NotEqual(0, refusal.Code);
            Assert.Contains("captured at registration or release adoption", refusal.Out + refusal.Err, StringComparison.Ordinal);
            Assert.False(probe.Ran);
            Assert.Equal(records, Directory.GetFiles(Path.Combine(root, "records"), "*.json", SearchOption.AllDirectories).Length);
        }
        finally { CliHarness.Delete(root); }
    }

    // The observation without the time it was taken.
    private static JsonObject Observation(string json)
    {
        JsonObject observation = JsonNode.Parse(json)!.AsObject();
        Assert.True(observation.Remove("asOf"), json);
        return observation;
    }
}
