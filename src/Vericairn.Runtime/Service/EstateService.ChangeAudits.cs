// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static ChangeAuditProfile AuditProfile => ChangeAuditProfile.Shipped;

    /// <summary>Run the shipped pack's declared-target audit or recover its recorded ask.</summary>
    public ChangeResponse ChangesAudit(ChangesAuditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using IDisposable counted = SessionAction("changes audit", planned: null, session: null);
        ChangeClaim? audit = null;
        try
        {
            if (ClientOperationActivity.StopRequested)
                return ChangeProblem(DeadlineStopCode, "The command's deadline passed before the audit recorded its intent.");
            ChangeAuditRange range;
            ChangeConfiguration configuration;
            lock (gate)
            {
                EstateModel model = session.Load();
                RequireChangeAuthority(model, request.By);
                if (request.From is not null && !AuditProfile.AllowsBaseline(model, request.By, request.From))
                    return ChangeProblem("change.audit-baseline", "Only the operator can name an exact starting commit with --from.");
                configuration = ChangeConfigurationFor(model, request.Product, request.Repository, currentDeclaration: true);
                RecordEnvelope? pending = model.Current("operation").FirstOrDefault(candidate => ChangeAuditProfile.Fact(candidate, "operation") is null
                    && ChangeAuditProfile.Fact(candidate, "product") == configuration.Product.Id
                    && ChangeAuditProfile.Fact(candidate, "repository") == configuration.Repository.Id
                    && ChangeAuditProfile.Fact(candidate, "declarationHash") == configuration.Declaration.Hash
                    && (request.From is null || ChangeAuditProfile.Fact(candidate, "baseline") == request.From)
                    && ChangeAuditProfile.NeedsAsk(candidate) && ValidAuditReceipt(model, candidate) && AuditProfile.Ask(model, candidate) is null);
                if (pending is not null) return RecoverAuditAsk(request.By, pending);
                ChangeAuditRange? selected = request.From is { } start ? new(start) : AuditProfile.Range(model, AuditScope(configuration));
                if (selected is null)
                    return ChangeProblem("change.audit-baseline", "No checked merge is recorded for this target. The operator can name an exact starting commit with --from.");
                range = selected;
            }

            RecordEnvelope recorded = ReadAndRecordAudit(configuration, request.By, range, null, out audit);
            return RecoverAuditAsk(request.By, recorded);
        }
        catch (ProviderRefusedException exception) { return ChangeProblem(exception.SharedSummary ?? exception.Message); }
        catch (Exception exception) when (AuditWriteInterrupted(exception))
        {
            const string message = "The target audit could not be recorded completely. Run changes audit again.";
            return audit is null ? ChangeProblem(message) : ChangeAnswer(audit, false, message) with { Operation = null, Observation = audit.Written };
        }
    }

    private static ChangeAuditScope AuditScope(ChangeConfiguration configuration) =>
        new(configuration.Repository.Id, configuration.Provider.Provider, configuration.Destination, configuration.Target);

    private RecordEnvelope ReadAndRecordAudit(ChangeConfiguration configuration, string by, ChangeAuditRange range, ChangeClaim? merge,
        out ChangeClaim? audit)
    {
        audit = null;
        JsonObject body = merge is null
            ? ChangeIntent(configuration, "change-observe", "change-audit:" + Ulid.NewUlid().Value, range.Baseline)
            : ChangeObservationIntent(merge, AuditProfile.Kind);
        RecordCheckRelaxation(configuration, body);
        foreach (JsonNode? item in body["evidence"]!.AsArray()) item!["location"] ??= "declaration";
        JsonObject target = body["target"]!.AsObject();
        target["observation"] = AuditProfile.Kind;
        target["baseline"] = range.Baseline;
        if (range.Through is not null) target["through"] = range.Through;
        if (range.EndpointReceipt is { } endpoint)
        {
            target["targetRun"] = endpoint.Id;
            target["targetRunHash"] = endpoint.ComputedHash;
        }
        RecordReference subject = merge is null ? configuration.Product.Reference : new("operation", merge.Written.Id, merge.Written.Hash);
        ChangeAuditScope scope = AuditScope(configuration);
        ILookup<string, string?> covered;
        lock (gate) covered = AuditProfile.CoveredLandings(session.Load(), scope);
        using CancellationTokenSource cooperating = ClientOperationActivity.Cooperating(CancellationToken.None);
        ClientOperationActivity.Report("auditing the declared target");
        // Author the same envelope shape without invoking a signer. Record IDs, pins, timestamps
        // and the hash have fixed widths. An operation settlement has at most one signature,
        // including when a device becomes available after an optional unsigned dispatch.
        string dispatchId = Ulid.NewUlid().Value;
        RecordDraft sizing = new("operation", by, EstateServiceValues.Element(body), subject, dispatchId,
            Format: Math.Min(session.Manifest.RecordFormat, RecordFormats.Current));
        JsonObject envelope = JsonNode.Parse(RecordAuthor.Create(sizing).Bytes)!.AsObject();
        envelope["signatures"] = new JsonArray(new JsonObject
        {
            ["algorithm"] = RecordSigning.Algorithm,
            ["device"] = dispatchId,
            ["signature"] = new string('A', (RecordSigning.SignatureBytes * 8 + 5) / 6),
        });

        ChangeAuditRead result = configuration.Provider.ReadCheckedAudit(
            new(configuration, scope, range, covered, CheckedChangeFacade.ResolvePushObservation(Providers, configuration) is not null,
                EstateLayout.MaxFileBytes, Measure), cooperating.Token)
            ?? AuditProfile.Unavailable(range, configuration.Repository);

        ChangeClaim? written = null;
        try
        {
            lock (gate)
            {
                return UnderWriteLock(() =>
                {
                    EstateModel model = session.Load();
                    string? endpoint = range.Through ?? result.Facts.GetValueOrDefault("observedHead");
                    RecordEnvelope? prior = TargetAuditReceipts(model, scope, range, endpoint).FirstOrDefault();
                    if (prior is not null && AuditEndpoint(prior) == endpoint && AuditProfile.SameOutcome(prior, result)
                        && (NamesGap(prior) || merge is not null && ChangeAuditProfile.Fact(prior, "operation") == merge.Written.Id
                                && ChangeAuditProfile.Fact(prior, "through") == range.Through))
                        return prior;

                    string key = merge is null ? "product " + configuration.Product.Id : OperationKey(EstateServiceValues.Element(merge.Body));
                    ExpectPresence(by, ObservationPresence(key, AuditProfile.Kind), "the declared target's audit is recorded");
                    WriteOutcome intent = NewRecord(new("operation", by, EstateServiceValues.Element(body),
                        $"{subject.Type}:{subject.Id}:{subject.Hash}"));
                    if (!intent.Ok) throw new ChangeWriteException(intent.Problem!);
                    written = new(configuration, by, body, intent.Written!);
                    DispatchChange(written, checkDeclaration: false);
                    SaveChange(written, AuditStatus(result), SettledBody(written.Body, result));
                    return session.Load().ById[written.Written.Id];
                }, problem => throw new ChangeWriteException(problem));
            }
        }
        finally
        {
            audit = written;
            written?.InFlight?.Dispose();
        }

        long Measure(ChangeAuditRead candidate)
        {
            envelope["body"] = SettledBody(body, candidate);
            return CanonicalJson.SerializePrettyUtf8(EstateServiceValues.Element(envelope)).LongLength;
        }

        JsonObject SettledBody(JsonObject intent, ChangeAuditRead candidate)
        {
            string at = Now();
            JsonObject settled = intent.DeepClone().AsObject();
            JsonObject facts = settled["target"]!.AsObject();
            foreach ((string key, string value) in candidate.Facts) facts[key] = value;
            JsonArray evidence = settled["evidence"]!.AsArray();
            var shown = evidence.Where(item => item?["location"] is null)
                .Select(item => item?["summary"]?.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (string finding in candidate.Findings)
                if (shown.Add(finding)) evidence.Add(new JsonObject { ["summary"] = finding });
            settled["status"] = AuditStatus(candidate);
            settled["dispatchedAt"] ??= at;
            settled["observed"] = new JsonObject
            {
                ["at"] = at,
                ["summary"] = $"Declared target {scope.Destination} ({scope.Target}). " + candidate.Summary,
            };
            return settled;
        }
    }

    private static string AuditStatus(ChangeAuditRead read) =>
        read.Facts["complete"] == "true" ? "observed-success" : "uncertain";

    private ChangeResponse? ObserveRecordedAudit(ChangesObserveRequest request)
    {
        if (!Ulid.IsValid(request.Operation)) return null;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (!model.ById.TryGetValue(request.Operation, out RecordEnvelope? named) || !AuditProfile.IsAudit(named)) return null;
            RequireChangeAuthority(model, request.By);
            if (request.Cancel is not null)
                return ChangeProblem("A target audit cannot be canceled. Observe its receipt to recover its ask.");
            RecordEnvelope receipt = AuditProfile.IsReceipt(named) ? named : model.Latest(named);
            if (!model.Counts(named) || !model.Counts(receipt))
                return ChangeProblem("The named audit record does not count as evidence.");
            if (ClientOperationActivity.StopRequested) return ExactAuditDeadlineStop(request.By, receipt);
            if (ValidAuditReceipt(model, receipt)) return RecoverAuditAsk(request.By, receipt, exactObservation: true);
            string retry = ChangeAuditProfile.Fact(receipt, "operation") is { } merge
                ? "Run changes observe --operation " + merge + " --by <principal>." : "Run changes audit again.";
            return ChangeProblem("The audit did not finish recording its observation. " + retry);
        }
    }

    private static ChangeResponse ExactAuditDeadlineStop(string by, RecordEnvelope receipt) =>
        ChangeProblem(DeadlineStopCode, $"The command's deadline passed before it recovered the target audit. "
            + $"Run changes observe --operation {receipt.Id} --by {by} to recover it.");

    private ChangeResponse RecoverAuditAsk(string by, RecordEnvelope receipt, bool exactObservation = false)
    {
        string message = AuditSummary(receipt);
        RecordWritten written = AuditWritten(receipt);
        string identity = EstateModel.BodyString(receipt, "identity")!;
        string status = EstateModel.BodyString(receipt, "status")!;
        try
        {
            if (!ChangeAuditProfile.NeedsAsk(receipt))
                return new(identity, status, message, status == "observed-success", Observation: written);
            RecordWritten? ask = RaiseAuditAsk(by, receipt, exactObservation);
            if (ask is null) return ExactAuditDeadlineStop(by, receipt);
            return new(identity, status, message, status == "observed-success", Observation: written, Ask: ask);
        }
        catch (Exception exception) when (AuditWriteInterrupted(exception))
        {
            return new(identity, status, PendingAuditAsk(receipt), false, Observation: written);
        }
    }

    private static string AuditSummary(RecordEnvelope receipt) =>
        receipt.Body.TryGetProperty("observed", out JsonElement observed)
            ? ChangeText(observed, "summary") ?? "The target audit is recorded." : "The target audit is recorded.";

    private static string PendingAuditAsk(RecordEnvelope receipt) =>
        AuditSummary(receipt) + $" The ask is pending. Run changes observe --operation {receipt.Id} --by <principal> to recover it.";

    private static bool AuditWriteInterrupted(Exception exception) => exception is ChangeWriteException or ProviderUncertainException
        or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException;

    private static RecordWritten AuditWritten(RecordEnvelope record) => new(record.ExpectedPath, record.Id, record.ComputedHash);

    private static bool ValidAuditReceipt(EstateModel model, RecordEnvelope receipt) =>
        AuditProfile.IsReceipt(receipt) && model.Counts(receipt) && !EstateLoader.CheckStoredRecord(model, receipt).HasErrors;

    private static RecordEnvelope? MergeAuditReceipt(EstateModel model, string merge) =>
        model.Current("operation").Where(receipt => ChangeAuditProfile.Fact(receipt, "operation") == merge
            && ValidAuditReceipt(model, receipt))
            .OrderByDescending(receipt => receipt.AtTime).ThenByDescending(receipt => receipt.Id, StringComparer.Ordinal).FirstOrDefault();

    private static IEnumerable<RecordEnvelope> TargetAuditReceipts(EstateModel model, ChangeAuditScope scope,
        ChangeAuditRange range, string? endpoint) =>
        model.Current("operation").Where(receipt => AuditProfile.IsReceipt(receipt) && AuditProfile.MatchesTarget(model, scope, receipt)
            && ChangeAuditProfile.Fact(receipt, "baseline") == range.Baseline
            && (AuditEndpoint(receipt) == endpoint || range.Through is null && ChangeAuditProfile.Fact(receipt, "operation") is null))
            .OrderByDescending(receipt => receipt.AtTime).ThenByDescending(receipt => receipt.Id, StringComparer.Ordinal)
            .Where(receipt => ValidAuditReceipt(model, receipt));

    private static bool NamesGap(RecordEnvelope receipt) =>
        ChangeAuditProfile.NeedsAsk(receipt) && ChangeAuditProfile.Fact(receipt, "complete") == "false";

    private static string? AuditEndpoint(RecordEnvelope receipt) =>
        ChangeAuditProfile.Fact(receipt, "through") ?? ChangeAuditProfile.Fact(receipt, "observedHead");

    private bool MergeAuditRecorded(EstateModel model, RecordEnvelope merge, ChangeResponse response, bool checkCurrentBaseline)
    {
        if (response.Audit is not { } saved || !model.ById.TryGetValue(saved.Id, out RecordEnvelope? receipt)
            || receipt.ComputedHash != saved.Hash || !ValidAuditReceipt(model, receipt)) return false;
        if (ChangeAuditProfile.Fact(receipt, "operation") != merge.Id)
        {
            // An unchanged gap may already be pinned by another audit of this exact target and endpoint.
            ChangeAuditScope scope = AuditScope(ChangeConfigurationForOperation(model, merge));
            ChangeAuditRange? range = AuditProfile.Range(model, scope, merge, AuditRun(model, response));
            if (range is null || !NamesGap(receipt) || !AuditProfile.MatchesTarget(model, scope, receipt)
                || AuditEndpoint(receipt) != range.Through) return false;
            // Completion checks the current range. Replay uses the receipt and ask the completed action pinned.
            if (checkCurrentBaseline && ChangeAuditProfile.Fact(receipt, "baseline") != range.Baseline) return false;
        }
        return !ChangeAuditProfile.NeedsAsk(receipt) || AuditProfile.Ask(model, receipt) is { } ask
            && response.AuditAsk is { } recordedAsk && ask.Id == recordedAsk.Id && ask.ComputedHash == recordedAsk.Hash;
    }

    private static RecordEnvelope? AuditRun(EstateModel model, ChangeResponse response) =>
        response.Observation is { } observed && model.ById.TryGetValue(observed.Id, out RecordEnvelope? run)
            && run.ComputedHash == observed.Hash ? run : null;

    private ChangeResponse RecoverMergeAudit(string by, RecordEnvelope merge, ChangeResponse response, bool refresh = false)
    {
        try
        {
            ChangeClaim claim;
            lock (gate)
            {
                EstateModel model = session.Load();
                ChangeConfiguration configuration = ChangeConfigurationForOperation(model, merge);
                claim = new(configuration, by, JsonNode.Parse(merge.Body.GetRawText())!.AsObject(), AuditWritten(merge));
            }
            return WithMergeAudit(claim, response, refresh);
        }
        catch (ProviderRefusedException) { return AuditPending(response, merge.Id); }
    }

    private ChangeResponse WithRecordedMergeAudit(ChangeClaim merge, ChangeResponse response)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? receipt = MergeAuditReceipt(model, merge.Written.Id);
            ChangeAuditScope scope = AuditScope(merge.Configuration);
            ChangeAuditRange? range = AuditProfile.Range(model, scope, model.ById[merge.Written.Id], AuditRun(model, response));
            if (range is not null && TargetAuditReceipts(model, scope, range, range.Through).FirstOrDefault() is { } latest
                && NamesGap(latest)) receipt = latest;
            if (receipt is null) return response;
            RecordEnvelope? ask = AuditProfile.Ask(model, receipt);
            string summary = ask is null && ChangeAuditProfile.NeedsAsk(receipt) ? PendingAuditAsk(receipt) : AuditSummary(receipt);
            return response with
            {
                Audit = AuditWritten(receipt), AuditAsk = ask is null ? null : AuditWritten(ask), Message = response.Message + " " + summary,
            };
        }
    }

    private ChangeResponse WithMergeAudit(ChangeClaim merge, ChangeResponse response, bool refresh = false)
    {
        try
        {
            RecordEnvelope? recorded;
            ChangeAuditRange? range;
            lock (gate)
            {
                EstateModel model = session.Load();
                ChangeAuditScope scope = AuditScope(merge.Configuration);
                recorded = MergeAuditReceipt(model, merge.Written.Id);
                range = AuditProfile.Range(model, scope, model.ById[merge.Written.Id], AuditRun(model, response));
                if (recorded is not null && range is not null && ShouldReadAgain(recorded, range, scope, model))
                {
                    // Settle the earlier exact ask before attempting new coverage.
                    if (ChangeAuditProfile.NeedsAsk(recorded) && AuditProfile.Ask(model, recorded) is null)
                    {
                        ChangeResponse earlier = RecoverAuditAsk(merge.By, recorded);
                        if (earlier.Ask is null) return WithAuditResponse(response, earlier);
                    }
                    recorded = null;
                }
                if (recorded is null && range is null) return AuditPending(response, merge.Written.Id);
            }
            recorded ??= ReadAndRecordAudit(merge.Configuration, merge.By, range!, merge, out _);
            return WithAuditResponse(response, RecoverAuditAsk(merge.By, recorded));
        }
        catch (Exception exception) when (AuditWriteInterrupted(exception) || exception is ProviderRefusedException)
        {
            return AuditPending(response, merge.Written.Id);
        }

        bool ShouldReadAgain(RecordEnvelope receipt, ChangeAuditRange range, ChangeAuditScope scope, EstateModel model)
        {
            if (refresh) return true;
            if (range.Through != ChangeAuditProfile.Fact(receipt, "through")) return range.EndpointReceipt is not null;
            // Keep looking at an endpoint whose coverage was once incomplete so a returning gap is visible.
            return ChangeAuditProfile.Fact(receipt, "complete") == "false"
                || TargetAuditReceipts(model, scope, range, range.Through)
                    .Any(earlier => ChangeAuditProfile.Fact(earlier, "complete") == "false");
        }
    }

    private static ChangeResponse WithAuditResponse(ChangeResponse response, ChangeResponse audit) =>
        response with { Audit = audit.Observation, AuditAsk = audit.Ask, Message = response.Message + " " + audit.Message };

    private static ChangeResponse AuditPending(ChangeResponse response, string merge) => response with
    {
        Message = response.Message + $" The target audit is pending. Run changes observe --operation {merge} --by <principal> to recover it.",
    };

    private RecordWritten? RaiseAuditAsk(string by, RecordEnvelope receipt, bool exactObservation)
    {
        lock (gate)
        {
            if (exactObservation && ClientOperationActivity.StopRequested) return null;
            return UnderWriteLock<RecordWritten?>(() =>
            {
                if (exactObservation && ClientOperationActivity.StopRequested) return null;
                EstateModel model = session.Load();
                if (AuditProfile.Ask(model, receipt) is { } existing) return AuditWritten(existing);
                ExpectPresence(by, [new("ask", "operation " + receipt.Id, "records a question that waits on its principal")],
                    "the target audit found discrepancies and asks you how to resolve them");
                JsonObject body = new()
                {
                    ["to"] = model.RootOperator!, ["state"] = "open", ["question"] = AuditProfile.Question(receipt),
                    ["recommendation"] = AuditProfile.Recommendation, ["consequence"] = "The target audit findings remain unresolved.",
                };
                if (exactObservation && ClientOperationActivity.StopRequested) return null;
                WriteOutcome result = WriteLocked(new("ask", by, EstateServiceValues.Element(body), receipt.Reference), model);
                if (!result.Ok) throw new ChangeWriteException(result.Problem!);
                return result.Written!;
            }, problem => throw new ChangeWriteException(problem));
        }
    }
}
