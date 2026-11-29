// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class McpWritePresenceTests
{
    [Theory]
    [InlineData("required", false, null)]
    [InlineData("declared", false, null)]
    [InlineData("none", false, null)]
    [InlineData("none", true, null)]
    [InlineData("none", true, "per-action")]
    public async Task LocalMcpJudgmentsCheckPairedSignersAndDeviceRequests(string presence, bool authenticateRequest, string? charterPresence)
    {
        using var writer = new PromptWriter();
        AddDocument(writer);
        using var phone = new WritePresenceSigner(writer.Fixture.Estate, writer.Api, presence, charterPresence, holdKey: !authenticateRequest);
        Assert.Equal(charterPresence, EstateType.PresencePolicy(writer.Model));
        if (authenticateRequest)
            Assert.False(Assert.Single(writer.Api.Devices(), d => d.Id == phone.Device).HeldHere);

        string signer = authenticateRequest
            ? Assert.Single(writer.Api.Devices(), d => d.Principal == writer.Operator && d.HeldHere).Id
            : phone.Device;
        // Exercise the local tool registry with the runtime's authenticated request scope already set.
        using var scope = authenticateRequest ? writer.Api.ForDeviceRequest(phone.Device, phone.PublicKey, "local-network") : null;
        var registry = new ToolRegistry(writer.Api, writer.Operator);
        ToolCallResult response = await registry.CallAsync("document_review", new JsonObject
        {
            ["path"] = "docs/guide.md", ["outcome"] = "current", ["summary"] = "Reviewed the guide.",
        }, TestContext.Current.CancellationToken);
        Assert.False(response.Unknown, response.Text);
        WriteOutcome outcome = JsonSerializer.Deserialize<WriteOutcome>(response.Text, ProtocolJson.Options)!;
        if (presence == "required")
        {
            Assert.True(outcome.Ok, outcome.Problem?.Message);
            var review = Assert.Single(writer.Model.OfType("document-review"));
            Assert.Equal(signer, Assert.Single(review.Signatures).Device);
            return;
        }

        Assert.Equal("presence-required", outcome.Problem?.Code);
        Assert.Contains(signer, outcome.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(outcome.Written);
        Assert.Empty(writer.Model.OfType("document-review"));
        Assert.Equal(0, phone.Signatures);
    }

    [Theory]
    [InlineData("prompt_use", "required")]
    [InlineData("prompt_use", "desktop")]
    [InlineData("prompt_use", "declared")]
    [InlineData("prompt_use", "none")]
    [InlineData("prompts/get", "required")]
    [InlineData("prompts/get", "desktop")]
    [InlineData("prompts/get", "declared")]
    [InlineData("prompts/get", "none")]
    [InlineData("work_review", "required")]
    [InlineData("work_review", "desktop")]
    [InlineData("work_review", "declared")]
    [InlineData("work_review", "none")]
    [InlineData("document_review", "required")]
    [InlineData("document_review", "desktop")]
    [InlineData("document_review", "declared")]
    [InlineData("document_review", "none")]
    public async Task LocalMcpWritesUseVerifiedPresenceUnderTheEstateRule(string surface, string presence)
    {
        using var writer = new PromptWriter();
        PromptRow row = writer.Add();
        RecordEnvelope ask = writer.Fixture.Add("ask", new JsonObject
        {
            ["to"] = writer.Operator, ["question"] = "Which evidence?", ["recommendation"] = "Use the assigned evidence.",
            ["consequence"] = "Work waits.", ["state"] = "open",
        }, builder: true);
        RecordEnvelope result = writer.Fixture.Result();
        AddDocument(writer);
        using var signer = new WritePresenceSigner(writer.Fixture.Estate, writer.Api, presence);
        bool verified = presence is "required" or "desktop";
        string type = surface switch { "work_review" => "review", "document_review" => "document-review", _ => "decision" };
        int before = writer.Model.OfType(type).Count();
        var registry = new ToolRegistry(writer.Api, writer.Operator);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var values = new Dictionary<string, string> { ["topic"] = "the assigned evidence" };

        if (surface == "prompts/get")
        {
            var arguments = new JsonObject
            {
                ["topic"] = values["topic"], ["_expected"] = row.Hash,
                ["_target"] = new JsonObject { ["ask"] = ask.Id }.ToJsonString(),
            };
            if (verified)
            {
                JsonObject response = await registry.PromptGetAsync(row.Identity, arguments, cancellationToken);
                Assert.NotNull(response["_meta"]!["vericairn/record"]);
            }
            else
            {
                var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => registry.PromptGetAsync(row.Identity, arguments, cancellationToken));
                Assert.StartsWith("presence-required:", refusal.Message, StringComparison.Ordinal);
                Assert.Contains(signer.Device, refusal.Message, StringComparison.Ordinal);
            }
        }
        else
        {
            JsonObject arguments = surface switch
            {
                "work_review" => new()
                {
                    ["result"] = result.Id, ["expected"] = result.ComputedHash,
                    ["body"] = new JsonObject { ["independence"] = "operator", ["outcome"] = "pass", ["summary"] = "Reviewed the result.", ["findings"] = new JsonArray() },
                },
                "document_review" => new() { ["path"] = "docs/guide.md", ["outcome"] = "current", ["summary"] = "Reviewed the guide." },
                _ => new()
                {
                    ["body"] = new JsonObject
                    {
                        ["ask"] = ask.Id,
                        ["selection"] = JsonSerializer.SerializeToNode(new PromptSelection(row.Identity, row.Hash, values), ProtocolJson.Options),
                    },
                },
            };
            ToolCallResult response = await registry.CallAsync(surface, arguments, cancellationToken);
            Assert.False(response.Unknown, response.Text);
            Assert.True(response.IsError == !verified, response.Text);
            if (!verified)
            {
                using JsonDocument refused = JsonDocument.Parse(response.Text);
                JsonElement problem = refused.RootElement.GetProperty("problem");
                Assert.Equal("presence-required", problem.GetProperty("code").GetString());
                Assert.Contains(signer.Device, problem.GetProperty("message").GetString()!, StringComparison.Ordinal);
                Assert.False(refused.RootElement.TryGetProperty("written", out JsonElement written) && written.ValueKind != JsonValueKind.Null);
            }
        }

        Assert.Equal(before + (verified ? 1 : 0), writer.Model.OfType(type).Count());
        Assert.Equal(verified ? 1 : 0, signer.Signatures);
    }

    [Theory]
    [InlineData("required")]
    [InlineData("desktop")]
    [InlineData("declared")]
    [InlineData("none")]
    public void DeviceSignedMcpAuthoringChecksTheKeyItPreparesTheReviewFor(string presence)
    {
        using var writer = new PromptWriter();
        RecordEnvelope declaration = AddDocument(writer);
        using var signer = new WritePresenceSigner(writer.Fixture.Estate, writer.Api, presence);
        bool verified = presence is "required" or "desktop";
        var review = new DocumentReviewRequest(writer.Operator, "current", "Reviewed the guide.");
        DeviceSigning prepare = DeviceSigning.Prepare();
        using (writer.Api.ForDeviceRequest(signer.Device, signer.PublicKey, "local-network", prepare))
        {
            WriteOutcome outcome = writer.Api.DocumentReview(declaration.Id, review);
            Assert.Equal(verified ? "prepared" : "presence-required", outcome.Problem?.Code);
            if (!verified)
            {
                Assert.Contains(signer.Device, outcome.Problem!.Message, StringComparison.Ordinal);
                Assert.Null(prepare.Prepared);
            }
        }

        if (verified)
        {
            RecordPrepared plan = Assert.IsType<RecordPrepared>(prepare.Prepared);
            using var request = writer.Api.ForDeviceRequest(signer.Device, signer.PublicKey, "local-network",
                DeviceSigning.Sign(plan.Plan, signer.Sign(RecordSigning.Digest(plan.Hash))));
            WriteOutcome written = writer.Api.DocumentReview(declaration.Id, review);
            Assert.True(written.Ok, written.Problem?.Message);
        }
        Assert.Equal(verified ? 1 : 0, writer.Model.OfType("document-review").Count());
    }

    [Theory]
    [InlineData("goal_decide", "required")]
    [InlineData("goal_decide", "desktop")]
    [InlineData("goal_decide", "declared")]
    [InlineData("goal_decide", "none")]
    [InlineData("work_result", "required")]
    [InlineData("work_result", "desktop")]
    [InlineData("work_result", "declared")]
    [InlineData("work_result", "none")]
    public async Task HumanFlowDecisionsRequirePresenceThroughBothMcpTools(string tool, string presence)
    {
        using var flow = new GoalDecisionPresenceFixture(withOpenAttempt: tool == "work_result");
        string person = flow.Estate.OperatorId;
        // Local MCP first checks that the principal has an admitted key on the machine.
        WriteOutcome device = flow.Api.DeviceCreate(new(person, "MCP visibility fixture", "file"));
        Assert.True(device.Ok, device.Problem?.Message);
        WriteOutcome admission = flow.Api.DeviceAdmit(new(device.Written!.Id, person, "Admit the MCP visibility fixture."));
        Assert.True(admission.Ok, admission.Problem?.Message);
        using var signer = new WritePresenceSigner(flow.Estate, flow.Api, presence);
        bool verified = presence is "required" or "desktop";
        int before = flow.Api.Session.Load().Records.Count;
        var arguments = new JsonObject
        {
            ["goal"] = flow.Goal.Id, ["step"] = "gate", ["paths"] = new JsonArray("ship"),
            ["reasons"] = "The lyrics are ready.", ["evidence"] = new JsonArray(flow.Evidence.Id),
        };
        if (tool == "work_result")
        {
            FlowDecisions.Plan plan = FlowDecisions.Prepare(flow.Api.Session.Load(), flow.Goal, person, "gate", ["ship"],
                "The lyrics are ready.", [flow.Evidence.Id], DateTimeOffset.UtcNow);
            Assert.Empty(plan.Refusals);
            arguments = new() { ["attempt"] = plan.Attempt!.Id, ["body"] = plan.ResultBody() };
        }

        var registry = new ToolRegistry(flow.Api, person);
        ToolCallResult response = await registry.CallAsync(tool, arguments, TestContext.Current.CancellationToken);
        Assert.False(response.Unknown, response.Text);
        WriteOutcome outcome = JsonSerializer.Deserialize<WriteOutcome>(response.Text, ProtocolJson.Options)!;
        if (verified)
        {
            Assert.True(outcome.Ok, outcome.Problem?.Message);
            RecordEnvelope result = flow.Api.Session.Load().ById[outcome.Written!.Id];
            Assert.Equal(signer.Device, Assert.Single(result.Signatures).Device);
        }
        else
        {
            Assert.Equal("presence-required", outcome.Problem?.Code);
            Assert.Contains(signer.Device, outcome.Problem!.Message, StringComparison.Ordinal);
            Assert.Null(outcome.Written);
            Assert.Equal(before, flow.Api.Session.Load().Records.Count);
            Assert.Equal(0, signer.Signatures);
        }
    }

    [Fact]
    public async Task McpRechecksTheCurrentCharterBeforeStoringAnAlreadySignedDecision()
    {
        using var writer = new PromptWriter();
        PromptRow prompt = writer.Add();
        RecordEnvelope ask = writer.Fixture.Add("ask", new JsonObject
        {
            ["to"] = writer.Operator, ["question"] = "Which evidence?", ["recommendation"] = "Use the assigned evidence.",
            ["consequence"] = "Work waits.", ["state"] = "open",
        }, builder: true);
        TestEstate estate = writer.Fixture.Estate;
        string? signer = null;
        writer.Api.BeforeValidatingRecords = records =>
        {
            RecordEnvelope proposed = Assert.Single(records).Envelope;
            Assert.Equal("decision", proposed.Type);
            signer = Assert.Single(proposed.Signatures).Device;
            var charter = JsonNode.Parse(estate.Estate.Body.GetRawText())!.AsObject();
            charter["policies"]!["presence"] = "per-action";
            estate.Add("estate", writer.Operator, charter.ToJsonString(), supersedes: estate.Estate.Id);
        };
        var registry = new ToolRegistry(writer.Api, writer.Operator);
        ToolCallResult response = await registry.CallAsync("prompt_use", new JsonObject
        {
            ["body"] = new JsonObject
            {
                ["ask"] = ask.Id,
                ["selection"] = JsonSerializer.SerializeToNode(new PromptSelection(prompt.Identity, prompt.Hash,
                    new Dictionary<string, string> { ["topic"] = "the assigned evidence" }), ProtocolJson.Options),
            },
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(signer);
        Assert.True(response.IsError, response.Text);
        PromptUseResponse outcome = JsonSerializer.Deserialize<PromptUseResponse>(response.Text, ProtocolJson.Options)!;
        Assert.Equal("presence-required", outcome.Problem?.Code);
        Assert.Contains(signer, outcome.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(outcome.Written);
        Assert.DoesNotContain(writer.Model.OfType("decision"), decision => decision.Body.TryGetProperty("promptUse", out _));
    }

    private static RecordEnvelope AddDocument(PromptWriter writer)
    {
        string docs = Path.Combine(writer.Fixture.Estate.Root, "docs");
        Directory.CreateDirectory(docs);
        File.WriteAllText(Path.Combine(docs, "guide.md"), "# Guide\n");
        return writer.Fixture.Add("living-document", new JsonObject
        {
            ["path"] = "docs/guide.md", ["title"] = "Guide", ["kind"] = "authored", ["source"] = "estate-file",
            ["triggers"] = new JsonArray(new JsonObject { ["on"] = "decision", ["level"] = "warn" }), ["summary"] = "A living guide.",
        });
    }
}
