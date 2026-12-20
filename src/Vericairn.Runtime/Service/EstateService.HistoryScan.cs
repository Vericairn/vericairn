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
    private const string HistoryScanGaps = "The scan excludes objects unreachable from advertised refs, pull-request, issue and discussion text, release assets, Actions logs and artifacts, and the wiki. Review those on the host before changing its visibility.";

    /// <summary>Scans advertised repository history and records an aggregate observation signed on the runtime's machine.</summary>
    public ChangeResponse ChangesScan(ChangesScanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (requestDevice.Value is { Closed: false, Signing: not null })
            return HistoryScanFailure("This operation requires the runtime's signer on its machine.");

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
                    return HistoryScanFailure("A repository history scan requires record format 3.");
                configuration = ChangeConfigurationFor(session.Load(), request.Product, request.Repository, currentDeclaration: true);
                directory = ChangeClone(configuration);
                adapter = Providers.PushAdapter as IRepositoryHistoryAdapter
                    ?? throw new ProviderRefusedException("No repository history adapter is registered.");
                scanner = Providers.SecretScanner ?? throw new ProviderRefusedException("No secret scanner is registered.");
            }

            if (ClientOperationActivity.StopRequested)
                return HistoryScanFailure("The scan stopped before observing the remote.");
            ClientOperationActivity.Report("scanning the advertised remote history");
            string remote = configuration.Provider.PushRemote(configuration.Destination);
            RepositoryHistoryScan result = adapter.ScanHistory(directory, remote, scanner);
            if (!ContentHash.IsValid(result.RefsDigest) || result.Secrets.Range != result.RefsDigest
                || result.Commits.Any(commit => !Patterns.GitObjectId.IsMatch(commit.Commit) || commit.Message is null))
                return HistoryScanFailure("The repository adapter did not return complete evidence for the advertised refs.");

            lock (gate)
            {
                if (ClientOperationActivity.StopRequested)
                    return HistoryScanFailure("The scan stopped before recording its observation.");
                RequireChangeAuthority(request.By);
                EstateModel model = session.Load();
                RequireCurrentChangeDeclaration(model, configuration);
                return RecordHistoryScan(model, configuration, request.By, result);
            }
        }
        catch (ProviderRefusedException exception)
        {
            return HistoryScanFailure(exception.Message);
        }
        catch (ProviderUncertainException)
        {
            return HistoryScanFailure("The repository provider could not complete the advertised history observation.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return HistoryScanFailure("The advertised history could not be read or its result could not be recorded.");
        }
    }

    // Each remote scan is an observation with its own identity. It never dispatches a change on the host.
    private ChangeResponse RecordHistoryScan(EstateModel model, ChangeConfiguration configuration, string by, RepositoryHistoryScan result)
    {
        SecretScan evidence = result.Secrets;
        int? count = evidence.FindingCount;
        string verdict = evidence.Verdict;
        if (verdict is "passed" or "findings")
        {
            if (verdict == "passed" && (count != 0 || evidence.Version == "unknown" || string.IsNullOrWhiteSpace(evidence.Version))
                || verdict == "findings" && count is not > 0)
                return HistoryScanFailure("The scanner did not return complete evidence for the advertised refs.");
            int messageFindings = HistoryMessageFindings(model, result.Commits);
            count = (int)Math.Min(int.MaxValue, (long)count!.Value + messageFindings);
            verdict = count > 0 ? "findings" : "passed";
        }

        bool passed = verdict == "passed";
        string identity = $"change-scan:{configuration.Repository.Id}:{Ulid.NewUlid().Value}";
        string status = passed ? "observed-success" : "known-failure";
        string summary = passed ? "The advertised history scan passed."
            : verdict == "findings" ? "The advertised history scan found material requiring review."
            : "The advertised history scan could not complete.";
        string message = summary + " " + HistoryScanGaps;
        var scan = new JsonObject
        {
            ["tool"] = evidence.Tool,
            ["version"] = evidence.Version,
            ["refsDigest"] = result.RefsDigest,
            ["verdict"] = verdict,
        };
        if (count is int total) scan["findingCount"] = total;
        var body = new JsonObject
        {
            ["provider"] = configuration.Provider.Provider,
            ["action"] = ChangeOperationRules.HistoryScan,
            ["identity"] = identity,
            ["intent"] = "Scan the full history reachable from the repository's advertised refs.",
            ["status"] = status,
            ["target"] = ChangeTarget(configuration),
            ["requiredChecks"] = new JsonArray(configuration.Required.Select(n => (JsonNode)n).ToArray()),
            ["evidence"] = new JsonArray(),
            ["scan"] = scan,
            ["observed"] = new JsonObject { ["summary"] = message, ["at"] = Now() },
        };

        WriteOutcome saved = WriteRuntimeRecordLocked(new RecordDraft("operation", by, EstateServiceValues.Element(body),
            configuration.Product.Reference), model, HistoryScanWrite);
        if (!saved.Ok)
            return new(identity, "not-started", saved.Problem!.Message + " " + HistoryScanGaps, false, saved.Written, Problem: saved.Problem);
        return new(identity, status, message, passed, saved.Written);
    }

    private static int HistoryMessageFindings(EstateModel model, IReadOnlyList<PushedCommit> commits)
    {
        // A publication scan checks all blocked terms, with no warnings or required-trailer exemptions, and the active holds' keys.
        CommitMessages.Settings settings = CommitMessages.In(model, DateTimeOffset.UtcNow) with { Level = CommitMessages.Warn, Trailers = [] };
        IReadOnlyList<DisclosureHolds.Hold> holds = [.. DisclosureHolds.Active(model).Select(hold => hold with { Phrases = [] })];
        return commits.Count(commit => DisclosureHolds.Disclosed(holds, commit.Message) is not null
            || CommitMessages.Check(settings, [(commit.Commit, commit.Message)], trailers: false).Warnings.Count > 0);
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

    private static ChangeResponse HistoryScanFailure(string message) => ChangeProblem("change.history-scan", message + " " + HistoryScanGaps);

    internal static RecordWriteRequirement HistoryScanWrite { get; } = new(
        (type, body) => type == "operation" && ChangeText(body, "action") == ChangeOperationRules.HistoryScan,
        new("change.history-scan", "Record a repository history scan with vericairn changes scan --history.", []),
        new("change.history-scan", "A history scan requires an admitted signing device held by this runtime.", []));

    internal static RecordWriteRequirement CheckedPushReceiptWrite { get; } = new(
        (type, body) => type == "operation" && ChangeText(body, "action") == "change-push" && HasFirstPushReceiptEvidence(body),
        new("change.history-scan", "Only checked dispatch can record the first push's whole-history receipt.", []),
        new("change.history-scan", "The first checked push requires an admitted signing device held by this runtime.", []));

    internal static RecordWriteJudgment RepositoryPublicationWrite { get; } = new(
        record => record.Type is "resource" or "operator-request" or "operator-request-close",
        (runtime, current, proposed, record) => runtime.RepositoryPublicationProblem(current, proposed, record));
}
