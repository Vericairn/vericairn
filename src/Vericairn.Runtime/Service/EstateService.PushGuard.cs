// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // The hook has no API endpoint, signing plan, operation record, or host write. One record judgment serves the whole batch.
    internal IReadOnlyList<string> ChangesGuard(string repository, string directory, string address, TextReader updates,
        CancellationToken cancellationToken = default) =>
        PushGuardCancellation.Run(() => JudgePushGuard(repository, directory, address, updates, cancellationToken), cancellationToken);

    private List<string> JudgePushGuard(string repository, string directory, string address, TextReader updates,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<GuardRefUpdate> refs = GuardRefUpdate.Read(updates);
        cancellationToken.ThrowIfCancellationRequested();
        (EstateModel model, IReadOnlyList<RecordFile> files) = session.LoadWithFiles();
        if (CheckedChangeUpgrade.InventoryRecoveryCandidate(model) is not null)
            throw new GuardRefusedException("guard.unavailable", CheckedChangeUpgrade.InventoryRequired);
        if (ActingRefusal.BeforeActing(model, "judging the push") is { } invalid)
            throw new GuardRefusedException("guard.unavailable", invalid.Message);
        if (!model.ById.TryGetValue(repository, out RecordEnvelope? named)
            || model.Latest(named) is not { Type: "resource" } resource || EstateModel.BodyString(resource, "kind") != "repository"
            || !model.IsCurrent(resource))
            throw new GuardRefusedException("guard.remote", "The hook's repository resource is unavailable. Check the registration with vericairn doctor.");

        ChangeConfiguration? declaration = GuardDeclaration(model, resource);
        string expected = declaration is null ? UndeclaredGuardRemote(resource) : declaration.Provider.PushRemote(declaration.Destination);
        IPushGuardAdapter adapter = Providers.PushAdapter as IPushGuardAdapter
            ?? throw new GuardRefusedException("guard.unavailable", "The Git push adapter is unavailable.");
        string remote = adapter.GuardRemote(directory, expected, address);
        if (refs.Count == 0) return [];
        string target = declaration?.Target ?? adapter.ObserveDefaultBranch(directory, remote);
        string destination = declaration?.Destination ?? expected;
        string coverageRepository = declaration?.Repository.Id ?? resource.Id;
        RecordEnvelope disclosureRepository = declaration?.Repository is { } declared
            && EstateModel.BodyString(declared, "visibility") == "public" ? declared : resource;
        CommitMessages.Settings settings = CommitMessages.In(model, DateTimeOffset.UtcNow);
        var warnings = new List<string>();
        foreach (GuardRefUpdate update in refs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] covered = [.. PushCoverage.Covering(model, coverageRepository, destination, update.Branch, target).Select(c => c.Head)];
            PushPlan? plan = adapter.PrepareGuard(directory, remote, update, target, covered);
            if (plan is null && update.Head is null) continue;
            if (plan is null || plan.Head != update.Head || plan.RemoteHead != update.RemoteHead || plan.Branch != update.Branch
                || plan.Target != target || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead))
                throw new GuardRefusedException("guard.unavailable", "The Git adapter could not verify the exact push range. Refresh the clone and retry.");
            cancellationToken.ThrowIfCancellationRequested();
            ISecretScanner scanner = Providers.SecretScanner
                ?? throw new GuardRefusedException("guard.scan", $"The required secret scan for commit `{plan.Head}` is unavailable. Install the supported gitleaks version and retry.");
            SecretScan? scan = null;
            try
            {
                scan = scanner.Scan(directory, plan);
                cancellationToken.ThrowIfCancellationRequested();
                RequirePassingScan(scan, plan);
            }
            catch (ProviderRefusedException error)
            {
                string detail = scan?.Verdict switch
                {
                    "unavailable" => "The required gitleaks version could not be run. Install a supported version and retry.",
                    "findings" => "The scan found a possible secret. Review the covered range before retrying.",
                    "incomplete" => "The scanner could not read the complete range. Check the clone and scanner before retrying.",
                    _ => error.Message,
                };
                throw new GuardRefusedException("guard.scan", $"Commit `{plan.Head}` could not pass the required secret scan. {detail}");
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                (_, string? warning) = CheckPushMessages(settings, adapter, directory, plan, guarded: true);
                if (warning is not null) warnings.Add(warning);
            }
            catch (ProviderRefusedException error)
            {
                throw new GuardRefusedException("guard.message", error.Message);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                RefuseHeldDisclosure(model, disclosureRepository, declaration?.Product.Id, adapter, directory, plan);
                RefusePublicOutsideRecords(disclosureRepository, adapter, directory, plan, (model, files));
            }
            catch (ProviderRefusedException error)
            {
                throw new GuardRefusedException("guard.disclosure", $"Commit `{plan.Head}`. {error.Message}");
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return warnings;
    }

    private ChangeConfiguration? GuardDeclaration(EstateModel model, RecordEnvelope resource)
    {
        (RecordEnvelope Product, ProductChangeDeclaration Entry)? selected = null;
        string? github = GuardGitHubLocation(resource);
        foreach (RecordEnvelope product in model.Current("product"))
        {
            IReadOnlyList<ProductChangeDeclaration> entries = ProductChanges.Read(product.Body)
                ?? throw new GuardRefusedException("guard.unavailable", "A current product's checked-change declaration is unreadable.");
            foreach (ProductChangeDeclaration entry in entries)
            {
                if (!model.ById.TryGetValue(entry.Repository, out RecordEnvelope? declared))
                    throw new GuardRefusedException("guard.unavailable", "A checked-change declaration names an unavailable repository.");
                bool sameResource = ProductChanges.RepositoryKeys(model, resource, entry.Provider)
                    .Intersect(ProductChanges.RepositoryKeys(model, declared, entry.Provider)).Any();
                if (!sameResource && (github is null
                    || !string.Equals(github, GuardGitHubLocation(declared), StringComparison.OrdinalIgnoreCase))) continue;
                if (selected is not null)
                    throw new GuardRefusedException("guard.unavailable", "More than one declaration applies to this repository. Resolve the declaration conflict and retry.");
                selected = (product, entry);
            }
        }
        return selected is { } match
            ? ChangeConfigurationFor(model, match.Product.Id, match.Entry.Key, currentDeclaration: true)
            : null;
    }

    private string UndeclaredGuardRemote(RecordEnvelope resource)
    {
        if (SecurityReportRules.GitHubLocation(resource) is string github && Providers.PullRequests("github") is { } provider)
            return provider.PushRemote(github);
        if (resource.Body.TryGetProperty("location", out var location) && ChangeText(location, "url") is string url) return url;
        throw new GuardRefusedException("guard.remote", "The repository resource has no usable network address. Record its location before pushing.");
    }

    private static string? GuardGitHubLocation(RecordEnvelope resource)
    {
        if (SecurityReportRules.GitHubLocation(resource) is string named) return named;
        if (!resource.Body.TryGetProperty("location", out var location) || ChangeText(location, "url") is not string address
            || !Uri.TryCreate(address, UriKind.Absolute, out Uri? url) || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort
            || !url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || url.UserInfo.Length != 0
            || url.Query.Length != 0 || url.Fragment.Length != 0) return null;
        string repository = url.AbsolutePath.Trim('/');
        if (repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repository = repository[..^4];
        return Patterns.GitHubRepository.IsMatch(repository) ? repository : null;
    }
}
