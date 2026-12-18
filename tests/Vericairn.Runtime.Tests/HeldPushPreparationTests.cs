// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class HeldPushPreparationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLockedWriterUsesTheAdmittedProviderDeclaration(bool replacement)
    {
        using var fixture = new Fixture(renderAndHold: true);
        RecordWritten? prior = replacement ? Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(fixture.Push).Operation) : null;
        fixture.Provider.BeforeEndpoint = () =>
            fixture.Provider.BeforeDescriptor = () => throw new InvalidOperationException(LocalDiagnostic);

        ChangeResponse stopped = fixture.Service.ChangesPush(fixture.Push);

        RecordWritten current = Assert.IsType<RecordWritten>(stopped.Operation);
        Assert.NotEqual(prior?.Id, current.Id);
        EstateModel model = fixture.Service.Session.Load();
        Assert.Single(model.Current("operator-request"), request => request.Subject == model.ById[current.Id].Reference);
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    [Theory]
    [InlineData("endpoint", false)]
    [InlineData("endpoint", true)]
    [InlineData("initial-history", false)]
    [InlineData("initial-history", true)]
    [InlineData("deferred-history", false)]
    [InlineData("deferred-history", true)]
    public void AThrowingProviderReadRecordsTheStopAndRequest(string read, bool replacement)
    {
        using var fixture = new Fixture(renderAndHold: true);
        if (read == "deferred-history") AddRunWithSeparateHistory(fixture);
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        var history = new HeldChangeHistory();
        fixture.Service.Providers.Register(history);
        RecordEnvelope? prior = null;
        if (replacement)
        {
            RecordWritten first = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(fixture.Push).Operation);
            prior = fixture.Service.Session.Load().ById[first.Id];
            fixture.Adapter.Outgoing += "\nChanged payload.";
        }

        int failures = 0;
        void Fail()
        {
            failures++;
            throw new InvalidOperationException(LocalDiagnostic);
        }
        if (read == "endpoint") fixture.Provider.BeforeEndpoint = Fail;
        else history.BeforeRead = commit =>
        {
            if (commit == (read == "initial-history" ? Head : Merged)) Fail();
        };

        ChangeResponse stopped = fixture.Service.ChangesPush(fixture.Push);

        Assert.Equal(1, failures);
        RecordWritten recorded = Assert.IsType<RecordWritten>(stopped.Operation);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[recorded.Id];
        Assert.NotEmpty(operation.Signatures);
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), item => item.Subject == operation.Reference);
        Assert.NotEmpty(request.Signatures);
        Assert.Equal("not-started", EstateModel.BodyString(operation, "status"));
        JsonElement exposure = operation.Body.GetProperty("exposure");
        Assert.Equal("stop", exposure.GetProperty("verdict").GetString());
        JsonElement[] facts = [.. exposure.GetProperty("facts").EnumerateArray()];
        if (read == "endpoint")
            Assert.Contains("host could not resolve the declared receiving repository", EffectReviewPolicy.PreparationRefusal(operation), StringComparison.Ordinal);
        else
        {
            Assert.Contains(facts, fact => fact.GetProperty("state").ValueEquals("unknown")
                && fact.GetProperty("name").ValueEquals("unavailable carried exposure evidence"));
            Assert.True(operation.Body.GetProperty("target").TryGetProperty("pushPayloadHash", out _));
        }
        if (prior is not null)
        {
            Assert.NotEqual(prior.Id, operation.Id);
            Assert.Contains(facts, fact => fact.GetProperty("state").ValueEquals("present")
                && fact.GetProperty("name").ValueEquals("carried commit material"));
        }
        Assert.DoesNotContain(LocalDiagnostic, operation.Body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(LocalDiagnostic, request.Body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(LocalDiagnostic, stopped.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Equal(0, fixture.Provider.Calls);
    }

    private const string LocalDiagnostic = "Read-only provider diagnostic that stays local.";

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public void MissingReadersLeaveNamedUnknownExposureAndTheExactRendering(bool history, bool source, bool inventory)
    {
        using var fixture = new Fixture(renderAndHold: true);
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        if (history) fixture.Service.Providers.Register(new HeldChangeHistory());
        if (source) fixture.Service.Providers.Register(new ReleaseGateSource(Head));
        if (inventory) fixture.Adapter.Paths = new Dictionary<string, IReadOnlyList<string>> { [Head] = [] };

        ChangeResponse stopped = fixture.Service.ChangesPush(fixture.Push);

        RecordWritten recorded = Assert.IsType<RecordWritten>(stopped.Operation);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope operation = model.ById[recorded.Id];
        Assert.NotEmpty(operation.Signatures);
        RecordEnvelope request = Assert.Single(model.Current("operator-request"), item => item.Subject == operation.Reference);
        Assert.NotEmpty(request.Signatures);
        JsonElement[] facts = [.. operation.Body.GetProperty("exposure").GetProperty("facts").EnumerateArray()];
        Check("workspace history reader", history);
        Check("release note source reader", source);
        Check("release note inventory reader", inventory);

        IEffectReviewProvider review = Assert.IsAssignableFrom<IEffectReviewProvider>(fixture.Service.Providers.EffectReview(operation));
        EffectReviewFile file = Assert.Single(review.Read(model, fixture.Service.Session.Home, fixture.Estate.Estate.Id,
            operation, judging: true, EffectReviewPolicy.MaximumCustodyBytes).Files);
        Assert.Contains("Exact test push payload.", file.VerifiedText(), StringComparison.Ordinal);
        Assert.Null(EffectReviewPolicy.PreparationRefusal(operation));
        Assert.Equal("not-started", EstateModel.BodyString(operation, "status"));
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Equal(0, fixture.Provider.Calls);

        void Check(string name, bool available)
        {
            string[] unknown = [.. facts.Where(fact => fact.GetProperty("state").ValueEquals("unknown")
                && fact.GetProperty("name").ValueEquals("unavailable " + name))
                .Select(fact => fact.GetProperty("kind").GetString()!).Order(StringComparer.Ordinal)];
            if (available) Assert.Empty(unknown);
            else Assert.Equal(["holds", "reads"], unknown);
        }
    }

    private static void AddRunWithSeparateHistory(Fixture fixture)
    {
        TestEstate estate = fixture.Estate;
        string by = estate.OperatorId;
        RecordEnvelope order = estate.Add("work-order", by, HandoffTests.Order);
        RecordEnvelope assignment = estate.Add("assignment", by,
            $$$"""{"contributor":"{{{estate.BuilderId}}}","brief":{{{RunEstate.Brief.Replace("path:widget/", "the work order", StringComparison.Ordinal)}}}}""",
            order.Reference);
        string repositoryId = Assert.Single(estate.Load().Current("resource")).Id;
        JsonObject body = JsonNode.Parse($$$"""
            {"action":"agent-run","provider":"fixture","identity":"agent-run:another-workspace","intent":"A previous workspace run.",
             "status":"not-started","evidence":[],"cap":{"wallMinutes":1},
             "target":{"assignment":"{{{assignment.Id}}}","principal":"{{{estate.BuilderId}}}","repository":"{{{repositoryId}}}","workspace":"Fixture workspace"}}
            """)!.AsObject();
        RecordEnvelope intent = estate.Add("operation", by, body.ToJsonString(), assignment.Reference);
        body["status"] = "dispatched";
        body["dispatchedAt"] = intent.At;
        RecordEnvelope dispatched = estate.Add("operation", by, body.ToJsonString(), assignment.Reference, supersedes: intent.Id);
        body["status"] = "observed-success";
        body["observed"] = new JsonObject { ["summary"] = "The run exited.", ["at"] = dispatched.At };
        body["usage"] = new JsonObject { ["wallMinutes"] = 1, ["unreported"] = new JsonArray() };
        body["commits"] = new JsonObject { ["base"] = Basis, ["head"] = Merged };
        estate.Add("operation", by, body.ToJsonString(), assignment.Reference, supersedes: dispatched.Id);
        Assert.False(estate.Load().Findings.HasErrors, string.Join('\n', estate.Load().Findings));
    }

    private sealed class HeldChangeHistory : IWorkspaceProvider
    {
        internal Action<string>? BeforeRead { get; set; }
        public ProviderDescriptor Descriptor { get; } = new("held-change-history", IWorkspaceProvider.Contract, "implemented", [], []);

        public WorkspaceHistory CheckCommitHistory(string clone, string head)
        {
            BeforeRead?.Invoke(head);
            return new(head, [head, Basis], [Basis], null)
            {
                Parents = new Dictionary<string, IReadOnlyList<string>> { [head] = [Basis], [Basis] = [] },
                Remote = "https://github.com/Example/widget",
            };
        }

        public PreparedWorkspace Prepare(string clone, string branch, string? baseReference, string directory) => throw new NotSupportedException();
    }
}
