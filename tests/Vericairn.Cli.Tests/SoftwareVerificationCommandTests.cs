// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class SoftwareVerificationCommandTests
{
    [Fact]
    public void VerificationCommandsUseTheCurrentRepositoryResourceRevision()
    {
        string checkout = CliHarness.TempDirectory("release-check-revision");
        try
        {
            using var estate = new TestEstate(recordFormat: 3);
            var original = estate.Add("resource", estate.OperatorId, """
                {"kind":"repository","name":"Widget","role":"Product source","location":{"github":"Example/Widget"},"visibility":"public"}
                """);
            var current = estate.Add("resource", estate.OperatorId, """
                {"kind":"repository","name":"Widget","role":"Release source","location":{"github":"Example/Widget"},"visibility":"public"}
                """, supersedes: original.Id);
            using var api = EstateService.Open(estate.Root);
            ContextJourneyTests.Git(checkout, "init", "-q", "--initial-branch=main");
            ContextJourneyTests.Git(checkout, "config", "core.autocrlf", "false");
            ContextJourneyTests.Git(checkout, "remote", "add", "origin", "https://github.com/Example/Widget.git");
            ContextJourneyTests.Git(checkout, "commit", "-qm", "Fixture", "--allow-empty");

            CliHarness.Outcome passed = CheckRun(current.Id, "rev-parse", "HEAD");
            Assert.True(passed.Code == 0, passed.Out + passed.Err);
            Assert.Equal("passed", passed.Json.GetProperty("outcome").GetString());
            string verification = passed.Json.GetProperty("verification").GetProperty("id").GetString()!;
            JsonElement envelope = api.Record(verification)!.Envelope;
            JsonElement subject = envelope.GetProperty("subject");
            Assert.Equal(current.Id, subject.GetProperty("id").GetString());
            Assert.Equal(current.ComputedHash, subject.GetProperty("hash").GetString());
            Assert.Equal(["git", "rev-parse", "HEAD"], envelope.GetProperty("body").GetProperty("commandArguments")
                .EnumerateArray().Select(argument => argument.GetString()));

            const string marker = "check-started";
            CliHarness.Outcome staleLocal = CheckRun(original.Id, "init", "-q", marker);
            Assert.Equal(2, staleLocal.Code);
            Assert.False(Directory.Exists(Path.Combine(checkout, marker)), "The local command ran with a superseded resource ID.");
            Assert.Contains("Use the current repository resource record ID with --resource.", staleLocal.Err, StringComparison.Ordinal);

            CliHarness.Outcome staleCi = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "--json", "check", "observe",
                "--by", estate.OperatorId, "--resource", original.Id, "--run", "12345");
            Assert.Equal(2, staleCi.Code);
            Assert.Contains("Use the current repository resource record ID with --resource.", staleCi.Err, StringComparison.Ordinal);
            Assert.Single(api.Records("verification"));

            CliHarness.Outcome CheckRun(string resource, params string[] arguments) =>
                CliHarness.RunWithApi(api, null, ["--estate", estate.Root, "--json", "check", "run", "--by", estate.OperatorId,
                    "--resource", resource, "--in", checkout, "--", "git", .. arguments]);
        }
        finally
        {
            WorkspaceCleanup.Delete(checkout);
        }
    }

    [Fact]
    public void LocalVerificationSourceRequiresTheNamedRepositoryAndAnUnchangedCleanCheckout()
    {
        string checkout = CliHarness.TempDirectory("release-check-checkout");
        try
        {
            using var estate = new TestEstate(recordFormat: 2);
            var resource = estate.Add("resource", estate.OperatorId, """
                {"kind":"repository","name":"Widget","role":"Product source","location":{"github":"Example/Widget"},"visibility":"public"}
                """);
            using var api = EstateService.Open(estate.Root);
            ContextJourneyTests.Git(checkout, "init", "-q", "--initial-branch=main");
            ContextJourneyTests.Git(checkout, "config", "core.autocrlf", "false");
            ContextJourneyTests.Git(checkout, "remote", "add", "origin", "git@github.com:Example/Widget.git");
            ContextJourneyTests.Git(checkout, "commit", "-qm", "Fixture", "--allow-empty");

            JsonElement clean = Check("git", "rev-parse", "HEAD");
            Assert.Equal("https://github.com/example/widget", clean.GetProperty("repository").GetString());
            Assert.Equal(ContentHash.Sha256("""["git","rev-parse","HEAD"]"""u8), clean.GetProperty("checkSource").GetString());

            string untracked = Path.Combine(checkout, "untracked");
            File.WriteAllText(untracked, "Untracked fixture.");
            Assert.False(Check("git", "rev-parse", "HEAD").TryGetProperty("checkSource", out _));
            File.Delete(untracked);

            ContextJourneyTests.Git(checkout, "remote", "set-url", "origin", "https://github.com/Example/Other.git");
            Assert.False(Check("git", "rev-parse", "HEAD").TryGetProperty("checkSource", out _));
            ContextJourneyTests.Git(checkout, "remote", "set-url", "origin", "https://github.com/Example/Widget.git");

            ContextJourneyTests.Git(checkout, "commit", "-qm", "Another commit", "--allow-empty");
            Assert.False(Check("git", "checkout", "-q", "--detach", "HEAD^").TryGetProperty("checkSource", out _));

            JsonElement Check(params string[] command)
            {
                CliHarness.Outcome completed = CliHarness.RunWithApi(api, null, ["--estate", estate.Root, "--json", "check", "run",
                    "--by", estate.OperatorId, "--resource", resource.Id, "--in", checkout, "--", .. command]);
                Assert.True(completed.Code == 0, completed.Out + completed.Err);
                Assert.Equal("passed", completed.Json.GetProperty("outcome").GetString());
                string id = completed.Json.GetProperty("verification").GetProperty("id").GetString()!;
                return api.Record(id)!.Envelope.GetProperty("body").GetProperty("environment");
            }
        }
        finally
        {
            WorkspaceCleanup.Delete(checkout);
        }
    }
}
