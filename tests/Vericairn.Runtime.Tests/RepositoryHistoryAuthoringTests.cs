// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Tests;

public sealed class RepositoryHistoryAuthoringTests
{
    [Fact]
    public void AGenericPushDispatchCannotClaimTheFirstPushReceipt()
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        string refs = "sha256:" + new string('a', 64);
        f.Adapter.HistorySnapshot = new(refs, new("fixture-scanner", "1.2.3", refs, "passed", 0), []);
        ChangeResponse scan = f.Service.ChangesScan(new(f.Product, f.Estate.OperatorId));
        Assert.True(scan.Ok, scan.Message);

        ChangeResponse complete = f.Service.ExerciseCheckedPush(f.Push);
        Assert.True(complete.Ok, complete.Message);
        EstateModel model = f.Estate.Load();
        RecordEnvelope dispatched = model.ById[model.ById[complete.Operation!.Id].Supersedes!];
        RecordEnvelope original = model.ById[dispatched.Supersedes!];
        JsonObject intent = JsonNode.Parse(original.Body.GetRawText())!.AsObject();
        string identity = EstateModel.BodyString(original, "identity") + ":second";
        intent["identity"] = identity;
        string subject = OperatorRequestTests.Subject(model.ById[f.Product]);
        WriteOutcome started = f.Service.NewRecord(new("operation", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(intent), subject));
        Assert.True(started.Ok, started.Problem?.Message);

        JsonObject proposed = JsonNode.Parse(dispatched.Body.GetRawText())!.AsObject();
        proposed["identity"] = identity;
        proposed["evidence"]!.AsArray().Add(new JsonObject
        {
            ["summary"] = "Passing whole-history scan of the advertised repository refs before the first public checked push.",
            ["hash"] = scan.Operation!.Hash,
            ["location"] = scan.Operation.Id,
        });

        WriteOutcome forged = f.Service.NewRecord(new("operation", f.Estate.OperatorId,
            JsonSerializer.SerializeToElement(proposed), subject, started.Written!.Id));

        Assert.False(forged.Ok);
        Assert.Equal("change.history-scan", forged.Problem?.Code);
        model = f.Estate.Load();
        Assert.Equal(started.Written.Id, model.Latest(model.ById[started.Written.Id]).Id);
    }
}
