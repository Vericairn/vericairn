// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class LocalPushTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "vericairn-push-test-" + Guid.NewGuid().ToString("N"));
    private readonly string repository;
    private readonly string remote;
    private readonly string configuration;
    private readonly string hooks;

    public LocalPushTests()
    {
        repository = Path.Combine(directory, "work");
        remote = Path.Combine(directory, "remote.git");
        configuration = Path.Combine(directory, "gitconfig");
        hooks = Path.Combine(directory, "hooks");
        Directory.CreateDirectory(repository);
        RepositoryProgramProbe.MakePrivateCheckout(repository);
        Directory.CreateDirectory(hooks);
        File.WriteAllText(configuration, string.Empty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALocalBareRepositoryReceivesOnlyTheExactScannedHead(bool existingBranch)
    {
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--", repository, remote);
        if (existingBranch) Git(remote, "update-ref", "refs/heads/work/change", basis);
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "addition.txt"), "Checked addition.\n");
        Git(repository, "add", "addition.txt");
        Git(repository, "commit", "-m", "Add checked content");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        Assert.Equal(basis + ".." + head, plan.Range);
        Assert.Equal(existingBranch ? basis : null, plan.RemoteHead);
        adapter.Push(repository, remote, plan, new("test-scanner", "1.0.0", plan.Range, "passed", 0));
        Assert.Equal(head, adapter.Observe(repository, remote, "work/change"));
        Assert.Equal(basis, adapter.Observe(repository, remote, "main"));
        Assert.Empty(Git(remote, "tag", "--list"));
    }

    [Theory]
    [InlineData("ref")]
    [InlineData("receiver")]
    [InlineData("unavailable-receiver")]
    public void AFinalRefOrReceiverChangeKeepsSpecificReadOnlyGuidance(string changed)
    {
        (string worktree, string basis, string head) = StartWorktree();
        int handoffs = 0;
        int changes = 0;
        var adapter = new GitPushAdapter(info =>
        {
            if (info.ArgumentList.Contains("push")) handoffs++;
            ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
            if (info.ArgumentList.Contains("--patch") && changes++ == 0)
            {
                if (changed == "ref") Git(remote, "update-ref", "refs/heads/work/change", basis);
                else
                {
                    string config = Path.Combine(remote, "config");
                    string replacement = Path.Combine(remote, "new-config");
                    if (changed == "receiver")
                    {
                        File.Copy(config, replacement);
                        File.Move(replacement, config, overwrite: true);
                    }
                    else File.Move(config, replacement);
                }
            }
            return result;
        });
        using var fixture = new ChangesFlowTests.Fixture(clone: repository, renderAndHold: true,
            pushReview: (adapter, adapter.InspectOutgoing));
        fixture.Provider.Remote = remote;
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];

        ChangeResponse stopped = fixture.Service.ChangesPush(fixture.Push with { Head = head, Worktree = worktree });

        Assert.Equal(0, handoffs);
        Assert.Equal(1, changes);
        AssertPreparationGuidance(fixture, stopped, "receiving repository or its observed refs changed", "Re-observe the changed material");
        if (changed == "unavailable-receiver") File.Move(Path.Combine(remote, "new-config"), Path.Combine(remote, "config"));
        Assert.Equal(changed == "ref" ? basis : null, adapter.Observe(repository, remote, "work/change"));
        Assert.Equal(basis, adapter.Observe(repository, remote, "main"));
    }

    [Fact]
    public void InterruptedPreparationUsesTheExactLinkedCheckoutOrOffersCheckoutGuidance()
    {
        (string worktree, string basis, string head) = StartWorktree();
        var adapter = Adapter();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository, renderAndHold: true, pushReview: (adapter, adapter.InspectOutgoing));
        SoftwareEffectReviews.Register(fixture.Service.Providers, adapter.InspectOutgoing, adapter.ResolveReviewCheckout);
        fixture.Provider.Remote = remote;
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        ChangesPushRequest push = fixture.Push with { Head = head, Worktree = worktree };
        RecordWritten stopped = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation);
        var held = fixture.Service.Session.Load().ById[stopped.Id];
        Assert.True(EffectReviewPolicy.RequiresLocalSource(held));
        Assert.DoesNotContain(worktree, held.Body.GetRawText(), StringComparison.Ordinal);
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Supersedes == stopped.Id))
                throw new IOException("The original invalidation was interrupted.");
        };
        try { Assert.False(fixture.Service.ChangesPush(push).Ok); }
        finally { fixture.Service.BeforeValidatingRecords = null; }

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        runtime.KeyStores = fixture.Service.KeyStores;
        using var local = runtime.ForLocalSocketRequest();
        string by = push.By;
        var recover = new ChangesPushRequest("", "", "", by) { Recover = stopped.Id };
        Git(repository, "worktree", "remove", worktree);
        OperatorHeldItem unavailable = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Null(unavailable.RecoveryCommand);
        Assert.Contains("registered linked checkout", unavailable.Reason, StringComparison.Ordinal);
        Assert.Contains("registered linked checkout", runtime.ChangesPush(recover).Message, StringComparison.Ordinal);

        Git(repository, "worktree", "add", "--", worktree, "work/change");
        OperatorHeldItem ready = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal($"vericairn changes push --recover {stopped.Id} --by {by}", ready.RecoveryCommand);
        RecordWritten replacement = Assert.IsType<RecordWritten>(runtime.ChangesPush(recover).Operation);
        Assert.NotEqual(stopped.Id, replacement.Id);
        Assert.Null(EffectReviewPolicy.PreparationRefusal(runtime.Session.Load().ById[replacement.Id]));
        Assert.Null(adapter.Observe(repository, remote, "work/change"));
        Assert.Equal(basis, adapter.Observe(repository, remote, "main"));
    }

    [Theory]
    [InlineData("moved-head")]
    [InlineData("other-branch")]
    public void InterruptedPreparationFromTheRegisteredCloneVerifiesItsRecordedBranchAndHead(string moved)
    {
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Initial content");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "addition.txt"), "Checked addition.\n");
        Git(repository, "add", "addition.txt");
        Git(repository, "commit", "-m", "Add checked content");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository, renderAndHold: true, pushReview: (adapter, adapter.InspectOutgoing));
        SoftwareEffectReviews.Register(fixture.Service.Providers, adapter.InspectOutgoing, adapter.ResolveReviewCheckout);
        fixture.Provider.Remote = remote;
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        ChangesPushRequest push = fixture.Push with { Head = head };
        RecordWritten stopped = Assert.IsType<RecordWritten>(fixture.Service.ChangesPush(push).Operation);
        var held = fixture.Service.Session.Load().ById[stopped.Id];
        Assert.False(EffectReviewPolicy.RequiresLocalSource(held));
        Assert.Null(EffectReviewPolicy.PreparationRefusal(held));
        fixture.Service.BeforeValidatingRecords = records =>
        {
            if (records.Any(record => record.Envelope.Supersedes == stopped.Id))
                throw new IOException("The original invalidation was interrupted.");
        };
        try { Assert.False(fixture.Service.ChangesPush(push).Ok); }
        finally { fixture.Service.BeforeValidatingRecords = null; }

        using var runtime = EstateService.Open(fixture.Service.Root);
        runtime.Providers = fixture.Service.Providers;
        runtime.KeyStores = fixture.Service.KeyStores;
        using var local = runtime.ForLocalSocketRequest();
        string by = push.By;
        var recover = new ChangesPushRequest("", "", "", by) { Recover = stopped.Id };
        if (moved == "moved-head")
        {
            File.WriteAllText(Path.Combine(repository, "later.txt"), "Later content.\n");
            Git(repository, "add", "later.txt");
            Git(repository, "commit", "-m", "Move the branch past the recorded head");
        }
        else Git(repository, "checkout", "main");

        // Preparation from the registered clone requires the recorded branch at the recorded head, so recovery checks the same.
        OperatorHeldItem unavailable = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Null(unavailable.RecoveryCommand);
        Assert.Contains("recorded branch at the recorded head", unavailable.Reason, StringComparison.Ordinal);
        ChangeResponse refused = runtime.ChangesPush(recover);
        Assert.False(refused.Ok);
        Assert.Contains("recorded branch at the recorded head", refused.Message, StringComparison.Ordinal);
        Assert.Equal(stopped.Id, runtime.Session.Load().Latest(held).Id);

        if (moved == "moved-head") Git(repository, "reset", "--hard", head);
        else Git(repository, "checkout", "work/change");
        OperatorHeldItem ready = Assert.Single(runtime.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal($"vericairn changes push --recover {stopped.Id} --by {by}", ready.RecoveryCommand);
        RecordWritten replacement = Assert.IsType<RecordWritten>(runtime.ChangesPush(recover).Operation);
        Assert.NotEqual(stopped.Id, replacement.Id);
        Assert.Null(EffectReviewPolicy.PreparationRefusal(runtime.Session.Load().ById[replacement.Id]));
        Assert.Null(adapter.Observe(repository, remote, "work/change"));
        Assert.Equal(basis, adapter.Observe(repository, remote, "main"));
    }

    [Fact]
    public void AnEndpointFailureKeepsTheDeterminedLinkedCheckoutRequirement()
    {
        (string worktree, _, string head) = StartWorktree();
        var adapter = Adapter();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository, renderAndHold: true, pushReview: (adapter, adapter.InspectOutgoing));
        SoftwareEffectReviews.Register(fixture.Service.Providers, adapter.InspectOutgoing, adapter.ResolveReviewCheckout);
        fixture.Provider.Remote = remote;
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        fixture.Provider.BeforeEndpoint = () => throw new IOException("The receiving repository could not be resolved.");

        RecordWritten stopped = Assert.IsType<RecordWritten>(
            fixture.Service.ChangesPush(fixture.Push with { Head = head, Worktree = worktree }).Operation);

        var held = fixture.Service.Session.Load().ById[stopped.Id];
        Assert.Contains("could not resolve the declared receiving repository", EffectReviewPolicy.PreparationRefusal(held), StringComparison.Ordinal);
        Assert.True(EffectReviewPolicy.RequiresLocalSource(held));
        Assert.DoesNotContain(worktree, held.Body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARegisteredRepositoryWithoutACloneTellsTheOperatorHowToPrepareTheHold()
    {
        using var fixture = new ChangesFlowTests.Fixture(renderAndHold: true);
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        File.Delete(EstateLocations.ClonesPath(fixture.Estate.Estate.Id));

        ChangeResponse stopped = fixture.Service.ChangesPush(fixture.Push);

        AssertPreparationGuidance(fixture, stopped, "No local clone is registered", "Register the clone");
        Assert.Equal(0, fixture.Adapter.Inspections);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    private static void AssertPreparationGuidance(ChangesFlowTests.Fixture fixture, ChangeResponse stopped, string reason, string guidance)
    {
        RecordWritten written = Assert.IsType<RecordWritten>(stopped.Operation);
        var model = fixture.Service.Session.Load();
        var operation = model.ById[written.Id];
        Assert.Contains(reason, EffectReviewPolicy.PreparationRefusal(operation), StringComparison.Ordinal);
        Assert.Contains(guidance, stopped.Message, StringComparison.Ordinal);
        Assert.Single(model.Current("operator-request"), item => item.Subject == operation.Reference);
        ExposureStopRow status = Assert.Single(fixture.Service.Runs().ExposureStops!, item => item.Operation.Id == operation.Id);
        Assert.Contains(guidance, status.Reason, StringComparison.Ordinal);
        Assert.Equal("preparation-unavailable", status.Availability);
    }

    [Theory]
    [InlineData("records/batch", false)]
    [InlineData("work/change", true)]
    public void ThePushReviewShowsTheOrderedPayloadBeyondBothObservedRefs(string branch, bool existingBranch)
    {
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "base.txt"), "Already held by the target.\n");
        File.WriteAllText(Path.Combine(repository, ".gitattributes"), "*.bin diff\n*.txt -diff\n");
        Git(repository, "add", "base.txt", ".gitattributes");
        Git(repository, "commit", "-m", "Target history");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "-b", branch);
        File.WriteAllText(Path.Combine(repository, "prior.txt"), "Prior topic material.\n");
        Git(repository, "add", "prior.txt");
        Git(repository, "commit", "-m", "Prior topic commit");
        string topic = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        if (!existingBranch) Git(remote, "update-ref", "-d", "refs/heads/" + branch);

        File.WriteAllText(Path.Combine(repository, "outgoing.txt"), "Exact outgoing material.\n");
        File.WriteAllBytes(Path.Combine(repository, "outgoing.bin"), Enumerable.Range(0, 256).Select(value => (byte)value).ToArray());
        Git(repository, "add", "outgoing.txt", "outgoing.bin");
        Git(repository, "commit", "-m", "Payload commit");
        string outgoing = Git(repository, "rev-parse", "HEAD");
        Git(repository, "rm", "outgoing.txt");
        Git(repository, "commit", "-m", "Remove the outgoing text");
        string head = Git(repository, "rev-parse", "HEAD");
        // A clone-local attribute cannot hide the exact binary payload by changing the diff's representation.
        string info = Directory.CreateDirectory(Path.Combine(repository, ".git", "info")).FullName;
        File.WriteAllText(Path.Combine(info, "attributes"), "*.bin diff\n*.txt -diff\n");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, branch, "main", head);

        string? rendered = adapter.RenderOutgoing(repository, plan);

        Assert.NotNull(rendered);
        Assert.Equal(basis + ".." + head, plan.Range);
        Assert.DoesNotContain("commit " + basis, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Already held by the target.", rendered, StringComparison.Ordinal);
        Assert.Equal(!existingBranch, rendered.Contains("commit " + topic, StringComparison.Ordinal));
        Assert.Equal(!existingBranch, rendered.Contains("Prior topic material.", StringComparison.Ordinal));
        Assert.Contains("commit " + outgoing, rendered, StringComparison.Ordinal);
        Assert.Contains("commit " + head, rendered, StringComparison.Ordinal);
        Assert.True(rendered.IndexOf("commit " + outgoing, StringComparison.Ordinal) < rendered.IndexOf("commit " + head, StringComparison.Ordinal));
        Assert.Contains("Payload commit", rendered, StringComparison.Ordinal);
        Assert.Contains("+Exact outgoing material.", rendered, StringComparison.Ordinal);
        Assert.Contains("-Exact outgoing material.", rendered, StringComparison.Ordinal);
        Assert.Contains("GIT binary patch", rendered, StringComparison.Ordinal);
        Assert.Equal(existingBranch ? topic : null, adapter.Observe(repository, remote, branch));
        Assert.Equal(rendered, adapter.RenderOutgoing(repository, plan));
    }

    [Theory]
    [InlineData("records/reviewed-batch", true)]
    [InlineData("work/reviewed-topic", false)]
    public async Task AStandaloneStopRendersTheExactPayloadWithoutPublishingToTheScratchRemote(string branch, bool estateRecord)
    {
        var adapter = Adapter();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository, renderAndHold: true,
            pushReview: (adapter, adapter.InspectOutgoing));
        var grant = fixture.Grant();
        fixture.Provider.Remote = remote;
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Checked target");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "-b", branch);
        string path = estateRecord ? grant.ExpectedPath : "topic.txt";
        string changed = Path.Combine(repository, path);
        Directory.CreateDirectory(Path.GetDirectoryName(changed)!);
        if (estateRecord)
            File.Copy(Path.Combine(fixture.Estate.Root, path), changed);
        else
            File.WriteAllText(changed, "Exact reviewed product material.\n");
        Git(repository, "add", "--", path);
        Git(repository, "commit", "-m", "Carry the exact reviewed material");
        string head = Git(repository, "rev-parse", "HEAD");

        ChangeResponse stopped = fixture.Service.ChangesPush(fixture.Push with { Branch = branch, Head = head, By = fixture.Estate.BuilderId });
        Assert.Equal("operation.exposure-unknown", stopped.Problem?.Code);
        Assert.Null(adapter.Observe(repository, remote, branch));
        var request = Assert.Single(fixture.Service.Session.Load().Current("operator-request"), item => item.Subject?.Id == stopped.Operation!.Id);
        using var signer = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        using (fixture.Service.ForLocalSocketRequest())
        using (fixture.Service.ForDeviceRequest(signer.Device, signer.PublicKey))
        {
            OperatorActListResponse response = await fixture.Service.OperatorHeldReviewAsync(fixture.Estate.OperatorId, request.Id,
                TestContext.Current.CancellationToken);
            JsonElement rendering = Assert.IsType<OperatorHeldReview>(response.ExactReview).Rendering;
            Assert.Contains(stopped.Operation!.Hash, rendering.GetRawText(), StringComparison.Ordinal);
            JsonElement file = Assert.Single(rendering.GetProperty("files").EnumerateArray());
            Assert.Equal("Outgoing commit range and payload", file.GetProperty("name").GetString());
            string text = file.GetProperty("text").GetString()!;
            Assert.Contains("Receiving repository: " + WorkspacePaths.Canonical(remote), text, StringComparison.Ordinal);
            Assert.Contains("commit " + head, text, StringComparison.Ordinal);
            Assert.Contains(estateRecord ? grant.ComputedHash : "+Exact reviewed product material.", text, StringComparison.Ordinal);
        }

        fixture.Service.RenderedCutReview = (_, _) => throw new InvalidOperationException("A held standalone push reached the approval signer.");
        Assert.False(fixture.Service.OperatorRequestDone(request.Id, new(fixture.Estate.OperatorId, Expected: request.ComputedHash)).Ok);
        Assert.False(fixture.Service.ChangesObserve(new(stopped.Operation!.Id, fixture.Estate.OperatorId) { Resume = true }).Ok);
        Assert.Null(adapter.Observe(repository, remote, branch));
        Assert.Equal(basis, adapter.Observe(repository, remote, "main"));
    }

    [Fact]
    public void AThrowingInspectionRecordsAnUnavailableHoldWithABoundedReason()
    {
        using var fixture = new ChangesFlowTests.Fixture(renderAndHold: true);
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        const string privateDetail = "Adapter-only diagnostic that must stay local.";
        int inspections = 0;
        fixture.Adapter.BeforeInspect = () =>
        {
            inspections++;
            throw new InvalidOperationException(privateDetail + new string('x', 600));
        };

        ChangeResponse stopped = fixture.Service.ChangesPush(fixture.Push);

        Assert.StartsWith("operation.exposure", stopped.Problem?.Code, StringComparison.Ordinal);
        RecordWritten written = Assert.IsType<RecordWritten>(stopped.Operation);
        fixture.Reopen();
        var model = fixture.Service.Session.Load();
        var operation = model.ById[written.Id];
        Assert.Equal(written.Hash, operation.ComputedHash);
        Assert.Contains("could not inspect the exact outgoing material", EffectReviewPolicy.PreparationRefusal(operation), StringComparison.Ordinal);
        Assert.DoesNotContain(privateDetail, operation.Body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(privateDetail, stopped.Message, StringComparison.Ordinal);
        Assert.False(operation.Body.GetProperty("target").TryGetProperty("pushPayloadHash", out _));
        Assert.Single(model.Current("operator-request"), item => item.Subject == operation.Reference);
        ExposureStopRow status = Assert.Single(fixture.Service.Runs().ExposureStops!, item => item.Operation.Id == written.Id);
        Assert.Contains("Check the adapter and registered checkout", status.Reason, StringComparison.Ordinal);
        Assert.Equal("preparation-unavailable", status.Availability);
        Assert.Equal(1, inspections);
        Assert.Equal(0, fixture.Adapter.Preparations);
        Assert.Equal(0, fixture.Adapter.Pushes);
    }

    [Theory]
    [InlineData("shallow", "The clone is shallow", "Fetch complete history")]
    [InlineData("checkout-moved", "The local branch or checked-out head moved", "Check the intended branch and head")]
    [InlineData("worktree-moved", "The worktree is not a checkout", "Select the registered worktree")]
    [InlineData("topic-diverged", "The remote branch is not a known ancestor", "Fetch and reconcile the remote topic")]
    public void ReadOnlyInspectionKeepsItsSpecificReasonAndRecoveryGuidance(string failure, string reason, string guidance)
    {
        var adapter = Adapter();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository, renderAndHold: true,
            pushReview: (adapter, adapter.InspectOutgoing));
        fixture.Provider.Remote = remote;
        fixture.Estate.AdmitFileSigner();
        fixture.Service.KeyStores = [new FileKeyStore(fixture.Service.Session.Home)];
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Checked target");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "-b", "receiver-topic");
        Git(repository, "commit", "--allow-empty", "-m", "A divergent receiver topic");
        string receiverTopic = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "main");
        Git(repository, "checkout", "-b", fixture.Push.Branch);
        Git(repository, "commit", "--allow-empty", "-m", "Outgoing work");
        var push = fixture.Push with { Head = Git(repository, "rev-parse", "HEAD") };
        if (failure == "shallow") File.WriteAllText(Path.Combine(repository, ".git", "shallow"), basis + "\n");
        if (failure is "checkout-moved" or "worktree-moved") Git(repository, "checkout", "main");
        if (failure == "worktree-moved")
        {
            string worktree = Path.Combine(directory, "linked checkout");
            Git(repository, "worktree", "add", worktree, push.Branch);
            Git(worktree, "checkout", "--detach", push.Head);
            push = push with { Worktree = worktree };
        }
        if (failure == "topic-diverged") Git(remote, "update-ref", "refs/heads/" + push.Branch, receiverTopic);
        string checkout = Git(repository, "rev-parse", "HEAD");
        string refs = Git(remote, "for-each-ref", "--format=%(refname) %(objectname)");

        ChangeResponse stopped = fixture.Service.ChangesPush(push);

        RecordWritten written = Assert.IsType<RecordWritten>(stopped.Operation);
        var operation = fixture.Service.Session.Load().ById[written.Id];
        Assert.Contains(reason, EffectReviewPolicy.PreparationRefusal(operation), StringComparison.Ordinal);
        Assert.Contains(guidance, stopped.Message, StringComparison.Ordinal);
        ExposureStopRow status = Assert.Single(fixture.Service.Runs().ExposureStops!, item => item.Operation.Id == operation.Id);
        Assert.Contains(reason, status.Reason, StringComparison.Ordinal);
        Assert.Contains(guidance, status.Reason, StringComparison.Ordinal);
        Assert.Equal("preparation-unavailable", status.Availability);
        Assert.Equal(checkout, Git(repository, "rev-parse", "HEAD"));
        Assert.Equal(refs, Git(remote, "for-each-ref", "--format=%(refname) %(objectname)"));
    }

    [Fact]
    public void MissingObservedTargetShowsARecoveryStepAndCanBeRenderedAfterRecovery()
    {
        var adapter = Adapter();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository, renderAndHold: true,
            pushReview: (adapter, adapter.InspectOutgoing));
        fixture.Provider.Remote = remote;
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Checked target");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(remote, "update-ref", "-d", "refs/heads/main");
        Git(repository, "checkout", "-b", fixture.Push.Branch);
        Git(repository, "commit", "--allow-empty", "-m", "Outgoing work");
        var push = fixture.Push with { Head = Git(repository, "rev-parse", "HEAD") };

        ChangeResponse failed = fixture.Service.ChangesPush(push);
        var first = Assert.IsType<RecordWritten>(failed.Operation);
        OperatorHeldItem item = Assert.Single(fixture.Service.OperatorActItems(push.By, heldCommands: true).Held);
        Assert.Contains("Restore the declared target", item.Reason, StringComparison.Ordinal);
        Assert.Null(adapter.Observe(repository, remote, push.Branch));

        Git(remote, "update-ref", "refs/heads/main", basis);
        ChangeResponse recovered = fixture.Service.ChangesPush(push);
        var next = Assert.IsType<RecordWritten>(recovered.Operation);
        Assert.NotEqual(first.Id, next.Id);
        var operation = fixture.Service.Session.Load().ById[next.Id];
        Assert.Equal(basis, operation.Body.GetProperty("target").GetProperty("targetHead").GetString());
        Assert.True(operation.Body.GetProperty("target").TryGetProperty("pushPayloadHash", out _));
        Assert.Null(adapter.Observe(repository, remote, push.Branch));
    }

    [Fact]
    public void ThePushReviewShowsAMergesOwnChangesAgainstBothObservedParents()
    {
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Common history");
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "topic.txt"), "A topic change.\n");
        Git(repository, "add", "topic.txt");
        Git(repository, "commit", "-m", "Topic already at the remote");
        string topic = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "main");
        File.WriteAllText(Path.Combine(repository, "target.txt"), "A target change.\n");
        Git(repository, "add", "target.txt");
        Git(repository, "commit", "-m", "Target already at the remote");
        string target = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "work/change");
        Git(repository, "merge", "--no-ff", "--no-commit", "main");
        File.WriteAllText(Path.Combine(repository, "merge.txt"), "Add material during the merge.\n");
        Git(repository, "add", "merge.txt");
        Git(repository, "commit", "-m", "Merge the target");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);

        string? rendered = adapter.RenderOutgoing(repository, plan);

        Assert.NotNull(rendered);
        Assert.DoesNotContain("commit " + topic, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("commit " + target, rendered, StringComparison.Ordinal);
        Assert.Contains($"commit {head} (from {topic})", rendered, StringComparison.Ordinal);
        Assert.Contains($"commit {head} (from {target})", rendered, StringComparison.Ordinal);
        Assert.Contains("+Add material during the merge.", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingOrUnrenderablePushMaterialDoesNotProduceAPreview()
    {
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Common history");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "outgoing.txt"), "A complete and readable change.\n");
        Git(repository, "add", "outgoing.txt");
        Git(repository, "commit", "-m", "Outgoing payload");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        Assert.Contains("A complete and readable change.", adapter.RenderOutgoing(repository, plan), StringComparison.Ordinal);

        Assert.Null(adapter.RenderOutgoing(repository, plan with { TargetHead = new string('f', 40) }));
        var bounded = new GitPushAdapter(info => BoundedProcess.Run(info, TestTiming.HangTimeout,
            info.ArgumentList.Contains("log") ? 64 : BoundedProcess.DefaultOutputLimit));
        Assert.Null(bounded.RenderOutgoing(repository, plan));

        File.WriteAllBytes(Path.Combine(repository, "outgoing.txt"), [0x41, 0xff, 0x42, 0x0a]);
        Git(repository, "commit", "-am", "Bytes a text preview cannot show");
        string invalidText = Git(repository, "rev-parse", "HEAD");
        Assert.Null(adapter.RenderOutgoing(repository, plan with { Head = invalidText }));
    }

    [Fact]
    public void TheGitReviewReaderRefusesMaterialOverTheUtf8CustodyLimit()
    {
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Common history");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        // The UTF-8 bytes exceed the custody budget while the fixture's process character limit still fits.
        File.WriteAllText(Path.Combine(repository, "outgoing.txt"), new string('€', EffectReviewPolicy.MaximumCustodyBytes / 3 + 1));
        Git(repository, "add", "outgoing.txt");
        Git(repository, "commit", "-m", "Add the carried material");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);

        Assert.Null(adapter.RenderOutgoing(repository, plan));
    }

    [Fact]
    public void AStaleRemoteTrackingRefOfTheTargetRefusesWithFetchFirstAndTheExactCommand()
    {
        // FIX-204 (decision 01M9GCJGEW16P1KNNQYDB22HMY): the clone's origin/main was behind the remote after a merge, and the push failed
        // with "git could not establish the exact push range or remote head". It now refuses before any range is computed, says to fetch
        // first and gives the exact command, which refreshes the remote-tracking ref; the range then starts from the remote's target head.
        string upstream = Path.Combine(directory, "upstream");
        Directory.CreateDirectory(upstream);
        Git(upstream, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(upstream, "readme.txt"), "Initial content.\n");
        Git(upstream, "add", "readme.txt");
        Git(upstream, "commit", "-m", "Initial content");
        string basis = Git(upstream, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--", upstream, remote);
        Git(directory, "clone", "--", remote, repository);
        // Another clone merges into main at the remote; this clone does not fetch it.
        File.WriteAllText(Path.Combine(upstream, "merged.txt"), "Merged elsewhere.\n");
        Git(upstream, "add", "merged.txt");
        Git(upstream, "commit", "-m", "Merged elsewhere");
        string merged = Git(upstream, "rev-parse", "HEAD");
        Git(upstream, "push", "--", remote, "main");
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "addition.txt"), "Checked addition.\n");
        Git(repository, "add", "addition.txt");
        Git(repository, "commit", "-m", "Add checked content");
        string head = Git(repository, "rev-parse", "HEAD");
        Assert.Equal(basis, Git(repository, "rev-parse", "refs/remotes/origin/main"));
        var adapter = Adapter();
        string refs = Git(repository, "for-each-ref", "--format=%(refname) %(objectname)");
        string objects = Git(repository, "count-objects", "-v");

        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => adapter.Prepare(repository, remote, "work/change", "main", head, []));

        // The refusal only reads: the clone's refs and objects are as they were, and its tracking ref still names the old head.
        Assert.Equal(refs, Git(repository, "for-each-ref", "--format=%(refname) %(objectname)"));
        Assert.Equal(objects, Git(repository, "count-objects", "-v"));

        Assert.StartsWith("Fetch first: ", refused.SharedSummary, StringComparison.Ordinal);
        Assert.Contains("Nothing was pushed; fetch main into the registered clone, then push again.", refused.SharedSummary, StringComparison.Ordinal);
        Assert.DoesNotContain(repository, refused.SharedSummary, StringComparison.Ordinal);
        Assert.EndsWith($" Run: git -C \"{repository}\" fetch origin main", refused.Message, StringComparison.Ordinal);

        Git(repository, "-C", repository, "fetch", "origin", "main");
        Assert.Equal(merged, Git(repository, "rev-parse", "refs/remotes/origin/main"));
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head, []);
        Assert.Equal(merged, plan.TargetHead);
        Assert.Equal(basis + ".." + head, plan.Range);
    }

    [Theory]
    [InlineData(false, "/home/a b/clone \"x\" $HOME `id`", "\"/home/a b/clone \\\"x\\\" \\$HOME \\`id\\`\"")]
    [InlineData(true, @"C:\Users\a b\clone", "\"C:\\Users\\a b\\clone\"")]
    [InlineData(true, @"\\server\share\clone", "\"\\\\server\\share\\clone\"")]
    public void TheFetchFirstCommandQuotesThePathForThePlatformsShell(bool windows, string path, string quoted)
    {
        // FIX-204 and lesson L-044: a Windows path keeps its backslashes, as cmd and PowerShell read them; a POSIX shell gets its escapes.
        // Both are checked on every platform.
        Assert.Equal(quoted, GitPushAdapter.Quoted(path, windows));
    }

    [Fact]
    public void AWorktreePushScansFromTheRegisteredCloneAndLeavesItOnMain()
    {
        (string worktree, string basis, string head) = StartWorktree();
        using var f = new ChangesFlowTests.Fixture(clone: repository);
        InstallRegisteredGuard(f);
        f.Provider.Remote = remote;
        var adapter = Adapter();
        var scanner = new WorktreeScanner((clone, plan) =>
        {
            Assert.Equal(repository, clone);
            Assert.Equal(basis + ".." + head, plan.Range);
            Assert.Equal(head, Assert.Single(adapter.CommitMessages(clone, plan)!).Commit);
        });
        f.Service.Providers = new() { PushAdapter = adapter, SecretScanner = scanner };
        f.Service.Providers.Register(f.Provider);

        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { Head = head, Worktree = worktree });
        Assert.True(result.Ok, result.Message);
        Assert.Equal("refs/heads/main", Git(repository, "symbolic-ref", "HEAD"));
        Assert.Equal(basis, Git(repository, "rev-parse", "HEAD"));
        Assert.Equal(head, Git(remote, "rev-parse", "refs/heads/work/change"));
        Assert.Equal(basis, Git(remote, "rev-parse", "refs/heads/main"));
        var operation = f.Current("change-push");
        Assert.Equal(basis + ".." + head, operation.Body.GetProperty("scan").GetProperty("range").GetString());
        Assert.False(operation.Body.GetProperty("target").TryGetProperty("worktree", out _));
    }

    [Theory]
    [InlineData("relative", "readable, absolute directory")]
    [InlineData("missing", "readable, absolute directory")]
    [InlineData("subdirectory", "root of the checkout")]
    [InlineData("another clone", "Git common directory differs")]
    [InlineData("unregistered", "unique Git worktree")]
    [InlineData("detached", "branch is not checked out")]
    [InlineData("different branch", "branch is not checked out")]
    [InlineData("moved head", "not at the requested head")]
    public void AnInvalidWorktreeCheckoutRefusesBeforeReadingTheRemote(string invalid, string message)
    {
        (string worktree, _, string head) = StartWorktree();
        switch (invalid)
        {
            case "relative":
                worktree = Path.GetFileName(worktree);
                break;
            case "missing":
                worktree = Path.Combine(directory, "missing");
                break;
            case "subdirectory":
                worktree = Directory.CreateDirectory(Path.Combine(worktree, "nested")).FullName;
                break;
            case "another clone":
                worktree = Path.Combine(directory, "unregistered clone");
                Git(directory, "clone", "--", repository, worktree);
                Git(worktree, "checkout", "work/change");
                break;
            case "unregistered":
                string unregistered = Directory.CreateDirectory(Path.Combine(directory, "unregistered worktree")).FullName;
                File.Copy(Path.Combine(worktree, ".git"), Path.Combine(unregistered, ".git"));
                worktree = unregistered;
                break;
            case "detached":
                Git(worktree, "checkout", "--detach", head);
                break;
            case "different branch":
                Git(worktree, "checkout", "-b", "work/other");
                break;
            case "moved head":
                Git(worktree, "commit", "--allow-empty", "-m", "Move the branch");
                break;
        }

        var adapter = new GitPushAdapter(info =>
        {
            Assert.Equal("git", info.FileName);
            Assert.DoesNotContain("ls-remote", info.ArgumentList);
            Assert.DoesNotContain("push", info.ArgumentList);
            return BoundedProcess.Run(info, TestTiming.HangTimeout);
        });
        var refused = Assert.Throws<ProviderRefusedException>(() => adapter.Prepare(repository, remote, "work/change", "main", head, [], worktree));
        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));
    }

    [Fact]
    public void AWorktreeCheckoutThatChangesDuringItsScanRefusesThePush()
    {
        (string worktree, _, string head) = StartWorktree();
        using var f = new ChangesFlowTests.Fixture(clone: repository);
        InstallRegisteredGuard(f);
        var log = new List<string>();
        f.Service.ChangeLog = log.Add;
        f.Provider.Remote = remote;
        f.Service.Providers = new()
        {
            PushAdapter = Adapter(),
            SecretScanner = new WorktreeScanner((_, _) => Git(worktree, "checkout", "--detach", head)),
        };
        f.Service.Providers.Register(f.Provider);

        ChangeResponse result = f.Service.ExerciseCheckedPush(f.Push with { Head = head, Worktree = worktree });
        Assert.Equal("known-failure", result.Status);
        Assert.Equal("The worktree is not a checkout of this repository's registered clone at the branch and head.", result.Message);
        Assert.Equal("The requested branch is not checked out in the worktree.", Assert.Single(log));
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));
    }

    private (string Worktree, string Basis, string Head) StartWorktree()
    {
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Initial content");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        string worktree = Path.Combine(directory, "linked checkout");
        Git(repository, "worktree", "add", "-b", "work/change", worktree);
        File.WriteAllText(Path.Combine(worktree, "addition.txt"), "Checked addition.\n");
        Git(worktree, "add", "addition.txt");
        Git(worktree, "commit", "-m", "Add checked content");
        return (worktree, basis, Git(worktree, "rev-parse", "HEAD"));
    }

    private sealed class WorktreeScanner(Action<string, PushPlan> observe) : ISecretScanner, IHistorySecretScanner
    {
        public SecretScan ScanHistory(string directory, string refsDigest) => new("test-scanner", "1.0.0", refsDigest, "passed", 0);

        public SecretScan Scan(string directory, PushPlan plan)
        {
            observe(directory, plan);
            return new("test-scanner", "1.0.0", plan.Range, "passed", 0);
        }
    }

    [Fact]
    public void TheClonesAndTheUsersRewritesAndHooksDoNotChangeWhereOrHowACheckedPushGoes()
    {
        string decoy = Path.Combine(directory, "decoy.git");
        string clientHooks = Path.Combine(directory, "client-hooks");
        string marker = Path.Combine(directory, "hook-ran");
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(directory, "clone", "--bare", "--", repository, decoy);
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "addition.txt"), "Checked addition.\n");
        Git(repository, "add", "addition.txt");
        Git(repository, "commit", "-m", "Add checked content");
        string head = Git(repository, "rev-parse", "HEAD");

        // The clone's own configuration sends every fetch and push for the declared remote to the decoy and runs a hook that would
        // refuse the push; the user's global configuration rewrites pushes too. None of it may apply to a checked push.
        Directory.CreateDirectory(clientHooks);
        string hook = Path.Combine(clientHooks, "pre-push");
        File.WriteAllText(hook, "#!/bin/sh\necho ran > '" + marker.Replace('\\', '/') + "'\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Git(repository, "config", "url." + decoy + ".insteadOf", remote);
        Git(repository, "config", "url." + decoy + ".pushInsteadOf", remote);
        Git(repository, "config", "core.hooksPath", clientHooks);
        Git(repository, "config", "--file", configuration, "url." + decoy + ".pushInsteadOf", remote);
        Git(repository, "config", "--file", configuration, "credential.helper", "store --file=" + Path.Combine(directory, "unused").Replace('\\', '/'));

        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        Assert.Null(plan.RemoteHead);
        adapter.Push(repository, remote, plan, new("test-scanner", "1.0.0", plan.Range, "passed", 0));
        Assert.Equal(head, adapter.Observe(repository, remote, "work/change"));
        Assert.Equal(head, Git(remote, "rev-parse", "refs/heads/work/change"));
        Assert.Empty(Git(decoy, "for-each-ref", "refs/heads/work"));
        Assert.False(File.Exists(marker));
    }

    // FIX-137: a checked push reads one file at its head or its target branch's head, absent as null and never through the clone's filters.
    [Fact]
    public void APushReadsAFileAtItsHeadOrTargetOnly()
    {
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "docs/set");
        Directory.CreateDirectory(Path.Combine(repository, "docs", "releases", "1.0.0"));
        File.WriteAllText(Path.Combine(repository, "docs", "releases", "1.0.0", "manifest.json"), "{\"format\":\"vericairn.docs/1\"}\n");
        File.WriteAllText(Path.Combine(repository, ".gitattributes"), "*.json filter=rewrite\n");
        Git(repository, "add", ".");
        Git(repository, "commit", "-m", "Add the set");
        string head = Git(repository, "rev-parse", "HEAD");
        Git(repository, "config", "filter.rewrite.smudge", "echo rewritten");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "docs/set", "main", head);
        Assert.Equal("{\"format\":\"vericairn.docs/1\"}\n", adapter.FileText(repository, plan, plan.Head, "docs/releases/1.0.0/manifest.json"));
        Assert.Null(adapter.FileText(repository, plan, plan.TargetHead, "docs/releases/1.0.0/manifest.json"));
        Assert.Null(adapter.FileText(repository, plan, plan.Head, "docs/releases/1.0.0"));
        Assert.Null(adapter.FileText(repository, plan, plan.Head, "docs/releases/2.0.0/manifest.json"));
        Assert.Throws<ProviderRefusedException>(() => adapter.FileText(repository, plan, new string('e', 40), "readme.txt"));
        Assert.Throws<ProviderRefusedException>(() => adapter.FileText(repository, plan, plan.Head, "docs/../readme.txt"));
    }

    // CODE-81: a checked push reads every commit of its range, merge commits included, with its whole message, trailers included.
    [Fact]
    public void APushReadsEveryCommitMessageOfItsRangeIncludingMerges()
    {
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "addition.txt"), "Checked addition.\n");
        Git(repository, "add", "addition.txt");
        Git(repository, "commit", "-m", "Add checked content\n\nWhy it changed.\n\nSigned-off-by: Test <test@example.invalid>");
        string first = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "main");
        File.WriteAllText(Path.Combine(repository, "other.txt"), "Other content.\n");
        Git(repository, "add", "other.txt");
        Git(repository, "commit", "-m", "Other content");
        string other = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "work/change");
        Git(repository, "merge", "--no-ff", "-m", "Merge main into the change\n\nSigned-off-by: Test <test@example.invalid>", "main");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        IReadOnlyList<PushedCommit> commits = adapter.CommitMessages(repository, plan)!;
        // The remote's main is still the initial commit, so the range holds both sides of the merge and the merge itself.
        Assert.Equal(new[] { head, other, first }.Order(StringComparer.Ordinal), commits.Select(c => c.Commit).Order(StringComparer.Ordinal));
        Assert.Equal("Merge main into the change\n\nSigned-off-by: Test <test@example.invalid>\n", Assert.Single(commits, c => c.Commit == head).Message);
        Assert.Equal("Add checked content\n\nWhy it changed.\n\nSigned-off-by: Test <test@example.invalid>\n", Assert.Single(commits, c => c.Commit == first).Message);
        // FIX-137: each commit's paths, read on their own, a clean merge naming none, since none differs from every one of its parents.
        IReadOnlyDictionary<string, IReadOnlyList<string>> paths = adapter.ChangedPaths(repository, plan)!;
        Assert.Equal(new[] { head, other, first }.Order(StringComparer.Ordinal), paths.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["addition.txt"], paths[first]);
        Assert.Equal(["other.txt"], paths[other]);
        Assert.Empty(paths[head]);
    }

    // FIX-137: a path is kept exactly as git names it with -z: a directory whose name begins with a line break is not docs/.
    [Fact]
    public void APathIsReadExactlyAsGitNamesIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows file names cannot hold a line break.");
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "docs/set");
        Directory.CreateDirectory(Path.Combine(repository, "\ndocs"));
        File.WriteAllText(Path.Combine(repository, "\ndocs", "code.cs"), "class Code { }\n");
        Directory.CreateDirectory(Path.Combine(repository, "docs"));
        File.WriteAllText(Path.Combine(repository, "docs", "guide.md"), "A guide.\n");
        Git(repository, "add", "--", "\ndocs/code.cs");
        Git(repository, "commit", "-m", "Add code under a line-break directory");
        string first = Git(repository, "rev-parse", "HEAD");
        Git(repository, "add", "--", "docs/guide.md");
        Git(repository, "commit", "-m", "Add a guide");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "docs/set", "main", head);
        IReadOnlyDictionary<string, IReadOnlyList<string>> paths = adapter.ChangedPaths(repository, plan)!;
        Assert.Equal(["\ndocs/code.cs"], paths[first]);
        Assert.Equal(["docs/guide.md"], paths[head]);
    }

    // CODE-81: a commit the target branch already holds is in the repository already, so a pushed branch that takes in a newer target
    // carries none of its commits to the message check, such as the merge commits a checked merge creates without the push's trailer.
    [Fact]
    public void AMessageReadLeavesOutTheCommitsTheTargetAlreadyHolds()
    {
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "addition.txt"), "Checked addition.\n");
        Git(repository, "add", "addition.txt");
        Git(repository, "commit", "-m", "Add checked content\n\nSigned-off-by: Test <test@example.invalid>");
        string pushed = Git(repository, "rev-parse", "HEAD");
        Git(repository, "push", remote, "work/change");
        Git(repository, "checkout", "main");
        File.WriteAllText(Path.Combine(repository, "other.txt"), "Other content.\n");
        Git(repository, "add", "other.txt");
        Git(repository, "commit", "-m", "Merge pull request #2 from Example/work/other");
        string landed = Git(repository, "rev-parse", "HEAD");
        Git(repository, "push", remote, "main");
        Git(repository, "checkout", "work/change");
        Git(repository, "merge", "--no-ff", "-m", "Take in main\n\nSigned-off-by: Test <test@example.invalid>", "main");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        // The branch's pushed head is the head of a complete recorded push, so the range continues from it (FIX-154).
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head, [pushed]);
        Assert.Equal((pushed, landed), (plan.Base, plan.TargetHead));
        Assert.Equal(head, Assert.Single(adapter.CommitMessages(repository, plan)!).Commit);
    }

    // FIX-154: a recorded head counts only when the remote branch, observed now, still holds it; otherwise, as when the clone lacks it
    // or nothing is recorded, the scan starts at the merge base with the target, never at the remote branch's head.
    [Theory]
    [InlineData("held")]
    [InlineData("none")]
    [InlineData("missing")]
    [InlineData("beside")]
    public void TheScanBaseIsARecordedHeadTheRemoteBranchHoldsOrTheMergeBase(string recorded)
    {
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        string start = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "beside");
        File.WriteAllText(Path.Combine(repository, "beside.txt"), "Beside.\n");
        Git(repository, "add", "beside.txt");
        Git(repository, "commit", "-m", "A commit on another line");
        string beside = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "-b", "work/change", start);
        File.WriteAllText(Path.Combine(repository, "one.txt"), "One.\n");
        Git(repository, "add", "one.txt");
        Git(repository, "commit", "-m", "Add one");
        string one = Git(repository, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(repository, "two.txt"), "Two.\n");
        Git(repository, "add", "two.txt");
        Git(repository, "commit", "-m", "Add two");
        Git(repository, "push", remote, "work/change");
        File.WriteAllText(Path.Combine(repository, "three.txt"), "Three.\n");
        Git(repository, "add", "three.txt");
        Git(repository, "commit", "-m", "Add three");
        string head = Git(repository, "rev-parse", "HEAD");
        string[] heads = recorded switch
        {
            "held" => [one],
            "missing" => [new string('e', 40), "not a commit"],
            "beside" => [beside],
            _ => [],
        };
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head, heads);
        Assert.Equal(recorded == "held" ? one : start, plan.Base);
        // The push prepares again from the same heads; other heads give another plan, which refuses before anything is pushed.
        var scan = new SecretScan("test-scanner", "1.0.0", plan.Range, "passed", 0);
        if (recorded == "held") Assert.Throws<ProviderRefusedException>(() => adapter.Push(repository, remote, plan, scan, []));
        adapter.Push(repository, remote, plan, scan, heads);
        Assert.Equal(head, adapter.Observe(repository, remote, "work/change"));
    }

    // The adapter isolates its own git processes. Only its read of the user's credential settings sees this test's stand-in
    // for the user's global configuration.
    private GitPushAdapter Adapter(Action<ProcessStartInfo, ProcessResult>? afterRun = null) => new(info =>
    {
        // Every remote access in this test is to the bare repository this test just created.
        if ((info.ArgumentList.Contains("ls-remote") || info.ArgumentList.Contains("push")) && !info.ArgumentList.Contains(remote))
            Assert.Contains(WorkspacePaths.Canonical(remote), info.ArgumentList);
        if (info.ArgumentList.Contains("config"))
        {
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = configuration;
        }
        ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
        afterRun?.Invoke(info, result);
        return result;
    }) { GuardCommandLine = () => [Environment.ProcessPath!] };

    private string Git(string workingDirectory, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = workingDirectory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in args) info.ArgumentList.Add(argument);
        ProcessResult result = Run(info);
        Assert.Equal(ProcessOutcome.Exited, result.Outcome);
        Assert.True(result.ExitCode == 0, "The isolated git command did not succeed.");
        return result.StandardOutput.Trim();
    }

    private ProcessResult Run(ProcessStartInfo info)
    {
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = configuration;
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        string[] arguments = info.ArgumentList.ToArray();
        info.ArgumentList.Clear();
        foreach (string value in new[] { "user.name=Test", "user.email=test@example.invalid", "commit.gpgsign=false", "core.autocrlf=false", "core.hooksPath=" + hooks })
        { info.ArgumentList.Add("-c"); info.ArgumentList.Add(value); }
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return BoundedProcess.Run(info, TestTiming.HangTimeout);
    }

    [Fact]
    public void ACraftedCommitGraphCannotMakeANonAncestorPassTheFastForwardCheck()
    {
        // The remote's work/change is a commit the local head does not descend from, so a push to it is not a fast-forward and must
        // be refused. A clone writes its own commit-graph; tampering with that cache to claim the remote commit is an ancestor must
        // not change the adapter's answer, because the check reads the real objects.
        CommitAt("2026-01-01T00:00:00Z", "readme.txt", "Initial content.\n", "init", "init", "--initial-branch=main");
        string basis = Git(repository, "rev-parse", "HEAD");

        Git(repository, "checkout", "-b", "remote-only");
        CommitAt("2026-01-01T00:00:01Z", "remote-only.txt", "A remote commit not in the local head.\n", "Remote-only commit");
        string remoteOnly = Git(repository, "rev-parse", "HEAD");

        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(remote, "update-ref", "refs/heads/work/change", remoteOnly);

        Git(repository, "checkout", "main");
        Git(repository, "checkout", "-b", "work/change");
        CommitAt("2026-01-02T00:00:00Z", "addition.txt", "First local commit.\n", "First local commit");
        string middle = Git(repository, "rev-parse", "HEAD");
        CommitAt("2026-01-03T00:00:00Z", "addition.txt", "Second local commit.\n", "Second local commit");
        string head = Git(repository, "rev-parse", "HEAD");

        // Build the cache, then rewire the middle commit's first parent to the remote-only commit. git then reports the remote-only
        // commit as an ancestor of the head unless the cache is ignored; the honest graph's generation numbers do not block the walk
        // because the remote-only commit is dated before the rewired commit.
        Git(repository, "commit-graph", "write", "--reachable");
        RewireFirstParent(Path.Combine(repository, ".git", "objects", "info", "commit-graph"), middle, remoteOnly);

        var adapter = Adapter();
        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(
            () => adapter.Prepare(repository, remote, "work/change", "main", head));
        Assert.Contains("not a known ancestor", refused.Message, StringComparison.Ordinal);
        Assert.Equal(remoteOnly, Git(remote, "rev-parse", "refs/heads/work/change"));
    }

    // CODE-81: a clone's info/grafts rewrites parents as replace objects do, and turning replace objects off does not disable it. A graft
    // making the head's parent the base must not hide the middle commit, whose message carries a blocked term, from the message read,
    // while the push, which reads the real objects, would still deliver it.
    [Fact]
    public void AGraftCannotHideACommitFromTheMessageRead()
    {
        CommitAt("2026-01-01T00:00:00Z", "readme.txt", "Initial content.\n", "init", "init", "--initial-branch=main");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        CommitAt("2026-01-02T00:00:00Z", "addition.txt", "First local commit.\n", "Add the widget\n\nWritten in a Tern session.");
        string middle = Git(repository, "rev-parse", "HEAD");
        CommitAt("2026-01-03T00:00:00Z", "addition.txt", "Second local commit.\n", "Tidy the widget");
        string head = Git(repository, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(repository, ".git", "info", "grafts"), head + " " + basis + "\n");
        Assert.Equal(basis, Git(repository, "rev-parse", "HEAD^"));

        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        IReadOnlyList<PushedCommit> commits = adapter.CommitMessages(repository, plan)!;
        Assert.Equal(new[] { head, middle }.Order(StringComparer.Ordinal), commits.Select(c => c.Commit).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { head, middle }.Order(StringComparer.Ordinal), adapter.ChangedPaths(repository, plan)!.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("Written in a Tern session.", adapter.PublishedText(repository, plan), StringComparison.Ordinal);
        var settings = new Vericairn.Records.Estate.CommitMessages.Settings(Vericairn.Records.Estate.CommitMessages.Refuse, [],
            [new("terms", Vericairn.Records.Estate.BlockedTerms.TermsOf(System.Text.Json.JsonSerializer.SerializeToElement(new { terms = TernOnly })))], []);
        Assert.Equal(middle, Vericairn.Records.Estate.CommitMessages.Check(settings, commits.Select(c => (c.Commit, c.Message))).Refusal?.Commit);
    }

    // The same graft class against the fast-forward check: a graft claiming the remote branch's head as the middle commit's parent must
    // not make a non-ancestor pass, so the leased push never overwrites the remote branch.
    [Fact]
    public void AGraftCannotMakeANonAncestorPassTheFastForwardCheck()
    {
        CommitAt("2026-01-01T00:00:00Z", "readme.txt", "Initial content.\n", "init", "init", "--initial-branch=main");
        Git(repository, "checkout", "-b", "remote-only");
        CommitAt("2026-01-01T00:00:01Z", "remote-only.txt", "A remote commit not in the local head.\n", "Remote-only commit");
        string remoteOnly = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(remote, "update-ref", "refs/heads/work/change", remoteOnly);
        Git(repository, "checkout", "main");
        Git(repository, "checkout", "-b", "work/change");
        CommitAt("2026-01-02T00:00:00Z", "addition.txt", "First local commit.\n", "First local commit");
        string middle = Git(repository, "rev-parse", "HEAD");
        CommitAt("2026-01-03T00:00:00Z", "addition.txt", "Second local commit.\n", "Second local commit");
        string head = Git(repository, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(repository, ".git", "info", "grafts"), middle + " " + remoteOnly + "\n");
        Assert.Equal(remoteOnly, Git(repository, "rev-parse", middle + "^"));

        var adapter = Adapter();
        ProviderRefusedException refused = Assert.Throws<ProviderRefusedException>(() => adapter.Prepare(repository, remote, "work/change", "main", head));
        Assert.Contains("not a known ancestor", refused.Message, StringComparison.Ordinal);
        Assert.Equal(remoteOnly, Git(remote, "rev-parse", "refs/heads/work/change"));
    }

    private static readonly string[] TernOnly = ["Tern"];

    // FIX-137: the disclosure hold reads every added line and every message the push carries, whatever the clone's settings and
    // attributes: a file git would call binary (a NUL byte, a -diff attribute committed or the clone's own, a big-file threshold below
    // its size), an added line whose own text begins with "++", and messages under a clone's UTF-16 output encoding.
    [Theory]
    [InlineData("nul-byte")]
    [InlineData("committed-attribute")]
    [InlineData("clone-attribute")]
    [InlineData("big-file-threshold")]
    [InlineData("plus-plus-line")]
    [InlineData("utf16-messages")]
    [InlineData("utf16le-with-bom")]
    [InlineData("utf16be")]
    [InlineData("utf16le-without-bom")]
    [InlineData("utf32")]
    public void ThePublishedTextHoldsEveryAddedFormWhateverTheClonesSettings(string form)
    {
        const string held = "the held phrase of FIX-90";
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        switch (form)
        {
            case "nul-byte":
                File.WriteAllBytes(Path.Combine(repository, "data.txt"), [.. System.Text.Encoding.UTF8.GetBytes("prefix\0\n" + held + "\n")]);
                break;
            case "committed-attribute":
                File.WriteAllText(Path.Combine(repository, ".gitattributes"), "*.txt -diff\n");
                File.WriteAllText(Path.Combine(repository, "data.txt"), held + "\n");
                break;
            case "clone-attribute":
                File.WriteAllText(Path.Combine(repository, ".git", "info", "attributes"), "*.txt -diff\n");
                File.WriteAllText(Path.Combine(repository, "data.txt"), held + "\n");
                break;
            case "big-file-threshold":
                Git(repository, "config", "core.bigFileThreshold", "16");
                File.WriteAllText(Path.Combine(repository, "data.txt"), held + "\n");
                break;
            case "plus-plus-line":
                File.WriteAllText(Path.Combine(repository, "data.txt"), "++ " + held + "\n");
                break;
            case "utf16-messages":
                File.WriteAllText(Path.Combine(repository, "data.txt"), "Unrelated content.\n");
                break;
            // A file stored in UTF-16 or UTF-32 reads, as UTF-8, with NUL characters between its letters.
            case "utf16le-with-bom":
                File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\nIt closes " + held + ".\n", new System.Text.UnicodeEncoding(false, true));
                break;
            case "utf16be":
                File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\nIt closes " + held + ".\n", new System.Text.UnicodeEncoding(true, true));
                break;
            case "utf16le-without-bom":
                File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\nIt closes " + held + ".\n", new System.Text.UnicodeEncoding(false, false));
                break;
            case "utf32":
                File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\nIt closes " + held + ".\n", new System.Text.UTF32Encoding(false, true));
                break;
        }
        Git(repository, "add", "--all");
        Git(repository, "commit", "-m", form == "utf16-messages" ? "Add content\n\nIt closes " + held + "." : "Add content");
        if (form == "utf16-messages") Git(repository, "config", "i18n.logOutputEncoding", "UTF-16LE");
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        string? text = adapter.PublishedText(repository, plan);
        Assert.NotNull(text);
        Assert.Contains(held, text, StringComparison.Ordinal);
        if (form.StartsWith("utf16le", StringComparison.Ordinal) || form is "utf16be" or "utf32")
            Assert.DoesNotContain(held, text.Split('\n').First(l => l.Contains('\0', StringComparison.Ordinal)), StringComparison.Ordinal);
        IReadOnlyList<DisclosureHolds.Hold> holds = [new("FIX-90", "order", [])];
        Assert.Equal("FIX-90", DisclosureHolds.Disclosed(holds, text));
    }

    // FIX-137: the hold's reads do not depend on the clone's display settings. A root commit an unrelated history brings in by a merge
    // shows its patch whatever log.showRoot says, and its paths too; the merge's combined diff leaves out the lines the root already
    // holds, so only the root's own patch carries them. Prefix, color, signature and ordering settings change nothing read, and a
    // submodule change is read though the clone ignores submodules; a commit whose tree changed but whose patch showed nothing would
    // refuse the read.
    [Theory]
    [InlineData("show-root-off")]
    [InlineData("display-settings")]
    [InlineData("ignored-submodules")]
    public void ThePublishedTextDoesNotDependOnTheClonesDisplaySettings(string setting)
    {
        const string held = "the held phrase of FIX-90";
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        string initial = Git(repository, "rev-parse", "HEAD");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        string? root = null;
        switch (setting)
        {
            case "show-root-off":
                Git(repository, "checkout", "--orphan", "orphan");
                Git(repository, "rm", "-q", "-r", "--cached", ".");
                File.Delete(Path.Combine(repository, "readme.txt"));
                File.WriteAllText(Path.Combine(repository, "orphan.txt"), "Orphan notes.\n" + held + "\n");
                Git(repository, "add", "orphan.txt");
                Git(repository, "commit", "-m", "An unrelated root");
                root = Git(repository, "rev-parse", "HEAD");
                Git(repository, "checkout", "-f", "work/change");
                Git(repository, "merge", "--allow-unrelated-histories", "--no-edit", "orphan");
                Git(repository, "config", "log.showRoot", "false");
                break;
            case "display-settings":
                File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\n" + held + "\n");
                Git(repository, "add", "data.txt");
                Git(repository, "commit", "-m", "Add notes");
                foreach ((string key, string value) in new[] { ("diff.noprefix", "true"), ("diff.mnemonicPrefix", "true"), ("diff.relative", "true"),
                    ("diff.orderFile", "readme.txt"), ("color.diff", "always"), ("color.ui", "always"), ("log.showSignature", "true"), ("diff.context", "9") })
                    Git(repository, "config", key, value);
                break;
            case "ignored-submodules":
                Git(repository, "update-index", "--add", "--cacheinfo", "160000," + initial + ",vendor/module");
                Git(repository, "commit", "-m", "Pin a module");
                Git(repository, "config", "diff.ignoreSubmodules", "all");
                break;
        }
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        string? text = adapter.PublishedText(repository, plan);
        Assert.NotNull(text);
        IReadOnlyDictionary<string, IReadOnlyList<string>> paths = adapter.ChangedPaths(repository, plan)!;
        Assert.NotNull(paths);
        if (setting == "ignored-submodules")
        {
            Assert.Contains("Subproject commit " + initial, text, StringComparison.Ordinal);
            Assert.Equal(["vendor/module"], paths[head]);
            return;
        }
        Assert.Equal("FIX-90", DisclosureHolds.Disclosed([new("FIX-90", "order", [])], text));
        Assert.DoesNotContain("\u001b[", text, StringComparison.Ordinal);
        if (root is not null) Assert.Equal(["orphan.txt"], paths[root]);
    }

    // FIX-137: the hold's read has a bound of its own, here a test's small one: a commit within it is read, one beyond it refuses, and so
    // do commits each within it whose patches add up to more.
    [Theory]
    [InlineData(16, 1, true)]
    [InlineData(256, 1, false)]
    [InlineData(40, 2, false)]
    public void ThePublishedTextReadsWithinItsOwnBound(int kibibytes, int commits, bool readable)
    {
        const int limit = 64 * 1024;
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        for (int commit = 0; commit < commits; commit++)
        {
            var lines = new System.Text.StringBuilder();
            while (lines.Length < kibibytes * 1024) lines.Append("A line of the documentation set, long enough to add up quickly.\n");
            File.WriteAllText(Path.Combine(repository, "set-" + commit + ".md"), lines + "the held phrase of FIX-90\n");
            Git(repository, "add", "set-" + commit + ".md");
            Git(repository, "commit", "-m", "Add part " + commit + " of the set");
        }
        string head = Git(repository, "rev-parse", "HEAD");
        GitPushAdapter standard = Adapter();
        var adapter = new GitPushAdapter(info => BoundedProcess.Run(info, TestTiming.HangTimeout), info => BoundedProcess.Run(info, TestTiming.HangTimeout, limit), limit);
        PushPlan plan = standard.Prepare(repository, remote, "work/change", "main", head);
        string? text = adapter.PublishedText(repository, plan);
        Assert.Equal(readable, text is not null);
        if (readable) Assert.Equal("FIX-90", DisclosureHolds.Disclosed([new("FIX-90", "order", [])], text!));
        // The other reads keep their own bound.
        Assert.Equal(commits, adapter.CommitMessages(repository, plan)!.Count);
    }

    // FIX-137: each commit's own added lines are read, so text one commit adds and a later one removes, which the push still publishes
    // in its history, is read; an evil merge's own lines are read, even once a later commit removes them, while a line its target
    // parent already holds is not; and a clean push of several commits discloses nothing.
    [Theory]
    [InlineData("added-then-removed", true)]
    [InlineData("evil-merge", true)]
    [InlineData("clean", false)]
    public void ThePublishedTextReadsEveryCommitsOwnAddedLines(string history, bool discloses)
    {
        const string held = "the held phrase of FIX-90";
        Git(repository, "init", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repository, "readme.txt"), "Initial content.\n");
        Git(repository, "add", "readme.txt");
        Git(repository, "commit", "-m", "Initial content");
        Git(directory, "clone", "--bare", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        File.WriteAllText(Path.Combine(repository, "data.txt"), history == "added-then-removed" ? "Notes.\n" + held + "\n" : "Notes.\n");
        Git(repository, "add", "data.txt");
        Git(repository, "commit", "-m", "Add notes");
        if (history == "added-then-removed")
        {
            File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\n");
            Git(repository, "commit", "-am", "Tidy notes");
        }
        if (history == "evil-merge")
        {
            // The target moves on with a line of its own, already in the remote; the branch takes it in by a merge that adds a line
            // neither parent holds.
            Git(repository, "checkout", "main");
            File.WriteAllText(Path.Combine(repository, "main.txt"), "The target's own line.\n");
            Git(repository, "add", "main.txt");
            Git(repository, "commit", "-m", "Target change");
            Git(repository, "push", remote, "main");
            Git(repository, "checkout", "work/change");
            Git(repository, "merge", "--no-ff", "--no-commit", "main");
            File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\n" + held + "\n");
            Git(repository, "add", "data.txt");
            Git(repository, "commit", "-m", "Take in main");
            // A later commit removes the merge's own line, so only the merge's own diff shows it.
            File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\n");
            Git(repository, "commit", "-am", "Tidy notes");
        }
        if (history == "clean")
        {
            File.WriteAllText(Path.Combine(repository, "data.txt"), "Notes.\nMore notes.\n");
            Git(repository, "commit", "-am", "More notes");
        }
        string head = Git(repository, "rev-parse", "HEAD");
        var adapter = Adapter();
        PushPlan plan = adapter.Prepare(repository, remote, "work/change", "main", head);
        string text = adapter.PublishedText(repository, plan)!;
        Assert.NotNull(text);
        IReadOnlyList<DisclosureHolds.Hold> holds = [new("FIX-90", "order", [])];
        Assert.Equal(discloses ? "FIX-90" : null, DisclosureHolds.Disclosed(holds, text));
        Assert.Contains("Notes.", text, StringComparison.Ordinal);
        if (history == "evil-merge") Assert.DoesNotContain("The target's own line.", text, StringComparison.Ordinal);
        if (history == "clean") Assert.Contains("More notes.", text, StringComparison.Ordinal);
    }

    // Commit one file at an exact author and committer date, so the commit-graph's generation numbers are predictable.
    private void CommitAt(string date, string file, string content, string message, params string[] before)
    {
        if (before.Length > 0) Git(repository, before);
        File.WriteAllText(Path.Combine(repository, file), content);
        Git(repository, "add", file);
        GitAt(repository, date, "commit", "-m", message);
    }

    private string GitAt(string workingDirectory, string date, params string[] args)
    {
        string? author = Environment.GetEnvironmentVariable("GIT_AUTHOR_DATE");
        string? committer = Environment.GetEnvironmentVariable("GIT_COMMITTER_DATE");
        Environment.SetEnvironmentVariable("GIT_AUTHOR_DATE", date);
        Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", date);
        try { return Git(workingDirectory, args); }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_AUTHOR_DATE", author);
            Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", committer);
        }
    }

    // Overwrite one commit's first-parent slot in a version-1 commit-graph so the cache misreports ancestry. The checksum trailer
    // is left stale on purpose: git still trusts the cache, which is why a checked push must not consult it.
    private static void RewireFirstParent(string path, string child, string parent)
    {
        byte[] data = File.ReadAllBytes(path);
        Assert.True(data[0] == (byte)'C' && data[1] == (byte)'G' && data[2] == (byte)'P' && data[3] == (byte)'H' && data[4] == 1);
        int hashLength = data[5] == 1 ? 20 : 32;
        int chunks = data[6];
        var offsets = new Dictionary<string, long>();
        for (int i = 0; i <= chunks; i++)
        {
            int entry = 8 + 12 * i;
            string id = System.Text.Encoding.ASCII.GetString(data, entry, 4);
            offsets[id] = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(entry + 4, 8));
        }
        long names = offsets["OIDL"];
        long records = offsets["CDAT"];
        int count = (int)((records - names) / hashLength);
        int Index(string hex)
        {
            byte[] id = Convert.FromHexString(hex);
            for (int i = 0; i < count; i++)
                if (data.AsSpan((int)names + i * hashLength, hashLength).SequenceEqual(id)) return i;
            throw new InvalidOperationException("The commit is not in the graph.");
        }
        long slot = records + (long)Index(child) * (hashLength + 16) + hashLength;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan((int)slot, 4), (uint)Index(parent));
        // git writes the commit-graph read-only; clear that (the ReadOnly attribute on Windows, the owner write bit elsewhere) before rewriting it.
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        File.WriteAllBytes(path, data);
    }

    public void Dispose() => WorkspaceCleanup.Delete(directory);
}
