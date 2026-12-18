// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class McpExposureTests
{
    private const string Distinctive = "blue-sand outside-derived working text";
    private const string At = "2026-10-13T12:00:00Z";

    [Fact]
    public void SessionWithholdsOutsideRecordsFromListingsSearchAndExactPins()
    {
        using var estate = new TestEstate(recordFormat: 3);
        (_, RecordEnvelope attempt) = Work(estate);
        using EstateService service = EstateService.Open(estate.Root);
        byte[] original = File.ReadAllBytes(Path.Combine(estate.Root, attempt.ExpectedPath));
        string pin = ContextRetrieval.Pin(ContextAssembly.Record(attempt, new RecordFile(attempt.ExpectedPath, original), true, "").Identity, estate.Estate.Id);

        Assert.NotNull(service.Record(attempt.Id));
        Assert.Equal(original, service.ContextRead(pin).Content);
        using IDisposable mcp = service.ForMcpRequest();

        Assert.NotNull(service.Record(estate.Estate.Id));
        Assert.Throws<McpExposureRefusal>(() => service.Record(attempt.Id));
        Assert.Empty(service.Records("attempt"));
        Assert.DoesNotContain(service.Resources().Resources, resource => resource.Request.Key == attempt.Id);
        Assert.Equal("mcp.exposure", service.ResourceRead(new("record", attempt.Id)).Problem?.Code);
        Assert.Equal("mcp.exposure", service.ContextRead(pin).Problem?.Code);
        Assert.Null(service.ContextRead(pin).Content);
        ContextResponse context = service.Context("H-1");
        Assert.Null(context.Problem);
        Assert.DoesNotContain(Distinctive, JsonSerializer.Serialize(context, ProtocolJson.Options), StringComparison.Ordinal);
        SearchResponse searched = service.Search(new SearchRequest("blue-sand", null, false, null));
        Assert.Null(searched.Problem);
        Assert.Empty(searched.Candidates);
    }

    [Fact]
    public void SessionProgressDoesNotServeAgentNotesByAttemptId()
    {
        using var estate = new TestEstate(recordFormat: 3);
        (_, RecordEnvelope attempt) = Work(estate);
        using EstateService service = EstateService.Open(estate.Root);
        WorkProgressResponse note = service.WorkProgress(new(attempt.Id, estate.BuilderId, "exploration", Distinctive));
        Assert.True(note.Ok, note.Problem?.Message);
        Assert.Contains(Distinctive, JsonSerializer.Serialize(service.WorkProgressGet(attempt.Id), ProtocolJson.Options), StringComparison.Ordinal);

        RequestedProgress original = Assert.IsType<RequestedProgress>(service.WorkProgressGet(attempt.Id));
        string pin = Assert.IsType<string>(original.ClaimPin);
        Assert.Equal(Distinctive, JsonSerializer.Deserialize<WorkProgressClaim>(service.ContextRead(pin).Content!, ProtocolJson.Options)!.Note);
        using (service.ForMcpRequest())
        {
            RequestedProgress withheld = Assert.IsType<RequestedProgress>(service.WorkProgressGet(attempt.Id));
            Assert.Equal(pin, withheld.ClaimPin);
            Assert.Null(withheld.Claim);
            Assert.Equal("mcp.exposure", service.ContextRead(pin).Problem?.Code);
        }
        Assert.True(service.WorkProgress(new(attempt.Id, estate.BuilderId, "exploration", "A replacement note.")).Ok);
        Assert.Null(service.ContextRead(pin).Content);
        Assert.NotEqual(pin, service.WorkProgressGet(attempt.Id)?.ClaimPin);
    }

    [Theory]
    [InlineData("public", false)]
    [InlineData("private", true)]
    public void PublicEstatePushStopsForAnOutsideDerivedOriginalInAnIntermediateCommit(string visibility, bool pushed)
    {
        using var fixture = new ChangesFlowTests.Fixture(visibility: visibility);
        fixture.Service.Providers.Register(new EstateSource(fixture.Estate.Root));
        (_, RecordEnvelope attempt) = Work(fixture.Estate);
        string intermediate = new('e', 40);
        fixture.Adapter.Paths = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [intermediate] = [attempt.ExpectedPath],
            [ChangesFlowTests.Head] = [attempt.ExpectedPath],
        };
        fixture.Adapter.Files[(intermediate, attempt.ExpectedPath)] = File.ReadAllText(Path.Combine(fixture.Estate.Root, attempt.ExpectedPath));

        ChangeResponse result = fixture.Service.ExerciseCheckedPush(fixture.Push);

        Assert.Equal(pushed, result.Ok);
        Assert.Equal(pushed ? 1 : 0, fixture.Adapter.Pushes);
        if (!pushed) Assert.Contains("stops for a person", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectionAllowsOnlyDeclaredFieldsAndBounds()
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope measured = estate.Add("observation", estate.OperatorId,
            $$"""{"kind":"repository","asOf":"{{At}}","summary":"{{Distinctive}}","facts":{"passed":3,"ignored":999,"text":"{{Distinctive}}"},"limitations":["{{Distinctive}}"]}""",
            estate.Estate.Reference);
        var declaration = new FlowInput("counts", "step", null, "check", "measure")
        {
            Projection = "measure",
            Measures = [new("passed", 0, 3)],
        };

        JsonObject sample = FlowProjections.Of(declaration, null, measured)!;
        Assert.Equal([ "contentHash", "form", "values" ], sample.Select(pair => pair.Key).Order(StringComparer.Ordinal));
        Assert.Equal(3L, sample["values"]!["passed"]!.GetValue<long>());
        Assert.DoesNotContain(Distinctive, sample.ToJsonString(), StringComparison.Ordinal);
        Assert.Null(FlowProjections.Of(declaration with { Measures = [new("passed", 0, 2)] }, null, measured));
        Assert.Null(FlowProjections.Of(declaration with { Measures = [new("text", 0, 9)] }, null, measured));
        Assert.Null(FlowProjections.Of(declaration with
            { Measures = Enumerable.Range(0, 9).Select(i => new FlowMeasure($"field-{i}", 0, 9)).ToArray() }, null, measured));
    }

    [Fact]
    public void ObservedWritesRetainOnlyOneThousandReferencesAndCountEveryWrite()
    {
        using var estate = new TestEstate(recordFormat: 3);
        var directory = new RunDirectory(estate.Estate.Id, Ulid.NewUlid().Value);
        directory.Create();
        string hash = ContentHash.Sha256("record"u8);
        for (int i = 0; i < 1002; i++)
            ObservedMcpWrites.Append(directory, new RecordReference("result", Ulid.NewUlid().Value, hash));
        var observed = ObservedMcpWrites.Read(directory);

        Assert.Equal(1002, observed.Count);
        Assert.Equal(1000, observed.Records.Count);
        Assert.All(observed.Records, reference => Assert.Equal(hash, reference.Hash));
    }

    private static (RecordEnvelope Assignment, RecordEnvelope Attempt) Work(TestEstate estate)
    {
        RecordEnvelope order = estate.Add("work-order", estate.OperatorId, HandoffTests.Order);
        RecordEnvelope assignment = estate.Add("assignment", estate.OperatorId,
            $$$"""{"contributor":"{{{estate.BuilderId}}}","brief":{{{RunEstate.Brief.Replace("path:widget/", "the work order", StringComparison.Ordinal)}}}}""", order.Reference);
        return (assignment, estate.Add("attempt", estate.BuilderId,
            $$"""{"startedAt":"{{At}}","workspace":"widget clone","note":"{{Distinctive}}"}""", assignment.Reference));
    }

    private sealed class EstateSource(string root) : ISourceAdapter
    {
        public ProviderDescriptor Descriptor { get; } = new("git", ISourceAdapter.Contract, "implemented", ["inspect"], []);
        public bool IsRepository(string path) => path == root;
        public RepositoryObservation Inspect(string path) =>
            new(ChangesFlowTests.Head, "main", "https://github.com/Example/widget.git", ChangesFlowTests.Basis, true, 0, 0, [], [], At);
    }
}
