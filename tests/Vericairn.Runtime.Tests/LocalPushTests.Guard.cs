// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class LocalPushTests
{
    private static readonly string UnsentObject = new('0', 40);
    private static readonly string UnavailableCommit = new('f', 40);

    [Fact]
    public void GuardUsesTheCheckedPushRangeWithoutRequiringTheBranchCheckedOut()
    {
        (string basis, string first, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();
        GitGuardUpdate update = RefUpdate("refs/heads/topic", second, first);

        Assert.Equal("main", Git(repository, "branch", "--show-current"));
        PushPlan continued = Assert.IsType<PushPlan>(adapter.PrepareGuard(repository, remote, update, "main", [first]));
        PushPlan unrecorded = Assert.IsType<PushPlan>(adapter.PrepareGuard(repository, remote, update, "main", []));
        Assert.Equal(first, continued.Base);
        Assert.Equal(basis, unrecorded.Base);
        Assert.Equal(second, Assert.Single(adapter.CommitMessages(repository, continued)!).Commit);
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal),
            adapter.CommitMessages(repository, unrecorded)!.Select(message => message.Commit).Order(StringComparer.Ordinal));
        Assert.Equal(basis, Assert.IsType<PushPlan>(
            adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", first, first), "main", [])).Base);
        Assert.Equal(first, Git(remote, "rev-parse", "refs/heads/topic"));

        Git(repository, "checkout", "topic");
        Assert.Equal(continued, adapter.Prepare(repository, remote, "topic", "main", second, [first]));
        Assert.Equal(unrecorded, adapter.Prepare(repository, remote, "topic", "main", second, []));
    }

    [Fact]
    public void GuardHonorsOnlyCompleteRecordedHeadsStillHeldByTheRemoteBranch()
    {
        (string basis, string first, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();

        PushPlan plan = Assert.IsType<PushPlan>(adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", second, first),
            "main", [UnavailableCommit, second]));
        Assert.Equal(basis, plan.Base);
    }

    [Fact]
    public void GuardProtectsTheDefaultTargetAndPermitsOtherBranchDeletions()
    {
        (string basis, string first, string second) = GuardHistory();
        Git(remote, "symbolic-ref", "HEAD", "refs/heads/topic");
        GitPushAdapter adapter = Adapter();
        string target = adapter.ObserveDefaultBranch(repository, remote);

        Assert.Equal("topic", target);
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", second, first), target, [])).Code);
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", null, first), target, [])).Code);
        Assert.Null(adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/main", null, basis), target, []));
        Assert.Equal(basis, Git(remote, "rev-parse", "refs/heads/main"));
    }

    [Fact]
    public void GuardRefusesAChangedRemoteHeadOrUnavailableRemoteAndRange()
    {
        (_, string first, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();

        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", second, UnavailableCommit), "main", [])).Code);
        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", null, UnavailableCommit), "main", [])).Code);
        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", UnavailableCommit, first), "main", [])).Code);
        Git(remote, "symbolic-ref", "HEAD", "refs/heads/nonexistent");
        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(
            () => adapter.ObserveDefaultBranch(repository, remote)).Code);

        Directory.Move(remote, Path.Combine(directory, "unavailable.git"));
        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", second, first), "main", [])).Code);
        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(
            () => adapter.ObserveDefaultBranch(repository, remote)).Code);
    }

    [Fact]
    public void GuardRefusesAProposedNonFastForwardAndAnInvalidDestination()
    {
        (string basis, string first, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();

        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", basis, first), "main", []));
        Assert.Equal("guard.non-fast-forward", refusal.Code);
        Assert.Contains(basis, refusal.Message, StringComparison.Ordinal);
        Assert.Equal("guard.ref", Assert.Throws<GuardRefusedException>(
            () => adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic..later", second, null), "main", [])).Code);
    }

    [Fact]
    public void GuardReportsTheFastForwardExemptionOnlyWhenTheObservedBranchNeedsIt()
    {
        (string basis, string first, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();
        Git(repository, "checkout", "-b", "independent");
        Git(repository, "commit", "--allow-empty", "-m", "Independent change");
        string head = Git(repository, "rev-parse", "HEAD");

        var (range, used) = adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", head, first),
            "main", [first], allowNonFastForward: true);

        Assert.True(used);
        PushPlan proved = Assert.IsType<PushPlan>(range);
        Assert.Equal(basis, proved.Base);
        Assert.Equal(head, Assert.Single(adapter.CommitMessages(repository, proved)!).Commit);
        Assert.False(adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", second, first),
            "main", [first], allowNonFastForward: true).ExemptionUsed);
        Assert.Equal("guard.target", Assert.Throws<GuardRefusedException>(() =>
            adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/main", head, basis),
                "main", [], allowNonFastForward: true)).Code);
    }

    [Fact]
    public void GuardCannotExemptAnObservedBranchWithoutLocalAncestry()
    {
        (_, string first, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();
        string tree = Git(remote, "rev-parse", first + "^{tree}");
        string remoteOnly = Git(remote, "commit-tree", tree, "-p", first, "-m", "Remote change");
        Git(remote, "update-ref", "refs/heads/topic", remoteOnly, first);

        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(() =>
            adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", second, remoteOnly),
                "main", [first], allowNonFastForward: true)).Code);
        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(() =>
            adapter.PrepareGuard(repository, remote, RefUpdate("refs/heads/topic", second, first),
                "main", [first], allowNonFastForward: true)).Code);
    }

    [Fact]
    public void GuardUsesFullTargetCoverageAndTheExactRemoteObjectForAnAllowedTag()
    {
        (string basis, string first, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();
        Git(remote, "update-ref", "refs/tags/main", first);
        GitGuardUpdate update = RefUpdate("refs/tags/main", second, first, allowTags: true);

        IPushGuardAdapter guard = adapter;
        GuardRules rules = new("fixture.guard-off", kind => kind == "refs/tags/" ? "fixture.allow-tags" : null);
        guard.RequireSupportedUpdates([update], rules);
        GuardPreparation prepared = guard.PrepareGuard(repository, remote, update, "main",
            () => throw new InvalidOperationException("A tag must not read a branch's recorded heads."), rules);

        Assert.True(update.IsTag);
        Assert.Equal("main", update.Destination);
        Assert.Equal("refs/tags/main", prepared.PublishedName);
        Assert.Equal("fixture.allow-tags", Assert.Single(prepared.AppliedRelaxations));
        PushPlan proved = Assert.IsType<PushPlan>(prepared.Plan);
        Assert.Equal(first, proved.RemoteHead);
        Assert.Equal(basis, proved.Base);
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal),
            adapter.CommitMessages(repository, proved)!.Select(message => message.Commit).Order(StringComparer.Ordinal));
        Assert.Null(adapter.PrepareGuard(repository, remote, RefUpdate("refs/tags/main", null, first, allowTags: true), "main", []));
        Assert.Equal("guard.unavailable", Assert.Throws<GuardRefusedException>(() => adapter.PrepareGuard(repository, remote,
            RefUpdate("refs/tags/main", null, second, allowTags: true), "main", [])).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuardRefusesAllowedTagsWhoseObjectsAreOutsideTheCommitScanner(bool annotated)
    {
        (string basis, _, string second) = GuardHistory();
        GitPushAdapter adapter = Adapter();
        string proposed;
        if (annotated)
        {
            Git(repository, "-c", "tag.gpgSign=false", "tag", "-a", "-m", "Release description", "candidate", second);
            proposed = Git(repository, "rev-parse", "refs/tags/candidate");
        }
        else
        {
            proposed = Git(repository, "rev-parse", basis + "^{tree}");
        }

        var refused = Assert.Throws<GuardRefusedException>(() => adapter.PrepareGuard(repository, remote,
            RefUpdate("refs/tags/candidate", proposed, null, allowTags: true), "main", []));

        Assert.Equal("guard.tag", refused.Code);
        Assert.Contains(proposed, refused.Message, StringComparison.Ordinal);
        Assert.Contains("lightweight tag", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Release description", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://github.com/Example/widget.git", "https://github.com/Example/widget.git")]
    [InlineData("https://github.com/example/Widget", "https://github.com/Example/widget.git")]
    [InlineData("https://github.com/Example/widget.git/", "https://github.com/Example/widget.git")]
    [InlineData("git@github.com:Example/widget.git", "git@github.com:Example/widget.git")]
    [InlineData("ssh://git@github.com/Example/widget.git", "ssh://git@github.com/Example/widget.git")]
    public void GuardMatchesTheRepositoryInHttpsAndSshAddresses(string address, string isolatedAddress)
    {
        var provider = new GitHubGuardDestination();
        Assert.Equal(isolatedAddress, provider.MatchGuardAddress("https://github.com/Example/widget.git", address));
    }

    [Fact]
    public void GuardAcceptsAnExactRecordedHttpsLocationOutsideGitHub()
    {
        const string address = "https://example.invalid/groups/project/source.git";
        var registry = new ProviderRegistry();
        SoftwareGuardDestinations.Register(registry);
        Assert.Equal(address, registry.GuardDestination("git")!.MatchGuardAddress(address, address));
    }

    [Theory]
    [InlineData("https://example.invalid/Example/widget.git")]
    [InlineData("https://github.com/Example/other.git")]
    [InlineData("https://github.com/Example/widget.git?branch=main")]
    [InlineData("https://github.com/Example/other/../widget.git")]
    [InlineData("https://github.com/Example%2fwidget.git")]
    [InlineData("ssh://git@github.com:2222/Example/widget.git")]
    [InlineData("https://git@github.com/Example/widget.git")]
    public void GitHubGuardProviderRejectsDifferentRemoteAddresses(string address)
    {
        var provider = new GitHubGuardDestination();
        Assert.Null(provider.MatchGuardAddress("https://github.com/Example/widget.git", address));
    }

    [Fact]
    public void GuardReadsSshRefsWithAnIsolatedNonInteractiveTransport()
    {
        const string address = "git@github.com:Example/widget.git";
        ProcessStartInfo? observed = null;
        GitPushAdapter adapter = new GitPushAdapter(info =>
        {
            if (info.ArgumentList.Contains("config")) return new(ProcessOutcome.Exited, true, 1, "", "");
            if (info.ArgumentList.Contains("check-ref-format")) return new(ProcessOutcome.Exited, true, 0, "", "");
            observed = info;
            return new(ProcessOutcome.Exited, true, 0, $"ref: refs/heads/main\tHEAD\n{UnavailableCommit}\tHEAD\n", "");
        });

        Assert.Equal("main", adapter.ObserveDefaultBranch(repository, address));
        Assert.NotNull(observed);
        Assert.Contains("protocol.allow=never", observed.ArgumentList);
        Assert.Contains("protocol.ssh.allow=always", observed.ArgumentList);
        Assert.Equal("1", observed.Environment["GIT_CONFIG_NOSYSTEM"]);
        Assert.Equal("", observed.Environment["GIT_CONFIG_GLOBAL"]);
        Assert.Equal("ssh -o BatchMode=yes", observed.Environment["GIT_SSH_COMMAND"]);
    }

    [Theory]
    [InlineData("git@github.com:Example/widget.git")]
    [InlineData("ssh://git@github.com/Example/widget.git")]
    public void GuardAdmitsAPublicPushOverSshAfterOneScanWithoutListingTheRefsAgain(string address)
    {
        (string basis, string first, string head) = GuardHistory();
        using var fixture = new ChangesFlowTests.Fixture(visibility: "public", clone: repository);
        JsonObject declaration = JsonNode.Parse(fixture.Estate.Load().ById[fixture.Product].Body.GetRawText())!.AsObject();
        JsonObject entry = declaration["changes"]!.AsObject();
        entry["provider"] = "github-pull-requests";
        string resource = entry["repository"]!.GetValue<string>();
        string product = fixture.Estate.Add("product", fixture.Estate.OperatorId, declaration.ToJsonString(), supersedes: fixture.Product).Id;
        fixture.Estate.AdmitFileSigner();
        var provider = new GitHubPullRequestProvider(info =>
        {
            Assert.Contains("github.com/Example/widget", info.ArgumentList);
            return new(ProcessOutcome.Exited, true, 0, """{"nameWithOwner":"Example/widget","visibility":"PUBLIC"}""", "");
        });
        fixture.Service.Providers.Register(provider);
        SoftwareGuardDestinations.Register(fixture.Service.Providers);
        string digest = Adapter().ObserveHistory(remote);
        fixture.Adapter.HistorySnapshot = new(digest, new("scanner", "1.2.3", digest, "findings", 1), [])
            { Findings = [new(basis, "content", "scanner-rule")] };
        ChangeResponse scan = fixture.Service.ChangesScan(new(product, fixture.Estate.OperatorId));
        Assert.NotNull(scan.Operation);

        fixture.Service.Providers.PushAdapter = new GitPushAdapter(info =>
        {
            Assert.DoesNotContain("push", info.ArgumentList);
            if (info.ArgumentList.Contains("config")) return new(ProcessOutcome.Exited, true, 1, "", "");
            if (!info.ArgumentList.Contains("ls-remote")) return BoundedProcess.Run(info, TestTiming.HangTimeout);

            string[] endpoint = info.ArgumentList.SkipWhile(argument => argument != "--").Skip(1).ToArray();
            Assert.Equal(address, endpoint[0]);
            Assert.Contains("protocol.allow=never", info.ArgumentList);
            Assert.Contains("protocol.ssh.allow=always", info.ArgumentList);
            Assert.Equal("ssh -o BatchMode=yes", info.Environment["GIT_SSH_COMMAND"]);
            Assert.True(endpoint.Length > 1, "The guard listed every ref of the remote.");
            string advertisement = Git(repository, ["ls-remote", "--", remote, .. endpoint.Skip(1)]);
            return new(ProcessOutcome.Exited, true, 0, advertisement.Length == 0 ? "" : advertisement + "\n", "");
        });
        int rangeScans = 0;
        fixture.Scanner.BeforeScan = () => rangeScans++;
        using EstateService readOnly = EstateService.OpenReadOnly(fixture.Estate.Root);
        readOnly.Providers = fixture.Service.Providers;
        GuardUpdate update = RefUpdate("refs/heads/topic", head, first);
        int records = fixture.Estate.Load().Records.Count;

        Assert.Empty(readOnly.ChangesGuard(resource, repository, address, [update], TestContext.Current.CancellationToken));
        Git(remote, "update-ref", "refs/tags/outside", basis);
        Assert.Empty(readOnly.ChangesGuard(resource, repository, address, [update], TestContext.Current.CancellationToken));
        Assert.Equal(2, rangeScans);
        Assert.Equal(records, fixture.Estate.Load().Records.Count);
    }

    [Fact]
    public void GuardFullyReadsMultiRefInputWithExactObjectIds()
    {
        string newHead = new('a', 64);
        string oldHead = new('b', 64);
        string zero = new('0', 64);
        using var input = new StringReader($"HEAD {newHead} refs/heads/new {zero}\r\n(delete) {zero} refs/heads/old {oldHead}\n");

        Assert.Collection(GitPrePushUpdates.Read(input),
            update => { Assert.Equal("new", update.Destination); Assert.Equal(newHead, update.Head); Assert.Null(update.RemoteHead); },
            update => { Assert.Equal("old", update.Destination); Assert.Null(update.Head); Assert.Equal(oldHead, update.RemoteHead); });
        Assert.Empty(GitPrePushUpdates.Read(TextReader.Null));
    }

    [Theory]
    [InlineData("refs/tags/release", "guard.tag")]
    [InlineData("refs/notes/review", "guard.ref")]
    [InlineData("refs/remotes/origin/topic", "guard.ref")]
    public void GuardRefusesATagOrOtherNonBranchEvenAfterAPrecedingValidRef(string reference, string code)
    {
        using var input = new StringReader(
            $"HEAD {UnavailableCommit} refs/heads/topic {UnsentObject}\nHEAD {UnavailableCommit} {reference} {UnsentObject}\n");
        Assert.Equal(code, Assert.Throws<GuardRefusedException>(() => GitPrePushUpdates.Read(input)).Code);
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("duplicate")]
    [InlineData("deletion marker")]
    [InlineData("invalid id")]
    [InlineData("too long")]
    public void GuardRefusesMalformedOrRepeatedProtocolLines(string invalid)
    {
        string valid = $"HEAD {UnavailableCommit} refs/heads/topic {UnsentObject}\n";
        string omittedOrMalformed = invalid switch
        {
            "incomplete" => valid.TrimEnd('\n'),
            "duplicate" => valid + valid,
            "deletion marker" => $"(delete) {UnavailableCommit} refs/heads/topic {UnsentObject}\n",
            "invalid id" => $"HEAD {UnavailableCommit} refs/heads/topic nonexistent\n",
            _ => valid + new string('a', 4097),
        };
        using var input = new StringReader(omittedOrMalformed);
        Assert.Equal("guard.ref", Assert.Throws<GuardRefusedException>(() => GitPrePushUpdates.Read(input)).Code);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CheckedWorktreePushRefusesAMissingGuardBeforeDispatch(bool removedDuringScan, bool embedded)
    {
        (string worktree, _, string head) = StartWorktree();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository);
        RegisterGuardFixture(fixture, install: removedDuringScan);
        fixture.Provider.Remote = remote;
        fixture.Service.HostsEmbedded = embedded;
        var log = new List<string>();
        fixture.Service.ChangeLog = log.Add;
        bool scanned = false;
        fixture.Service.Providers = new()
        {
            PushAdapter = Adapter(),
            SecretScanner = new WorktreeScanner((_, _) =>
            {
                scanned = true;
                var hooks = GitPushGuardHooks.Locate(repository);
                File.Delete(Path.Combine(hooks.Hooks, GitPushGuardShim.Hook));
            }),
        };
        fixture.Service.Providers.Register(fixture.Provider);

        var result = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = head, Worktree = worktree });

        const string summary = "The worktree is not a checkout of this repository's registered clone at the branch and head.";
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Status);
        string detail = Assert.Single(log);
        Assert.Contains("pre-push guard", detail, StringComparison.Ordinal);
        Assert.Equal(embedded ? detail : summary, result.Message);
        var receipt = fixture.Current("change-push");
        Assert.Equal(summary, receipt.Body.GetProperty("observed").GetProperty("summary").GetString());
        Assert.False(receipt.Body.TryGetProperty("dispatchedAt", out _));
        Assert.Equal(removedDuringScan, scanned);
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));
    }

    [Fact]
    public void CheckedWorktreePushRechecksTheGuardInsideTheIsolatedTransportHandoff()
    {
        (string worktree, _, string head) = StartWorktree();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository);
        InstallRegisteredGuard(fixture);
        fixture.Provider.Remote = remote;
        string hook = Path.Combine(GitPushGuardHooks.Locate(repository).Hooks, GitPushGuardShim.Hook);
        bool scanned = false;
        bool observedLateTarget = false;
        bool changed = false;
        bool pushed = false;
        fixture.Service.Providers = new()
        {
            PushAdapter = Adapter((info, _) =>
            {
                if (info.ArgumentList.Contains("push")) pushed = true;
                if (observedLateTarget && info.ArgumentList.Contains("--show-scope"))
                {
                    // The isolated transport has read its settings, after the late preparation observed both remote refs.
                    File.Delete(hook);
                    changed = true;
                }
                if (scanned && info.ArgumentList.Contains("ls-remote") && info.ArgumentList.Contains("refs/heads/main"))
                    observedLateTarget = true;
            }),
            SecretScanner = new WorktreeScanner((_, _) => scanned = true),
        };
        fixture.Service.Providers.Register(fixture.Provider);

        var result = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = head, Worktree = worktree });

        Assert.True(changed);
        Assert.False(pushed);
        Assert.False(result.Ok);
        Assert.Equal("known-failure", result.Status);
        Assert.False(fixture.Current("change-push").Body.TryGetProperty("dispatchedAt", out _));
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CheckedWorktreePushRefusesAStaleLauncherOrPriorContractBeforeScanAndDispatch(bool priorContract, bool replaceDuringHandoff)
    {
        (string worktree, _, string head) = StartWorktree();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository);
        InstallRegisteredGuard(fixture);
        fixture.Provider.Remote = remote;
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(repository);
        string hook = Path.Combine(location.Hooks, GitPushGuardShim.Hook);
        BindingFixture(location, hook, priorContract, out byte[] replacement);
        bool scanned = false;
        bool observedLateTarget = false;
        bool pushed = false;
        bool replaced = false;
        if (!replaceDuringHandoff) Replace();

        fixture.Service.Providers = new()
        {
            PushAdapter = Adapter((info, _) =>
            {
                if (info.ArgumentList.Contains("push")) pushed = true;
                if (replaceDuringHandoff && observedLateTarget && info.ArgumentList.Contains("--show-scope")) Replace();
                if (scanned && info.ArgumentList.Contains("ls-remote") && info.ArgumentList.Contains("refs/heads/main"))
                    observedLateTarget = true;
            }),
            SecretScanner = new WorktreeScanner((_, _) => scanned = true),
        };
        fixture.Service.Providers.Register(fixture.Provider);

        var result = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = head, Worktree = worktree });

        Assert.True(replaced);
        Assert.Equal(replaceDuringHandoff, scanned);
        Assert.False(pushed);
        Assert.Equal("known-failure", result.Status);
        Assert.False(fixture.Current("change-push").Body.TryGetProperty("dispatchedAt", out _));
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));

        void Replace()
        {
            if (replaced) return;
            File.WriteAllBytes(hook, replacement);
            replaced = true;
        }
    }

    private static void BindingFixture(GitPushGuardHooks.Location location, string hook, bool priorContract, out byte[] replacement)
    {
        byte[] current = File.ReadAllBytes(hook);
        var binding = Assert.IsType<GitPushGuardShim.Binding>(GitPushGuardShim.ReadBinding(current));
        if (priorContract)
        {
            string script = Encoding.UTF8.GetString(current).Replace($"push guard contract {GitPushGuardShim.Contract}\n",
                "push guard contract 2\n", StringComparison.Ordinal);
            if (OperatingSystem.IsWindows())
            {
                script = script.Replace("MSYS2_ARG_CONV_EXCL='*' exec ", "exec ", StringComparison.Ordinal);
                script = script.Insert(script.IndexOf("if [", StringComparison.Ordinal), "export MSYS2_ARG_CONV_EXCL='*'\n");
            }
            replacement = Encoding.UTF8.GetBytes(script);
        }
        else
        {
            string old = Path.Combine(location.Root, OperatingSystem.IsWindows() ? "old launcher.exe" : "old launcher");
            File.WriteAllText(old, "#!/bin/sh\nexit 0\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(old, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            replacement = GitPushGuardShim.CreateClone([old], binding.Estate!, binding.Repository!, location.Identity, savedHookIdentity: null);
        }
        Assert.NotNull(GitPushGuardShim.ReadBinding(replacement));
    }

    [Fact]
    public void AGuardedWorktreeStillRequiresAVerifiedRegistration()
    {
        (string worktree, _, string head) = StartWorktree();
        using var fixture = new ChangesFlowTests.Fixture(clone: repository);
        string resource = Assert.Single(ProductChanges.Read(fixture.Estate.Load().ById[fixture.Product].Body)!).Repository;
        GitPushGuardHooks.Install(GitPushGuardHooks.Locate(repository), fixture.Estate.Root, resource, [Environment.ProcessPath!], false);
        fixture.Provider.Remote = remote;
        bool scanned = false;
        fixture.Service.Providers = new()
        {
            PushAdapter = Adapter(),
            SecretScanner = new WorktreeScanner((_, _) => scanned = true),
        };
        fixture.Service.Providers.Register(fixture.Provider);

        var result = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = head, Worktree = worktree });

        Assert.False(scanned);
        Assert.Equal("known-failure", result.Status);
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));
    }

    [Theory]
    [InlineData("pull_request_target", "forbidden trigger")]
    [InlineData("push", "full commit SHA")]
    public void TheGuardCheckedPushAndCiJudgeTheSameCommittedWorkflow(string trigger, string diagnostic)
    {
        Git(repository, "init", "--initial-branch=main");
        const string relativeAllowList = ".github/workflows/actions.allow";
        const string relativeWorkflow = ".github/workflows/build.yml";
        string workflow = Path.Combine(repository, relativeWorkflow);
        Directory.CreateDirectory(Path.GetDirectoryName(workflow)!);
        string pin = new('a', 40);
        File.WriteAllText(Path.Combine(repository, relativeAllowList), $"example/action@{pin}\n");
        Git(repository, "add", "--", relativeAllowList);
        Git(repository, "commit", "-m", "Approve one action");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "-b", "work/change");
        string badPin = trigger == "push" ? "v1" : pin;
        File.WriteAllText(workflow, Workflow(trigger, badPin));
        Git(repository, "add", "--", relativeWorkflow);
        Git(repository, "commit", "-m", "Add a workflow that does not pass policy");
        string bad = Git(repository, "rev-parse", "HEAD");
        File.WriteAllText(workflow, Workflow("push", pin));

        using var fixture = new ChangesFlowTests.Fixture(clone: repository);
        fixture.Provider.Remote = remote;
        var adapter = Adapter();
        fixture.Service.Providers.PushAdapter = adapter;
        fixture.Service.Providers.RegisterIfAbsent(new GuardJudgmentTests.MemoryGuardDestination(fixture.Provider));
        string resource = fixture.Entry("code")["repository"]!.GetValue<string>();
        using EstateService guard = EstateService.OpenReadOnly(fixture.Estate.Root);
        guard.Providers = fixture.Service.Providers;

        ChangeResponse refused = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = bad });
        Assert.Equal("change.workflow-policy", refused.Problem?.Code);
        Assert.Contains(diagnostic, refused.Message, StringComparison.OrdinalIgnoreCase);
        GuardRefusedException refusal = Assert.Throws<GuardRefusedException>(() =>
            guard.ChangesGuard(resource, repository, remote, [RefUpdate("refs/heads/work/change", bad, null)],
                TestContext.Current.CancellationToken));
        Assert.Equal("guard.workflow", refusal.Code);
        Assert.Contains(diagnostic, refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(diagnostic, adapter.CheckWorkflowTree(repository, bad, relativeAllowList), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));

        Git(repository, "add", "--", relativeWorkflow);
        Git(repository, "commit", "-m", "Use a permitted trigger and exact allowed pin");
        string good = Git(repository, "rev-parse", "HEAD");
        Assert.Null(adapter.CheckWorkflowTree(repository, good, relativeAllowList));
        Assert.Empty(guard.ChangesGuard(resource, repository, remote, [RefUpdate("refs/heads/work/change", good, null)],
            TestContext.Current.CancellationToken));
        ChangeResponse accepted = fixture.Service.ExerciseCheckedPush(fixture.Push with { Head = good });
        Assert.True(accepted.Ok, accepted.Message);
        Assert.Equal(good, Git(remote, "rev-parse", "refs/heads/work/change"));

        static string Workflow(string workflowTrigger, string actionPin) => $$"""
            on: {{workflowTrigger}}
            permissions: {}
            jobs:
              check:
                runs-on: ubuntu-latest
                steps:
                  - uses: example/action@{{actionPin}}
            """;
    }

    // The same order from a linked worktree: the workflow at the exact commit first, then the scan of the repository's present location.
    [Fact]
    public void ACheckedPushFromALinkedWorktreeRequiresWorkflowPolicyBeforeTheHistoryScan()
    {
        (string worktree, _, _) = StartWorktree();
        string bad = CommitWorkflow("pull_request_target");
        using var fixture = new ChangesFlowTests.Fixture(visibility: "public", clone: repository);
        fixture.Provider.Remote = remote;
        fixture.Provider.Memory.HostVisibility = RepositoryVisibility.Public;
        fixture.Service.Providers.PushAdapter = Adapter();
        fixture.Service.Providers.SecretScanner = new WorktreeScanner((_, _) => { });
        var signer = fixture.Estate.AdmitFileSigner();
        InstallRegisteredGuard(fixture);
        ChangeResponse scanned = fixture.Service.ChangesScan(new(fixture.Product, fixture.Estate.OperatorId));
        Assert.True(scanned.Ok, scanned.Message);

        // The recorded location changed after that scan, so the repository needs one of its own.
        var scannedRepository = Assert.Single(fixture.Estate.Load().Current("resource"));
        JsonObject body = JsonNode.Parse(scannedRepository.Body.GetRawText())!.AsObject();
        body["location"]!["url"] = "https://github.com/Example/widget";
        fixture.Estate.SetClock(DateTimeOffset.UtcNow);
        string resource = fixture.Estate.Add("resource", fixture.Estate.OperatorId, body.ToJsonString(), supersedes: scannedRepository.Id, signer: signer).Id;
        using (RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(fixture.Estate.Estate.Id))
            inventory.Register(resource, repository, scannedRepository.Id, GitPushGuardHooks.Locate(repository).Identity);
        JsonObject entry = fixture.Entry("code");
        entry["repository"] = resource;
        ChangesPushRequest push = fixture.Push with { Product = fixture.Declare(fixture.Product, entry), Worktree = worktree };

        ChangeResponse policyRefusal = fixture.Service.ExerciseCheckedPush(push with { Head = bad });

        Assert.Equal("change.workflow-policy", policyRefusal.Problem?.Code);
        Assert.Contains("forbidden trigger", policyRefusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));

        string good = CommitWorkflow("push");
        ChangeResponse historyRefusal = fixture.Service.ExerciseCheckedPush(push with { Head = good });

        Assert.Equal("change.public-unscanned", historyRefusal.Problem?.Code);
        Assert.Empty(Git(remote, "for-each-ref", "refs/heads/work"));

        scanned = fixture.Service.ChangesScan(new(push.Product, fixture.Estate.OperatorId));
        Assert.True(scanned.Ok, scanned.Message);
        ChangeResponse pushed = fixture.Service.ExerciseCheckedPush(push with
        {
            Head = good, Reconciliation = "The push was refused before it started. One completed scan is on record now.",
        });

        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(good, Git(remote, "rev-parse", "refs/heads/work/change"));
        Assert.Equal("refs/heads/main", Git(repository, "symbolic-ref", "HEAD"));

        string CommitWorkflow(string trigger)
        {
            string workflows = Path.Combine(worktree, ".github", "workflows");
            Directory.CreateDirectory(workflows);
            File.WriteAllText(Path.Combine(workflows, "actions.allow"), string.Empty);
            File.WriteAllText(Path.Combine(workflows, "build.yml"), $"on: {trigger}\npermissions: {{}}\njobs: {{}}\n");
            Git(worktree, "add", ".");
            Git(worktree, "commit", "-m", "Build on " + trigger);
            return Git(worktree, "rev-parse", "HEAD");
        }
    }

    private (string Basis, string First, string Second) GuardHistory()
    {
        Git(repository, "init", "--initial-branch=main");
        Git(repository, "commit", "--allow-empty", "-m", "Initial content");
        string basis = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "-b", "topic");
        Git(repository, "commit", "--allow-empty", "-m", "First topic change");
        string first = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "main");
        Git(directory, "clone", "--bare", "--no-hardlinks", "--", repository, remote);
        Git(repository, "checkout", "topic");
        Git(repository, "commit", "--allow-empty", "-m", "Second topic change");
        string second = Git(repository, "rev-parse", "HEAD");
        Git(repository, "checkout", "main");
        return (basis, first, second);
    }

    private static GitGuardUpdate RefUpdate(string reference, string? head, string? remoteHead, bool allowTags = false)
    {
        string local = head is null ? "(delete)" : "HEAD";
        using var input = new StringReader($"{local} {head ?? UnsentObject} {reference} {remoteHead ?? UnsentObject}\n");
        return Assert.Single(GitPrePushUpdates.Read(input, includeTags: allowTags));
    }

    private void InstallRegisteredGuard(ChangesFlowTests.Fixture fixture) => RegisterGuardFixture(fixture, install: true);

    private void RegisterGuardFixture(ChangesFlowTests.Fixture fixture, bool install)
    {
        string resource = Assert.Single(ProductChanges.Read(fixture.Estate.Load().ById[fixture.Product].Body)!).Repository;
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(repository);
        using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(fixture.Estate.Estate.Id);
        if (install) GitPushGuardHooks.Install(location, fixture.Estate.Root, resource, [Environment.ProcessPath!], false);
        inventory.Register(resource, repository, resource, location.Identity);
    }
}
