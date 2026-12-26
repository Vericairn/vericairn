// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    internal sealed record HistoryDestination(IPullRequestProvider? Provider, string ProviderId, string Name, string Remote,
        ChangeConfiguration? Configuration);

    // What a person does about a finding while the record says private. Deleting the target would leave nothing to scan.
    private const string PrivateHistoryAdvice = "If only one branch other than the target, or only a tag, holds a finding, delete it at the host, then scan again. "
        + "If the target holds one, do not delete the target: keep the repository private at its host, or make it private there again.";

    /// <summary>Scans advertised repository history and records an aggregate observation signed on the runtime's machine.</summary>
    public ChangeResponse ChangesScan(ChangesScanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Providers.RepositoryHistory is not { } policy)
            return ChangeProblem("change.history-scan", "No repository history policy is registered.");
        ChangeResponse Fail(string message) => HistoryScanFailure(message, policy);

        if (requestDevice.Value is { Closed: false, Signing: not null })
            return Fail("This operation requires the runtime's signer on its machine.");

        try
        {
            (RecordEnvelope Repository, HistoryDestination Destination) selection;
            string directory;
            IRepositoryHistoryAdapter adapter;
            ISecretScanner scanner;
            lock (gate)
            {
                RequireChangeAuthority(request.By);
                if (session.Manifest.RecordFormat < 3)
                    return Fail("A repository history scan requires record format 3.");
                EstateModel model = session.Load();
                selection = SelectHistoryRepository(model, request);
                directory = HistoryClone(model, selection.Repository, selection.Destination);
                adapter = Providers.PushAdapter as IRepositoryHistoryAdapter
                    ?? throw new ProviderRefusedException("No repository history adapter is registered.");
                scanner = Providers.SecretScanner ?? throw new ProviderRefusedException("No secret scanner is registered.");
            }

            if (ClientOperationActivity.StopRequested)
                return Fail("The scan stopped before observing the remote.");
            ClientOperationActivity.Report("scanning the advertised remote history");
            RepositoryHistoryScan result = adapter.ScanHistory(directory, selection.Destination.Remote, scanner);
            if (!ContentHash.IsValid(result.RefsDigest) || result.Secrets.Range != result.RefsDigest
                || result.Commits.Any(commit => string.IsNullOrWhiteSpace(commit.Commit) || commit.Message is null))
                return Fail("The repository adapter did not return complete evidence for the advertised refs.");

            lock (gate)
            {
                if (ClientOperationActivity.StopRequested)
                    return Fail("The scan stopped before recording its observation.");
                RequireChangeAuthority(request.By);
                EstateModel model = session.Load();
                var current = SelectHistoryRepository(model, request);
                if (current.Repository.Reference != selection.Repository.Reference
                    || current.Destination.ProviderId != selection.Destination.ProviderId
                    || !ReferenceEquals(current.Destination.Provider, selection.Destination.Provider)
                    || current.Destination.Name != selection.Destination.Name
                    || current.Destination.Remote != selection.Destination.Remote
                    || HistoryClone(model, current.Repository, current.Destination) != directory)
                    return Fail("The repository, provider, or registered clone changed during the scan. Run the scan again.");
                if (selection.Destination.Configuration is { } declared) RequireCurrentChangeDeclaration(model, declared);
                return RecordHistoryScan(model, selection.Repository, selection.Destination, request.By, result, policy);
            }
        }
        catch (ProviderRefusedException exception)
        {
            return Fail(exception.Message);
        }
        catch (ProviderUncertainException)
        {
            return Fail("The repository provider could not complete the advertised history observation.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Fail("The advertised history could not be read or its result could not be recorded.");
        }
    }

    private (RecordEnvelope Repository, HistoryDestination Destination) SelectHistoryRepository(EstateModel model, ChangesScanRequest request)
    {
        if (request.Product is { } product)
        {
            ChangeConfiguration declared = ChangeConfigurationFor(model, product, request.Repository, currentDeclaration: true);
            return (declared.EffectiveRepository, DeclaredHistoryDestination(declared));
        }

        if (request.Repository is not { } id || !model.ById.TryGetValue(id, out RecordEnvelope? named) || named.Type != "resource")
            throw new ProviderRefusedException("Name a registered repository resource ID with --repository, or select a declaration with --product.");
        RecordEnvelope repository = model.Latest(named);
        if (!model.IsCurrent(repository) || EstateModel.BodyString(repository, "kind") != "repository")
            throw new ProviderRefusedException("The selected repository resource is unavailable.");
        return (repository, RepositoryHistoryDestination(model, repository));
    }

    internal HistoryDestination RepositoryHistoryDestination(EstateModel model, RecordEnvelope repository)
    {
        IReadOnlyList<string> lineage = model.Chain(repository);
        var matches = new List<(RecordEnvelope Product, ProductChangeDeclaration Entry)>();
        foreach (RecordEnvelope product in model.Current("product"))
        {
            foreach (ProductChangeDeclaration entry in ProductChanges.Read(product.Body) ?? [])
            {
                if (lineage.Contains(entry.Repository) && model.ById.GetValueOrDefault(entry.Repository) is { } pinned
                    && SameChangeRepositoryLocation(pinned, repository))
                    matches.Add((product, entry));
            }
        }
        // One provider can have several declarations of the same resource at the same destination.
        if (matches.Count > 0 && matches.All(match => match.Entry.Provider == matches[0].Entry.Provider))
        {
            (RecordEnvelope product, ProductChangeDeclaration entry) = matches[0];
            return DeclaredHistoryDestination(ChangeConfigurationFor(model, product.Id, entry.Key, currentDeclaration: true));
        }

        try
        {
            (GuardDestination destination, IGuardDestinationProvider capability) = UndeclaredGuardRemote(GuardLocation(repository));
            return new(Providers.PullRequests(capability.Provider), capability.Provider,
                destination.VisibilityKey ?? destination.DeclarationKey ?? destination.Address, destination.Address, null);
        }
        catch (GuardRefusedException error)
        {
            throw new ProviderRefusedException(error.Message);
        }
    }

    private static HistoryDestination DeclaredHistoryDestination(ChangeConfiguration configuration) =>
        new(configuration.Provider, configuration.Provider.Provider, configuration.Destination,
            configuration.Provider.PushRemote(configuration.Destination), configuration);

    private string HistoryClone(EstateModel model, RecordEnvelope repository, HistoryDestination destination) =>
        destination.Configuration is { } configuration ? ChangeClone(configuration)
            : RegisteredChangeClone(ChangeCloneResources(model, repository))
                ?? throw new ProviderRefusedException("The repository has no registered clone. Register its clone before scanning history.");

    // Each remote scan is an observation with its own identity. It never dispatches a change on the host.
    private ChangeResponse RecordHistoryScan(EstateModel model, RecordEnvelope effective, HistoryDestination destination, string by,
        RepositoryHistoryScan result, RepositoryHistoryPolicy policy)
    {
        SecretScan evidence = result.Secrets;
        int? count = evidence.FindingCount;
        string verdict = evidence.Verdict;
        IReadOnlyList<HistoryScanFinding> findings = [];
        if (verdict is "passed" or "findings")
        {
            if (count != result.Findings.Count || evidence.Version == "unknown" || string.IsNullOrWhiteSpace(evidence.Version)
                || verdict == "passed" && count != 0 || verdict == "findings" && count is not > 0)
                return HistoryScanFailure("The scanner did not return complete evidence for the advertised refs.", policy);
            findings = [.. result.Findings, .. policy.TextFindings(model, result)];
            count = findings.Count;
            verdict = count > 0 ? "findings" : "passed";
        }

        bool passed = verdict == "passed";
        ChangeConfiguration? configuration = destination.Configuration;
        string identity = $"change-scan:{configuration?.Repository.Id ?? effective.Id}:{Ulid.NewUlid().Value}";
        string status = passed ? "observed-success" : "known-failure";
        string summary = passed ? "The advertised history scan passed."
            : verdict == "findings" ? "The advertised history scan found material requiring review. "
                // The scan does not read the host. A record can say public before the host does, so the answer speaks of the record.
                + (EstateModel.BodyString(effective, "visibility") == "public"
                    ? "If a finding is a real credential, revoke it first. This repository is recorded as public. "
                        + "If its host does not show it to the public yet, keep it private there until a scan passes. "
                        + "The findings do not hold a push, unless its branch has one that the target does not have. Then start a new branch from the target."
                    : "This repository cannot be recorded as public until a scan passes. If its host already shows it to the public, revoke a real credential first. "
                        + PrivateHistoryAdvice)
            : "The advertised history scan could not complete.";
        string message = summary + " " + policy.Gaps;
        var scan = new JsonObject
        {
            ["tool"] = evidence.Tool,
            ["version"] = evidence.Version,
            ["refsDigest"] = result.RefsDigest,
            ["verdict"] = verdict,
        };
        if (count is int total) scan["findingCount"] = total;
        JsonObject target = configuration is not null ? ChangeTarget(configuration) : new()
        {
            ["repository"] = effective.Id, ["repositoryHash"] = effective.ComputedHash,
            ["destination"] = destination.Name,
        };
        if (passed && EstateModel.BodyString(effective, "visibility") != "public")
        {
            target[ChangeOperationRules.ScanRepository] = effective.Id;
            target[ChangeOperationRules.ScanRepositoryHash] = effective.ComputedHash;
        }
        var body = new JsonObject
        {
            ["provider"] = destination.ProviderId,
            ["action"] = ChangeOperationRules.HistoryScan,
            ["identity"] = identity,
            ["intent"] = "Scan the full history reachable from the repository's advertised refs.",
            ["status"] = status,
            ["target"] = target,
            ["evidence"] = new JsonArray(),
            ["scan"] = scan,
            ["observed"] = new JsonObject { ["summary"] = message, ["at"] = Now() },
        };

        if (configuration is not null)
            body["requiredChecks"] = new JsonArray(configuration.Required.Select(n => (JsonNode)n).ToArray());
        WriteOutcome saved = WriteRuntimeRecordLocked(new RecordDraft("operation", by, EstateServiceValues.Element(body),
            configuration?.Product.Reference ?? effective.Reference), model);
        if (!saved.Ok)
            return new(identity, "not-started", saved.Problem!.Message + " " + policy.Gaps, false, saved.Written, Problem: saved.Problem);
        return new(identity, status, message, passed, saved.Written)
        {
            HistoryFindings = findings.Count > 0 ? findings : null,
        };
    }

    private static JsonObject ChangeTarget(ChangeConfiguration configuration, string? head = null)
    {
        var target = new JsonObject
        {
            ["product"] = configuration.Product.Id, ["productHash"] = configuration.Product.ComputedHash,
            ["repository"] = configuration.Repository.Id, ["repositoryHash"] = configuration.Repository.ComputedHash,
            ["destination"] = configuration.Destination, ["target"] = configuration.Target,
            ["declaration"] = configuration.Declaration.Key, ["declarationHash"] = configuration.Declaration.Hash,
        };
        if (head is not null) target["head"] = head;
        return target;
    }

    private static ChangeResponse HistoryScanFailure(string message, RepositoryHistoryPolicy policy) =>
        ChangeProblem("change.history-scan", message + " " + policy.Gaps);
}
