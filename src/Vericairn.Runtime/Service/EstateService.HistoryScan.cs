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
            ChangeConfiguration configuration;
            string directory;
            IRepositoryHistoryAdapter adapter;
            ISecretScanner scanner;
            lock (gate)
            {
                RequireChangeAuthority(request.By);
                if (session.Manifest.RecordFormat < 3)
                    return Fail("A repository history scan requires record format 3.");
                configuration = ChangeConfigurationFor(session.Load(), request.Product, request.Repository, currentDeclaration: true);
                directory = ChangeClone(configuration);
                adapter = Providers.PushAdapter as IRepositoryHistoryAdapter
                    ?? throw new ProviderRefusedException("No repository history adapter is registered.");
                scanner = Providers.SecretScanner ?? throw new ProviderRefusedException("No secret scanner is registered.");
            }

            if (ClientOperationActivity.StopRequested)
                return Fail("The scan stopped before observing the remote.");
            ClientOperationActivity.Report("scanning the advertised remote history");
            string remote = configuration.Provider.PushRemote(configuration.Destination);
            RepositoryHistoryScan result = adapter.ScanHistory(directory, remote, scanner);
            if (!ContentHash.IsValid(result.RefsDigest) || result.Secrets.Range != result.RefsDigest
                || result.Commits.Any(commit => string.IsNullOrWhiteSpace(commit.Commit) || commit.Message is null))
                return Fail("The repository adapter did not return complete evidence for the advertised refs.");

            lock (gate)
            {
                if (ClientOperationActivity.StopRequested)
                    return Fail("The scan stopped before recording its observation.");
                RequireChangeAuthority(request.By);
                EstateModel model = session.Load();
                RequireCurrentChangeDeclaration(model, configuration);
                return RecordHistoryScan(model, configuration, request.By, result, policy);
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

    // Each remote scan is an observation with its own identity. It never dispatches a change on the host.
    private ChangeResponse RecordHistoryScan(EstateModel model, ChangeConfiguration configuration, string by,
        RepositoryHistoryScan result, RepositoryHistoryPolicy policy)
    {
        SecretScan evidence = result.Secrets;
        int? count = evidence.FindingCount;
        string verdict = evidence.Verdict;
        if (verdict is "passed" or "findings")
        {
            if (verdict == "passed" && (count != 0 || evidence.Version == "unknown" || string.IsNullOrWhiteSpace(evidence.Version))
                || verdict == "findings" && count is not > 0)
                return HistoryScanFailure("The scanner did not return complete evidence for the advertised refs.", policy);
            int messageFindings = policy.MessageFindings(model, result.Commits);
            count = (int)Math.Min(int.MaxValue, (long)count!.Value + messageFindings);
            verdict = count > 0 ? "findings" : "passed";
        }

        bool passed = verdict == "passed";
        string identity = $"change-scan:{configuration.Repository.Id}:{Ulid.NewUlid().Value}";
        string status = passed ? "observed-success" : "known-failure";
        string summary = passed ? "The advertised history scan passed."
            : verdict == "findings" ? "The advertised history scan found material requiring review."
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
        JsonObject target = ChangeTarget(configuration);
        RecordEnvelope effective = configuration.EffectiveRepository;
        if (passed && EstateModel.BodyString(effective, "visibility") != "public")
        {
            target[ChangeOperationRules.ScanRepository] = effective.Id;
            target[ChangeOperationRules.ScanRepositoryHash] = effective.ComputedHash;
        }
        var body = new JsonObject
        {
            ["provider"] = configuration.Provider.Provider,
            ["action"] = ChangeOperationRules.HistoryScan,
            ["identity"] = identity,
            ["intent"] = "Scan the full history reachable from the repository's advertised refs.",
            ["status"] = status,
            ["target"] = target,
            ["requiredChecks"] = new JsonArray(configuration.Required.Select(n => (JsonNode)n).ToArray()),
            ["evidence"] = new JsonArray(),
            ["scan"] = scan,
            ["observed"] = new JsonObject { ["summary"] = message, ["at"] = Now() },
        };

        WriteOutcome saved = WriteRuntimeRecordLocked(new RecordDraft("operation", by, EstateServiceValues.Element(body),
            configuration.Product.Reference), model);
        if (!saved.Ok)
            return new(identity, "not-started", saved.Problem!.Message + " " + policy.Gaps, false, saved.Written, Problem: saved.Problem);
        return new(identity, status, message, passed, saved.Written);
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
