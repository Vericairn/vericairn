// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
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

        GuardDeclaration? declaration = FindGuardDeclaration(model, resource);
        (GuardDestination expected, IGuardDestinationProvider provider) = declaration is null
            ? UndeclaredGuardRemote(GuardLocation(resource))
            : (declaration.Destination, declaration.Provider);
        IPushGuardAdapter adapter = Providers.PushAdapter as IPushGuardAdapter
            ?? throw new GuardRefusedException("guard.unavailable", "The checked push adapter is unavailable.");
        string remote = provider.MatchGuardAddress(expected.Address, address)
            ?? throw new GuardRefusedException("guard.remote", "The push address does not name the registered repository. Push to its declared remote.");
        CommitMessages.Settings estate = CommitMessages.In(model, DateTimeOffset.UtcNow);
        CheckedChangeSettings repositorySettings = declaration?.Entry.Settings ?? CheckedChangeSettings.Default;
        string? key = declaration?.Entry.Key;
        IReadOnlyList<CheckedChangeRelaxation> relaxations = repositorySettings.EffectiveRelaxations(estate);
        var approvals = relaxations.ToDictionary(approval => approval.Setting, StringComparer.Ordinal);
        GuardRules rules = Providers.CheckedChangeGuardRules?.Invoke(repositorySettings) ?? GuardRules.Default;
        adapter.RequireSupportedUpdates(updates, rules);
        if (updates.Count == 0) return [];
        string target = declaration?.Entry.Target ?? adapter.ObserveDefaultTarget(directory, remote);
        adapter.RequireTargetUntouched(updates, target);
        string destination = declaration?.Destination.DeclarationKey ?? expected.Address;
        string coverageRepository = declaration?.Repository.Id ?? resource.Id;
        RecordEnvelope effectiveRepository = declaration?.EffectiveRepository ?? resource;
        bool effectivePublic = EstateModel.BodyString(effectiveRepository, "visibility") == "public";
        bool hookPublic = EstateModel.BodyString(resource, "visibility") == "public";
        RecordEnvelope? publicRepository = effectivePublic ? effectiveRepository : hookPublic ? resource : null;
        var additionalPublic = publicRepository is null ? FindPublicGuardRepository(model, provider, expected,
            resource.Id == effectiveRepository.Id ? [resource] : [resource, effectiveRepository], cancellationToken) : null;
        publicRepository ??= additionalPublic?.Repository;
        bool recordedPublic = publicRepository is not null;
        // The declaration still governs coverage. History receipts belong to the resource that records public visibility.
        RecordEnvelope historyRepository = publicRepository ?? effectiveRepository;
        IPullRequestProvider? hostProvider = Providers.PullRequests(provider.Provider);
        bool usesHostVisibility = provider.UsesHostVisibility || hostProvider is not null;
        ChangeVisibility visibility = hostProvider is not null && expected.VisibilityKey is { } visibilityKey
            ? ChangeVisibility.Observe(hostProvider, visibilityKey, recordedPublic, cancellationToken)
            : new(recordedPublic, RepositoryVisibility.Unavailable);
        cancellationToken.ThrowIfCancellationRequested();
        string historyDestination = expected.DeclarationKey ?? expected.VisibilityKey ?? expected.Address;
        string historySelection = declaration is { } selected && historyRepository.Id == effectiveRepository.Id
            ? $"--repository {selected.Entry.Key} --product {selected.Product.Id}"
            : $"--repository {historyRepository.Id}";
        if (historyRepository.Id != effectiveRepository.Id)
        {
            HistoryDestination scanDestination;
            try { scanDestination = additionalPublic?.Destination ?? RepositoryHistoryDestination(model, historyRepository); }
            catch (ProviderRefusedException error) { throw new GuardRefusedException("guard.remote", error.Message, error); }
            if (scanDestination.ProviderId != provider.Provider || provider.MatchGuardAddress(expected.Address, scanDestination.Remote) is null)
                throw new GuardRefusedException("guard.remote", "Align the public resource's repository location with the checked-change declaration before pushing.");
            // The receipt keeps the name of the scanned resource. Advertisement checks still use the actual push address.
            historyDestination = scanDestination.Name;
        }
        if (visibility.Mismatch is { } mismatch)
            throw new GuardRefusedException(mismatch.Code, mismatch.Message
                + $" Run {HistoryScanCommand(model, historySelection)}, and revise the resource to public after a passing scan. "
                + PrivateHistoryAdvice + " Until the host and the record agree, the guard refuses a deletion too.");
        bool applyPublicHold = recordedPublic || usesHostVisibility && visibility.ApplyPublicHold;
        // The hook or declaration still identifies an estate clone for the outside-record check.
        RecordEnvelope disclosureRepository = effectivePublic ? effectiveRepository : resource;
        var warnings = new List<string>();
        var applied = new HashSet<string>(StringComparer.Ordinal);
        string? optional = rules.OptionalChecksExemption;
        if (optional is not null)
        {
            if (!approvals.ContainsKey(optional))
                throw new GuardRefusedException("guard.unavailable", "The push guard reported an unapproved relaxation. Review the repository settings.");
            applied.Add(optional);
        }
        CommitMessages.Settings settings = optional is not null ? CommitMessages.Settings.None
            : key is null ? estate : repositorySettings.Messages(estate, key);
        foreach (GuardUpdate update in updates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GuardPreparation prepared = adapter.PrepareGuard(directory, remote, update, target,
                () => [.. PushCoverage.Covering(model, coverageRepository, destination, update.Destination, target).Select(c => c.Head)],
                rules);
            if (prepared.AppliedRelaxations.Any(setting => !approvals.ContainsKey(setting)))
                throw new GuardRefusedException("guard.unavailable", "The push guard adapter reported an unapproved relaxation. Review the repository settings.");
            applied.UnionWith(prepared.AppliedRelaxations);
            PushPlan? plan = prepared.Plan;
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
                    // The scan reads the commits' texts too (FIX-250), and its answer does not say where the finding is.
                    "findings" => "The scan found a possible secret in the covered range. Review its files and each commit's message, author and committer. "
                        + "If the secret is in a message or an author, change that commit before it is pushed."
                        + (plan.RemoteHead is null ? string.Empty : " If the remote branch already holds the commit, revoke the credential first, then push the corrected commits on a new branch."),
                    "incomplete" => "The scanner could not read the complete range. Check the clone and scanner before retrying.",
                    _ => error.Message,
                };
                throw new GuardRefusedException("guard.scan", $"Commit `{plan.Head}` could not pass the required secret scan. {detail}");
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var (messages, findings) = CheckPushMessages(settings, adapter, directory, plan, guarded: true);
                if (optional is null && approvals.ContainsKey(CheckedChangeSettings.TrailerSetting) && RequiresWaivedTrailer(estate, messages))
                    applied.Add(CheckedChangeSettings.TrailerSetting);
                if (MessageWarning(key, settings, relaxations, findings) is string warning)
                    warnings.Add(warning + " The change was permitted by the guard.");
            }
            catch (ProviderRefusedException error)
            {
                throw new GuardRefusedException("guard.message", error.Message);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                RefuseHeldDisclosure(model, disclosureRepository, declaration?.Product.Id, adapter, directory, plan,
                    prepared.PublishedName, treatAsPublic: applyPublicHold);
                RefusePublicOutsideRecords(disclosureRepository, adapter, directory, plan, (model, files),
                    treatAsPublic: recordedPublic || visibility.Host == RepositoryVisibility.Public);
            }
            catch (ProviderRefusedException error)
            {
                throw new GuardRefusedException("guard.disclosure", $"Commit `{plan.Head}`. {error.Message}");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (adapter is IPushPolicySource source)
            {
                PushPolicyCheck? policy = source.PolicyForPush(expected.Address, declaration?.Entry, out string? appliedRelaxation);
                if (appliedRelaxation is not null)
                {
                    if (!approvals.ContainsKey(appliedRelaxation))
                        throw new GuardRefusedException("guard.unavailable", "The push policy reported an unapproved relaxation. Review the repository settings.");
                    applied.Add(appliedRelaxation);
                }
                if (policy is not null && PushPolicy.Check(policy, directory, plan) is string policyFailure)
                    throw new GuardRefusedException(policy.GuardRefusalCode, $"Commit `{plan.Head}`. {policyFailure}");
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        // The scan's record is written into the estate. A push of the estate's own clone takes it along when a commit of the branch holds it.
        // A deletion carries no commit, and the clone of another repository does not have the record.
        string again = SameAbsoluteDirectory(Root, directory) && updates.Any(update => update.Head is not null) ? "commit its record on this branch, then push again" : "push again";
        if (UnscannedPublicPush(model, historyRepository, provider.Provider, historyDestination, historySelection, again) is { } historyProblem)
            throw new GuardRefusedException(historyProblem.Code, historyProblem.Message);
        cancellationToken.ThrowIfCancellationRequested();
        if (warnings.Count != 0)
        {
            string[] notices = [.. WarningApprovals(settings, relaxations).Select(approval =>
                GuardRelaxation(CheckedChangeSettings.BlockedTermsSetting, approval.Reason, approval.Decision, approval.Policy))];
            warnings[^1] = string.Join(" ", new[] { warnings[^1] }.Concat(notices));
        }
        foreach (string setting in applied.Order(StringComparer.Ordinal))
        {
            CheckedChangeRelaxation approval = approvals[setting];
            warnings.Add(GuardRelaxation(setting, approval.Reason, approval.Decision));
        }
        if (usesHostVisibility && visibility.Host == RepositoryVisibility.Unavailable)
        {
            const string notice = "The repository host's visibility could not be read. The public disclosure hold was applied.";
            warnings.Add(notice + (expected.VisibilityKey is not null
                ? " Configure access or sign in through the host's provider, then retry."
                : " Check visibility at the repository host. If it is public, scan its history and revise its record."));
        }
        return warnings;
    }

    private static string GuardRelaxation(string setting, string? reason, string? decision, string? policy = null) =>
        ChangeRelaxationSummary(setting, decision, policy)
        + (SafeChangeRelaxationReason(reason) is { } safe ? " " + safe : string.Empty);

    private sealed record GuardDeclaration(RecordEnvelope Product, RecordEnvelope Repository, RecordEnvelope EffectiveRepository,
        ProductChangeDeclaration Entry, IGuardDestinationProvider Provider, GuardDestination Destination);

    private GuardDeclaration? FindGuardDeclaration(EstateModel model, RecordEnvelope resource)
    {
        GuardDeclaration? selected = null;
        JsonElement location = GuardLocation(resource);
        foreach (RecordEnvelope product in model.Current("product"))
        {
            IReadOnlyList<ProductChangeDeclaration> entries = ProductChanges.Read(product.Body)
                ?? throw new GuardRefusedException("guard.unavailable", "A current product's checked-change declaration is unreadable.");
            foreach (ProductChangeDeclaration entry in entries)
            {
                if (!model.ById.TryGetValue(entry.Repository, out RecordEnvelope? declared))
                    throw new GuardRefusedException("guard.unavailable", "A checked-change declaration names an unavailable repository.");
                IGuardDestinationProvider provider = Providers.GuardDestination(entry.Provider)
                    ?? throw new GuardRefusedException("guard.unavailable", "A checked-change declaration names a provider without an installed guard destination capability.");
                JsonElement declaredLocation = GuardLocation(declared);
                // Resource lineage binds the exact declaration. Only its pack decides whether a different resource is an alias.
                if (model.Latest(declared).Id != resource.Id && !provider.LocationsMatch(location, declaredLocation))
                    continue;
                if (selected is not null)
                    throw new GuardRefusedException("guard.unavailable", "More than one declaration applies to this repository. Resolve the declaration conflict and retry.");
                // A same-location revision supplies current visibility without changing the declaration or the push coverage pin.
                if (declared.Type != "resource" || EstateModel.BodyString(declared, "kind") != "repository"
                    || CurrentChangeResource(model, declared) is not { } effective)
                    throw new GuardRefusedException("guard.unavailable", "The declared repository is unavailable or changed its kind or location. Update the declaration and retry.");
                if (provider.Resolve(declaredLocation) is not { DeclarationKey: not null } destination)
                    throw new GuardRefusedException("guard.remote", Providers.PullRequests(entry.Provider) is { } reader
                        ? UnidentifiedDeclaration(product, entry, reader.Descriptor.ServedLocations) : UnavailableDeclaration(product, entry));
                selected = new(product, declared, effective, entry, provider, destination);
            }
        }
        return selected;
    }

    // Finds a current record that says the repository pushed to is public. Its scan is the way forward only when that scan reads
    // this repository. Every other record that can name it is corrected first.
    private (RecordEnvelope Repository, HistoryDestination Destination)? FindPublicGuardRepository(EstateModel model,
        IGuardDestinationProvider provider, GuardDestination expected, IReadOnlyList<RecordEnvelope> pushed, CancellationToken cancellationToken)
    {
        IReadOnlyList<IGuardDestinationProvider> providers = Providers.GuardDestinationProviders;
        string? correction = null;
        foreach (RecordEnvelope candidate in model.Current("resource"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (EstateModel.BodyString(candidate, "kind") != "repository" || EstateModel.BodyString(candidate, "visibility") != "public")
                continue;

            foreach (RecordEnvelope named in pushed)
            {
                if (RecordedLocations.Matches(providers, GuardLocation(candidate), GuardLocation(named)) is not [{ } match, ..]) continue;
                string? unavailable = null;
                try
                {
                    HistoryDestination destination = RepositoryHistoryDestination(model, candidate);
                    if (destination.ProviderId == provider.Provider && provider.MatchGuardAddress(expected.Address, destination.Remote) is not null)
                        return (candidate, destination);
                }
                catch (ProviderRefusedException error)
                {
                    unavailable = error.Message;
                }
                correction ??= PublicRecordCorrection(providers, candidate, named, match, unavailable);
            }
        }
        return correction is null ? null : throw new GuardRefusedException("guard.remote", correction);
    }

    private static string PublicRecordCorrection(IReadOnlyList<IGuardDestinationProvider> providers, RecordEnvelope published,
        RecordEnvelope named, RecordedLocations.Match match, string? unavailable)
    {
        JsonElement publicLocation = GuardLocation(published);
        JsonElement namedLocation = GuardLocation(named);
        if ((RecordedLocations.HoldsOnlyRootCommit(publicLocation) ? published
            : RecordedLocations.HoldsOnlyRootCommit(namedLocation) ? named : null) is { } bare)
            return $"Public resource {published.Id} and resource {named.Id} have the same root commit, and resource {bare.Id} holds no name or address. "
                + "A fork has the root commit of its source, so the records do not show whether both are the same repository. "
                + $"Write the repository's own name or address into resource {bare.Id}, then push again.";

        string? publicOther = RecordedLocations.OtherRepository(providers, publicLocation, match.First);
        string? namedOther = RecordedLocations.OtherRepository(providers, namedLocation, match.Second);
        string publicTwo = $"Public resource {published.Id} names two repositories. Its location.{match.First} matches resource {named.Id} and its location.{publicOther} does not.";
        string namedTwo = $"Resource {named.Id} names two repositories. Its location.{match.Second} matches public resource {published.Id} and its location.{namedOther} does not.";
        const string correct = " Correct that resource's location so that it names one repository, then push again.";
        return (publicOther, namedOther) switch
        {
            (not null, not null) => $"{publicTwo} {namedTwo} Correct both locations so that each resource names one repository, then push again.",
            (not null, null) => publicTwo + correct,
            (null, not null) => namedTwo + correct + $" If the repository was renamed, write its present name or address into public resource {published.Id} too.",
            _ => $"Public resource {published.Id} names the repository pushed to, and its history cannot be scanned there. "
                + (unavailable ?? "Correct the provider that its product declares, then push again."),
        };
    }

    private (GuardDestination Destination, IGuardDestinationProvider Provider) UndeclaredGuardRemote(JsonElement location)
    {
        var matches = Providers.GuardDestinationProviders.Select(provider => (Destination: provider.Resolve(location), Provider: provider))
            .Where(match => match.Destination is not null).ToArray();
        if (matches.Length > 1)
            throw new GuardRefusedException("guard.remote", "More than one provider identifies the repository. Declare its provider before pushing.");
        if (matches.Length == 1) return (matches[0].Destination!, matches[0].Provider);
        throw new GuardRefusedException("guard.remote", "The repository resource has no usable network address. Record its location before pushing.");
    }

    private static JsonElement GuardLocation(RecordEnvelope resource) =>
        resource.Body.TryGetProperty("location", out JsonElement location) ? location : default;
}
