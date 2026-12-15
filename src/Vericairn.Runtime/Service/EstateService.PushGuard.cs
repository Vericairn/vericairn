// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // The hook has no API endpoint, signing plan, operation record, or host write. One record judgment serves the whole batch.
    internal IReadOnlyList<string> ChangesGuard(string repository, string directory, string address, IReadOnlyList<GuardUpdate> updates,
        CancellationToken cancellationToken = default) =>
        PushGuardCancellation.Run(() => JudgePushGuard(repository, directory, address, updates, cancellationToken), cancellationToken);

    private List<string> JudgePushGuard(string repository, string directory, string address, IReadOnlyList<GuardUpdate> updates,
        CancellationToken cancellationToken)
    {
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

        JsonElement location = GuardLocation(resource);
        GuardDestination[] destinations = [.. Providers.GuardDestinationProviders
            .Select(candidate => (Provider: candidate, Location: candidate.GuardDestination(location)))
            .Where(match => match.Location is not null)
            .Select(match => new GuardDestination(match.Provider, match.Location!))];
        ChangeConfiguration? declaration = GuardDeclaration(model, resource, destinations);
        (string expected, IGuardDestinationProvider? provider) = declaration is null
            ? UndeclaredGuardRemote(location, destinations)
            : (declaration.Provider.PushRemote(declaration.Destination), declaration.Provider as IGuardDestinationProvider);
        IPushGuardAdapter adapter = Providers.PushAdapter as IPushGuardAdapter
            ?? throw new GuardRefusedException("guard.unavailable", "The checked push adapter is unavailable.");
        string remote = provider?.MatchGuardAddress(expected, address) ?? adapter.GuardRemote(directory, expected, address);
        if (updates.Count == 0) return [];
        string target = declaration?.Target ?? adapter.ObserveDefaultBranch(directory, remote);
        string destination = declaration?.Destination ?? expected;
        string coverageRepository = declaration?.Repository.Id ?? resource.Id;
        RecordEnvelope disclosureRepository = declaration?.Repository is { } declared
            && EstateModel.BodyString(declared, "visibility") == "public" ? declared : resource;
        CommitMessages.Settings settings = CommitMessages.In(model, DateTimeOffset.UtcNow);
        var warnings = new List<string>();
        foreach (GuardUpdate update in updates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] covered = [.. PushCoverage.Covering(model, coverageRepository, destination, update.Destination, target).Select(c => c.Head)];
            PushPlan? plan = adapter.PrepareGuard(directory, remote, update, target, covered);
            if (plan is null && update.Head is null) continue;
            if (plan is null || plan.Head != update.Head || plan.RemoteHead != update.RemoteHead || plan.Branch != update.Destination
                || plan.Target != target || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead))
                throw new GuardRefusedException("guard.unavailable", "The checked push adapter could not verify the exact push range. Refresh the clone and retry.");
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

    private sealed record GuardDestination(IGuardDestinationProvider Provider, GuardRepositoryLocation Location);

    private ChangeConfiguration? GuardDeclaration(EstateModel model, RecordEnvelope resource, IReadOnlyList<GuardDestination> destinations)
    {
        (RecordEnvelope Product, ProductChangeDeclaration Entry)? selected = null;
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
                if (!sameResource && !destinations.Any(match => match.Location.Identity == match.Provider.GuardDestination(GuardLocation(declared))?.Identity))
                    continue;
                if (selected is not null)
                    throw new GuardRefusedException("guard.unavailable", "More than one declaration applies to this repository. Resolve the declaration conflict and retry.");
                selected = (product, entry);
            }
        }
        return selected is { } entryMatch
            ? ChangeConfigurationFor(model, entryMatch.Product.Id, entryMatch.Entry.Key, currentDeclaration: true)
            : null;
    }

    private static (string Address, IGuardDestinationProvider? Provider) UndeclaredGuardRemote(JsonElement location,
        IReadOnlyList<GuardDestination> destinations)
    {
        if (destinations.Count > 1)
            throw new GuardRefusedException("guard.remote", "More than one provider identifies the repository. Declare its provider before pushing.");
        if (destinations.Count == 1) return (destinations[0].Location.Address, destinations[0].Provider);
        if (ChangeText(location, "url") is string url) return (url, null);
        throw new GuardRefusedException("guard.remote", "The repository resource has no usable network address. Record its location before pushing.");
    }

    private static JsonElement GuardLocation(RecordEnvelope resource) =>
        resource.Body.TryGetProperty("location", out JsonElement location) ? location : default;
}
