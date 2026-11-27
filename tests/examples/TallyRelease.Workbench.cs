// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

public partial class ReleaseJourneyTests
{
    [Fact]
    public async Task J158_TheReleaseWorkspaceChecksAndOpensTheExactTallyCandidate()
    {
        const string repository = "Example/tally";
        const string version = "0.2.0";
        string root = Seed.Temp("wb-tally-release");
        string scratch = Seed.Temp("wb-tally-inputs");
        try
        {
            string op = Seed.Init(root, "Example Ventures");
            string device = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Tally release signer", "--custody", "file"));
            Seed.Cli("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "Admit the tally fixture signer.");
            string product = Seed.Id(Seed.Cli("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", Seed.Write(scratch, "product.json", """
                {"name":"tally","slug":"tally","summary":"A tiny command-line tally.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}],"release":{"destination":{"provider":"github-releases","settings":{"repository":"Example/tally"}}}}
                """)));
            var provider = new FakeReleaseProvider();
            using EstateService api = EstateService.Open(root);
            api.Providers = new ProviderRegistry();
            api.Providers.Register(provider);
            ReleaseGateSource.Prepare(api, repository, provider.HeadSha);
            RecordResponse exactProduct = api.Record(product)!;
            var workspace = new ReleaseWorkspace([new ProductRow(product, "tally", "tally", "A tiny command-line tally.", "Community", "CLI",
                "github-releases", new Dictionary<string, string>(StringComparer.Ordinal) { ["repository"] = repository }, exactProduct.Hash)], api.ProviderRows())
            {
                Version = version, Commit = provider.HeadSha, Qualified = "linux-x64", Limitations = "The builder uses a test provider.",
            };

            await workspace.CheckAsync(api, op, TestContext.Current.CancellationToken);
            Assert.Equal("checked", workspace.LastResponse?.Status);
            Assert.Equal(provider.HeadSha, workspace.LastResponse?.Check?.Commit);
            Assert.True(workspace.LastResponse?.Check?.BasisBytes > 0);
            Assert.Empty(provider.Dispatches);
            Assert.Empty(api.Records("operation"));

            await workspace.SubmitAsync(api, op, TestContext.Current.CancellationToken);
            Assert.Equal("dispatched", workspace.LastResponse?.Status);
            string run = workspace.LastResponse!.Run!;
            provider.CompleteRun(repository, run, true, version, ["tally-0.2.0-linux-x64.tar.gz"]);
            await workspace.ObserveAsync(api, op, TestContext.Current.CancellationToken);
            Assert.Equal("observed-success", workspace.LastResponse?.Status);
            RecordWritten candidate = Assert.IsType<RecordWritten>(workspace.LastResponse?.Candidate);
            RecordResponse exactCandidate = api.Record(candidate.Id)!;
            var review = new ReviewWorkspace(exactCandidate, "", "Review tally", "Review the exact tally candidate.", [], op, "operator");
            Assert.Equal(candidate.Id, review.SubjectId);
            Assert.Equal(candidate.Hash, review.Prepared.SubjectHash);
            Assert.Equal("candidate", exactCandidate.Envelope.GetProperty("body").GetProperty("status").GetString());
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }
}
