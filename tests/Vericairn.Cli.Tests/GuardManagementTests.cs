// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.TestSupport;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class GuardManagementTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void DoctorReportsTheRegisteredAndDisplacedClonesAndNamesEveryCoverageGap()
    {
        string estate = CliHarness.TempDirectory("guard-inventory");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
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
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        try
        {
            string resource = Adopt(estate, probe.Repository);
            string additional = Path.Combine(probe.Root, "additional");
            probe.Git("clone", "--no-hardlinks", "--", probe.Repository, additional);
            string hook = Hook(additional);
            const string original = "#!/bin/sh\nexit 0\n";
            File.WriteAllText(hook, original);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            CliHarness.Outcome withoutKeep = CliHarness.Run("--estate", estate, "changes", "guard", "--install", additional, "--repository", resource);
            Assert.Equal(2, withoutKeep.Code);
            Assert.Contains("--keep-existing", withoutKeep.Err, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllText(hook));
            JsonElement installed = CliHarness.Ok("--estate", estate, "--json", "changes", "guard", "--install", additional, "--keep-existing").Json;
            Assert.Equal(resource, installed.GetProperty("repository").GetString());
            Assert.Equal(original, File.ReadAllText(hook + ".before-vericairn"));
            Assert.Equal("present", Finding(Doctor(estate), additional).GetProperty("state").GetString());

            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", additional);
            Assert.Equal(original, File.ReadAllText(hook));
            Assert.False(File.Exists(hook + ".before-vericairn"));
            Assert.Empty(Doctor(estate));

            CliHarness.Ok("--estate", estate, "changes", "guard", "--install", additional, "--keep-existing");
            CliHarness.Delete(additional);
            Assert.Equal("unavailable", Finding(Doctor(estate), additional).GetProperty("state").GetString());
            CliHarness.Ok("--estate", estate, "changes", "guard", "--remove", additional);
            Assert.Empty(Doctor(estate));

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
    public void MachineGlobalHooksPathShadowsTheGuardAndPreventsAnInstall()
    {
        string estate = CliHarness.TempDirectory("guard-global");
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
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
        using var probe = new RepositoryProgramProbe(RepositoryProgramProbe.Hooks);
        using var estate = new TestEstate(3);
        string repository = estate.Add("resource", estate.OperatorId, """
            {"kind":"repository","name":"Widget","role":"Source","location":{"github":"Example/widget"},"visibility":"private"}
            """).Id;
        RepositoryClones.Register(estate.Estate.Id, repository, probe.Repository);
        const string reason = "The operator approved a temporary exception.";
        string decision = estate.Add("decision", estate.OperatorId, $$"""
            {"title":"Guard decision","statement":"Approve the exception.","summary":"Temporary exception.","synthesis":"For this fixture.","effects":["Approve the guard relaxation."],"affects":[],"decidedBy":"{{estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":[]}
            """).Id;
        estate.Add("product", estate.OperatorId, $$"""
            {"name":"Widget","slug":"widget","summary":"A widget.",
             "editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
             "changes":{"repositories":[{"key":"code","role":"code","provider":"github-pull-requests",
                "repository":"{{repository}}","target":"main","requiredChecks":[],
                "settings":{"guard":{"state":"off"} },
                "relaxations":[{"setting":"guard.state","reason":"{{reason}}","decision":"{{decision}}"}]}]} }
            """);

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
        Assert.Equal(expected, GuardManagement.Matches(resource, observation));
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

    private static string Hook(string path) => Path.Combine(path, ".git", "hooks", "pre-push");
}
