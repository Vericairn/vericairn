// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Cli;

/// <summary>
/// What this distribution ships beside the foundation: the GitHub provider (releases, pull requests, the security-advisory reader and, from 0.9.4, the GitHub Discussions progress target), the git adapter with its isolated workspaces and git-file
/// source for living documents of other repositories, and the software pack's coding-agent launchers, registered as available. Being
/// available selects nothing: a release goes through the provider its product declares or its request names, and a provider with
/// no implementation here is refused. Registration keeps an implementation already registered (tests register in-memory ones).
/// </summary>
internal static class Composition
{
    /// <summary>Registers the shipped implementations unless the registry already holds one for the same provider or adapter.</summary>
    public static void Register(ProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.VericairnReleases ??= Vericairn.Providers.GitHub.Releases.GitHubReleaseSource.Default;
        registry.RegisterIfAbsent(new GitHubReleaseProvider());
        registry.RegisterReleaseAdmissionIfAbsent(GitHubReleaseProvider.ProviderId, new SoftwareReleaseAdmission());
        SoftwareVerificationConfirmation.Register(registry, () =>
            registry.Release(GitHubReleaseProvider.ProviderId) is GitHubReleaseProvider provider ? provider.ConfirmVerificationRun : null);
        registry.RegisterIfAbsent(new GitHubPullRequestProvider());
        registry.RegisterIfAbsent(new GitHubSecurityAdvisoryReader());
        registry.RegisterIfAbsent(new GitHubDiscussionsTarget());
        registry.RegisterIfAbsent(new ProgressFileTarget());
        registry.RegisterIfAbsent(new ProgressWebhookTarget());
        registry.RegisterIfAbsent(Vericairn.Providers.NuGet.NuGetRegistryProvider.Default);
        registry.PushAdapter ??= new GitPushAdapter { GuardCommandLine = GuardManagement.CommandLine };
        registry.SecretScanner ??= new GitleaksScanner();
        registry.RecordCommitAdapter ??= new GitRecordCommitAdapter();
        registry.RegisterIfAbsent(new GitCommandAdapter(new GitWorktreeWorkspaces(GuardManagement.CommandLine)));
        SoftwareGuardDestinations.Register(registry);
        if (registry.PushAdapter is GitPushAdapter push)
            SoftwareEffectReviews.Register(registry, push.InspectOutgoing, push.ResolveReviewCheckout);
        else SoftwareEffectReviews.Register(registry);
        registry.RegisterIfAbsent(new ClaudeCodeLauncher());
        registry.RegisterIfAbsent(new CodexLauncher());
        registry.RegisterIfAbsent(new GenericLauncher());
        Records.Estate.DocumentSources.Register(new GitFileSource(SoftwareCompanionSources.Select));
        SoftwareCompanions.Register();
        registry.Prompts.Register(SoftwarePrompts.All);
        Runtime.Policies.PolicySources.RepositorySource ??= new GitPolicySource();
        Runtime.Policies.PolicySources.Register(ReferenceCoverage.Registration(Runtime.Policies.PolicySources.Digest(typeof(ReferenceInventory).Assembly)));
    }
}
