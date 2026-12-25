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
            ChangeConfiguration configuration;
            lock (gate)
            {
                EstateModel model = session.Load();
                RequireChangeAuthority(model, request.By);
                if (request.From is not null && !AuditProfile.AllowsBaseline(model, request.By, request.From))
                    return ChangeProblem("change.audit-baseline", "Only the operator can name an exact starting commit with --from.");
                configuration = ChangeConfigurationFor(model, request.Product, request.Repository, currentDeclaration: true);
                List<(RecordEnvelope Receipt, ChangeResponse Answer)> recovered = RecoverPendingAsks(model, AuditScope(configuration), request.By);
                if (recovered is [.., { Answer: { Ask: null } held }]) return held;
                // The receipt of an interrupted request like this one is this request's answer.
                ChangeResponse? own = recovered.LastOrDefault(earlier => ChangeAuditProfile.Fact(earlier.Receipt, "operation") is null
                    && ChangeAuditProfile.Fact(earlier.Receipt, "product") == configuration.Product.Id
                    && ChangeAuditProfile.Fact(earlier.Receipt, "repository") == configuration.Repository.Id
                    && ChangeAuditProfile.Fact(earlier.Receipt, "declarationHash") == configuration.Declaration.Hash
                    && (request.From is null || ChangeAuditProfile.Fact(earlier.Receipt, "baseline") == request.From)).Answer;
                if (own is not null) return own;
                if (recovered.Count > 0) model = session.Load();
                if (Selected(model) is null)
                    return ChangeProblem("change.audit-baseline", "No checked merge is recorded for this target. The operator can name an exact starting commit with --from.");
            }

            RecordEnvelope recorded = ReadAndRecordAudit(configuration, request.By, Selected, null, null, out audit);
            return RecoverAuditAsk(request.By, recorded);

            ChangeAuditRange? Selected(EstateModel model) =>
                request.From is { } start ? new(start) : AuditProfile.Range(model, AuditScope(configuration));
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

    // How often a look reads the history again because another look recorded something about the target meanwhile.
    private const int AuditReads = 3;

    // The order in which audits were recorded is the order in which they read the history: a reading is recorded only when nothing about
    // the target was recorded since it began, and is made again otherwise. The record itself does not say when its history was read.
    private RecordEnvelope ReadAndRecordAudit(ChangeConfiguration configuration, string by, Func<EstateModel, ChangeAuditRange?> select,
        ChangeClaim? merge, ActionLook? look, out ChangeClaim? audit)
    {
        audit = null;
        for (int read = 0; read < AuditReads; read++)
        {
            // What another process recorded meanwhile can have lost its ask. That ask comes before anything newer, as at the first read.
            if (read > 0)
                lock (gate)
                    if (RecoverPendingAsks(session.Load(), AuditScope(configuration), by, merge) is [.., { Answer.Ask: null }]) break;
            if (TryRecordAudit(configuration, by, select, merge, look, out audit) is { } recorded) return recorded;
        }
        throw new ProviderUncertainException("Other audits of the target were recorded each time while its history was read.");
    }

    // What a reading rests on: its range, the audits of the target on record, and the landings that checked merges cover.
    private static string[] AuditBasis(EstateModel model, ChangeAuditScope scope, ChangeAuditRange? range) =>
    [
        range?.Baseline ?? "", range?.Through ?? "", range?.EndpointReceipt?.Id ?? "",
        .. model.Current("operation").Where(record => AuditProfile.IsReceipt(record) && AuditProfile.MatchesTarget(model, scope, record))
            .Select(record => record.Id).Order(StringComparer.Ordinal),
        "", .. AuditProfile.CoveredLandings(model, scope).Select(landing => landing.Key).Order(StringComparer.Ordinal),
    ];

    // Null when something about the target was recorded while the history was read.
    private RecordEnvelope? TryRecordAudit(ChangeConfiguration configuration, string by, Func<EstateModel, ChangeAuditRange?> select,
        ChangeClaim? merge, ActionLook? look, out ChangeClaim? audit)
    {
        audit = null;
        ChangeAuditScope scope = AuditScope(configuration);
        ChangeAuditRange range;
        ILookup<string, string?> covered;
        string[] basis;
        lock (gate)
        {
            EstateModel model = session.Load();
            range = select(model) ?? throw new ProviderRefusedException("The target audit has no recorded starting commit.");
            covered = AuditProfile.CoveredLandings(model, scope);
            basis = AuditBasis(model, scope, range);
        }
        string readAt = Now();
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
        // The look that ends an action is no reading when the command's own deadline cut it short. Nobody saw what it left out.
        if (look is { Fresh: true }) cooperating.Token.ThrowIfCancellationRequested();

        ChangeClaim? written = null;
        try
        {
            lock (gate)
            {
                return UnderWriteLock<RecordEnvelope?>(() =>
                {
                    EstateModel model = session.Load();
                    if (!AuditBasis(model, scope, select(model)).SequenceEqual(basis, StringComparer.Ordinal)) return null;
                    if (AuditProfile.Repeated(model, scope, range, result, merge?.Written.Id) is { } earlier) return earlier;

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
                // The history was observed when its read began, which is before anything of this audit was recorded.
                ["at"] = readAt,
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
            if (ValidAuditReceipt(model, receipt)) return RecoverAuditAsk(request.By, receipt, lost: true, exactObservation: true);
            string retry = ChangeAuditProfile.Fact(receipt, "operation") is { } merge
                ? "Run changes observe --operation " + merge + " --by <principal>." : "Run changes audit again.";
            return ChangeProblem("The audit did not finish recording its observation. " + retry);
        }
    }

    private static ChangeResponse ExactAuditDeadlineStop(string by, RecordEnvelope receipt) =>
        ChangeProblem(DeadlineStopCode, $"The command's deadline passed before it recovered the target audit. "
            + $"Run changes observe --operation {receipt.Id} --by {by} to recover it.");

    // The answer for a recorded audit with an ask for what it found. An ask that an earlier look lost can belong to an operator action.
    private ChangeResponse RecoverAuditAsk(string by, RecordEnvelope receipt, bool lost = false, ChangeClaim? merge = null, bool exactObservation = false)
    {
        RecordWritten written = AuditWritten(receipt);
        string identity = EstateModel.BodyString(receipt, "identity")!;
        string status = EstateModel.BodyString(receipt, "status")!;
        try
        {
            if (RaiseAuditAsk(by, receipt, lost, merge, exactObservation) is not { } standing) return ExactAuditDeadlineStop(by, receipt);
            return new(identity, status, AuditSummary(receipt, standing), status == "observed-success", Observation: written, Ask: AuditAsk(standing));
        }
        catch (Exception exception) when (AuditWriteInterrupted(exception))
        {
            return new(identity, status, PendingAuditAsk(receipt), false, Observation: written);
        }
    }

    private static string AuditSummary(RecordEnvelope receipt) =>
        receipt.Body.TryGetProperty("observed", out JsonElement observed)
            ? ChangeText(observed, "summary") ?? "The target audit is recorded." : "The target audit is recorded.";

    // What the audit says, and which asks of other audits answer for what it found.
    private static string AuditSummary(RecordEnvelope receipt, ChangeAuditStanding standing)
    {
        string[] others = [.. standing.Asks.Where(ask => ask.Subject != receipt.Reference).Select(ask => ask.Id)];
        return AuditSummary(receipt) + (others.Length == 0 ? "" : $" Named by {(others.Length == 1 ? "ask" : "asks")}: {string.Join(", ", others)}.");
    }

    private static string PendingAuditAsk(RecordEnvelope receipt) =>
        AuditSummary(receipt) + $" The ask is pending. Run changes observe --operation {receipt.Id} --by <principal> to recover it.";

    private static RecordWritten? AuditAsk(ChangeAuditStanding standing) =>
        standing.Open.Count == 0 && standing.Asks is [var ask, ..] ? AuditWritten(ask) : null;

    private static bool AuditWriteInterrupted(Exception exception) => exception is ChangeWriteException or ProviderUncertainException
        or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException;

    private static RecordWritten AuditWritten(RecordEnvelope record) => new(record.ExpectedPath, record.Id, record.ComputedHash);

    private static bool ValidAuditReceipt(EstateModel model, RecordEnvelope receipt) =>
        AuditProfile.IsReceipt(receipt) && model.Counts(receipt) && !EstateLoader.CheckStoredRecord(model, receipt).HasErrors;

    private static RecordEnvelope? MergeAuditReceipt(EstateModel model, string merge) =>
        model.Current("operation").Where(receipt => ChangeAuditProfile.Fact(receipt, "operation") == merge
            && ValidAuditReceipt(model, receipt))
            .OrderByDescending(receipt => receipt.AtTime).ThenByDescending(receipt => receipt.Id, StringComparer.Ordinal).FirstOrDefault();

    // The receipts of a merge's range on either route, newest first.
    private static IEnumerable<RecordEnvelope> EndpointReceipts(EstateModel model, ChangeAuditScope scope, ChangeAuditRange range) =>
        model.Current("operation").Where(receipt => AuditProfile.IsReceipt(receipt) && AuditProfile.MatchesTarget(model, scope, receipt)
            && ChangeAuditProfile.Fact(receipt, "baseline") == range.Baseline && ChangeAuditProfile.Endpoint(receipt) == range.Through)
            .OrderByDescending(receipt => receipt.AtTime).ThenByDescending(receipt => receipt.Id, StringComparer.Ordinal)
            .Where(receipt => ValidAuditReceipt(model, receipt));

    // Records the lost ask of each earlier receipt of this target, whichever route wrote it, oldest first. Newer findings wait for them,
    // so this stops at the first ask that still cannot be recorded. Caller holds the gate.
    private List<(RecordEnvelope Receipt, ChangeResponse Answer)> RecoverPendingAsks(EstateModel model, ChangeAuditScope scope, string by,
        ChangeClaim? merge = null)
    {
        var recovered = new List<(RecordEnvelope Receipt, ChangeResponse Answer)>();
        foreach (RecordEnvelope receipt in AuditProfile.Unasked(model, scope).Where(receipt => ValidAuditReceipt(model, receipt)).ToArray())
        {
            recovered.Add((receipt, RecoverAuditAsk(by, receipt, lost: true, merge)));
            if (recovered[^1].Answer.Ask is null) break;
        }
        return recovered;
    }

    // Whether an audit of the same merge was started after this receipt and never recorded what it found.
    private static bool AuditInterrupted(EstateModel model, RecordEnvelope receipt) =>
        ChangeAuditProfile.Fact(receipt, "operation") is { } merge && model.Current("operation").Any(started =>
            AuditProfile.IsAudit(started) && !AuditProfile.IsReceipt(started) && ChangeAuditProfile.Fact(started, "operation") == merge
            && GoalRules.Before(receipt, started) && model.Counts(started));

    private static bool NamesGap(RecordEnvelope receipt) =>
        ChangeAuditProfile.NeedsAsk(receipt) && ChangeAuditProfile.Fact(receipt, "complete") == "false";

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
                || ChangeAuditProfile.Endpoint(receipt) != range.Through) return false;
            // Completion checks the current range. Replay uses the receipt and ask the completed action pinned.
            if (checkCurrentBaseline && ChangeAuditProfile.Fact(receipt, "baseline") != range.Baseline) return false;
        }
        return !ChangeAuditProfile.NeedsAsk(receipt) || AuditProfile.Standing(model, receipt).Open.Count == 0
            && response.AuditAsk is { } recordedAsk && model.ById.TryGetValue(recordedAsk.Id, out RecordEnvelope? ask)
            && ask.ComputedHash == recordedAsk.Hash && AuditProfile.Answers(model, receipt, ask.Id);
    }

    private static RecordEnvelope? AuditRun(EstateModel model, ChangeResponse response) =>
        response.Observation is { } observed && model.ById.TryGetValue(observed.Id, out RecordEnvelope? run)
            && run.ComputedHash == observed.Hash ? run : null;

    /// <summary>An operator action's own look at the target of its merge.</summary>
    private sealed class ActionLook(bool fresh)
    {
        /// <summary>
        /// Whether this look reads the history whatever is on record. Passing checks need a read that this command makes after their run
        /// is on record, because no record of another look says when it read.
        /// </summary>
        internal bool Fresh => fresh;

        /// <summary>Whether this look read the history and what it read is on record.</summary>
        internal bool Read { get; set; }
    }

    private ChangeResponse RecoverMergeAudit(string by, RecordEnvelope merge, ChangeResponse response, ActionLook look)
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
            return WithMergeAudit(claim, response, look);
        }
        catch (ProviderRefusedException) { return AuditPending(response, merge.Id); }
    }

    // The answer with the audit and ask that the merge already has, and what that audit says.
    private (ChangeResponse Response, string? Summary) WithRecordedMergeAudit(ChangeClaim merge, ChangeResponse response)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? receipt = MergeAuditReceipt(model, merge.Written.Id);
            ChangeAuditScope scope = AuditScope(merge.Configuration);
            ChangeAuditRange? range = AuditProfile.Range(model, scope, model.ById[merge.Written.Id], AuditRun(model, response));
            if (range is not null && EndpointReceipts(model, scope, range).FirstOrDefault() is { } latest && NamesGap(latest)) receipt = latest;
            if (receipt is null) return (response, null);
            ChangeAuditStanding standing = AuditProfile.Standing(model, receipt);
            return (response with { Audit = AuditWritten(receipt), AuditAsk = AuditAsk(standing) },
                standing.Open.Count > 0 ? PendingAuditAsk(receipt) : AuditSummary(receipt, standing));
        }
    }

    /// <summary>Adds the merge's audit and ask to its answer.</summary>
    private ChangeResponse WithMergeAudit(ChangeClaim merge, ChangeResponse response, ActionLook? look = null)
    {
        try
        {
            RecordEnvelope? recorded;
            ChangeAuditScope scope = AuditScope(merge.Configuration);
            lock (gate)
            {
                EstateModel model = session.Load();
                recorded = MergeAuditReceipt(model, merge.Written.Id);
                ChangeAuditRange? range = Selected(model);
                if (recorded is null || range is not null && ShouldReadAgain(recorded, range, scope, model))
                {
                    List<(RecordEnvelope Receipt, ChangeResponse Answer)> recovered = RecoverPendingAsks(model, scope, merge.By, merge);
                    if (recovered is [.., { Answer.Ask: null } held])
                    {
                        ChangeResponse waiting = WithRecordedMergeAudit(merge, response).Response with { Message = response.Message + " " + held.Answer.Message };
                        return waiting.Audit?.Id == held.Receipt.Id ? waiting : AuditPending(waiting, merge.Written.Id);
                    }
                    if (range is null) return AuditPending(response, merge.Written.Id);
                    recorded = null;
                }
            }
            if (recorded is null)
            {
                // The range is selected again for each read. An ask recorded above can let it start later.
                recorded = ReadAndRecordAudit(merge.Configuration, merge.By, Selected, merge, look, out _);
                if (look is not null) look.Read = true;
            }
            return WithAuditResponse(response, RecoverAuditAsk(merge.By, recorded));

            ChangeAuditRange? Selected(EstateModel model) =>
                AuditProfile.Range(model, scope, model.ById[merge.Written.Id], AuditRun(model, response));
        }
        catch (Exception exception) when (AuditWriteInterrupted(exception) || exception is ProviderRefusedException)
        {
            return AuditPending(WithEarlierAudit(), merge.Written.Id);
        }

        // An audit made before the interrupted one stays readable, and the answer says that it is the earlier one.
        ChangeResponse WithEarlierAudit()
        {
            try
            {
                (ChangeResponse earlier, string? summary) = WithRecordedMergeAudit(merge, response);
                return summary is null ? earlier : earlier with { Message = $"{response.Message} Earlier audit: {summary}" };
            }
            catch (Exception exception) when (AuditWriteInterrupted(exception) || exception is ProviderRefusedException) { return response; }
        }

        bool ShouldReadAgain(RecordEnvelope receipt, ChangeAuditRange range, ChangeAuditScope scope, EstateModel model)
        {
            if (look is { Fresh: true } || AuditInterrupted(model, receipt)) return true;
            if (range.Through != ChangeAuditProfile.Fact(receipt, "through")) return range.EndpointReceipt is not null;
            // Keep looking at an endpoint whose coverage was once incomplete so a returning gap is visible.
            return ChangeAuditProfile.Fact(receipt, "complete") == "false"
                || EndpointReceipts(model, scope, range).Any(earlier => ChangeAuditProfile.Fact(earlier, "complete") == "false");
        }
    }

    private static ChangeResponse WithAuditResponse(ChangeResponse response, ChangeResponse audit) =>
        response with { Audit = audit.Observation, AuditAsk = audit.Ask, Message = response.Message + " " + audit.Message };

    private static ChangeResponse AuditPending(ChangeResponse response, string merge) => response with
    {
        Message = response.Message + $" The target audit is pending. Run changes observe --operation {merge} --by <principal> to recover it.",
    };

    // The asks that answer for the audit, with a new one for exactly what no ask answers for. Null when the exact observation's deadline has passed.
    private ChangeAuditStanding? RaiseAuditAsk(string by, RecordEnvelope receipt, bool lost, ChangeClaim? merge, bool exactObservation)
    {
        if (!ChangeAuditProfile.NeedsAsk(receipt)) return new([], []);
        lock (gate)
        {
            if (exactObservation && ClientOperationActivity.StopRequested) return null;
            return UnderWriteLock<ChangeAuditStanding?>(() =>
            {
                if (exactObservation && ClientOperationActivity.StopRequested) return null;
                EstateModel model = session.Load();
                ChangeAuditStanding standing = AuditProfile.Standing(model, receipt);
                if (standing.Open.Count == 0) return standing;
                ExpectPresence(by, [new("ask", "operation " + receipt.Id, "records a question that waits on its principal")],
                    "the target audit found discrepancies and asks you how to resolve them");
                JsonObject body = new()
                {
                    ["to"] = model.RootOperator!, ["state"] = "open", ["question"] = AuditProfile.Question(receipt, standing.Open),
                    ["recommendation"] = AuditProfile.Recommendation, ["consequence"] = "The target audit findings remain unresolved.",
                };
                if (exactObservation && ClientOperationActivity.StopRequested) return null;
                string id = Ulid.NewUlid().Value;
                if (lost) CarryRecoveredAsk(id, merge);
                WriteOutcome result = WriteLocked(new("ask", by, EstateServiceValues.Element(body), receipt.Reference, Id: id), model);
                if (!result.Ok) throw new ChangeWriteException(result.Problem!);
                return AuditProfile.Standing(session.Load(), receipt);
            }, problem => throw new ChangeWriteException(problem));
        }
    }
}
