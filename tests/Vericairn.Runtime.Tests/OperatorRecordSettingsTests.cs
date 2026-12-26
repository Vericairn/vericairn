// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-273: what the early refusal of an operator record leaves alone, whose rule it is, and what it never catches.
/// <see cref="OperatorRecordSettingsRouteTests"/> follows the ways that it names.
/// </summary>
public sealed class OperatorRecordSettingsTests
{
    private const string AtTheMerge = "The repository requires the checked-push status. Add vericairn/checked-push to the declaration's requiredChecks.";

    // One text for every entry: what it lacks, the two ways, and with a declared queue how to take it out. "s" stands for the status, "q" for
    // the declared queue and "j" for its job. That an earlier record met a queue here changes nothing, since the host may have dropped it.
    [Theory]
    [InlineData("", false, OperatorRecordRefusals.Status, OperatorRecordRefusals.QueueNeeds)]
    [InlineData("", true, OperatorRecordRefusals.Status, OperatorRecordRefusals.QueueNeeds)]
    [InlineData("q", false, OperatorRecordRefusals.Status, OperatorRecordRefusals.QueueDeclared)]
    [InlineData("qj", false, OperatorRecordRefusals.Status, OperatorRecordRefusals.QueueDeclared)]
    [InlineData("sq", false, OperatorRecordRefusals.QueueJob, OperatorRecordRefusals.QueueDeclared)]
    public void TheWordsNameAllThatTheDeclarationNeeds(string entry, bool queueSeen, string lacks, string queue)
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true, queuedStatus: queueSeen);
        if (queueSeen)
        {
            Assert.Equal("waiting", f.Run().Status);
            f.Remote.Memory.SettleQueue("Example/widget", "1", "merged");
            string merged = new('b', 40), group = new('d', 40);
            ChangeCheck[] passed = [.. f.Remote.Memory.ObserveTarget("Example/widget", "main", merged).Checks.Select(check => check with { Head = group })];
            f.Remote.Memory.SetQueuedTarget("Example/widget", new("main", merged, [.. passed, new(CheckedPushStatus.QueueCheck, group, "completed", "success")]) { Group = group });
            f.Remote.QualifyQueueJob = true;
            OperatorRecordResponse earlier = f.Run();
            Assert.True(earlier.Ok, earlier.Message);
        }
        string product = OperatorRecordTests.Revise(f, changes =>
        {
            changes["requiredChecks"] = new JsonArray(entry.Contains('s', StringComparison.Ordinal) ? [CheckedPushStatus.Context, "tests (linux)"] : ["tests (linux)"]);
            changes.Remove("queueChecks");
            changes.Remove("mergeQueue");
            if (entry.Contains('q', StringComparison.Ordinal)) changes["mergeQueue"] = "required";
            if (entry.Contains('j', StringComparison.Ordinal)) changes["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
        });

        OperatorRecordResponse refused = f.Service.OperatorRecord(Another(f), TestContext.Current.CancellationToken);

        OperatorRecordRefusals.AssertSettings(refused, product, f.Actor, lacks, OperatorRecordRefusals.Ways(queue));
    }

    // A replaced product's own body is judged too, since it holds the settings of the next record.
    [Fact]
    public void AReplacementThatBringsTheStatusIsToldWhatElseItNeeds()
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true);
        JsonElement met = f.Service.Session.Load().ById[f.Product].Body.Clone();
        string product = OperatorRecordTests.Revise(f, entry => entry["requiredChecks"]!.AsArray().RemoveAt(3));

        OperatorRecordResponse refused = f.Service.OperatorRecord(new("product", f.Actor, met, Supersedes: product, WaitSeconds: 0), TestContext.Current.CancellationToken);
        OperatorRecordRefusals.AssertProduct(refused, product, f.Actor, change: "- " + OperatorRecordRefusals.QueueNeeds);

        refused = f.Service.OperatorRecord(new("product", f.Actor, Renamed(f, product), Supersedes: product, WaitSeconds: 0), TestContext.Current.CancellationToken);
        OperatorRecordRefusals.AssertProduct(refused, product, f.Actor, lacks: OperatorRecordRefusals.Status, change: OperatorRecordRefusals.Ways());
    }

    // An earlier action whose merge is recorded would otherwise be finished first, with signatures of its own.
    [Theory]
    [InlineData("the status is not named")]
    [InlineData("the queue's job is not named")]
    [InlineData("the product is replaced")]
    public void TheRefusalComesBeforeAnyPromptAndLeavesAnEarlierMergedActionAsItWas(string reason)
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true);
        TargetObservation passed = f.Remote.Memory.ObserveTarget("Example/widget", "main", new('b', 40));
        f.Remote.Memory.SetTarget("Example/widget", passed with { Checks = [.. passed.Checks.Select(check => check with { Status = "queued", Conclusion = null })] });
        Assert.Equal("pending", f.Run().Change!.CheckStatus);
        string finish = $"Once its target checks pass, run vericairn operator unfinished --finish --by {f.Actor}";
        Assert.Equal(finish + ", or start the next operator action, which finishes this one first.", f.Service.OperatorUnfinished().Action!.NextStep);
        string product = reason switch
        {
            "the status is not named" => OperatorRecordTests.Revise(f, entry => entry["requiredChecks"]!.AsArray().RemoveAt(3)),
            "the queue's job is not named" => OperatorRecordTests.Revise(f, entry => entry["mergeQueue"] = "required"),
            _ => f.Product,
        };
        // Only an action that would start finishes this one first.
        OperatorUnfinishedAction earlier = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        Assert.True(earlier.Finishable);
        Assert.Equal(finish + (product == f.Product ? ", or start the next operator action, which finishes this one first."
            : ". The next operator action cannot finish it: it would be refused."), earlier.NextStep);
        var custody = new RecordingCustody(VericairnHome.Path());
        f.Service.KeyStores = [custody];
        f.Service.PresenceRequired = device => device == f.Device;
        string[] records = Records(f);
        string[] events = [.. f.Events];
        long notices = f.Service.PresencePrompts(new()).Cursor;

        OperatorRecordResponse refused = f.Service.OperatorRecord(reason == "the product is replaced"
            ? new("product", f.Actor, Renamed(f, product), Supersedes: product, WaitSeconds: 0) : Another(f), TestContext.Current.CancellationToken);

        if (reason == "the product is replaced") OperatorRecordRefusals.AssertProduct(refused, product, f.Actor, earlier: true);
        else if (reason == "the status is not named") OperatorRecordRefusals.AssertSettings(refused, product, f.Actor, earlier: true);
        else OperatorRecordRefusals.AssertSettings(refused, product, f.Actor, OperatorRecordRefusals.QueueJob, OperatorRecordRefusals.Ways(OperatorRecordRefusals.QueueDeclared), earlier: true);
        Assert.Empty(custody.Reasons);
        Assert.Equal(notices, f.Service.PresencePrompts(new()).Cursor);
        Assert.Equal(records, Records(f));
        Assert.Equal(events, f.Events);
        Assert.Equal(earlier, f.Service.OperatorUnfinished().Action);

        // The earlier action still has its own end.
        f.Remote.Memory.SetTarget("Example/widget", passed);
        OperatorRecordResponse finished = f.Service.OperatorFinish(new(f.Actor, 0), TestContext.Current.CancellationToken);
        Assert.True(finished.Ok, finished.Message);
    }

    // Whether another action would start cannot be told when this machine's list of clones is cut short. The action and the command that
    // finishes it are shown all the same, and that command works.
    [Fact]
    public void ADamagedListOfClonesStillLeavesTheUnfinishedActionAndTheCommandThatFinishesIt()
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true);
        TargetObservation passed = f.Remote.Memory.ObserveTarget("Example/widget", "main", new('b', 40));
        f.Remote.Memory.SetTarget("Example/widget", passed with { Checks = [.. passed.Checks.Select(check => check with { Status = "queued", Conclusion = null })] });
        Assert.Equal("pending", f.Run().Change!.CheckStatus);
        OperatorUnfinishedAction before = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);
        string clones = EstateLocations.ClonesPath(f.Service.Session.Manifest.Estate);
        byte[] whole = File.ReadAllBytes(clones);
        File.WriteAllBytes(clones, whole[..(whole.Length / 2)]);

        OperatorUnfinishedAction shown = Assert.IsType<OperatorUnfinishedAction>(f.Service.OperatorUnfinished().Action);

        Assert.Equal(before with { NextStep = $"Once its target checks pass, run vericairn operator unfinished --finish --by {f.Actor}." }, shown);
        f.Remote.Memory.SetTarget("Example/widget", passed);
        OperatorRecordResponse finished = f.Service.OperatorFinish(new(f.Actor, 0), TestContext.Current.CancellationToken);
        Assert.True(finished.Ok, finished.Message);
    }

    // A policy that is not asked before a merge's intent stands for the runtime under which the action began.
    [Theory]
    [InlineData("branch")]
    [InlineData("push")]
    [InlineData("pull")]
    public void AnActionWithACheckpointGoesOnToItsMergeUnderTheSettingsThatItBeganWith(string step)
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true);
        OperatorRecordTests.Revise(f, entry => entry["requiredChecks"]!.AsArray().RemoveAt(3));
        UsePolicy(f, new OperatorRecordSettingsRoute.AskedAtTheMerge(() =>
            f.Service.Session.Load().OfType("operation").Any(operation => EstateModel.BodyString(operation, "action") == "change-merge")));
        f.Fail = step;
        OperatorRecordResponse began = f.Run();
        Assert.Equal("stopped", began.Status);
        UsePolicy(f, CheckedPushPolicy.Instance);
        f.Fail = null;

        OperatorRecordResponse resumed = f.Run("The failed step is repaired.");

        Assert.Equal(("stopped", AtTheMerge, began.Record!.Id), (resumed.Status, resumed.Message, resumed.Record?.Id));
        Assert.Contains("open", f.Events);
        Assert.Equal("merge-failed", f.Service.OperatorUnfinished().Action!.Stage);
    }

    [Fact]
    public void TheRefusalSpeaksInTheInstalledPacksOwnWords()
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true);
        UsePolicy(f, new OwnRule("This edition needs its rights cleared. Name the clearance in the declaration's requiredChecks."));

        OperatorRecordResponse refused = f.Run();

        OperatorRecordRefusals.AssertSettings(refused, f.Product, f.Actor, rule: "This edition needs its rights cleared. Name the clearance in the declaration's requiredChecks.");
        Assert.Empty(f.Events);
        Assert.DoesNotContain("checked-push", refused.Message + refused.NextStep, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AProviderWithoutAPolicyIsNotJudgedEarly()
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true);
        OperatorRecordTests.Revise(f, entry => entry["requiredChecks"]!.AsArray().RemoveAt(3));
        UsePolicy(f, null);
        f.Remote.Policy = null;

        OperatorRecordResponse stopped = f.Run();

        Assert.Equal(("stopped", "The installed Domain Pack does not supply the checked merge policy."), (stopped.Status, stopped.Message));
        Assert.Contains("open", f.Events);
    }

    [Fact]
    public void ARevisionOfAnotherProductIsStillCarried()
    {
        using var f = new OperatorRecordTests.Fixture(multipleRepositories: true);
        const string other = """{"name":"Atlas","slug":"atlas","summary":"An atlas.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"Book","slug":"book","summary":"Pages."}]}""";
        string atlas = f.Estate.Add("product", f.Actor, other).Id;

        OperatorRecordResponse carried = f.Service.OperatorRecord(new("product", f.Actor, Renamed(f, atlas), Supersedes: atlas, WaitSeconds: 0), TestContext.Current.CancellationToken);

        Assert.True(carried.Ok, carried.Message + " " + carried.NextStep);
        Assert.Equal(atlas, f.Service.Session.Load().ById[carried.Record!.Id].Supersedes);
    }

    private static OperatorRecordRequest Another(OperatorRecordTests.Fixture f) => f.Request with
    {
        Body = JsonSerializer.SerializeToElement(new { statement = "I accept it again.", basis = Array.Empty<string>(), self = true }),
    };

    private static JsonElement Renamed(OperatorRecordTests.Fixture f, string product)
    {
        JsonObject body = JsonNode.Parse(f.Service.Session.Load().ById[product].Body.GetRawText())!.AsObject();
        body["name"] = body["name"]!.GetValue<string>() + " two";
        return JsonSerializer.SerializeToElement(body);
    }

    private static string[] Records(OperatorRecordTests.Fixture f) => [.. f.Service.Session.Load().Records.Select(record => record.Id + " " + record.ComputedHash).Order(StringComparer.Ordinal)];

    private static void UsePolicy(OperatorRecordTests.Fixture f, ICheckedChangeCheckPolicy? policy) =>
        f.Service.Providers.CheckedChanges = f.Service.Providers.CheckedChanges! with { CheckPolicy = policy };

    private sealed class OwnRule(string words) : ICheckedChangeCheckPolicy
    {
        public void RequireDeclaration(ProductChangeDeclaration declaration) => throw new ProviderRefusedException(words);
        public IReadOnlyList<ChangeCheck> FilterHeadChecks(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool queued) => checks;
        public IReadOnlyList<string> RefuseHead(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool complete) => [];
        public string? ValidateTarget(EstateService.ChangeConfiguration configuration, bool queued) => null;
        public string? QueueEvidence(EstateService.ChangeConfiguration configuration, PullRequestObservation pull, string? targetHead) => null;
        public CheckedChangeTargetObservation ObserveTarget(EstateService.ChangeConfiguration configuration, bool queued, string commit) => throw new NotSupportedException();
        public IReadOnlyList<string> RefuseTarget(ProductChangeDeclaration declaration, bool queued, string head, IReadOnlyList<ChangeCheck> checks, string? qualifiedCheck) => [];
    }
}
