// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>Follows the guide's fallback for a release that checked observation cannot finish, with the guide's own commands and files.</summary>
[Collection("cli")]
public sealed class ReleaseFallbackGuideTests
{
    [Theory]
    [InlineData(2, "missing attempt")]
    [InlineData(3, "missing attempt")]
    [InlineData(2, "no run number")]
    [InlineData(3, "no run number")]
    [InlineData(3, "no run number after a resumption")]
    public void TheGuidesFallbackEndsInARecordedPublication(int format, string stopped)
    {
        CliHarness.EnsureHome();
        using var fixture = new GitHubProductReleaseProofTests.Fixture(receipt: stopped == "missing attempt", recordFormat: format);
        string scratch = CliHarness.TempDirectory("release-fallback");
        try
        {
            RecordEnvelope? stop = stopped == "no run number after a resumption" ? fixture.ResumeAHeldRelease() : null;
            string operation = stop is null ? fixture.Dispatch().Operation!.Id : fixture.Service.Session.Load().Latest(stop).Id;
            if (stopped == "missing attempt") fixture.ChangeEvidence(stopped);
            ReleaseResponse stuck = fixture.Service.ReleaseObserve(fixture.Observe);
            Assert.Equal("held", stuck.Status);

            string[] blocks = Blocks();
            var values = new Dictionary<string, string>
            {
                ["1.4.0"] = "1.0.0", ["4711"] = "100", ["<operator-id>"] = fixture.Observe.By, ["<product-id>"] = fixture.Submit.Product,
                ["<operation-id>"] = operation, ["<release-commit>"] = fixture.Submit.Commit!,
                ["<widget-hash>"] = ContentHash.Sha256("Widget archive"u8), ["<manual-hash>"] = ContentHash.Sha256("Widget manual"u8),
            };
            string[] commands = Fill(blocks[0]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(5, commands.Length);

            JsonObject build = JsonNode.Parse(fixture.Service.Session.Load().ById[operation].Body.GetRawText())!.AsObject();
            foreach ((string member, JsonNode? value) in JsonNode.Parse(Fill(blocks[1]))!.AsObject()) build[member] = value!.DeepClone();
            // A revision that leaves a signed fact out is refused, and the refusal names the fact.
            JsonObject lacking = build.DeepClone().AsObject();
            lacking["target"]!.AsObject().Remove("release-authorities");
            CliHarness.WriteJson(scratch, "build.json", lacking.ToJsonString());
            CliHarness.Outcome refused = Run(commands[0]);
            Assert.NotEqual(0, refused.Code);
            Assert.Contains("release-authorities", refused.Out + refused.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("release submit", refused.Out + refused.Err, StringComparison.Ordinal);

            CliHarness.WriteJson(scratch, "build.json", build.ToJsonString());
            RecordEnvelope revision = Written(commands[0], "operation");
            (values["<build-id>"], values["<build-hash>"]) = (revision.Id, revision.ComputedHash);
            CliHarness.WriteJson(scratch, "candidate.json", Fill(blocks[2]));
            RecordEnvelope candidate = Written(commands[1], "release");
            (values["<candidate-id>"], values["<candidate-hash>"]) = (candidate.Id, candidate.ComputedHash);
            CliHarness.WriteJson(scratch, "accept-release.json", """{"statement":"Accept the checked candidate.","basis":[],"self":true}""");
            Written(commands[2], "acceptance");
            fixture.PublishByHand(Fill(commands[3]), fixture.Submit.Commit!);

            CliHarness.Outcome published = Run(commands[4]);

            Assert.True(published.Code == 0, published.Out + published.Err);
            Assert.Equal("published", published.Json.GetProperty("status").GetString());
            Assert.Equal("published", EstateModel.BodyString(fixture.Service.Session.Load().Latest(candidate), "status"));
            Assert.Equal(1, fixture.Dispatches);
            Assert.Equal(0, fixture.Service.Validate().Errors);

            string Fill(string text) => values.Aggregate(text, (filled, value) => filled.Replace(value.Key, value.Value, StringComparison.Ordinal));

            CliHarness.Outcome Run(string command)
            {
                string[] words = Fill(command).Split(' ');
                Assert.Equal("vericairn", words[0]);
                int body = Array.IndexOf(words, "--body");
                if (body > 0) words[body + 1] = Path.Combine(scratch, words[body + 1]);
                return CliHarness.RunWithApi(fixture.Service, null, ["--estate", fixture.Root, "--json", .. words[1..]]);
            }

            RecordEnvelope Written(string command, string type)
            {
                CliHarness.Outcome outcome = Run(command);
                Assert.True(outcome.Code == 0, outcome.Out + outcome.Err);
                return fixture.Service.Session.Load().Records.Where(record => record.Type == type).OrderBy(record => record.Id, StringComparer.Ordinal).Last();
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    // The fallback's commands, the two members of build.json, and candidate.json.
    private static string[] Blocks()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx"))) root = Path.GetDirectoryName(root);
        string guide = File.ReadAllText(Path.Combine(root!, "docs", "software.md")).ReplaceLineEndings("\n");
        int start = guide.IndexOf("**When checked observation cannot finish a release.**", StringComparison.Ordinal);
        Assert.True(start >= 0, "The guide has no fallback.");
        // The product's guide names no work order of Vericairn's own estate.
        string fallback = guide[start..guide.IndexOf("fencing the previous dispatch path.", start, StringComparison.Ordinal)];
        Assert.DoesNotMatch(@"\b(OPS|CODE|PROC|FIX|REL)-\d+", fallback);
        string[] blocks = [.. Regex.Matches(guide[start..], @"```(?:sh|json)\n(.*?)```", RegexOptions.Singleline).Take(3)
            .Select(match => Regex.Replace(match.Groups[1].Value, "^   ", "", RegexOptions.Multiline).Trim())];
        Assert.Equal(3, blocks.Length);
        return blocks;
    }
}
