// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class SoftwareVerificationCommandTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDeclaredLocalCheckWritesItsRecordAndLeavesReleaseCommitOpen(bool canKeepReceipt)
    {
        string scratch = CliHarness.TempDirectory("release-check-observation");
        string checkout = Path.Combine(scratch, "checkout");
        Directory.CreateDirectory(checkout);
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            ContextJourneyTests.Git(checkout, "init", "-q", "--initial-branch=main");
            ContextJourneyTests.Git(checkout, "config", "core.autocrlf", "false");
            ContextJourneyTests.Git(checkout, "remote", "add", "origin", $"https://github.com/{ReleaseFlowFixture.Repository}.git");
            ContextJourneyTests.Git(checkout, "commit", "-qm", "Release commit fixture", "--allow-empty");
            string commit = new GitCommandAdapter().Inspect(checkout).Commit;
            string[] command = ["git", "rev-parse", "HEAD"];
            using var flow = new ReleaseCommitVerificationFixture(declareCi: false, releaseCommit: commit, localCommand: command);
            var repository = PolicyFixture.Body(flow.Repository);
            repository["role"] = "Current source for releases.";
            RecordEnvelope current = flow.Run.Add("resource", repository, supersedes: flow.Repository.Id);
            string root = flow.Run.Estate.Root;
            using var api = EstateService.Open(root);
            api.KeyStores = [flow.Run.Records.BuilderSigner.Store];
            if (!canKeepReceipt)
            {
                var receipts = new ObservationReceipts(root, api.Session.Manifest.Estate, api.Session.Profile, api.Session.Home);
                File.WriteAllText(Path.GetDirectoryName(receipts.IndexPath)!, "Receipt directory unavailable in this fixture.");
            }

            Assert.NotEqual("done", ReleaseCommit(api, flow.Run.Goal.Id).GetProperty("state").GetString());

            CliHarness.Outcome passed = CliHarness.RunWithApi(api, null, ["--estate", root, "--json", "check", "run",
                "--by", flow.Run.Estate.BuilderId, "--resource", current.Id, "--in", checkout, "--", .. command]);
            Assert.True(passed.Code == 0, passed.Out + passed.Err);
            Assert.Equal("passed", passed.Json.GetProperty("outcome").GetString());
            Assert.Equal(commit, passed.Json.GetProperty("commit").GetString());

            string verification = passed.Json.GetProperty("verification").GetProperty("id").GetString()!;
            Assert.NotNull(api.Record(verification));
            JsonElement step = ReleaseCommit(api, flow.Run.Goal.Id);
            Assert.NotEqual("done", step.GetProperty("state").GetString());
            Assert.NotEqual("failed", step.GetProperty("state").GetString());
            Assert.DoesNotContain(step.GetProperty("outputs").EnumerateArray(), output => output.GetProperty("name").GetString() == "check");
            CliHarness.Outcome text = CliHarness.RunWithApi(api, null, "--estate", root, "goal", "next", flow.Run.Goal.Id);
            CliHarness.Outcome json = CliHarness.RunWithApi(api, null, "--estate", root, "--json", "goal", "next", flow.Run.Goal.Id);
            Assert.Equal(0, text.Code);
            Assert.Equal(0, json.Code);
            Assert.Contains(text.Out.Split('\n'), NamesLocalWait);
            JsonElement renderedStep = Assert.Single(json.Json.GetProperty("flow").GetProperty("steps").EnumerateArray(),
                entry => entry.GetProperty("key").GetString() == "release-commit");
            Assert.Contains(renderedStep.GetProperty("reasons").EnumerateArray(), reason => NamesLocalWait(reason.GetString()!));
            if (canKeepReceipt)
            {
                var receipts = new ObservationReceipts(root, api.Session.Manifest.Estate, api.Session.Profile, api.Session.Home);
                RecordEnvelope record = api.Session.Load().ById[verification];
                Assert.NotNull(receipts.Matches(record));
            }
            else
            {
                Assert.Contains("could not keep its local receipt", passed.Err, StringComparison.Ordinal);
            }

            bool NamesLocalWait(string reason) => reason.Contains(verification, StringComparison.Ordinal)
                && reason.Contains(commit, StringComparison.Ordinal)
                && reason.Contains("CODE-217", StringComparison.Ordinal)
                && reason.Contains("0.9.8", StringComparison.Ordinal)
                && reason.Contains("declared CI", StringComparison.Ordinal);
        }
        finally
        {
            WorkspaceCleanup.Delete(scratch);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObservingCIRequiresTheApprovedCheckoutToCompleteTheReleaseCommit(bool dispatch)
    {
        string scratch = CliHarness.TempDirectory("release-ci-observation");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            var (provider, workflowHash) = GitHubVerificationCheckoutTests.ObservedCheckout.Create(dispatch);
            using var flow = new ReleaseCommitVerificationFixture(ciWorkflowHash: workflowHash);
            string root = flow.Run.Estate.Root;
            using var api = EstateService.Open(root);
            api.KeyStores = [flow.Run.Records.BuilderSigner.Store];
            api.Providers = new ProviderRegistry();
            api.Providers.Register(provider);

            CliHarness.Outcome observed = CliHarness.RunWithApi(api, null, "--estate", root, "--json", "check", "observe",
                "--by", flow.Run.Estate.BuilderId, "--resource", flow.Repository.Id, "--run", "42",
                "--workflow", ReleaseCommitVerificationFixture.CiWorkflow);
            Assert.True(observed.Code == 0, observed.Out + observed.Err);
            Assert.Equal("success", observed.Json.GetProperty("conclusion").GetString());
            Assert.Equal(ReleaseCommitVerificationFixture.Commit, observed.Json.GetProperty("commit").GetString());
            Assert.Equal(dispatch, ReleaseCommit(api, flow.Run.Goal.Id).GetProperty("state").GetString() == "done");
        }
        finally
        {
            WorkspaceCleanup.Delete(scratch);
        }
    }

    private static JsonElement ReleaseCommit(EstateService api, string goal)
    {
        NextResponse next = Assert.IsType<NextResponse>(api.GoalNext(goal));
        return Assert.Single(next.Json.GetProperty("flow").GetProperty("steps").EnumerateArray(),
            instance => instance.GetProperty("key").GetString() == "release-commit");
    }

    [Theory]
    [InlineData("url", false)]
    [InlineData("url", true)]
    [InlineData("ssh", false)]
    [InlineData("ssh", true)]
    [InlineData("ambiguous", false)]
    [InlineData("ambiguous", true)]
    public void ARunNotFoundNeverDisplaysTheRepositoryLogin(string form, bool json)
    {
        using var estate = new TestEstate(recordFormat: 3);
        var resource = estate.Add("resource", estate.OperatorId, """
            {"kind":"repository","name":"Widget","role":"Product source","location":{"github":"Example/Widget"},"visibility":"public"}
            """);
        using var api = EstateService.Open(estate.Root);
        api.Providers = new ProviderRegistry();
        string marker = Guid.NewGuid().ToString("N");
        (string address, string display) = form switch
        {
            "url" => ($"https://git:{marker}@github.com/Example/Widget.git", "https://github.com/Example/Widget.git"),
            "ssh" => ($"{marker}@github.com:Example/Widget.git", "github.com:Example/Widget.git"),
            _ => ($"https://git:{marker}@@github.com/Example/Widget.git", $"resource {resource.Id}"),
        };
        var calls = new List<string[]>();
        api.Providers.Register(new GitHubReleaseProvider(info =>
        {
            calls.Add([.. info.ArgumentList]);
            return new ProcessResult(ProcessOutcome.Exited, true, 1, "", "No such run.");
        }));

        string[] options = json ? ["--json"] : [];
        CliHarness.Outcome outcome = CliHarness.RunWithApi(api, null, ["--estate", estate.Root, .. options, "check", "observe",
            "--by", estate.OperatorId, "--resource", resource.Id, "--repository", address, "--run", "42"]);
        Assert.True(outcome.Code == 2 && outcome.Out.Length == 0
            && !outcome.Err.Contains(marker, StringComparison.Ordinal), "The observation error exposed the repository login.");
        Assert.Equal($"error: No run 42 is observable in {display}.{Environment.NewLine}", outcome.Err);
        Assert.True(Assert.Single(calls)[4] == address, "The observation did not use the original address.");
        Assert.Empty(api.Records("verification"));
    }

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
