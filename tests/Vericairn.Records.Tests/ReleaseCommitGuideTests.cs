// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public sealed class ReleaseCommitGuideTests
{
    [Fact]
    public void DocumentedReleaseCommitResultPassesValidation()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Vericairn.slnx"))) root = root.Parent;
        Assert.NotNull(root);

        string guide = File.ReadAllText(Path.Combine(root.FullName, "docs", "software.md")).ReplaceLineEndings("\n");
        string section = Assert.Single(Regex.Matches(guide,
            @"^### Verifying the release commit in 1\.0\.1\n(?<body>[\s\S]+?)(?=^#{1,3} )", RegexOptions.Multiline)).Groups["body"].Value;
        Match[] examples = Regex.Matches(section, @"^```json\n(?<body>[\s\S]+?)^```$", RegexOptions.Multiline).ToArray();

        using var run = new ReleaseFlowFixture();
        RecordEnvelope repository = run.Add("resource", new JsonObject
        {
            ["kind"] = "repository", ["name"] = "Example source", ["role"] = "Source for releases.",
            ["location"] = new JsonObject { ["github"] = ReleaseFlowFixture.Repository }, ["visibility"] = "private",
        });
        RecordEnvelope scaffold = run.WorkStep("release-commit", ("frozen-index", ReleaseFlowFixture.Hash('3'), "application/json"));
        JsonObject body;
        if (examples.Length == 1)
        {
            // The prose-only procedure names the output and two fields of the change.
            Assert.Contains("`change.repository`", section, StringComparison.Ordinal);
            Assert.Contains("`change.head`", section, StringComparison.Ordinal);
            body = PolicyFixture.Body(scaffold);
            body["change"] = new JsonObject { ["repository"] = repository.Id, ["head"] = new string('a', 40) };
        }
        else
        {
            string example = Assert.Single(examples.Skip(1)).Groups["body"].Value;
            body = JsonNode.Parse(example.Replace("<original repository resource ID>", repository.Id, StringComparison.Ordinal))!.AsObject();
        }
        RecordEnvelope result = run.Add("result", body, builder: true, subject: scaffold.Subject, supersedes: scaffold.Id);

        EstateModel model = run.Estate.Load();
        Finding[] errors = model.Findings.Where(f => f.Severity == Severity.Error &&
            f.Location.StartsWith(result.ExpectedPath, StringComparison.Ordinal)).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(e => e.ToString())));
    }
}
