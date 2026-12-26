// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using static Vericairn.Runtime.Tests.ChangesFlowTests;

namespace Vericairn.Runtime.Tests;

public sealed class CheckedPushStatusTests
{
    private const string Destination = "Example/widget";
    private const string Branch = "work/change";
    private const string Target = "main";
    internal const string HostStatusReason = "This test repository's host does not support commit status.";

    [Fact]
    public void ACompletePushPublishesItsExactStatusOnlyAfterTheObservedSuccessIsRecorded()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Provider.BeforeCheckedPushStatus = (destination, head) =>
        {
            Assert.Equal(Destination, destination);
            Assert.Equal(Head, head);
            Assert.Equal(Head, fixture.Adapter.RemoteHead);
            RecordEnvelope push = fixture.Current("change-push");
            Assert.Equal("observed-success", EstateModel.BodyString(push, "status"));
            Assert.Contains("Request success", Evidence(push), StringComparison.Ordinal);
        };

        ChangeResponse result = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.True(result.Ok, result.Message);
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        RecordEnvelope observation = StatusObservation(fixture);
        Assert.Equal("observed-success", EstateModel.BodyString(observation, "status"));
        RecordWritten operation = Assert.IsType<RecordWritten>(result.Operation);
        Assert.Equal(operation.Id, Field(observation, "operation"));
        Assert.Contains("host confirmed success", Evidence(observation), StringComparison.Ordinal);
        Assert.True(fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId)).Ok);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);

        fixture.Adapter.RemoteHead = Basis;
        ChangeResponse moved = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));

        Assert.False(moved.Ok);
        Assert.Equal("observed-success", moved.Status);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        Assert.Contains("remote", moved.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("head", moved.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(moved.Message, JsonSerializer.SerializeToElement(moved, ProtocolJson.Options).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePinnedHostStatusSettingGovernsAPushAndItsObservationAndPresencePlans(bool relaxed)
    {
        using var fixture = new Fixture();
        var helpers = PlanPresence(fixture, out IRecordSigner signer);
        string? decision = null;
        string product = relaxed
            ? DeclareHostStatusRelaxation(fixture, fixture.Product, signer, out decision)
            : Declare(fixture, signer: signer);

        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(relaxed ? [] : new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        RecordWritten push = Assert.IsType<RecordWritten>(pushed.Operation);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope dispatch = model.Chain(model.ById[push.Id]).Select(id => model.ById[id])
            .Single(operation => EstateModel.BodyString(operation, "status") == "dispatched");
        Assert.True(new EffectDispatchJournal(fixture.Service.Session).HasHandoff(dispatch));
        AssertPushStatusPlanned(Assert.Single(helpers), "changes push", !relaxed);
        AssertHostStatusEvidence(model.ById[push.Id], decision);
        AssertHostStatusEvidence(model.ById[Assert.IsType<RecordWritten>(pushed.Observation).Id], decision);
        helpers.Clear();

        ChangeResponse observed = fixture.Service.ChangesObserve(new(push.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(relaxed ? [] : new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        AssertPushStatusPlanned(Assert.Single(helpers), "changes observe", !relaxed, push.Id);
        model = fixture.Service.Session.Load();
        AssertHostStatusEvidence(model.ById[Assert.IsType<RecordWritten>(observed.Observation).Id], decision);
        if (relaxed) Assert.DoesNotContain(model.OfType("operation"), operation => Field(operation, "observation") == "push-status");
        Assert.Equal(1, fixture.Adapter.Pushes);
    }

    [Fact]
    public void AnUnconfirmedPushKeepsItsOriginalStatusPlanWhenANewDeclarationRelaxesStatus()
    {
        using var fixture = new Fixture();
        var helpers = PlanPresence(fixture, out IRecordSigner signer);
        string decision = RecordHostStatusDecision(fixture, signer);
        string originalProduct = Declare(fixture, signer: signer);
        fixture.Adapter.Uncertain = true;
        fixture.Adapter.RemoteHead = Basis;
        ChangeResponse uncertain = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = originalProduct });
        Assert.Equal("uncertain", uncertain.Status);
        RecordWritten original = Assert.IsType<RecordWritten>(uncertain.Operation);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        string revisedProduct = DeclareHostStatusRelaxation(fixture, originalProduct, signer, decision);
        helpers.Clear();
        fixture.Adapter.Uncertain = false;
        fixture.Adapter.RemoteHead = Head;

        ChangeResponse observed = fixture.Service.ChangesObserve(new(original.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Contains("host status was not confirmed", observed.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        AssertPushStatusPlanned(Assert.Single(helpers), "changes observe", expected: true, operation: original.Id);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope exactHead = model.ById[Assert.IsType<RecordWritten>(observed.Observation).Id];
        Assert.Equal(Head, Field(exactHead, "remoteObserved"));
        Assert.Equal(originalProduct, Field(exactHead, "product"));
        AssertHostStatusEvidence(exactHead, null);
        RecordEnvelope earlier = model.ById[original.Id];
        Assert.Equal(original.Hash, earlier.ComputedHash);
        Assert.True(earlier.HasSignatures);
        Assert.DoesNotContain(model.OfType("operation"), operation => Field(operation, "observation") == "push-status");
        Assert.Equal(1, fixture.Adapter.Pushes);
        helpers.Clear();

        ChangeResponse newPush = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = revisedProduct, Head = Merged });

        Assert.True(newPush.Ok, newPush.Message);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        AssertPushStatusPlanned(Assert.Single(helpers), "changes push", expected: false);
        RecordEnvelope recorded = fixture.Service.Session.Load().ById[Assert.IsType<RecordWritten>(newPush.Operation).Id];
        Assert.Equal(revisedProduct, Field(recorded, "product"));
        AssertHostStatusEvidence(recorded, decision);
        Assert.Equal(2, fixture.Adapter.Pushes);
    }

    [Fact]
    public void AStatusIntentStoppedAfterSigningSettlesWithoutRequestingTheHostUpdate()
    {
        using var fixture = new Fixture();
        _ = PlanPresence(fixture, out IRecordSigner signer);
        string product = Declare(fixture, signer: signer);
        var clock = new ClientClock();
        TimeSpan deadline = TimeSpan.FromMinutes(1);
        RecordEnvelope? signedIntent = null;
        Action<RecordEnvelope>? onWritten = fixture.Service.Session.Written;
        fixture.Service.Session.Written = record =>
        {
            onWritten?.Invoke(record);
            if (signedIntent is not null || record.Type != "operation" || Field(record, "observation") != "push-status") return;
            signedIntent = record;
            Assert.NotEmpty(record.Signatures);
            Assert.Equal("not-started", EstateModel.BodyString(record, "status"));
            clock.Elapse(deadline + ClientOperation.StallLimit);
            Assert.True(ClientOperationActivity.StopRequested);
        };

        ChangeResponse pushed;
        using (ClientOperationActivity.Serving(deadline, clock))
            pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal("observed-success", pushed.Status);
        Assert.Contains("deadline passed before the host update was requested", pushed.Message, StringComparison.Ordinal);
        RecordWritten push = Assert.IsType<RecordWritten>(pushed.Operation);
        RecordEnvelope intent = Assert.IsType<RecordEnvelope>(signedIntent);
        Assert.Equal(push.Id, Field(intent, "operation"));
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        RecordEnvelope stopped = fixture.Service.Session.Load().Latest(intent);

        ChangeResponse direct = fixture.Service.ChangesObserve(new(intent.Id, fixture.Estate.OperatorId));
        Assert.False(direct.Ok);
        Assert.Contains("Name a recorded push, opening or merge operation.", direct.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        ChangeResponse retried = fixture.Service.ChangesObserve(new(push.Id, fixture.Estate.OperatorId));
        Assert.True(retried.Ok, retried.Message);
        Assert.Equal(push, retried.Operation);
        Assert.Equal(1, fixture.Adapter.Pushes);
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        Assert.Equal("observed-success", EstateModel.BodyString(StatusObservation(fixture), "status"));
        EstateModel model = fixture.Service.Session.Load();
        Assert.Equal(stopped.Reference, model.Latest(intent).Reference);
        Assert.DoesNotContain(model.Chain(stopped).Select(id => model.ById[id]),
            record => record.Body.TryGetProperty("dispatchedAt", out _));

        Assert.Equal("known-failure", EstateModel.BodyString(stopped, "status"));
        Assert.Equal(intent.Id, stopped.Supersedes);
        Assert.NotEmpty(stopped.Signatures);
        Assert.Equal("unconfirmed", Field(stopped, "state"));
        Assert.Equal("false", Field(stopped, "complete"));
        Assert.Contains("deadline passed before the host update was requested",
            stopped.Body.GetProperty("observed").GetProperty("summary").GetString(), StringComparison.Ordinal);
        string retry = $"vericairn changes observe --operation {push.Id} --by {fixture.Estate.OperatorId}";
        Assert.Contains(retry, Evidence(stopped), StringComparison.Ordinal);
        Assert.Contains(retry, pushed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedStatusPreservesThePushAndObservationSetsItAgainWithoutPushingAgain()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Provider.CheckedPushStatusUnavailable = true;

        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal("observed-success", pushed.Status);
        Assert.Contains("host status was not confirmed", pushed.Message, StringComparison.Ordinal);
        RecordEnvelope failed = StatusObservation(fixture);
        Assert.Equal("uncertain", EstateModel.BodyString(failed, "status"));
        Assert.Contains("could not be confirmed", Evidence(failed), StringComparison.Ordinal);
        fixture.Provider.CheckedPushStatusUnavailable = false;

        ChangeResponse observed = fixture.Service.ChangesObserve(new(pushed.Operation!.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(pushed.Operation, observed.Operation);
        Assert.Equal(1, fixture.Adapter.Pushes);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        Assert.Equal("observed-success", EstateModel.BodyString(StatusObservation(fixture), "status"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStatusRetryCanUseARevisionTwoSignedPushWithoutALocalHandoff(bool remoteMovesAfterObservation)
    {
        using var fixture = new Fixture();
        StoreSigner signer = fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        string product = Declare(fixture);
        RecordEnvelope push = WriteRevisionTwoPush(fixture, signer, product, Head, Basis, "merge-base");
        fixture.Adapter.RemoteHead = Head;
        if (remoteMovesAfterObservation) fixture.Adapter.AfterObserve = () => fixture.Adapter.RemoteHead = Basis;

        ChangeResponse observed = fixture.Service.ChangesObserve(new(push.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Empty(fixture.Adapter.Recorded);
        if (remoteMovesAfterObservation)
        {
            Assert.Empty(fixture.Provider.CheckedPushRequests);
            Assert.Contains("remote branch head", observed.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(observed.Message, JsonSerializer.SerializeToElement(observed, ProtocolJson.Options).GetProperty("message").GetString());
            Assert.Equal("uncertain", EstateModel.BodyString(StatusObservation(fixture), "status"));
            return;
        }
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        Assert.Equal("observed-success", EstateModel.BodyString(StatusObservation(fixture), "status"));
    }

    [Fact]
    public void AStatusRetryCanUseSignedRecordsSyncedToAnotherRegisteredClone()
    {
        using var fixture = new Fixture();
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        string product = Declare(fixture);
        fixture.Provider.CheckedPushStatusUnavailable = true;
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Contains("host status was not confirmed", pushed.Message, StringComparison.Ordinal);
        RecordWritten written = Assert.IsType<RecordWritten>(pushed.Operation);
        EstateModel original = fixture.Service.Session.Load();
        RecordEnvelope complete = original.ById[written.Id];
        RecordEnvelope dispatch = original.Chain(complete).Select(id => original.ById[id])
            .Single(operation => EstateModel.BodyString(operation, "status") == "dispatched");
        Assert.NotEmpty(complete.Signatures);
        Assert.True(new EffectDispatchJournal(fixture.Service.Session).HasHandoff(dispatch));
        fixture.Provider.CheckedPushStatusUnavailable = false;

        UnlockedWriter.Sync(fixture.Estate.Root, clone =>
        {
            RepositoryClones.Register(fixture.Estate.Estate.Id, Field(complete, "repository")!, clone);
            using EstateService service = EstateService.Open(clone);
            service.KeyStores = [new FileKeyStore(service.Session.Home)];
            service.Providers = new() { PushAdapter = fixture.Adapter, SecretScanner = fixture.Scanner };
            service.Providers.Register(fixture.Provider);
            SoftwareEffectReviews.RegisterCheckedCompatibility(service.Providers);
            Assert.NotEqual(fixture.Service.Session.Live.Path, service.Session.Live.Path);
            Assert.False(new EffectDispatchJournal(service.Session).HasHandoff(dispatch));

            ChangeResponse observed = service.ChangesObserve(new(written.Id, fixture.Estate.OperatorId));

            Assert.True(observed.Ok, observed.Message);
            Assert.Equal(written, observed.Operation);
            Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);
            Assert.Equal(1, fixture.Adapter.Pushes);
            return true;
        });
    }

    [Fact]
    public void AnExposedObserverCanConfirmThePushWithoutSendingAStatus()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Single(fixture.Provider.CheckedPushRequests);
        fixture.Provider.CheckedPushRequests.Clear();

        using IDisposable context = fixture.Service.ForMcpRequest(principal: fixture.Estate.OperatorId);
        ChangeResponse observed = fixture.Service.ChangesObserve(new(pushed.Operation!.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Equal(pushed.Operation, observed.Operation);
        Assert.Equal(1, fixture.Adapter.Pushes);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        RecordEnvelope status = StatusObservation(fixture);
        Assert.True(status.Body.TryGetProperty("exposure", out JsonElement exposure));
        Assert.Equal("stop", exposure.GetProperty("verdict").GetString());
        Assert.Equal("operation.exposure-unknown", exposure.GetProperty("code").GetString());
        JsonElement[] facts = exposure.GetProperty("facts").EnumerateArray().ToArray();
        Assert.Contains(facts, fact => fact.GetProperty("kind").ValueEquals("holds")
            && fact.GetProperty("source").ValueEquals(fixture.Estate.OperatorId));
        Assert.Contains(facts, fact => fact.GetProperty("kind").ValueEquals("reads")
            && fact.GetProperty("source").ValueEquals(fixture.Estate.OperatorId));
        Assert.Contains(facts, fact => fact.GetProperty("kind").ValueEquals("sends")
            && fact.GetProperty("source").ValueEquals("push-status"));
        Assert.Contains("review the exact operation", Evidence(status), StringComparison.Ordinal);
        Assert.Contains("changes observe on the original push", Evidence(status), StringComparison.Ordinal);
        Assert.Equal("not-started", EstateModel.BodyString(status, "status"));
        Assert.Equal("unconfirmed", Field(status, "state"));
        Assert.Single(fixture.Service.Session.Load().Chain(status));
    }

    [Fact]
    public void AnUnconfirmedPushHasNoStatusUntilTheRemoteConfirmsTheExactHead()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Adapter.Uncertain = true;
        fixture.Adapter.RemoteHead = Basis;
        ChangeResponse uncertain = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.Equal("uncertain", uncertain.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        RecordWritten operation = Assert.IsType<RecordWritten>(uncertain.Operation);
        ChangeResponse mismatch = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));
        Assert.False(mismatch.Ok);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        fixture.Adapter.RemoteHead = Head;
        ChangeResponse reconciled = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));
        Assert.True(reconciled.Ok, reconciled.Message);
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
    }

    [Fact]
    public void AScanThatStopsBeforeDispatchCannotPublishCheckedPushStatus()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Scanner.BeforeScan = () => fixture.Provider.Remote = "https://example.invalid/other";

        ChangeResponse stopped = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.False(stopped.Ok);
        Assert.Contains("changed before the checked push", stopped.Message, StringComparison.Ordinal);
        RecordWritten operation = Assert.IsType<RecordWritten>(stopped.Operation);
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        fixture.Provider.Remote = null;
        fixture.Adapter.RemoteHead = Head;
        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain("Request success", Evidence(fixture.Current("change-push")), StringComparison.Ordinal);
    }

    [Fact]
    public void ARefusedDispatchJournalClaimCannotAuthorizeStatusOnAnAlreadyPresentHead()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Adapter.RemoteHead = Head;
        fixture.Scanner.BeforeScan = () =>
        {
            RecordEnvelope attempt = fixture.Current("change-push");
            string journal = Path.Combine(Path.GetDirectoryName(fixture.Service.Session.Live.Path)!, "effect-dispatch");
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "claimed-" + attempt.Id), "Unconfirmed journal claim");
        };

        ChangeResponse stopped = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.False(stopped.Ok);
        Assert.Equal("known-failure", stopped.Status);
        Assert.Contains("dispatch journal could not record the exact claim", stopped.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Adapter.Pushes);
        Assert.Empty(fixture.Provider.CheckedPushRequests);

        RecordWritten operation = Assert.IsType<RecordWritten>(stopped.Operation);
        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));

        RecordWritten observation = Assert.IsType<RecordWritten>(observed.Observation);
        Assert.Equal(Head, Field(fixture.Service.Session.Load().ById[observation.Id], "remoteObserved"));
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain("Request success", Evidence(fixture.Current("change-push")), StringComparison.Ordinal);
    }

    [Fact]
    public void ATransportThatRefusedToStartCannotAuthorizeStatusOnAnAlreadyPresentHead()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Adapter.RemoteHead = Head;
        fixture.Adapter.BeforePush = () => throw new ProviderRefusedException("The fixture transport did not start.");

        ChangeResponse refused = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.Equal("known-failure", refused.Status);
        Assert.Equal(0, fixture.Adapter.Pushes);
        RecordWritten operation = Assert.IsType<RecordWritten>(refused.Operation);
        ChangeResponse observed = fixture.Service.ChangesObserve(new(operation.Id, fixture.Estate.OperatorId));
        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStatusEligiblePushScansPastAnUnprovenHistoricalBasis(bool recordedDispatch)
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        RecordEnvelope prior = RecordHistoricalPush(fixture, product, fromMergeBase: true, recordedDispatch);
        fixture.Adapter.RemoteHead = Head;
        fixture.Adapter.PreparedRemoteHead = Head;
        fixture.Adapter.ChooseBase = candidates => candidates.Contains(Head, StringComparer.Ordinal) ? Head : Basis;

        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product, Head = Merged });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.DoesNotContain(Head, fixture.Adapter.Recorded[0]);
        RecordWritten operation = Assert.IsType<RecordWritten>(pushed.Operation);
        RecordEnvelope result = fixture.Service.Session.Load().ById[operation.Id];
        Assert.Equal("merge-base", Field(result, "basis"));
        Assert.True(Changes.PushCoverage.Complete(fixture.Service.Session.Load(), prior, Target));
        Assert.Equal(new[] { (Destination, Merged) }, fixture.Provider.CheckedPushRequests);
    }

    [Fact]
    public void AStatusEnabledRetryKeepsItsRevisionTwoPinnedScanBasis()
    {
        using var fixture = new Fixture();
        StoreSigner signer = fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        string product = Declare(fixture);
        RecordEnvelope basis = WriteRevisionTwoPush(fixture, signer, product, Head, Basis, "merge-base");
        RecordEnvelope stopped = WriteRevisionTwoPush(fixture, signer, product, Merged, Head, basis.Id, completed: false);
        fixture.Adapter.RemoteHead = Head;
        fixture.Adapter.PreparedRemoteHead = Head;
        fixture.Adapter.ChooseBase = candidates => candidates.Contains(Head, StringComparer.Ordinal) ? Head : Basis;

        ChangeResponse retried = fixture.Service.ExerciseCheckedPush(fixture.Push with
        {
            Product = product, Head = Merged, Reconciliation = "The earlier checked push was refused without an effect.",
        });

        Assert.True(retried.Ok, retried.Message);
        Assert.All(fixture.Adapter.Recorded, candidates => Assert.Equal([Head], candidates));
        Assert.Equal(1, fixture.Adapter.Pushes);
        EstateModel model = fixture.Service.Session.Load();
        RecordEnvelope result = model.ById[Assert.IsType<RecordWritten>(retried.Operation).Id];
        Assert.Contains(stopped.Id, model.Chain(result));
        Assert.Equal(basis.Id, Field(result, "basis"));
        Assert.Equal(Head + ".." + Merged, result.Body.GetProperty("scan").GetProperty("range").GetString());
        Assert.Equal(0, fixture.Service.Validate().Errors);
    }

    [Fact]
    public void ObservingAnIncompleteHistoricalPushNeverPublishesItsStatus()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        RecordEnvelope push = RecordHistoricalPush(fixture, product, fromMergeBase: false, recordedDispatch: true);
        fixture.Adapter.RemoteHead = Head;

        ChangeResponse observed = fixture.Service.ChangesObserve(new(push.Id, fixture.Estate.OperatorId));

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal("observed-success", observed.Status);
        Assert.Empty(fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain(fixture.Service.Session.Load().Current("operation"), operation => Field(operation, "observation") == "push-status");
        Assert.Contains("signed operation chain", observed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(observed.Message, JsonSerializer.SerializeToElement(observed, ProtocolJson.Options).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("undeclared")]
    [InlineData("missing")]
    [InlineData("other-head")]
    [InlineData("check-run")]
    [InlineData("rules-drift")]
    [InlineData("rules-unavailable")]
    public void RequiredHostStatusGatesAMergeBeforeAnyHostMutation(string scenario)
    {
        using var fixture = new Fixture();
        string product = Declare(fixture, includeStatus: scenario != "undeclared");
        fixture.Provider.CheckedPushRules = scenario switch
        {
            "rules-drift" => new(true, Required, false),
            "rules-unavailable" => new(false, [CheckedPushStatus.Context], false),
            _ => new(true, [CheckedPushStatus.Context], false),
        };
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null, scenario == "missing" ? Checks(Head)
            : [.. Checks(Head), Status(scenario == "other-head" ? Basis : Head, commitStatus: scenario != "check-run")]));

        ChangeResponse refused = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.False(refused.Ok);
        Assert.Equal("known-failure", refused.Status);
        Assert.Contains(CheckedPushStatus.Context, refused.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Provider.MergedHead);
        Assert.Null(fixture.Provider.EnqueuedHead);
    }

    [Fact]
    public void AnUnmarkedHistoricalRelaxationCannotDisableHostStatus()
    {
        using var fixture = new Fixture();
        JsonObject entry = fixture.Entry("code");
        const string reason = "The test provider cannot publish commit statuses.";
        RecordEnvelope decision = fixture.Estate.Add("decision", fixture.Estate.OperatorId, $$"""
            {"title":"Relax the checked-push status","statement":"Turn off the checked-push status.","summary":"Use the checked merge gate.",
             "synthesis":"The test host lacks commit statuses.","effects":["Allow the declared relaxation."],"affects":[],
             "decidedBy":"{{fixture.Estate.OperatorId}}","decidedAt":"2026-10-13T12:00:00Z","stake":"low","notAuthorized":["publication"]}
            """);
        entry["settings"] = new JsonObject { ["hostStatus"] = "none" };
        entry["relaxations"] = new JsonArray(new JsonObject { ["setting"] = "hostStatus", ["reason"] = reason, ["decision"] = decision.Id });
        string product = fixture.Declare(fixture.Product, entry);
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(new[] { (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        Assert.DoesNotContain(reason, Evidence(fixture.Current("change-push")), StringComparison.Ordinal);
        var helpers = PlanPresence(fixture, out _);
        Assert.True(fixture.Service.ChangesObserve(new(pushed.Operation!.Id, fixture.Estate.OperatorId)).Ok);
        Assert.Equal(new[] { (Destination, Head), (Destination, Head) }, fixture.Provider.CheckedPushRequests);
        AssertPushStatusPlanned(Assert.Single(helpers), "changes observe", expected: true, operation: pushed.Operation.Id);

        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null, Checks(Head)));
        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("known-failure", merged.Status);
        Assert.Contains("declaration's requiredChecks", merged.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Provider.MergedHead);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("legacy-status")]
    [InlineData("list-status")]
    public void ACheckedProviderSuppliesTheMergePolicyWithoutSeparatePackRegistration(string declaration)
    {
        bool status = declaration != "legacy";
        using var fixture = new Fixture(required: status ? [.. Required, CheckedPushStatus.Context] : Required, checkedCompatibility: false);
        string product = declaration == "list-status" ? fixture.Declare(fixture.Product, fixture.Entry("code")) : fixture.Product;
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.Context], false);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null,
            status ? [.. Checks(Head), Status(Head)] : Checks(Head)));

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("observed-success", merged.Status);
        Assert.Equal(Head, fixture.Provider.MergedHead);
        Assert.Equal("passed", merged.CheckStatus);
        ChangeResponse recovered = fixture.Service.ChangesObserve(new(merged.Operation!.Id, fixture.Estate.OperatorId));
        Assert.Equal("passed", recovered.CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACheckedProviderPublishesStatusWithoutSeparatePackRegistration(bool listForm)
    {
        using var fixture = new Fixture(required: [.. Required, CheckedPushStatus.Context], checkedCompatibility: false);
        string product = listForm ? fixture.Declare(fixture.Product, fixture.Entry("code")) : fixture.Product;

        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal((Destination, Head), Assert.Single(fixture.Provider.CheckedPushRequests));
        RecordEnvelope observation = StatusObservation(fixture);
        RecordWritten push = Assert.IsType<RecordWritten>(pushed.Operation);
        Assert.Equal(push.Id, Field(observation, "operation"));
        Assert.Equal("observed-success", EstateModel.BodyString(observation, "status"));
    }

    [Fact]
    public void ADirectMergeChecksTheStatusOnThePullRequestAndItsOwnChecksOnTheTargetCommit()
    {
        using var fixture = new Fixture();
        string product = Declare(fixture);
        fixture.Provider.CheckedPushRules = new(true, [CheckedPushStatus.Context], false);
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null, [.. Checks(Head), Status(Head)]));

        ChangeResponse merged = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        Assert.Equal("observed-success", merged.Status);
        Assert.Equal(Merged, merged.MergeCommit);
        Assert.Equal("passed", merged.CheckStatus);
    }

    [Theory]
    [InlineData("undeclared-job")]
    [InlineData("unrequired-job")]
    [InlineData("requires-raw-status")]
    [InlineData("queue-disabled")]
    [InlineData("queue-disabled-undeclared-job")]
    [InlineData("missing")]
    [InlineData("failed")]
    [InlineData("wrong-group")]
    [InlineData("passed")]
    public void AQueueRepositoryRequiresTheJobInItsRulesAndOnTheExactLandedCommit(string scenario)
    {
        using var fixture = new Fixture();
        bool disabled = scenario.StartsWith("queue-disabled", StringComparison.Ordinal);
        string product = Declare(fixture, queued: true, declareQueueJob: !scenario.EndsWith("undeclared-job", StringComparison.Ordinal));
        fixture.Provider.Memory.QueueRequired = !disabled;
        fixture.Provider.CheckedPushRules = scenario switch
        {
            "unrequired-job" or "queue-disabled" or "queue-disabled-undeclared-job" => new(true, [CheckedPushStatus.Context], !disabled),
            "requires-raw-status" => new(true, [CheckedPushStatus.Context, CheckedPushStatus.QueueCheck], true),
            _ => new(true, [CheckedPushStatus.QueueCheck], true),
        };
        Assert.True(fixture.Service.ExerciseCheckedPush(fixture.Push with { Product = product }).Ok);
        fixture.Provider.Memory.Set(Destination, new("1", Branch, Target, Head, "open", null,
            [.. Checks(Head), Status(Head), new(CheckedPushStatus.QueueCheck, Head, "completed", disabled ? "success" : "skipped")]));

        ChangeResponse enqueued = fixture.Service.ChangesMerge(fixture.Merge with { Product = product });

        string? required = scenario switch
        {
            "undeclared-job" or "unrequired-job" => CheckedPushStatus.QueueCheck,
            "requires-raw-status" => CheckedPushStatus.Context,
            // FIX-273: where the host has been read, only the way for that host is named, with or without the declared job.
            "queue-disabled" or "queue-disabled-undeclared-job" => "The declaration requires a merge queue with the checked-push job, but the target rules do not require a queue. "
                + "Require the queue on the host, which also helps an action that has begun. For a later action you can instead take mergeQueue and queueChecks out of the declaration.",
            _ => null,
        };
        if (required is not null)
        {
            Assert.Equal("known-failure", enqueued.Status);
            Assert.Contains(required, enqueued.Message, StringComparison.Ordinal);
            Assert.Null(fixture.Provider.EnqueuedHead);
            Assert.Null(fixture.Provider.MergedHead);
            return;
        }
        Assert.Equal("queued", enqueued.CheckStatus);
        Assert.Equal(Head, fixture.Provider.EnqueuedHead);
        fixture.Provider.Memory.SettleQueue(Destination, "1", "merged");
        fixture.Provider.Memory.SetQueuedTarget(Destination, new(Target, Merged, scenario == "missing" ? Checks(Merged)
            : [.. Checks(Merged), new(CheckedPushStatus.QueueCheck, scenario == "wrong-group" ? Head : Merged, "completed",
                scenario == "failed" ? "failure" : "success")]));

        ChangeResponse landed = fixture.Service.ChangesObserve(new(enqueued.Operation!.Id, fixture.Estate.OperatorId));

        Assert.Equal("observed-success", landed.Status);
        Assert.Equal(scenario switch { "missing" => "pending", "wrong-group" => "uncertain", _ => scenario }, landed.CheckStatus);
    }

    private static ChangeCheck Status(string head, bool commitStatus = true) =>
        new(CheckedPushStatus.Context, head, "completed", "success") { IsCommitStatus = commitStatus };

    private static string Declare(Fixture fixture, bool includeStatus = true, bool queued = false, bool declareQueueJob = true,
        IRecordSigner? signer = null)
    {
        JsonObject entry = fixture.Entry("code");
        if (includeStatus) entry["requiredChecks"]!.AsArray().Add(CheckedPushStatus.Context);
        if (queued) entry["mergeQueue"] = "required";
        if (queued && declareQueueJob) entry["queueChecks"] = new JsonArray(CheckedPushStatus.QueueCheck);
        return fixture.Declare(fixture.Product, signer, entry);
    }

    internal static string DeclareHostStatusRelaxation(Fixture fixture, string predecessor, IRecordSigner signer,
        out string decision, JsonObject? entry = null)
    {
        decision = RecordHostStatusDecision(fixture, signer);
        return DeclareHostStatusRelaxation(fixture, predecessor, signer, decision, entry);
    }

    internal static string RecordHostStatusDecision(Fixture fixture, IRecordSigner signer) =>
        fixture.Estate.Add("decision", fixture.Estate.OperatorId, $$"""
            {"title":"Relax the checked-push status","statement":"Approve this repository's host-status relaxation.",
             "summary":"Use the checked merge gate.","synthesis":"This test host lacks commit status.",
             "effects":["Allow the named relaxation."],"affects":[],
             "decidedBy":"{{fixture.Estate.OperatorId}}","decidedAt":"{{RecordParser.FormatTimestamp(fixture.Estate.Clock)}}",
             "stake":"low","notAuthorized":["publication"]}
            """, signer: signer).Id;

    internal static string DeclareHostStatusRelaxation(Fixture fixture, string predecessor, IRecordSigner signer,
        string decision, JsonObject? entry = null)
    {
        entry ??= fixture.Entry("code");
        entry["settings"] ??= new JsonObject();
        entry["settings"]!["hostStatus"] = "none";
        entry["settings"]!["requiresReader"] = true;
        entry["relaxations"] ??= new JsonArray();
        entry["relaxations"]!.AsArray().Add(new JsonObject
        {
            ["setting"] = "hostStatus", ["reason"] = HostStatusReason, ["decision"] = decision,
        });
        return fixture.Declare(predecessor, signer, entry);
    }

    private static List<PresenceHelperStandIn> PlanPresence(Fixture fixture, out IRecordSigner signer)
    {
        WriteOutcome created = fixture.Service.DeviceCreate(new(fixture.Estate.OperatorId, "Operator device", "file"));
        Assert.True(created.Ok, created.Problem?.Message);
        string device = created.Written!.Id;
        WriteOutcome admitted = fixture.Service.DeviceAdmit(new(device, fixture.Estate.OperatorId, "Admit the operator's own device."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        signer = new StoreSigner(new FileKeyStore(VericairnHome.Path()), device);
        fixture.Estate.SetClock(DateTimeOffset.UtcNow);
        fixture.Service.KeyStores = [new RecordingCustody(VericairnHome.Path())];
        fixture.Service.PresenceRequired = id => id == device;
        var helpers = new List<PresenceHelperStandIn>();
        fixture.Service.HostsEmbedded = true;
        fixture.Service.PresenceHost = StandInSessions.Host(helpers);
        return helpers;
    }

    private static void AssertPushStatusPlanned(PresenceHelperStandIn helper, string action, bool expected, string? operation = null)
    {
        PresenceSessionRules plan = PresenceSessionRules.ReadTerms(Assert.Single(helper.Terms));
        Assert.Equal(action, plan.Action);
        Assert.Contains(plan.Entries, entry => entry.Observation == "push-head" && entry.ObservesReference == operation);
        if (expected)
        {
            var statusTerms = plan.Entries.Where(entry => entry.Observation == "push-status");
            var operationReferences = statusTerms.Where(entry => entry.ObservesReference is not null);
            if (operation is null) Assert.Empty(operationReferences);
            else
            {
                var reference = Assert.Single(operationReferences);
                Assert.Equal(operation, reference.ObservesReference);
            }

            var inSession = Assert.Single(statusTerms, entry => entry.Observes is not null);
            var outcome = Assert.Single(plan.Entries, entry => entry.Type == "operation" && entry.Action == "change-push");
            Assert.Equal(outcome.Index, inSession.Observes);
        }
        else Assert.DoesNotContain(plan.Entries, entry => entry.Observation == "push-status");
    }

    internal static void AssertHostStatusEvidence(RecordEnvelope operation, string? decision)
    {
        string?[] summaries = operation.Body.GetProperty("evidence").EnumerateArray()
            .Select(row => row.GetProperty("summary").GetString()).ToArray();
        if (decision is null)
        {
            Assert.DoesNotContain(summaries, summary => summary?.Contains("hostStatus", StringComparison.Ordinal) == true);
            return;
        }
        Assert.Contains(summaries, summary => summary?.Contains("hostStatus", StringComparison.Ordinal) == true
            && summary.Contains(decision, StringComparison.Ordinal));
        Assert.Contains(HostStatusReason, summaries);
    }

    private static string? Field(RecordEnvelope operation, string key) =>
        operation.Body.GetProperty("target").TryGetProperty(key, out JsonElement field) ? field.GetString() : null;

    private static string Evidence(RecordEnvelope operation) => operation.Body.GetProperty("evidence").GetRawText();

    private static RecordEnvelope StatusObservation(Fixture fixture) => fixture.Service.Session.Load().Current("operation")
        .Where(operation => Field(operation, "observation") == "push-status").OrderBy(operation => operation.Id, StringComparer.Ordinal).Last();

    // Revision 2 signed these operation and observation revisions without writing a handoff receipt.
    private static RecordEnvelope WriteRevisionTwoPush(Fixture fixture, StoreSigner signer, string productId, string head, string scanBase,
        string basis, bool completed = true)
    {
        EstateModel model = fixture.Estate.Load();
        RecordEnvelope product = model.ById[productId];
        ProductChangeDeclaration entry = Assert.Single(ProductChanges.Read(product.Body)!);
        RecordEnvelope repository = model.ById[entry.Repository];
        string identity = $"{entry.Provider}:{repository.Id}:change-push:{Branch}:{head}:{entry.Hash[7..]}";
        var pins = new JsonObject
        {
            ["product"] = product.Id, ["productHash"] = product.ComputedHash, ["repository"] = repository.Id,
            ["repositoryHash"] = repository.ComputedHash, ["destination"] = Destination, ["target"] = Target, ["head"] = head,
            ["declaration"] = entry.Key, ["declarationHash"] = entry.Hash,
        };
        var push = new JsonObject
        {
            ["provider"] = entry.Provider, ["action"] = "change-push", ["identity"] = identity,
            ["intent"] = "change-push at the pinned head, with the declared repository and checks.", ["status"] = "not-started",
            ["target"] = pins.DeepClone(), ["requiredChecks"] = JsonSerializer.SerializeToNode(entry.RequiredChecks), ["evidence"] = new JsonArray(),
            ["exposure"] = new JsonObject
            {
                ["verdict"] = "pass",
                ["facts"] = new JsonArray(new JsonObject
                {
                    ["kind"] = "sends", ["name"] = "outward effect", ["source"] = "change-push", ["state"] = "present",
                }),
            },
        };
        push["target"]!["branch"] = Branch;
        RecordEnvelope intent = Write(push, product.Reference);
        push["status"] = "dispatched";
        push["dispatchedAt"] = Timestamp();
        push["target"]!["base"] = scanBase;
        push["target"]!["basis"] = basis;
        push["target"]!["remoteHead"] = basis == "merge-base" ? string.Empty : scanBase;
        push["target"]!["targetHead"] = Basis;
        push["scan"] = new JsonObject
        {
            ["tool"] = "scanner", ["version"] = "1.2.3", ["range"] = scanBase + ".." + head, ["verdict"] = "passed", ["findingCount"] = 0,
        };
        RecordEnvelope dispatch = Write(push, product.Reference, intent);
        if (!completed)
        {
            push["status"] = "known-failure";
            push["observed"] = Observation("The remote branch moved.");
            return Write(push, product.Reference, dispatch);
        }

        var observation = new JsonObject
        {
            ["provider"] = entry.Provider, ["action"] = "change-observe", ["identity"] = identity + ":observe:" + Ulid.NewUlid().Value,
            ["intent"] = "change-observe at the pinned head, with the declared repository and checks.", ["status"] = "not-started",
            ["target"] = pins, ["requiredChecks"] = JsonSerializer.SerializeToNode(entry.RequiredChecks), ["evidence"] = new JsonArray(),
        };
        pins["operation"] = dispatch.Id;
        pins["observation"] = "push-head";
        var subject = new RecordReference("operation", dispatch.Id, null);
        RecordEnvelope observationIntent = Write(observation, subject);
        observation["status"] = "dispatched";
        observation["dispatchedAt"] = Timestamp();
        RecordEnvelope observationDispatch = Write(observation, subject, observationIntent);
        pins["remoteObserved"] = head;
        pins["state"] = "present";
        observation["status"] = "observed-success";
        observation["observed"] = Observation("The host observation was recorded; missing facts and incomplete inventories remain uncertain.");
        Write(observation, subject, observationDispatch);

        push["status"] = "observed-success";
        push["evidence"]!.AsArray().Add(new JsonObject { ["summary"] = "Request success for vericairn/checked-push on this push's exact head." });
        push["observed"] = Observation("The scanned commit was observed at the remote branch.");
        RecordEnvelope result = Write(push, product.Reference, dispatch);
        Assert.NotEmpty(result.Signatures);
        Assert.False(new EffectDispatchJournal(fixture.Service.Session).HasHandoff(dispatch));
        return result;

        string Timestamp() => RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
        JsonObject Observation(string summary) => new() { ["summary"] = summary, ["at"] = Timestamp() };
        RecordEnvelope Write(JsonObject body, RecordReference subject, RecordEnvelope? previous = null) =>
            fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), subject, supersedes: previous?.Id, signer: signer);
    }

    private static RecordEnvelope RecordHistoricalPush(Fixture fixture, string productId, bool fromMergeBase, bool recordedDispatch)
    {
        EstateModel model = fixture.Estate.Load();
        RecordEnvelope product = model.ById[productId];
        ProductChangeDeclaration entry = Assert.Single(ProductChanges.Read(product.Body)!);
        RecordEnvelope repository = model.ById[entry.Repository];
        string scanBase = fromMergeBase ? Basis : Head;
        var body = new JsonObject
        {
            ["provider"] = entry.Provider, ["action"] = "change-push",
            ["identity"] = $"{entry.Provider}:{repository.Id}:change-push:{Branch}:{Head}:{entry.Hash[7..]}",
            ["intent"] = "A historical checked push.", ["status"] = "not-started",
            ["target"] = new JsonObject
            {
                ["product"] = product.Id, ["productHash"] = product.ComputedHash, ["repository"] = repository.Id,
                ["repositoryHash"] = repository.ComputedHash, ["destination"] = Destination, ["target"] = Target,
                ["head"] = Head, ["branch"] = Branch, ["base"] = scanBase, ["remoteHead"] = fromMergeBase ? string.Empty : Head, ["targetHead"] = Basis,
                ["declaration"] = entry.Key, ["declarationHash"] = entry.Hash,
            },
            ["requiredChecks"] = JsonSerializer.SerializeToNode(entry.RequiredChecks), ["evidence"] = new JsonArray(),
        };
        RecordEnvelope intent = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), product.Reference);
        body["status"] = recordedDispatch ? "dispatched" : "uncertain";
        body["dispatchedAt"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1));
        body["scan"] = new JsonObject { ["tool"] = "scanner", ["version"] = "1.2.3", ["range"] = scanBase + ".." + Head, ["verdict"] = "passed", ["findingCount"] = 0 };
        RecordEnvelope attempt = fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), product.Reference, supersedes: intent.Id);
        body["status"] = "observed-success";
        body["observed"] = new JsonObject { ["summary"] = "The remote held the head.", ["at"] = RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(1)) };
        return fixture.Estate.Add("operation", fixture.Estate.OperatorId, body.ToJsonString(), product.Reference, supersedes: attempt.Id);
    }
}
