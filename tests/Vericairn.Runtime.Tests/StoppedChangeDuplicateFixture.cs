// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>A checked push exposed by its signer with an operator request for the exact stop.</summary>
public sealed class StoppedChangeFixture : IDisposable
{
    private static readonly string[] ContributorRoles = ["contributor"];
    private readonly ChangesFlowTests.Fixture fixture = new(renderAndHold: true);
    private readonly StoreSigner? authority;
    private readonly StoreSigner? builder;

    public StoppedChangeFixture(bool localDestination = false, int extraPayloadBytes = 0, bool signedBuilder = false,
        bool requestPending = false, bool preparationUnavailable = false)
    {
        if (localDestination) fixture.Provider.Remote = Path.Combine(fixture.Estate.Root, "receiver.git");
        if (extraPayloadBytes > 0) fixture.Adapter.Outgoing += new string('x', extraPayloadBytes);
        fixture.Grant();
        if (signedBuilder)
        {
            authority = fixture.Estate.AdmitFileSigner();
            builder = fixture.Estate.AdmitFileSigner(fixture.Estate.BuilderId, authority);
            Service.KeyStores = [new FileKeyStore(Service.Session.Home)];
        }
        Push = fixture.Push with { By = fixture.Estate.BuilderId };
        if (preparationUnavailable) fixture.Adapter.Outgoing = null;
        if (requestPending)
            Service.BeforeValidatingRecords = records =>
            {
                if (records.Any(record => record.Envelope.Type == "operator-request"))
                    throw new IOException("The operator request could not be stored.");
            };
        ChangeResponse stopped;
        try { stopped = Service.ChangesPush(Push); }
        finally { Service.BeforeValidatingRecords = null; }
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        var model = Service.Session.Load();
        Operation = model.ById[stopped.Operation!.Id];
        Request = requestPending ? null! : Assert.Single(model.Current("operator-request"), item => item.Subject == Operation.Reference);
        Resume = new(Operation.Id, fixture.Estate.OperatorId) { Resume = true };
    }

    public EstateService Service => fixture.Service;
    public ChangesPushRequest Push { get; }
    public RecordEnvelope Operation { get; }
    public RecordEnvelope Request { get; private set; }
    internal RecordEnvelope? FormerClosure { get; private set; }
    public ChangesObserveRequest Resume { get; }
    public int Pushes => fixture.Adapter.Pushes;
    internal int Inspections => fixture.Adapter.Inspections;

    public WritePresenceSigner DesktopSigner(EstateService? service = null) =>
        new(fixture.Estate, service ?? Service, "desktop", charterPresence: null);

    internal RecordEnvelope Replace(EstateService? author = null)
    {
        author ??= Service;
        fixture.Adapter.Outgoing = $"commit {ChangesFlowTests.Head}\nThe replacement rendering has a new patch.\n";
        ChangeResponse held = author.ChangesPush(Push);
        Assert.True(held.Operation is not null, held.Message + "\n" + string.Join('\n', held.Problem?.Findings ?? []));
        RecordWritten operation = Assert.IsType<RecordWritten>(held.Operation);
        Assert.NotEqual(Operation.Id, operation.Id);
        return Assert.Single(author.Session.Load().Current("operator-request"), item => item.Subject?.Id == operation.Id);
    }

    internal RecordEnvelope InterruptReplacementRequest()
    {
        Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operator-request"))
                throw new IOException("The replacement request could not be stored.");
        };
        try
        {
            fixture.Adapter.Outgoing = $"commit {ChangesFlowTests.Head}\nThe replacement rendering has a new patch.\n";
            RecordWritten written = Assert.IsType<RecordWritten>(Service.ChangesPush(Push).Operation);
            Assert.NotEqual(Operation.Id, written.Id);
            return Service.Session.Load().ById[written.Id];
        }
        finally
        {
            Service.BeforeValidatingRecords = null;
        }
    }

    public void InterruptReplacement(bool afterSignedInvalidation = true)
    {
        Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Type == "operation"
                && (afterSignedInvalidation ? record.Envelope.Supersedes is null : record.Envelope.Supersedes == Operation.Id)))
                throw new IOException("The signed replacement intent could not be stored.");
        };
        try
        {
            fixture.Adapter.Outgoing = $"commit {ChangesFlowTests.Head}\nThe replacement rendering has a new patch.\n";
            Assert.False(Service.ChangesPush(Push).Ok);
        }
        finally
        {
            Service.BeforeValidatingRecords = null;
        }

        EstateModel model = Service.Session.Load();
        Assert.Equal(afterSignedInvalidation ? "known-failure" : "not-started", EstateModel.BodyString(model.Latest(Operation), "status"));
        Assert.Single(model.OfType("operation"), operation => operation.Supersedes is null);
    }

    public RecordEnvelope Dismiss()
    {
        using var signer = DesktopSigner();
        Func<string, string, bool>? previous = Service.RenderedCutReview;
        Service.RenderedCutReview = (device, _) => device == signer.Device;
        try
        {
            WriteOutcome dismissed = Service.OperatorRequestDismiss(Request.Id, new(Resume.By, Request.ComputedHash,
                "The original message was addressed separately."));
            Assert.True(dismissed.Ok, dismissed.Problem?.Message);
            return Service.Session.Load().ById[dismissed.Written!.Id];
        }
        finally
        {
            Service.RenderedCutReview = previous;
        }
    }

    public RecordEnvelope DuplicateOperation() => ExposureStopFixture.ImportDuplicate(fixture.Estate, Operation);

    internal RecordEnvelope ImportCancellationWithoutReceipt()
    {
        StoreSigner key = Assert.IsType<StoreSigner>(authority);
        fixture.Estate.SetClock(Operation.AtTime.AddSeconds(5));
        JsonObject body = JsonNode.Parse(Operation.Body.GetRawText())!.AsObject();
        body["status"] = "canceled";
        body["reconciliation"] = "The recorded cancellation claims nothing was sent.";
        return fixture.Estate.Add("operation", Resume.By, body.ToJsonString(), Operation.Subject, Operation.Id, signer: key);
    }

    internal RecordEnvelope ImportFailureAfterDispatch(string status)
    {
        StoreSigner key = Assert.IsType<StoreSigner>(builder);
        fixture.Estate.SetClock(Request.AtTime.AddSeconds(1));
        JsonObject body = JsonNode.Parse(Operation.Body.GetRawText())!.AsObject();
        body["status"] = status;
        body["dispatchedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock);
        body["scan"] = new JsonObject
        {
            ["tool"] = "fixture", ["version"] = "1", ["verdict"] = "passed",
            ["range"] = body["target"]!["base"]!.GetValue<string>() + ".." + Push.Head,
            ["findingCount"] = 0,
        };
        RecordEnvelope dispatched = fixture.Estate.Add("operation", Push.By, body.ToJsonString(), Operation.Subject, Operation.Id,
            signer: key);
        body["status"] = "known-failure";
        body.Remove("dispatchedAt");
        body["observed"] = new JsonObject
        {
            ["summary"] = "The original provider reported a failure.",
            ["at"] = RecordParser.FormatTimestamp(fixture.Estate.Clock),
        };
        return fixture.Estate.Add("operation", Push.By, body.ToJsonString(), Operation.Subject, dispatched.Id, signer: key);
    }

    public string RotateOperator(bool closeFormerRequest = false)
    {
        Assert.Null(Request);
        StoreSigner issuer = Assert.IsType<StoreSigner>(authority);
        (HistoryCheckpointResponse? plan, Problem? previewProblem) = Service.HistoryCheckpoint(new(null, Adopt: true, Check: true));
        Assert.NotNull(plan);
        Assert.Null(previewProblem);
        (HistoryCheckpointResponse? adopted, Problem? adoptionProblem) = Service.HistoryCheckpoint(new(Resume.By, Adopt: true, ExpectPlan: plan.PlanHash));
        Assert.True(adopted?.Applied == true, adoptionProblem?.Message);
        RecordEnvelope adoption = Assert.Single(Service.Session.Load().OfType("history-checkpoint"));
        fixture.Estate.SetClock(adoption.AtTime);
        RecordEnvelope delegateOperator = fixture.Estate.Add("principal", Resume.By,
            """{"kind":"human","name":"Delegated Operator","roles":["operator"]}""", signer: issuer);
        const string text = "Inspect the held operation assigned to you.";
        Request = fixture.Estate.Add("operator-request", Push.By, JsonSerializer.Serialize(new
        {
            to = delegateOperator.Id, askedBy = Push.By, action = "Review delegated effect", why = "The exact preparation is held.",
            recommendation = "Read the recorded effect.", consequence = "The effect stays held.", kind = "action",
            destination = "Example/widget", content = new[] { new { kind = "text", text, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(text)) } },
        }), Operation.Reference, signer: Assert.IsType<StoreSigner>(builder));
        if (closeFormerRequest)
        {
            TimeSpan untilPresent = Request.AtTime.AddSeconds(2) - DateTimeOffset.UtcNow;
            if (untilPresent > TimeSpan.Zero) Thread.Sleep(untilPresent);
            using var signer = new WritePresenceSigner(fixture.Estate, Service, "desktop", charterPresence: null,
                desktopPrincipal: delegateOperator.Id);
            Service.RenderedCutReview = (device, _) => device == signer.Device;
            try
            {
                WriteOutcome dismissed = Service.OperatorRequestDismiss(Request.Id, new(delegateOperator.Id, Request.ComputedHash,
                    "Leave the operation waiting for further review."));
                Assert.True(dismissed.Ok, dismissed.Problem?.Message);
                EstateModel signed = Service.Session.Load();
                FormerClosure = Assert.Single(OperatorRequests.Closures(signed, Request));
            }
            finally { Service.RenderedCutReview = null; }
        }
        TimeSpan untilRemoval = (FormerClosure ?? Request).AtTime.AddSeconds(1) - DateTimeOffset.UtcNow;
        if (untilRemoval > TimeSpan.Zero) Thread.Sleep(untilRemoval);
        WriteOutcome removal = Service.NewRecord(new("principal", Resume.By,
            JsonSerializer.SerializeToElement(new { kind = "human", name = "Delegated Operator", roles = ContributorRoles }),
            Supersedes: delegateOperator.Id));
        Assert.True(removal.Ok, removal.Problem?.Message);
        EstateModel model = Service.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.True(model.HasRole(Resume.By, Roles.Operator));
        Assert.False(model.HasRole(delegateOperator.Id, Roles.Operator));
        Assert.True(model.Counts(model.ById[Request.Id]));
        return Resume.By;
    }

    internal void ChangeRepositoryDeclaration()
    {
        RecordEnvelope product = Service.Session.Load().ById[Push.Product];
        JsonObject body = JsonNode.Parse(product.Body.GetRawText())!.AsObject();
        body["changes"]!["target"] = "new-target";
        WriteOutcome changed = Service.NewRecord(new("product", Resume.By, JsonSerializer.SerializeToElement(body), Supersedes: product.Id));
        Assert.True(changed.Ok, changed.Problem?.Message);
    }

    internal void EndRepositoryWriteAuthority()
    {
        RecordEnvelope grant = Assert.Single(Service.Session.Load().Current("authority"),
            record => EstateModel.BodyString(record, "grantee") == Push.By);
        JsonObject body = JsonNode.Parse(grant.Body.GetRawText())!.AsObject();
        body["scope"] = new JsonArray("local-engineering");
        WriteOutcome ended = Service.NewRecord(new("authority", Resume.By, JsonSerializer.SerializeToElement(body), Supersedes: grant.Id));
        Assert.True(ended.Ok, ended.Problem?.Message);
    }

    internal void RemoveCurrentOperatorRole()
    {
        DateTimeOffset after = fixture.Estate.Clock > Operation.AtTime ? fixture.Estate.Clock : Operation.AtTime;
        fixture.Estate.SetClock(after.AddSeconds(5));
        fixture.Estate.Add("principal", Resume.By, """{"kind":"human","name":"Test Operator","roles":["contributor"]}""",
            supersedes: fixture.Estate.OperatorId, signer: Assert.IsType<StoreSigner>(authority));
    }

    internal void IntroduceCompetingHeadDuringReplacement()
    {
        fixture.Adapter.BeforeInspect = () =>
        {
            fixture.Adapter.BeforeInspect = null;
            fixture.Estate.SetClock(Operation.AtTime.AddSeconds(5));
            JsonObject body = JsonNode.Parse(Operation.Body.GetRawText())!.AsObject();
            body["identity"] = body["identity"]!.GetValue<string>().Replace(Push.Head, ChangesFlowTests.Merged, StringComparison.Ordinal);
            body["target"]!["head"] = ChangesFlowTests.Merged;
            fixture.Estate.Add("operation", Push.By, body.ToJsonString(), Operation.Subject, signer: Assert.IsType<StoreSigner>(builder));
        };
    }

    internal void EnterInventoryRecovery()
    {
        StoreSigner operatorSigner = Assert.IsType<StoreSigner>(authority);
        fixture.Estate.SetClock(Request.AtTime.AddSeconds(1));
        fixture.Estate.Add("migration", Resume.By, """
            {"fromPin":"release 0.9.5","toPin":"release 0.9.7","fromFormat":3,"toFormat":3,"migrations":[],"changes":[]}
            """, signer: operatorSigner);
        string path = Path.Combine(Service.Root, EstateLayout.ManifestPath);
        JsonObject manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        manifest["vericairn"]!["mode"] = "release";
        manifest["vericairn"]!["version"] = "0.9.7";
        manifest["vericairn"]!.AsObject().Remove("commit");
        manifest["vericairn"]!["artifacts"] = new JsonObject { ["linux-x64"] = "sha256:" + new string('1', 64) };
        File.WriteAllBytes(path, CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(manifest)));
        EstateModel model = Service.Session.Load();
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        Assert.NotNull(CheckedChangeUpgrade.InventoryRecoveryCandidate(model));
    }

    internal void AddEarlierRequests()
    {
        fixture.Estate.SetClock(Request.AtTime.AddMinutes(-1));
        string by = fixture.Estate.OperatorId;
        RecordEnvelope work = fixture.Estate.Add("work-order", by, HandoffTests.Order);
        for (int index = 1; index <= 3; index++)
        {
            string note = "Open the work order.";
            string hash = Vericairn.Records.Hashing.ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(note));
            fixture.Estate.Add("operator-request", fixture.Estate.BuilderId, $$"""
                {"to":"{{by}}","askedBy":"{{fixture.Estate.BuilderId}}","kind":"action","action":"Read item {{index}}.",
                 "recommendation":"Read the work order.","why":"Check the scope.","destination":"The test work order.","consequence":"The work waits.",
                 "content":[{"kind":"text","text":"{{note}}","hash":"{{hash}}"}]}
                """, work.Reference);
        }
    }

    internal void AddLegacyReadingRun()
    {
        string by = fixture.Estate.OperatorId;
        fixture.Estate.SetClock(Request.AtTime.AddSeconds(-5));
        RecordEnvelope order = fixture.Estate.Add("work-order", by, HandoffTests.Order);
        RecordEnvelope assignment = fixture.Estate.Add("assignment", by,
            $$$"""{"contributor":"{{{fixture.Estate.BuilderId}}}","brief":{{{RunEstate.Brief.Replace("path:widget/", "the work order", StringComparison.Ordinal)}}}}""",
            order.Reference);
        WriteOutcome opened = Service.NewRecord(new("operation", by, RunEstate.Json($$"""
            {"action":"agent-run","provider":"fixture","identity":"agent-run:reading-test","intent":"Record an open reading run.",
             "status":"not-started","evidence":[],"cap":{"wallMinutes":1},
             "target":{"assignment":"{{assignment.Id}}","principal":"{{fixture.Estate.BuilderId}}","workspace":"Fixture workspace"}
            }
            """), $"assignment:{assignment.Id}:{assignment.ComputedHash}"));
        Assert.True(opened.Ok, opened.Problem?.Message + " " + string.Join(" ", opened.Problem?.Findings.Select(finding => finding.Message) ?? []));
    }

    public void LoseReviewMaterial(bool corrupt)
    {
        string hash = Operation.Body.GetProperty("target").GetProperty("pushPayloadHash").GetString()!;
        string path = Path.Combine(Service.Session.Home, "estates", fixture.Estate.Estate.Id, "change-push-payloads", hash["sha256:".Length..]);
        Assert.True(File.Exists(path));
        if (corrupt) File.WriteAllText(path, "These are not the exact review bytes.");
        else File.Delete(path);
    }

    public RecordEnvelope ImportRequestWithUnverifiedContent()
    {
        StoreSigner key = Assert.IsType<StoreSigner>(builder);
        fixture.Estate.SetClock(Request.AtTime.AddSeconds(1));
        JsonObject body = JsonNode.Parse(Request.Body.GetRawText())!.AsObject();
        body["content"]!.AsArray()[0]!["hash"] = ContentHash.Sha256(Encoding.UTF8.GetBytes("Different review content."));
        return fixture.Estate.Add("operator-request", Request.By, body.ToJsonString(), Operation.Reference, Request.Id, signer: key);
    }

    internal RecordEnvelope ImportDuplicateRequest()
    {
        fixture.Estate.SetClock(Request.AtTime);
        return fixture.Estate.Add("operator-request", Request.By, Request.Body.GetRawText(), Operation.Reference);
    }

    public void Dispose() => fixture.Dispose();
}

/// <summary>Imports a duplicate after the runtime's own request.</summary>
public sealed class StoppedChangeDuplicateFixture : IDisposable
{
    private readonly StoppedChangeFixture fixture = new();

    public StoppedChangeDuplicateFixture() => Duplicate = fixture.ImportDuplicateRequest();

    public EstateService Service => fixture.Service;
    public RecordEnvelope Duplicate { get; }
    public ChangesObserveRequest Resume => fixture.Resume;
    public int Pushes => fixture.Pushes;

    public void Dispose() => fixture.Dispose();
}
