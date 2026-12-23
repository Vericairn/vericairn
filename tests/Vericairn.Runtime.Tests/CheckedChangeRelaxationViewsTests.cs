// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class CheckedChangeRelaxationViewsTests
{
    [Fact]
    public void AllViewsShowCurrentRepositorySettingsWithTheirReasonsAndDecisions()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        RecordEnvelope decision = Decision(fixture.Estate, signing);
        JsonObject code = fixture.Entry("code");
        JsonObject tools = fixture.OtherEntry();
        string repository = code["repository"]!.GetValue<string>();
        code["settings"] = new JsonObject
        {
            ["guard"] = new JsonObject { ["tags"] = "allowed" },
            ["hostStatus"] = "none",
            ["requiresReader"] = true,
        };
        const string tagReason = "The code repository pushes release tags.";
        const string statusReason = "The host does not support commit status.";
        code["relaxations"] = new JsonArray(
            new JsonObject { ["setting"] = "guard.tags", ["reason"] = tagReason, ["decision"] = decision.Id },
            new JsonObject { ["setting"] = "hostStatus", ["reason"] = statusReason, ["decision"] = decision.Id });
        string current = fixture.Declare(fixture.Product, signing.Signer, code, tools);
        int recorded = fixture.Estate.Load().Records.Count;

        foreach ((string text, JsonElement json) in Views(fixture.Service))
        {
            Assert.Contains("Checked-change relaxations", text, StringComparison.Ordinal);
            Assert.Contains("Widget (" + repository + "), guard.tags", text, StringComparison.Ordinal);
            Assert.Contains("Widget (" + repository + "), hostStatus", text, StringComparison.Ordinal);
            Assert.Contains("decision " + decision.Id, text, StringComparison.Ordinal);
            JsonElement[] rows = json.GetProperty("checkedChangeRelaxations").EnumerateArray().ToArray();
            Assert.Equal(["guard.tags", "hostStatus"], rows.Select(row => Text(row, "setting")));
            Assert.Equal([tagReason, statusReason], rows.Select(row => Text(row, "reason")));
            Assert.All(rows, row =>
            {
                Assert.Equal(repository, Text(row, "repository"));
                Assert.Equal("Widget", Text(row, "repositoryName"));
                Assert.Equal("code", Text(row, "declaration"));
                Assert.Equal(decision.Id, Text(row, "decision"));
                Assert.Contains(Text(row, "reason")!, text, StringComparison.Ordinal);
            });
        }

        Assert.Equal(recorded, fixture.Estate.Load().Records.Count);
        fixture.Declare(current, fixture.Entry("code"), tools);
        foreach ((string text, JsonElement json) in Views(fixture.Service))
        {
            Assert.DoesNotContain("Checked-change relaxations", text, StringComparison.Ordinal);
            Assert.False(json.TryGetProperty("checkedChangeRelaxations", out _));
        }
    }

    [Fact]
    public void AllViewsShowTheApprovedReplacementTrailerForOnlyItsRepository()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        CommitMessageTests.Declare(fixture.Estate, signing, "message-trailers",
            CommitMessageTests.Rule("trailer", CommitMessages.Kind, new() { ["trailer"] = "Reviewed-by: Estate Reviewer" }));
        RecordEnvelope decision = Decision(fixture.Estate, signing);
        const string reason = "Use the repository's trailer during its transition.";
        JsonObject entry = fixture.Entry("code");
        entry["settings"] = new JsonObject
        {
            ["requiresReader"] = true,
            ["messages"] = new JsonObject { ["trailer"] = "Signed-off-by: Repository Builder" },
        };
        entry["relaxations"] = new JsonArray(new JsonObject
        {
            ["setting"] = "messages.trailer", ["reason"] = reason, ["decision"] = decision.Id,
        });
        fixture.Declare(fixture.Product, signing.Signer, entry, fixture.OtherEntry());
        string repository = entry["repository"]!.GetValue<string>();

        foreach ((string text, JsonElement json) in Views(fixture.Service))
        {
            Assert.Contains("Widget (" + repository + "), messages.trailer", text, StringComparison.Ordinal);
            Assert.Contains("decision " + decision.Id, text, StringComparison.Ordinal);
            Assert.Contains(reason, text, StringComparison.Ordinal);
            JsonElement row = Assert.Single(json.GetProperty("checkedChangeRelaxations").EnumerateArray());
            Assert.Equal(repository, Text(row, "repository"));
            Assert.Equal("code", Text(row, "declaration"));
            Assert.Equal("messages.trailer", Text(row, "setting"));
            Assert.Equal(reason, Text(row, "reason"));
            Assert.Equal(decision.Id, Text(row, "decision"));
        }
    }

    [Fact]
    public void AgentViewsListAnApprovedReplacementWhoseDecisionIsWithheld()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        CommitMessageTests.Declare(fixture.Estate, signing, "message-trailers",
            CommitMessageTests.Rule("trailer", CommitMessages.Kind, new() { ["trailer"] = "Reviewed-by: Estate Reviewer" }));
        const string decisionTitle = "Approve the repository transition";
        const string reason = "Use the replacement trailer during the transition.";
        const string statusReason = "The host does not support commit status.";
        const string replacement = "Signed-off-by: Repository Builder";
        string person = fixture.Estate.OperatorId;
        RecordWritten decision;
        using (fixture.Service.ForMcpRequest(localSession: Guid.NewGuid().ToString("N")))
        {
            decision = RunEstate.Ok(fixture.Service.NewRecord(new("decision", person, RunEstate.Json($$"""
                {"title":"{{decisionTitle}}","statement":"Approve these settings.","summary":"Set the repository checks.",
                 "synthesis":"Review the checks and their effects.","effects":["Allow the named relaxations."],"affects":[],
                 "decidedBy":"{{person}}","decidedAt":"{{RecordParser.FormatTimestamp(DateTimeOffset.UtcNow)}}","stake":"medium",
                 "notAuthorized":["publication"]}
                """))));
        }
        JsonObject entry = fixture.Entry("code");
        entry["settings"] = new JsonObject
        {
            ["requiresReader"] = true,
            ["hostStatus"] = "none",
            ["messages"] = new JsonObject { ["trailer"] = replacement },
        };
        entry["relaxations"] = new JsonArray(
            new JsonObject { ["setting"] = "messages.trailer", ["reason"] = reason, ["decision"] = decision.Id },
            new JsonObject { ["setting"] = "hostStatus", ["reason"] = statusReason, ["decision"] = decision.Id });
        string product = fixture.Declare(fixture.Product, signing.Signer, entry);
        Assert.Equal(0, fixture.Service.Validate().Errors);
        fixture.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget\n\n" + replacement)];
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Contains(decision.Id, pushed.Message, StringComparison.Ordinal);

        using IDisposable reading = fixture.Service.ForMcpRequest(localSession: Guid.NewGuid().ToString("N"));
        Assert.Throws<McpExposureRefusal>(() => fixture.Service.Record(decision.Id));
        string declaration = fixture.Service.Record(product)!.Envelope.GetRawText();
        Assert.Contains(reason, declaration, StringComparison.Ordinal);
        Assert.Contains(decision.Id, declaration, StringComparison.Ordinal);
        StatusResponse status = fixture.Service.Status();
        ProgressResponse progress = fixture.Service.Progress();
        Assert.False(status.HasErrors);
        Assert.False(progress.HasErrors);
        Assert.Multiple(() => CheckRows(status.Text, status.Json), () => CheckRows(progress.Text, progress.Json));

        void CheckRows(string text, JsonElement json)
        {
            Assert.DoesNotContain(decisionTitle, text, StringComparison.Ordinal);
            Assert.DoesNotContain(decisionTitle, json.GetRawText(), StringComparison.Ordinal);
            JsonElement rows = json.GetProperty("checkedChangeRelaxations");
            JsonElement host = Assert.Single(rows.EnumerateArray(), row => Text(row, "setting") == "hostStatus");
            Assert.Equal(statusReason, Text(host, "reason"));
            Assert.Equal(decision.Id, Text(host, "decision"));
            JsonElement trailer = Assert.Single(rows.EnumerateArray(), row => Text(row, "setting") == "messages.trailer");
            Assert.Equal(entry["repository"]!.GetValue<string>(), Text(trailer, "repository"));
            Assert.Equal(reason, Text(trailer, "reason"));
            Assert.Equal(decision.Id, Text(trailer, "decision"));
            Assert.Contains(reason, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AllViewsOmitAReplacementWithARefusedDecisionReference()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        CommitMessageTests.Declare(fixture.Estate, signing, "message-trailers",
            CommitMessageTests.Rule("trailer", CommitMessages.Kind, new() { ["trailer"] = "Reviewed-by: Estate Reviewer" }));
        const string replacement = "Signed-off-by: Repository Builder";
        const string reason = "Use the repository's trailer during its transition.";
        JsonObject entry = fixture.Entry("code");
        entry["settings"] = new JsonObject
        {
            ["requiresReader"] = true,
            ["messages"] = new JsonObject { ["trailer"] = replacement },
        };
        entry["relaxations"] = new JsonArray(new JsonObject
        {
            ["setting"] = "messages.trailer", ["reason"] = reason, ["decision"] = fixture.Product,
        });
        string product = fixture.Declare(fixture.Product, signing.Signer, entry);
        fixture.Reopen();
        fixture.Adapter.Commits = [new(ChangesFlowTests.Head, "Add the widget\n\n" + replacement)];

        Assert.Contains(fixture.Service.Validate().Findings, finding => finding.Code == "body.reference"
            && finding.Message.Contains("must reference a decision record", StringComparison.Ordinal));
        ChangeResponse push = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.False(push.Ok, push.Message);
        Assert.Equal(0, fixture.Adapter.Pushes);

        Assert.All(Views(fixture.Service, hasErrors: true), view =>
        {
            Assert.False(view.Json.TryGetProperty("checkedChangeRelaxations", out _));
            Assert.DoesNotContain(reason, view.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void RelaxationViewsKeepApprovalDetailsWithoutRepeatingCredentialShapedText()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        RecordEnvelope decision = Decision(fixture.Estate, signing);
        string inert = "sk-" + new string('x', 36);
        JsonObject entry = fixture.Entry("code");
        entry["settings"] = new JsonObject { ["hostStatus"] = "none", ["requiresReader"] = true };
        entry["relaxations"] = new JsonArray(new JsonObject
        {
            ["setting"] = "hostStatus", ["reason"] = "Transition reference " + inert, ["decision"] = decision.Id,
        });
        fixture.Declare(fixture.Product, signing.Signer, entry);

        foreach ((string text, JsonElement json) in Views(fixture.Service))
        {
            JsonElement row = Assert.Single(json.GetProperty("checkedChangeRelaxations").EnumerateArray());
            string reason = Text(row, "reason")!;
            Assert.False(text.Contains(inert, StringComparison.Ordinal), "The view printed credential-shaped text.");
            Assert.False(reason.Contains(inert, StringComparison.Ordinal), "The JSON reason contained credential-shaped text.");
            Assert.Contains("Transition reference <secret>", reason, StringComparison.Ordinal);
            Assert.Equal(decision.Id, Text(row, "decision"));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AllViewsShowWarningsForOnlyRepositoriesThatInheritThem(int version)
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        RecordEnvelope decision = Decision(fixture.Estate, signing);
        const string reason = "Report existing vocabulary during its transition.";
        var parameters = new JsonObject { ["blockedTerms"] = "warn" };
        if (version == 2)
        {
            parameters["reason"] = reason;
            parameters["decision"] = decision.Id;
        }
        JsonObject rule = CommitMessageTests.Rule("level", CommitMessages.Kind, parameters);
        rule["version"] = version;
        RecordEnvelope policy = CommitMessageTests.Declare(fixture.Estate, signing, "message-level", rule);
        JsonObject code = fixture.Entry("code");
        code["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "refuse" },
            ["requiresReader"] = true,
        };
        JsonObject tools = fixture.OtherEntry();
        fixture.Declare(fixture.Product, signing.Signer, code, tools);
        string repository = tools["repository"]!.GetValue<string>();

        foreach ((string text, JsonElement json) in Views(fixture.Service))
        {
            Assert.Contains("Checked-change relaxations", text, StringComparison.Ordinal);
            Assert.Contains("Tools (" + repository + "), messages.blockedTerms", text, StringComparison.Ordinal);
            Assert.Contains("estate policy " + policy.Id, text, StringComparison.Ordinal);
            Assert.Contains(version == 2 ? reason : "No reason was recorded.", text, StringComparison.Ordinal);
            if (version == 2) Assert.Contains("decision " + decision.Id, text, StringComparison.Ordinal);
            JsonElement row = Assert.Single(json.GetProperty("checkedChangeRelaxations").EnumerateArray());
            Assert.Equal(repository, Text(row, "repository"));
            Assert.Equal("tools", Text(row, "declaration"));
            Assert.Equal("messages.blockedTerms", Text(row, "setting"));
            Assert.Equal(policy.Id, Text(row, "policy"));
            Assert.Equal(version == 2 ? reason : null, Text(row, "reason"));
            Assert.Equal(version == 2 ? decision.Id : null, Text(row, "decision"));
        }
    }

    [Fact]
    public void AllViewsIncludeTheEstateWarningForAnUndeclaredRepository()
    {
        using var fixture = new ChangesFlowTests.Fixture();
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        RecordEnvelope repository = fixture.Estate.Add("resource", fixture.Estate.OperatorId, """
            {"kind":"repository","name":"Public site","role":"Source","location":{"github":"Example/site"},"visibility":"private"}
            """);
        RecordEnvelope policy = CommitMessageTests.Declare(fixture.Estate, signing, "message-level",
            CommitMessageTests.Rule("level", CommitMessages.Kind, new() { ["blockedTerms"] = "warn" }));

        foreach ((string text, JsonElement json) in Views(fixture.Service))
        {
            Assert.Contains("Public site (" + repository.Id + "), messages.blockedTerms", text, StringComparison.Ordinal);
            JsonElement row = Assert.Single(json.GetProperty("checkedChangeRelaxations").EnumerateArray(),
                item => Text(item, "repository") == repository.Id);
            Assert.Equal(policy.Id, Text(row, "policy"));
        }
    }

    private static RecordEnvelope Decision(TestEstate estate, CommitMessageTests.Signing signing) =>
        estate.Add("decision", estate.OperatorId, $$"""
            {"title":"Checked-change settings","statement":"Approve these settings.","summary":"Set the repository's checks.",
             "synthesis":"Review the checks and their effects.","effects":["Allow the named relaxations."],"affects":[],
             "decidedBy":"{{estate.OperatorId}}","decidedAt":"{{RecordParser.FormatTimestamp(estate.Clock)}}","stake":"medium",
             "notAuthorized":["publication"]}
            """, signer: signing.Signer);

    private static (string Text, JsonElement Json)[] Views(EstateService service, bool hasErrors = false)
    {
        StatusResponse status = service.Status();
        ProgressResponse progress = service.Progress();
        OperatorActionsResponse actions = service.OperatorActions(view: new(Status: "short"));
        Assert.Equal(hasErrors, actions.HasErrors);
        return [(status.Text, status.Json), (progress.Text, progress.Json), (actions.Text, actions.Json)];
    }

    private static string? Text(JsonElement row, string field) => row.GetProperty(field).GetString();
}
