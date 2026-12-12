// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Progress;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class ProgressExportTargetTests : IDisposable
{
    private const string TargetName = "dashboard";
    private const string Webhook = "https://dashboard.example.invalid/progress";
    private const string HeldTitle = "Confidential widget fix";
    private const string OperatorQuestion = "Is the widget ready?";

    private readonly TestEstate estate = new(recordFormat: 3);
    private readonly string directory = Directory.CreateTempSubdirectory("progress-export-").FullName;
    private readonly ProviderRegistry registry = new();

    public ProgressExportTargetTests() => registry.Register(new ProgressFileTarget());

    private ProgressTargetStore Store => new(directory);
    private string Output => Path.Combine(directory, "dashboard status.json");

    [Fact]
    public void AFileTargetPreviewsAndRefreshesOnlyOnItsTriggersThroughTheEffectGate()
    {
        RecordEnvelope first = Order("W-1", "First order");
        Save(FileTarget("work-orders,operator"));
        var effects = new List<ProgressEffect>();
        var runner = Runner((effect, _, send) =>
        {
            Assert.Equal(effects.Count != 0, File.Exists(Output));
            effects.Add(effect);
            return send();
        });

        ProgressOutcome dry = runner.Refresh(TargetName, dryRun: true);
        Assert.Equal("would-create", dry.Action);
        Assert.False(File.Exists(Output));
        Assert.Empty(effects);

        var target = Assert.IsType<ProgressTargetRunner.Target>(runner.Resolve(TargetName).Target);
        Assert.Empty(runner.Take(target, [Event(Ask())], look: false));
        Assert.False(File.Exists(Output));
        Assert.Empty(effects);

        ProgressOutcome created = Assert.Single(runner.Take(target, [Event(first)], look: false));
        Assert.Equal("created", created.Action);
        string original = Encoding.UTF8.GetString(File.ReadAllBytes(Output));
        Assert.Equal(Assert.Single(effects).Text, original);
        Assert.Contains(new RecordReference(first.Type, first.Id, first.ComputedHash), effects[0].Carried);
        using (JsonDocument json = JsonDocument.Parse(original))
        {
            JsonElement root = json.RootElement;
            Assert.Equal(ProgressReport.Format, root.GetProperty("format").GetString());
            Assert.Equal(1, root.GetProperty("workOrders").GetProperty("total").GetInt32());
            Assert.True(root.TryGetProperty("operator", out _));
            Assert.False(root.TryGetProperty("releases", out _));
        }

        RecordEnvelope second = Order("W-2", "Second order");
        ProgressOutcome replaced = Assert.Single(runner.Take(target, [Event(second)], look: false));
        Assert.Equal("replaced", replaced.Action);
        Assert.Equal(effects[1].Text, File.ReadAllText(Output));
        Assert.Contains("Second order", effects[1].Text, StringComparison.Ordinal);
        Assert.Equal("unchanged", runner.Refresh(TargetName).Action);
        Assert.Equal(2, effects.Count);
        Assert.True(WorkerConfigurationStore.HasOwnerOnlyPermissions(Output, isDirectory: false));
    }

    [Fact]
    public void APrivateFileKeepsTheSelectedContentAndAPublicFileOmitsHeldWorkAndPrincipals()
    {
        RecordEnvelope shown = Order("W-1", "Visible widget");
        RecordEnvelope held = Order("FIX-90", HeldTitle, held: true);
        RecordEnvelope disclosing = Order("DOCS-9", "Document FIX-90");
        RecordEnvelope naming = Order("W-2", "Ask Test Builder about the widget");
        RecordEnvelope ask = Ask();
        RecordEnvelope release = PublishRelease();
        var runner = Runner();
        ProgressTargetConfiguration config = FileTarget("work-orders,eligible,releases,operator,attention");

        Save(config with { Form = "private" });
        ProgressOutcome inside = runner.Refresh(TargetName);
        Assert.Equal("created", inside.Action);
        Assert.Equal("private", inside.Form);
        string privateText = File.ReadAllText(Output);
        Assert.Contains(HeldTitle, privateText, StringComparison.Ordinal);
        Assert.Contains(OperatorQuestion, privateText, StringComparison.Ordinal);
        Assert.Contains(estate.OperatorId, privateText, StringComparison.Ordinal);
        Assert.Contains(new RecordReference(ask.Type, ask.Id, ask.ComputedHash), inside.Carried);

        Save(config with { Form = "public" });
        ProgressOutcome outside = runner.Refresh(TargetName);
        Assert.Equal("replaced", outside.Action);
        Assert.Equal("public", outside.Form);
        string publicText = File.ReadAllText(Output);
        Assert.Contains("Visible widget", publicText, StringComparison.Ordinal);
        Assert.DoesNotContain(HeldTitle, publicText, StringComparison.Ordinal);
        Assert.DoesNotContain("FIX-90", publicText, StringComparison.Ordinal);
        Assert.DoesNotContain("DOCS-9", publicText, StringComparison.Ordinal);
        Assert.DoesNotContain(OperatorQuestion, publicText, StringComparison.Ordinal);
        Assert.DoesNotContain(estate.OperatorId, publicText, StringComparison.Ordinal);
        Assert.DoesNotContain("Test Operator", publicText, StringComparison.Ordinal);
        Assert.DoesNotContain("Test Builder", publicText, StringComparison.Ordinal);
        Assert.Contains(new RecordReference(shown.Type, shown.Id, shown.ComputedHash), outside.Carried);
        Assert.Contains(new RecordReference(release.Type, release.Id, release.ComputedHash), outside.Carried);
        Assert.DoesNotContain(outside.Carried, r => r.Type == "principal" || r.Id == held.Id || r.Id == disclosing.Id || r.Id == naming.Id || r.Id == ask.Id);
        using JsonDocument json = JsonDocument.Parse(publicText);
        Assert.Equal(1, json.RootElement.GetProperty("workOrders").GetProperty("total").GetInt32());
        Assert.Empty(json.RootElement.GetProperty("operator").GetProperty("asks").EnumerateArray());
        Assert.Empty(json.RootElement.GetProperty("attention").EnumerateArray());
        Assert.Equal("0.9.7", Assert.Single(json.RootElement.GetProperty("releases").GetProperty("published").EnumerateArray())
            .GetProperty("version").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("eligible").GetProperty("planned").GetInt32());
    }

    [Fact]
    public void APrivateJsonFileKeepsItsRecordCountsCurrentWithTheSameWindow()
    {
        const string from = "2026-10-13T12:00:00Z";
        const string to = "2026-10-14T00:00:00Z";
        ProgressTargetConfiguration config = FileTarget("work-orders");
        Save(config with
        {
            Form = "private",
            Settings = config.Settings.Add("from", from).Add("to", to),
            Refresh = [ProgressTrigger.Parse("record type=decision")],
        });
        var runner = Runner();
        Assert.Equal("created", runner.Refresh(TargetName).Action);
        Assert.Equal(0, CountDecisions(File.ReadAllText(Output)));

        RecordEnvelope decision = estate.Add("decision", estate.OperatorId, $$"""
            {"title":"Ship the widget","statement":"Proceed.","summary":"The widget may ship.","synthesis":"The operator decided.",
             "effects":["ship"],"affects":[],"decidedBy":"{{estate.OperatorId}}","decidedAt":"{{from}}","stake":"low","notAuthorized":[]}
            """);
        var target = Assert.IsType<ProgressTargetRunner.Target>(runner.Resolve(TargetName).Target);
        ProgressOutcome refreshed = Assert.Single(runner.Take(target, [Event(decision)], look: false));
        Assert.Equal("replaced", refreshed.Action);
        Assert.Equal(1, CountDecisions(File.ReadAllText(Output)));
        Assert.Contains(new RecordReference(decision.Type, decision.Id, decision.ComputedHash), refreshed.Carried);

        static int CountDecisions(string body)
        {
            using JsonDocument json = JsonDocument.Parse(body);
            JsonElement metrics = json.RootElement.GetProperty("metrics");
            Assert.Equal("vericairn.metrics/1", metrics.GetProperty("format").GetString());
            Assert.Equal(from, metrics.GetProperty("window").GetProperty("from").GetString());
            Assert.Equal(to, metrics.GetProperty("window").GetProperty("to").GetString());
            return Assert.Single(metrics.GetProperty("counts").EnumerateArray(), row => row.GetProperty("key").GetString() == "decisions")
                .GetProperty("count").GetInt32();
        }
    }

    [Fact]
    public void RefreshRestoresOwnerOnlyPermissionsEvenWhenTheBytesMatch()
    {
        Save(FileTarget("work-orders") with { Form = "private" });
        Order("W-1", "One widget");
        var runner = Runner();
        Assert.Equal("created", runner.Refresh(TargetName).Action);
        string expected = File.ReadAllText(Output);

        if (OperatingSystem.IsWindows())
        {
            var file = new FileInfo(Output);
            FileSecurity acl = file.GetAccessControl();
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(acl);
        }
        else
        {
            File.SetUnixFileMode(Output, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        }

        Assert.False(WorkerConfigurationStore.HasOwnerOnlyPermissions(Output, isDirectory: false));
        Assert.Equal("replaced", runner.Refresh(TargetName).Action);
        Assert.Equal(expected, File.ReadAllText(Output));
        Assert.True(WorkerConfigurationStore.HasOwnerOnlyPermissions(Output, isDirectory: false));
    }

    [Theory]
    [InlineData("json")]
    [InlineData("csv")]
    public void AForbiddenValueRefusesThePrivateExportBeforeDispatchAndLeavesTheFileAlone(string format)
    {
        ProgressTargetConfiguration config = FileTarget("work-orders");
        Save(config with { Form = "private", Settings = config.Settings.SetItem("format", format) });
        var runner = Runner();
        Order("W-1", "Visible widget");
        Assert.Equal("created", runner.Refresh(TargetName).Action);
        string original = File.ReadAllText(Output);
        Order("W-2", "Contact test@example.invalid");

        var blocked = Runner((_, _, _) => throw new InvalidOperationException("The export reached the effect gate."));
        ProgressOutcome refusal = blocked.Refresh(TargetName);
        Assert.Equal("refused", refusal.Action);
        Assert.Contains("contact address", refusal.Detail, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(Output));
    }

    [Theory]
    [InlineData("json", "application/json")]
    [InlineData("csv", "text/csv")]
    public void AWebhookPostsOnlyTheCheckedPublicPayloadWithTheChosenMediaType(string format, string mediaType)
    {
        RecordEnvelope shown = Order("W-1", "Visible widget");
        Order("FIX-90", HeldTitle, held: true);
        using var handler = new WebhookHandler(HttpStatusCode.NoContent);
        using var client = new HttpClient(handler);
        registry.Register(new ProgressWebhookTarget(client));
        Save(WebhookTarget(format) with { Form = "private" });
        var runner = Runner();
        ProgressOutcome dry = runner.Refresh(TargetName, dryRun: true);
        Assert.StartsWith("would-", dry.Action, StringComparison.Ordinal);
        Assert.Equal("public", dry.Form);
        Assert.Empty(handler.Requests);
        Assert.Contains("Visible widget", dry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("FIX-90", dry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(estate.OperatorId, dry.Text, StringComparison.Ordinal);

        ProgressOutcome sent = runner.Refresh(TargetName);
        Assert.False(sent.Failed, sent.Detail);
        Request post = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(Webhook, post.Url);
        Assert.Equal(mediaType, post.MediaType);
        if (format == "csv") Assert.StartsWith("key,kind,title,id,status,basis\r\n", post.Body, StringComparison.Ordinal);
        Assert.Equal(dry.Text, post.Body);

        var target = Assert.IsType<ProgressTargetRunner.Target>(runner.Resolve(TargetName).Target);
        Assert.Empty(runner.Take(target, [Event(Ask())], look: false));
        Assert.Single(handler.Requests);
        Assert.False(Assert.Single(runner.Take(target, [Event(shown)], look: false)).Failed);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(post, handler.Requests[1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void AnUnconfirmedWebhookPostsOnceAndReportsAnUncertainOutcome(HttpStatusCode response)
    {
        Order("W-1", "Visible widget");
        using var handler = new WebhookHandler(response);
        using var client = new HttpClient(handler);
        registry.Register(new ProgressWebhookTarget(client));
        Save(WebhookTarget("json"));

        ProgressOutcome result = Runner().Refresh(TargetName);
        Assert.Equal("uncertain", result.Action);
        Assert.Equal(Webhook, Assert.Single(handler.Requests).Url);
    }

    [Theory]
    [InlineData("sections", "unknown")]
    [InlineData("format", "xml")]
    [InlineData("path", "relative.status")]
    public void TheFileAdapterRejectsInvalidExportSettings(string key, string value)
    {
        ProgressTargetConfiguration target = FileTarget("work-orders");
        Assert.NotNull((target with { Settings = target.Settings.SetItem(key, value) }).Problem(registry.ProgressTarget("file")));
    }

    [Theory]
    [InlineData("http://dashboard.example.invalid/progress")]
    [InlineData("https://dashboard.example.invalid/progress?redirect=1")]
    [InlineData("https://dashboard.example.invalid/progress#fragment")]
    public void TheWebhookAdapterRejectsInvalidDestinations(string url)
    {
        var adapter = new ProgressWebhookTarget();
        ProgressTargetConfiguration target = WebhookTarget("json");
        Assert.NotNull((target with { Settings = target.Settings.SetItem("url", url) }).Problem(adapter));
    }

    [Fact]
    public void ExportsRejectMultipleCsvSectionsAndCommentTriggers()
    {
        ProgressTargetConfiguration target = FileTarget("work-orders,operator");
        IProgressTargetAdapter? adapter = registry.ProgressTarget("file");
        Assert.NotNull((target with { Settings = target.Settings.SetItem("format", "csv") }).Problem(adapter));
        Assert.NotNull((target with { Comment = ProgressTrigger.DefaultComment }).Problem(adapter));
    }

    public void Dispose()
    {
        estate.Dispose();
        TestDirectoryCleanup.Delete(directory);
    }

    private ProgressTargetRunner Runner(Func<ProgressEffect, ProgressOutcome, Func<ProgressOutcome>, ProgressOutcome>? dispatch = null) =>
        new(estate.Load, registry, Store) { Dispatch = dispatch ?? ProgressTargetTests.TestDispatch };

    private void Save(ProgressTargetConfiguration target) => Store.Save(target);

    private ProgressTargetConfiguration FileTarget(string sections) => Configuration("file", "path", Output, sections, "json");

    private static ProgressTargetConfiguration WebhookTarget(string format) => Configuration("webhook", "url", Webhook, "work-orders", format);

    private static ProgressTargetConfiguration Configuration(string adapter, string key, string destination, string sections, string format) =>
        new(TargetName, adapter, ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal,
            [KeyValuePair.Create(key, destination), KeyValuePair.Create("sections", sections), KeyValuePair.Create("format", format)]),
            "public", null, [ProgressTrigger.Parse("record type=work-order")], []);

    private RecordEnvelope PublishRelease()
    {
        RecordEnvelope product = estate.Add("product", estate.OperatorId, """
            {"name":"Example","slug":"example","summary":"A product.",
             "editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}
            """);
        var subject = new RecordReference("product", product.Id, null);
        var body = JsonNode.Parse($$"""
            {"version":"0.9.7","repository":"Example/example","commit":"{{new string('a', 40)}}","status":"candidate",
             "artifacts":[{"name":"example-0.9.7-linux-x64.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],
             "recordFormat":{"reads":[1,2],"writes":2},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}
            """)!.AsObject();
        RecordEnvelope candidate = estate.Add("release", estate.OperatorId, body.ToJsonString(), subject);
        estate.Add("acceptance", estate.OperatorId, """{"statement":"Accepted.","basis":[],"self":true}""", candidate.Reference);
        body["status"] = "published";
        body["publishedAt"] = RecordParser.FormatTimestamp(estate.Clock);
        body["url"] = "https://example.invalid/releases/0.9.7";
        return estate.Add("release", estate.OperatorId, body.ToJsonString(), subject, supersedes: candidate.Id);
    }

    private RecordEnvelope Order(string key, string title, bool held = false)
    {
        var body = new JsonObject
        {
            ["key"] = key,
            ["kind"] = "ordinary",
            ["title"] = title,
            ["intent"] = "Make the widget.",
            ["scope"] = new JsonArray("widget work"),
            ["exitQuestion"] = "Is the widget ready?",
            ["inputs"] = new JsonArray(),
            ["deliverables"] = new JsonArray("the widget"),
        };
        if (held) body["disclosure"] = "held";
        return estate.Add("work-order", estate.OperatorId, body.ToJsonString());
    }

    private RecordEnvelope Ask() => estate.Add("ask", estate.OperatorId, $$"""
        {"to":"{{estate.OperatorId}}","question":"{{OperatorQuestion}}","recommendation":"Answer yes.","consequence":"Nothing moves.","state":"open"}
        """);

    private static EventEnvelope Event(RecordEnvelope record) =>
        new(EventVocabulary.Format, record.ComputedHash, "cursor", "record", "written", "2026-10-13T12:00:00Z",
            new EventReference(record.Type, record.Id, record.ComputedHash), []);

    private sealed record Request(HttpMethod Method, string? Url, string? MediaType, string? Body);

    private sealed class WebhookHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<Request> Requests { get; } = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            SendAsync(request, cancellationToken).GetAwaiter().GetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Request(request.Method, request.RequestUri?.AbsoluteUri, request.Content?.Headers.ContentType?.MediaType,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            var response = new HttpResponseMessage(status);
            if (status == HttpStatusCode.TemporaryRedirect)
                response.Headers.Location = new Uri("https://another.example.invalid/");
            return response;
        }
    }
}
