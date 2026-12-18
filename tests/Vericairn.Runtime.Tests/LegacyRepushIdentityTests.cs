// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class LegacyRepushIdentityTests
{
    [Fact]
    public void AnObserved095RepushIsNotRepeated()
    {
        using var fixture = new Fixture();
        RecordEnvelope observed = RecordLegacyRepush(fixture, observed: true);
        int count = fixture.Service.Session.Load().OfType("operation").Count();

        ChangeResponse repeated = fixture.Service.ExerciseCheckedPush(fixture.Push);

        Assert.False(repeated.Ok, repeated.Message);
        Assert.Equal("observed-success", repeated.Status);
        Assert.Equal(EstateModel.BodyString(observed, "identity"), repeated.Identity);
        Assert.Equal(observed.Id, repeated.Operation?.Id);
        Assert.Equal(count, fixture.Service.Session.Load().OfType("operation").Count());
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Fact]
    public void AFailed095RepushRequiresReconciliationAndRetriesItsOriginalIntent()
    {
        using var fixture = new Fixture();
        RecordEnvelope failed = RecordLegacyRepush(fixture, observed: false);
        int count = fixture.Service.Session.Load().OfType("operation").Count();

        ChangeResponse refused = fixture.Service.ExerciseCheckedPush(fixture.Push);

        Assert.False(refused.Ok, refused.Message);
        Assert.Equal("known-failure", refused.Status);
        Assert.Equal(failed.Id, refused.Operation?.Id);
        Assert.Contains("supply reconciliation", refused.Message, StringComparison.Ordinal);
        Assert.Equal(count, fixture.Service.Session.Load().OfType("operation").Count());
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);

        const string reconciliation = "The scanner is available again. The earlier attempt did not push.";
        ChangeResponse retried = fixture.Service.ExerciseCheckedPush(fixture.Push with { Reconciliation = reconciliation });

        Assert.True(retried.Ok, retried.Message);
        Assert.Equal("observed-success", retried.Status);
        Assert.Equal(EstateModel.BodyString(failed, "identity"), retried.Identity);
        EstateModel after = fixture.Service.Session.Load();
        RecordEnvelope result = after.Latest(failed);
        Assert.Equal(result.Id, retried.Operation?.Id);
        Assert.Equal(reconciliation, EstateModel.BodyString(result, "reconciliation"));
        Assert.DoesNotContain(result.Body.GetProperty("target").EnumerateObject(), field => field.Name is "declaration" or "declarationHash");
        Assert.Equal(1, fixture.Adapter.Pushes);
        Assert.False(after.Findings.HasErrors, string.Join('\n', after.Findings));
    }

    private static RecordEnvelope RecordLegacyRepush(Fixture fixture, bool observed)
    {
        EstateModel model = fixture.Estate.Load();
        RecordEnvelope product = model.ById[fixture.Product];
        RecordEnvelope repository = model.ById[product.Body.GetProperty("changes").GetProperty("repository").GetString()!];
        // This is the product-hash identity 0.9.5 used, and its records had no declaration pins.
        string identity = $"memory-pull-requests:{repository.Id}:change-push:{fixture.Push.Branch}:{Head}:{product.ComputedHash[7..]}";
        var intent = new JsonObject
        {
            ["provider"] = "memory-pull-requests", ["action"] = "change-push", ["identity"] = identity,
            ["intent"] = "change-push at the pinned head, with the declared repository and checks.", ["status"] = "not-started",
            ["target"] = new JsonObject
            {
                ["product"] = product.Id, ["productHash"] = product.ComputedHash,
                ["repository"] = repository.Id, ["repositoryHash"] = repository.ComputedHash, ["destination"] = "Example/widget",
                ["branch"] = fixture.Push.Branch, ["target"] = "main", ["head"] = Head,
            },
            ["requiredChecks"] = new JsonArray(Required.Select(check => (JsonNode)check).ToArray()), ["evidence"] = new JsonArray(),
        };
        // An older push began at an unscanned remote ancestor, so even a complete re-push of Head leaves it incomplete.
        RecordEnvelope incomplete = RecordPush(fixture, product.Reference, intent, Merged, basis: null, observed: true);
        intent["identity"] = identity + ":after:" + incomplete.Id;
        RecordEnvelope repush = RecordPush(fixture, product.Reference, intent, Basis, "merge-base", observed);
        fixture.Adapter.RemoteHead = Head;
        fixture.Reopen();
        EstateModel loaded = fixture.Service.Session.Load();
        Assert.False(loaded.Findings.HasErrors, string.Join('\n', loaded.Findings));
        Assert.False(Changes.PushCoverage.Complete(loaded, loaded.ById[incomplete.Id], "main"));
        Assert.Equal(observed, Changes.PushCoverage.Complete(loaded, loaded.ById[repush.Id], "main"));
        return repush;
    }

    private static RecordEnvelope RecordPush(Fixture fixture, RecordReference subject, JsonObject intent, string scanBase, string? basis, bool observed)
    {
        JsonObject body = intent.DeepClone().AsObject();
        RecordEnvelope prior = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), subject);
        body["target"]!["base"] = scanBase;
        body["target"]!["remoteHead"] = basis is null ? scanBase : Head;
        body["target"]!["targetHead"] = Basis;
        body["scan"] = new JsonObject
        {
            ["tool"] = "scanner", ["version"] = "1.2.3", ["range"] = scanBase + ".." + Head,
            ["verdict"] = observed ? "passed" : "unavailable",
        };
        if (observed)
        {
            if (basis is not null) body["target"]!["basis"] = basis;
            body["scan"]!["findingCount"] = 0;
            body["status"] = "dispatched";
            body["dispatchedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
            prior = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), subject, supersedes: prior.Id);
        }
        body["status"] = observed ? "observed-success" : "known-failure";
        body["observed"] = new JsonObject
        {
            ["summary"] = observed ? "The scanned commit was observed at the remote branch." : "The scan of exactly the push's commits did not pass.",
            ["at"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1)),
        };
        return fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), subject, supersedes: prior.Id);
    }
}
