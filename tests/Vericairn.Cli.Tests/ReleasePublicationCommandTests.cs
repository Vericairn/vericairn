// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ReleasePublicationCommandTests
{
    private const string Version = "1.0.0";
    private const string Tag = "v" + Version;
    private const string Repository = "Example/widget";
    private const string Package = "widget.zip";
    private const string Manual = $"gh release edit {Tag} -R {Repository} --draft=false --latest";

    [Theory]
    [InlineData("unchanged", false, null, null)]
    [InlineData("unchanged", true, null, null)]
    [InlineData("deleted", true, "release.draft-missing", "accepted draft")]
    [InlineData("another commit", true, "release.publication-identity", "commit")]
    [InlineData("added file", true, "release.publication-assets", "extra.zip")]
    [InlineData("removed file", true, "release.publication-assets", "manual.txt")]
    [InlineData("changed bytes", true, "release.publication-assets", Package)]
    [InlineData("changed bytes", false, "release.publication-assets", Package)]
    [InlineData("unreadable digest", true, "provider", "could not read the digest for widget.zip")]
    public void ObserveShowsTheCommandOnlyForTheRecordedDraft(string change, bool accept, string? code, string? detail)
    {
        CliHarness.EnsureHome();
        using var fixture = new ReleaseLineFixture();
        TestEstate estate = fixture.Estate;
        var signer = estate.AdmitFileSigner();
        estate.NameFirstAuthority(Assert.Single(estate.Load().OfType("admission")).Id);
        using var api = EstateService.Open(estate.Root);
        api.KeyStores = [signer.Store];
        var provider = new FakeReleaseProvider();
        api.Providers = new ProviderRegistry();
        api.Providers.Register(provider);
        ReleaseGateSource.Prepare(api, Repository, provider.HeadSha);

        CliHarness.Outcome submitted = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "--json", "release", "submit",
            "--product", fixture.Product.Id, "--version", Version, "--by", estate.OperatorId, "--provider", provider.Provider,
            "--repository", Repository, "--commit", provider.HeadSha, "--expected", fixture.Product.ComputedHash);
        Assert.True(submitted.Code == 0, submitted.Out + submitted.Err);
        string run = submitted.Json.GetProperty("run").GetString()!;
        string[] files = [Package, "manual.txt"];
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [Package] = [1, 2, 3] };
        provider.CompleteRun(Repository, run, true, Version, files, contents: contents);

        string[] observe = ["--estate", estate.Root, "release", "observe", "--version", Version, "--by", estate.OperatorId,
            "--provider", provider.Provider, "--repository", Repository];
        CliHarness.Outcome built = CliHarness.RunWithApi(api, null, ["--json", .. observe]);
        Assert.True(built.Code == 0, built.Out + built.Err);
        RecordEnvelope candidate = api.Session.Load().ById[built.Json.GetProperty("candidate").GetProperty("id").GetString()!];
        Assert.Equal(JsonValueKind.Null, built.Json.GetProperty("publish").ValueKind);
        Assert.Contains($"Accept candidate {candidate.Id} at its exact hash", built.Json.GetProperty("message").GetString(), StringComparison.Ordinal);
        if (accept)
        {
            JsonElement body = JsonSerializer.SerializeToElement(new { statement = "Accept the exact build.", basis = Array.Empty<string>(), self = true });
            WriteOutcome acceptance = api.NewRecord(new("acceptance", estate.OperatorId, body, $"release:{candidate.Id}:{candidate.ComputedHash}"));
            Assert.True(acceptance.Ok, acceptance.Problem?.Message);
        }

        switch (change)
        {
            case "unchanged":
                break;
            case "deleted":
                provider.DeleteDraft(Repository, Tag);
                break;
            case "another commit":
                provider.HeadSha = new string('e', 40);
                DispatchReceipt rebuilt = provider.Dispatch(Assert.Single(provider.Dispatches) with { ExpectedCommit = provider.HeadSha });
                provider.CompleteRun(Repository, rebuilt.RunId!, true, Version, files, contents: contents);
                break;
            case "added file":
                provider.CompleteRun(Repository, run, true, Version, [.. files, "extra.zip"], contents: contents);
                break;
            case "removed file":
                provider.CompleteRun(Repository, run, true, Version, [Package], contents: contents);
                break;
            case "changed bytes":
                provider.CompleteRun(Repository, run, true, Version, files,
                    contents: new Dictionary<string, byte[]>(StringComparer.Ordinal) { [Package] = [4, 5, 6] });
                break;
            case "unreadable digest":
                api.Providers.Register(new UnreadableDraft(provider));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }

        string[] before = RecordHashes();
        DispatchRequest[] dispatches = [.. provider.Dispatches];
        CliHarness.Outcome machine = CliHarness.RunWithApi(api, null, ["--json", .. observe]);
        Assert.Equal(before, RecordHashes());
        CliHarness.Outcome plain = CliHarness.RunWithApi(api, null, observe);
        Assert.Equal(before, RecordHashes());
        Assert.Equal(dispatches, provider.Dispatches);

        if (detail is null && accept)
        {
            AssertShowsCommand(machine, plain);
        }
        else if (detail is null)
        {
            AssertNeedsAcceptance(machine, plain, candidate.Id);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, machine.Json.GetProperty("publish").ValueKind);
            Assert.DoesNotContain("gh release edit", plain.Out + plain.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("gh release edit", machine.Out + machine.Err, StringComparison.Ordinal);
            Assert.Contains(detail, machine.Json.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(detail, CliHarness.Unfold(plain.Out + plain.Err), StringComparison.OrdinalIgnoreCase);
            if (code is not null)
            {
                Assert.Equal(CommandContext.Failed, machine.Code);
                Assert.Equal(CommandContext.Failed, plain.Code);
                Assert.Equal(code, machine.Json.GetProperty("problem").GetProperty("code").GetString());
            }
            if (change == "deleted")
            {
                Assert.Contains("nothing was published by Vericairn", machine.Out, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("nothing was published by Vericairn", CliHarness.Unfold(plain.Out + plain.Err), StringComparison.OrdinalIgnoreCase);
            }

            api.Providers.Register(provider);
            provider.CompleteRun(Repository, run, true, Version, files, contents: contents);
            CliHarness.Outcome repaired = CliHarness.RunWithApi(api, null, ["--json", .. observe]);
            CliHarness.Outcome repairedPlain = CliHarness.RunWithApi(api, null, observe);
            if (accept)
                AssertShowsCommand(repaired, repairedPlain);
            else
                AssertNeedsAcceptance(repaired, repairedPlain, candidate.Id);
            Assert.Equal(before, RecordHashes());
            Assert.Equal(dispatches, provider.Dispatches);
        }

        string[] RecordHashes() => api.Session.Load().Records.Select(record => record.Id + ":" + record.ComputedHash).Order(StringComparer.Ordinal).ToArray();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    public void GitHubDraftProofControlsTheCommandInBothOutputForms(bool symbolic, bool tagExists, bool wrongTagCommit)
    {
        CliHarness.EnsureHome();
        using var fixture = new GitHubProductReleaseProofTests.Fixture();
        fixture.DraftTagExists = tagExists;
        if (symbolic) fixture.Draft["target_commitish"] = "main";
        fixture.Dispatch();
        var request = fixture.Observe;
        string[] observe = ["--estate", fixture.Root, "release", "observe", "--version", request.Version, "--by", request.By,
            "--product", request.Product!, "--provider", request.Provider!, "--repository", request.Repository!];
        CliHarness.Outcome admitted = CliHarness.RunWithApi(fixture.Service, null, ["--json", .. observe]);
        Assert.True(admitted.Code == 0, admitted.Out + admitted.Err);
        var candidate = fixture.Service.Session.Load().ById[admitted.Json.GetProperty("candidate").GetProperty("id").GetString()!];
        fixture.Accept(candidate);
        var before = fixture.RecordPins();
        if (wrongTagCommit) fixture.ChangeEvidence("existing tag moved");

        CliHarness.Outcome machine = CliHarness.RunWithApi(fixture.Service, null, ["--json", .. observe]);
        CliHarness.Outcome plain = CliHarness.RunWithApi(fixture.Service, null, observe);

        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(1, fixture.Dispatches);
        if (wrongTagCommit)
        {
            Assert.Equal(CommandContext.Failed, machine.Code);
            Assert.Equal(CommandContext.Failed, plain.Code);
            Assert.Equal(JsonValueKind.Null, machine.Json.GetProperty("publish").ValueKind);
            Assert.Equal("release.publication-identity", machine.Json.GetProperty("problem").GetProperty("code").GetString());
            Assert.DoesNotContain("gh release edit", plain.Out + plain.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("gh release edit", machine.Out + machine.Err, StringComparison.Ordinal);
            return;
        }

        string command = $"gh release edit v{request.Version} -R github.com/{request.Repository} --draft=false --latest";
        if (symbolic && !tagExists) command += $" --target {fixture.Submit.Commit}";
        Assert.Equal(0, machine.Code);
        Assert.Equal(0, plain.Code);
        Assert.Equal(command, machine.Json.GetProperty("publish").GetString());
        Assert.Contains(command, CliHarness.Unfold(plain.Out), StringComparison.Ordinal);
    }

    private static void AssertNeedsAcceptance(CliHarness.Outcome machine, CliHarness.Outcome plain, string candidate)
    {
        string instruction = $"Accept candidate {candidate} at its exact hash";
        Assert.Equal(0, machine.Code);
        Assert.Equal(0, plain.Code);
        Assert.Equal(JsonValueKind.Null, machine.Json.GetProperty("publish").ValueKind);
        Assert.DoesNotContain("gh release edit", CliHarness.Unfold(plain.Out + plain.Err), StringComparison.Ordinal);
        Assert.Contains(instruction, machine.Json.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains(instruction, CliHarness.Unfold(plain.Out), StringComparison.Ordinal);
    }

    private static void AssertShowsCommand(CliHarness.Outcome machine, CliHarness.Outcome plain)
    {
        Assert.Equal(0, machine.Code);
        Assert.Equal(0, plain.Code);
        Assert.Equal(Manual, machine.Json.GetProperty("publish").GetString());
        Assert.Contains(Manual, plain.Out, StringComparison.Ordinal);
    }

    private sealed class UnreadableDraft(FakeReleaseProvider inner) : IReleaseProvider
    {
        public string Provider => inner.Provider;
        public ProviderDescriptor Descriptor => inner.Descriptor;
        public DispatchReceipt Dispatch(DispatchRequest request) => throw new InvalidOperationException("This fixture only reads the draft.");
        public RunObservation? ObserveRun(string destination, string runId) => inner.ObserveRun(destination, runId);
        public ReleaseObservation? ObserveReleasePresence(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            inner.ObserveRelease(destination, tag, settings);
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            throw new ProviderRefusedException($"The provider could not read the digest for {Package}.");
        public string ManualPublicationCommand(string destination, string tag) => inner.ManualPublicationCommand(destination, tag);
    }
}
