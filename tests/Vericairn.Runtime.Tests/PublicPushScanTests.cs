// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The one rule on a push to a repository that is already public: one completed scan of its whole history is on record, whatever it found
/// and whatever the host advertises since. The real scanner's rows are in <see cref="RepositoryHistoryAdapterTests"/>.
/// </summary>
public sealed class PublicPushScanTests
{
    private static readonly string Refs = ContentHash.Sha256("advertised refs"u8);
    private static readonly string None = new('0', 40);

    public static TheoryData<string, bool, bool> Scans()
    {
        TheoryData<string, bool, bool> rows = new();
        foreach ((string scan, bool admitted) in new[]
        {
            ("none", false), ("passed", true), ("findings", true), ("text findings", true), ("incomplete", false),
            ("incomplete with a count", false), ("unavailable", false), ("stopped", false), ("another repository", false),
            ("findings of an unknown version", false),
        })
        {
            rows.Add(scan, admitted, true);
            rows.Add(scan, admitted, false);
        }
        return rows;
    }

    [Theory]
    [MemberData(nameof(Scans))]
    public void APublicRepositoryNeedsOneCompletedScanWhateverItFound(string scan, bool admitted, bool guarded)
    {
        using var f = new ChangesFlowTests.Fixture(visibility: "public");
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        Scan(f, scan);
        // No later read of the host's refs: the stand-in refuses one.
        f.Adapter.ObservedHistory = null;

        if (admitted)
        {
            Admitted(f, guarded, ChangesFlowTests.Head);
            Admitted(f, guarded, ChangesFlowTests.Merged);
            Assert.Empty(f.Adapter.HistoryObservations);
            return;
        }

        (string code, string message) = Refused(f, guarded);
        Assert.Equal("change.public-unscanned", code);
        Assert.Equal("This repository is public, and no completed scan of its whole history is on record. "
            + $"Run vericairn changes scan --history --repository default --product {Product(f)} --by {f.Estate.OperatorId}, then {(guarded ? "commit its record on this branch, then push again" : "push again")}. "
            + "One completed scan is enough, whatever it finds.", message);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    // What the scan that one record rests on must keep: the exact repository, at the same recorded location, in a signed operation.
    [Theory]
    [InlineData("another field", "change.public-unscanned")]
    [InlineData("root commit", "change.public-unscanned")]
    [InlineData("private", "change.visibility-mismatch")]
    [InlineData("another address", "guard.remote")]
    public void AChangeBetweenTheScanAndThePushNeedsAScanOfItsOwn(string change, string code)
    {
        using var f = new ChangesFlowTests.Fixture(visibility: "public");
        var signer = f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        Scan(f, "findings");
        Assert.Empty(GuardJudgmentTests.Judge(f, Update()));
        RecordEnvelope repository = Assert.Single(f.Estate.Load().Current("resource"));
        JsonObject body = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        if (change == "another field") body["location"]!["url"] = "https://github.com/Example/widget";
        if (change == "root commit") body["location"]!["rootCommit"] = ChangesFlowTests.Basis;
        if (change == "private") body["visibility"] = "private";
        string? hook = null;
        if (change != "another address")
        {
            // As another machine's runtime could have recorded it, without this one's judgment of the write.
            f.Estate.SetClock(DateTimeOffset.UtcNow);
            hook = f.Estate.Add("resource", f.Estate.OperatorId, body.ToJsonString(), supersedes: repository.Id, signer: signer).Id;
            RepositoryClones.Register(f.Estate.Estate.Id, hook, f.Estate.Root);
            JsonObject entry = f.Entry("code");
            entry["repository"] = hook;
            f.Declare(f.Product, entry);
        }

        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => GuardJudgmentTests.Judge(f, Update(), hook,
            change == "another address" ? f.Provider.PushRemote("Example/tools") : null));

        Assert.True(code == refused.Code, refused.Code + ": " + refused.Message);
        if (change != "private") return;
        // The way back is a passing scan. The one that found something does not lead there.
        body["visibility"] = "public";
        WriteOutcome published = Revise(f, hook!, body);
        Assert.Equal("change.public-unscanned", published.Problem?.Code);
    }

    [Fact]
    public void AReceiptThatRevision10WroteStillCounts()
    {
        using var f = new ChangesFlowTests.Fixture();
        var signer = f.Estate.AdmitFileSigner();
        f.Adapter.HistorySnapshot = new(Refs, new("scanner", "1.2.3", Refs, "passed", 0), []);
        f.Adapter.ObservedHistory = Refs;
        EstateModel model = f.Estate.Load();
        RecordEnvelope product = model.ById[f.Product];
        RecordEnvelope repository = Assert.Single(model.Current("resource"));
        ProductChangeDeclaration entry = Assert.Single(ProductChanges.Read(product.Body)!);
        f.Estate.Add("operation", f.Estate.OperatorId, new JsonObject
        {
            ["provider"] = entry.Provider, ["action"] = "change-scan", ["identity"] = $"change-scan:{repository.Id}:revision-10",
            ["intent"] = "Scan the full history reachable from the repository's advertised refs.", ["status"] = "observed-success",
            ["target"] = new JsonObject
            {
                ["product"] = product.Id, ["productHash"] = product.ComputedHash, ["repository"] = repository.Id,
                ["repositoryHash"] = repository.ComputedHash, ["destination"] = "Example/widget", ["target"] = entry.Target,
                ["declaration"] = entry.Key, ["declarationHash"] = entry.Hash, ["scanRepository"] = repository.Id,
                ["scanRepositoryHash"] = repository.ComputedHash,
            },
            ["evidence"] = new JsonArray(),
            ["scan"] = new JsonObject { ["tool"] = "gitleaks", ["version"] = "8.30.1", ["refsDigest"] = Refs, ["verdict"] = "passed", ["findingCount"] = 0 },
            ["observed"] = new JsonObject { ["summary"] = "The advertised history scan passed.", ["at"] = "2026-12-24T12:00:00Z" },
            ["requiredChecks"] = new JsonArray([.. entry.RequiredChecks.Select(name => (JsonNode)name)]),
        }.ToJsonString(), subject: product.Reference, signer: signer);
        Assert.Equal(0, f.Service.Validate().Errors);

        JsonObject body = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        body["visibility"] = "public";
        WriteOutcome published = Revise(f, repository.Id, body);
        Assert.True(published.Ok, published.Problem?.Message);
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        f.Adapter.ObservedHistory = null;

        Admitted(f, guarded: true, ChangesFlowTests.Head);
        Admitted(f, guarded: false, ChangesFlowTests.Merged);
    }

    // A finding of the push itself refuses it at both doors, whatever is on record of the history.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APushWithAFindingOfItsOwnIsRefusedAfterTheScan(bool guarded)
    {
        using var f = new ChangesFlowTests.Fixture(visibility: "public");
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        Scan(f, "findings");
        f.Scanner.Result = new("scanner", "1.2.3", ChangesFlowTests.Basis + ".." + ChangesFlowTests.Head, "findings", 1);

        (string code, string message) = Refused(f, guarded);

        Assert.Equal(guarded ? "guard.scan" : "known-failure", code);
        Assert.Contains("scan", message, StringComparison.Ordinal);
        Assert.Equal(0, f.Adapter.Pushes);
    }

    // The same findings hold a private repository's publication, and a record that says private is refused as before.
    [Theory]
    [InlineData(RepositoryVisibility.Private)]
    [InlineData(RepositoryVisibility.Public)]
    [InlineData(RepositoryVisibility.Unavailable)]
    public void APrivateRecordDoesNotBecomePublicOnAScanWithFindings(RepositoryVisibility host)
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = host;
        Scan(f, "findings");
        f.Adapter.ObservedHistory = Refs;
        RecordEnvelope repository = Assert.Single(f.Estate.Load().Current("resource"));
        JsonObject body = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        body["visibility"] = "public";

        WriteOutcome published = Revise(f, repository.Id, body);

        Assert.Equal("change.public-unscanned", published.Problem?.Code);
        if (host != RepositoryVisibility.Public) return;
        Assert.Equal("change.visibility-mismatch", Refused(f, guarded: true).Code);
        Assert.Equal("change.visibility-mismatch", Refused(f, guarded: false).Code);
    }

    // The record comes first and the host later. A new scan in between can find what someone else pushed, which nobody has read yet.
    [Theory]
    [InlineData(RepositoryVisibility.Private)]
    [InlineData(RepositoryVisibility.Public)]
    [InlineData(RepositoryVisibility.Unavailable)]
    public void AScanOfARepositoryRecordedAsPublicSaysToKeepAPrivateHostPrivate(RepositoryVisibility host)
    {
        using var f = new ChangesFlowTests.Fixture();
        f.Estate.AdmitFileSigner();
        f.Provider.Memory.HostVisibility = RepositoryVisibility.Private;
        Scan(f, "passed");
        f.Adapter.ObservedHistory = Refs;
        RecordEnvelope repository = Assert.Single(f.Estate.Load().Current("resource"));
        JsonObject body = JsonNode.Parse(repository.Body.GetRawText())!.AsObject();
        body["visibility"] = "public";
        WriteOutcome published = Revise(f, repository.Id, body);
        Assert.True(published.Ok, published.Problem?.Message);
        f.Provider.Memory.HostVisibility = host;

        ChangeResponse found = Scan(f, "findings")!;

        Assert.StartsWith("The advertised history scan found material requiring review. If a finding is a real credential, revoke it first. "
            + "This repository is recorded as public. If its host does not show it to the public yet, keep it private there until a scan passes. "
            + "The findings do not hold a push, unless its branch has one that the target does not have. Then start a new branch from the target. ",
            found.Message, StringComparison.Ordinal);
        JsonElement observed = f.Estate.Load().ById[found.Operation!.Id].Body.GetProperty("observed");
        Assert.Equal(found.Message, observed.GetProperty("summary").GetString());
        if (host != RepositoryVisibility.Unavailable) Admitted(f, guarded: true, ChangesFlowTests.Head);
    }

    private static ChangeResponse? Scan(ChangesFlowTests.Fixture f, string scan)
    {
        if (scan == "none") return null;
        SecretScan evidence = scan switch
        {
            "findings" => new("scanner", "1.2.3", Refs, "findings", 2),
            "findings of an unknown version" => new("scanner", "unknown", Refs, "findings", 2),
            "incomplete" => new("scanner", "1.2.3", Refs, "incomplete", null),
            "incomplete with a count" => new("scanner", "1.2.3", Refs, "incomplete", 2),
            "unavailable" => new("scanner", "unknown", Refs, "unavailable", null),
            _ => new("scanner", "1.2.3", Refs, "passed", 0),
        };
        if (scan == "text findings")
            f.Estate.Add("work-order", f.Estate.OperatorId, """
                {"key":"FIX-90","kind":"ordinary","title":"Widget cache","intent":"Review a private widget cache change.",
                 "scope":["Widget cache release"],"exitQuestion":"Is the release ready?","inputs":[],"deliverables":["The change"],"disclosure":"held"}
                """);
        f.Adapter.HistorySnapshot = new(Refs, evidence, [new(ChangesFlowTests.Basis, scan == "text findings" ? "Implements FIX-90." : "Add a note.")])
        {
            Findings = scan.StartsWith("findings", StringComparison.Ordinal)
                ? [new(ChangesFlowTests.Basis, "content", "scanner-rule"), new(ChangesFlowTests.Basis, "message", "scanner-rule")] : [],
        };
        ChangesScanRequest request = new(f.Product, f.Estate.OperatorId);
        if (scan == "another repository")
        {
            JsonObject tools = f.OtherEntry();
            JsonObject code = f.Entry(ProductChanges.DefaultKey);
            string product = f.Declare(f.Product, code, tools);
            request = new(product, f.Estate.OperatorId, "tools");
        }
        using IDisposable? serving = scan == "stopped" ? Stopped() : null;
        ChangeResponse response = f.Service.ChangesScan(request);
        Assert.Equal(scan is "passed" or "another repository", response.Ok);
        Assert.Equal(scan is "stopped" or "findings of an unknown version", response.Operation is null);
        return response;

        static IDisposable Stopped()
        {
            var clock = new ClientClock();
            IDisposable serving = ClientOperationActivity.Serving(TimeSpan.FromMinutes(1), clock);
            clock.Elapse(TimeSpan.FromMinutes(1) + ClientOperation.StallLimit);
            return serving;
        }
    }

    private static string Product(ChangesFlowTests.Fixture f)
    {
        EstateModel model = f.Estate.Load();
        return model.Latest(model.ById[f.Product]).Id;
    }

    private static WriteOutcome Revise(ChangesFlowTests.Fixture f, string predecessor, JsonObject body) => f.Service.NewRecord(
        new("resource", f.Estate.OperatorId, JsonSerializer.SerializeToElement(body), Supersedes: predecessor));

    private static string Update(string? head = null) => $"refs/heads/local {head ?? ChangesFlowTests.Head} refs/heads/work/change {None}\n";

    private static void Admitted(ChangesFlowTests.Fixture f, bool guarded, string head)
    {
        if (guarded)
        {
            Assert.Empty(GuardJudgmentTests.Judge(f, Update(head)));
            return;
        }
        ChangeResponse push = f.Service.ExerciseCheckedPush(f.Push with { Product = Product(f), Head = head });
        Assert.True(push.Ok, push.Message);
    }

    private static (string Code, string Message) Refused(ChangesFlowTests.Fixture f, bool guarded)
    {
        if (guarded)
        {
            GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() => GuardJudgmentTests.Judge(f, Update()));
            return (refusal.Code, refusal.Message);
        }
        ChangeResponse push = f.Service.ExerciseCheckedPush(f.Push with { Product = Product(f), Repository = ProductChanges.DefaultKey });
        Assert.False(push.Ok, push.Message);
        return (push.Problem?.Code ?? push.Status, push.Problem?.Message ?? push.Message);
    }
}
