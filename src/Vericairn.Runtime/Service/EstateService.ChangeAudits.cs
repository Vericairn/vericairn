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
        using IDisposable counted = SessionAction("changes audit", PresencePlan(request.By,
            () => ObservationPresence("product " + request.Product, AuditProfile.Kind)), session: null);
        ChangeClaim? audit = null;
        try
        {
            if (ClientOperationActivity.StopRequested)
                return ChangeProblem(DeadlineStopCode, "The command's deadline passed before the audit recorded its intent.");
            ChangeAuditRange range;
            lock (gate)
            {
                EstateModel model = session.Load();
                RequireChangeAuthority(model, request.By);
                if (request.From is not null && !AuditProfile.AllowsBaseline(model, request.By, request.From))
                    return ChangeProblem("change.audit-baseline", "Only the operator can name an exact starting commit with --from.");
                ChangeConfiguration configuration = ChangeConfigurationFor(model, request.Product, request.Repository, currentDeclaration: true);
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
                audit = StartAudit(configuration, request.By, range, null);
            }

            RecordEnvelope recorded = CompleteAudit(audit, range);
            return RecoverAuditAsk(request.By, recorded);
        }
        catch (ProviderRefusedException exception) { return ChangeProblem(exception.SharedSummary ?? exception.Message); }
        catch (Exception exception) when (AuditWriteInterrupted(exception))
        {
            const string message = "The target audit could not be recorded completely. Run changes audit again.";
            return audit is null ? ChangeProblem(message) : ChangeAnswer(audit, false, message) with { Operation = null, Observation = audit.Written };
        }
        finally { audit?.InFlight?.Dispose(); }
    }

    private static ChangeAuditScope AuditScope(ChangeConfiguration configuration) =>
        new(configuration.Repository.Id, configuration.Provider.Provider, configuration.Destination, configuration.Target);

    private ChangeClaim StartAudit(ChangeConfiguration configuration, string by, ChangeAuditRange range, ChangeClaim? merge)
    {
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
        string subject = merge is null ? $"product:{configuration.Product.Id}:{configuration.Product.ComputedHash}"
            : $"operation:{merge.Written.Id}:{merge.Written.Hash}";
        WriteOutcome intent = NewRecord(new("operation", by, EstateServiceValues.Element(body), subject));
        if (!intent.Ok) throw new ChangeWriteException(intent.Problem!);
        var audit = new ChangeClaim(configuration, by, body, intent.Written!);
        try { DispatchChange(audit, checkDeclaration: false); }
        catch
        {
            audit.InFlight?.Dispose();
            throw;
        }
        return audit;
    }

    private RecordEnvelope CompleteAudit(ChangeClaim audit, ChangeAuditRange range)
    {
        ChangeConfiguration configuration = audit.Configuration;
        ChangeAuditScope scope = AuditScope(configuration);
        ILookup<string, string?> covered;
        RecordEnvelope dispatch;
        lock (gate)
        {
            EstateModel model = session.Load();
            covered = AuditProfile.CoveredLandings(model, scope);
            dispatch = model.ById[audit.Written.Id];
        }
        using CancellationTokenSource cooperating = ClientOperationActivity.Cooperating(CancellationToken.None);
        ClientOperationActivity.Report("auditing the declared target");
        // Author the same envelope shape without invoking a signer. Record IDs, pins, timestamps
        // and the hash have fixed widths. An operation settlement has at most one signature,
        // including when a device becomes available after an optional unsigned dispatch.
        RecordDraft sizing = new(dispatch.Type, dispatch.By, dispatch.Body, dispatch.Subject,
            dispatch.Id, dispatch.AtTime, Format: dispatch.Format);
        JsonObject envelope = JsonNode.Parse(RecordAuthor.Create(sizing).Bytes)!.AsObject();
        envelope["signatures"] = new JsonArray(new JsonObject
        {
            ["algorithm"] = RecordSigning.Algorithm,
            ["device"] = dispatch.Id,
            ["signature"] = new string('A', (RecordSigning.SignatureBytes * 8 + 5) / 6),
        });

        string? at = null;
        ChangeAuditRead result = configuration.Provider.ReadCheckedAudit(
            new(configuration, scope, range, covered, PushObservation(audit) is not null, EstateLayout.MaxFileBytes, Measure), cooperating.Token)
            ?? AuditProfile.Unavailable(range, configuration.Repository);
        lock (gate)
        {
            audit.Body = SettledBody(result);
            SaveChange(audit, AuditStatus(result));
            return session.Load().ById[audit.Written.Id];
        }

        long Measure(ChangeAuditRead candidate)
        {
            envelope["body"] = SettledBody(candidate);
            return CanonicalJson.SerializePrettyUtf8(EstateServiceValues.Element(envelope)).LongLength;
        }

        JsonObject SettledBody(ChangeAuditRead candidate)
        {
            at ??= Now();
            JsonObject body = audit.Body.DeepClone().AsObject();
            JsonObject target = body["target"]!.AsObject();
            foreach ((string key, string value) in candidate.Facts) target[key] = value;
            JsonArray evidence = body["evidence"]!.AsArray();
            var shown = evidence.Where(item => item?["location"] is null)
                .Select(item => item?["summary"]?.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (string finding in candidate.Findings)
                if (shown.Add(finding)) evidence.Add(new JsonObject { ["summary"] = finding });
            body["status"] = AuditStatus(candidate);
            body["dispatchedAt"] ??= at;
            body["observed"] = new JsonObject
            {
                ["at"] = at,
                ["summary"] = $"Declared target {scope.Destination} ({scope.Target}). " + candidate.Summary,
            };
            return body;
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
        string message = receipt.Body.TryGetProperty("observed", out JsonElement observed)
            ? ChangeText(observed, "summary") ?? "The target audit is recorded." : "The target audit is recorded.";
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
            return new(identity, status, $"{message} The ask is pending. Run changes observe --operation {receipt.Id} --by <principal> to recover it.", false, Observation: written);
        }
    }

    private static bool AuditWriteInterrupted(Exception exception) => exception is ChangeWriteException or ProviderUncertainException
        or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException;

    private static RecordWritten AuditWritten(RecordEnvelope record) => new(record.ExpectedPath, record.Id, record.ComputedHash);

    private static bool ValidAuditReceipt(EstateModel model, RecordEnvelope receipt) =>
        AuditProfile.IsReceipt(receipt) && model.Counts(receipt) && !EstateLoader.CheckStoredRecord(model, receipt).HasErrors;

    private static RecordEnvelope? MergeAuditReceipt(EstateModel model, string merge) =>
        model.Current("operation").Where(receipt => ChangeAuditProfile.Fact(receipt, "operation") == merge
            && ValidAuditReceipt(model, receipt))
            .OrderByDescending(receipt => receipt.AtTime).ThenByDescending(receipt => receipt.Id, StringComparer.Ordinal).FirstOrDefault();

    private static bool MergeAuditRecorded(EstateModel model, RecordEnvelope merge, ChangeResponse response) =>
        response.Audit is { } saved && model.ById.TryGetValue(saved.Id, out RecordEnvelope? receipt)
        && receipt.ComputedHash == saved.Hash && ValidAuditReceipt(model, receipt)
        && ChangeAuditProfile.Fact(receipt, "operation") == merge.Id
        && (!ChangeAuditProfile.NeedsAsk(receipt) || AuditProfile.Ask(model, receipt) is { } ask
            && response.AuditAsk is { } recordedAsk && ask.Id == recordedAsk.Id && ask.ComputedHash == recordedAsk.Hash);

    private ChangeResponse RecoverMergeAudit(string by, RecordEnvelope merge, ChangeResponse response)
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
            return WithMergeAudit(claim, response);
        }
        catch (ProviderRefusedException) { return AuditPending(response, merge.Id); }
    }

    private ChangeResponse WithMergeAudit(ChangeClaim merge, ChangeResponse response)
    {
        ChangeClaim? audit = null;
        try
        {
            RecordEnvelope? recorded;
            ChangeAuditRange? range = null;
            lock (gate)
            {
                EstateModel model = session.Load();
                recorded = MergeAuditReceipt(model, merge.Written.Id);
                RecordEnvelope? endpoint = response.Observation is { } observed
                    && model.ById.TryGetValue(observed.Id, out RecordEnvelope? candidate) && candidate.ComputedHash == observed.Hash ? candidate : null;
                range = AuditProfile.Range(model, AuditScope(merge.Configuration), model.ById[merge.Written.Id], endpoint);
                if (recorded is not null && range is not null
                    && (range.EndpointReceipt is not null && range.Through != ChangeAuditProfile.Fact(recorded, "through")
                        || range.Through == ChangeAuditProfile.Fact(recorded, "through") && ChangeAuditProfile.Fact(recorded, "complete") == "false"))
                {
                    // Settle the earlier exact ask before attempting new coverage.
                    ChangeResponse earlier = RecoverAuditAsk(merge.By, recorded);
                    if (ChangeAuditProfile.NeedsAsk(recorded) && earlier.Ask is null)
                        return response with { Audit = earlier.Observation, Message = response.Message + " " + earlier.Message };
                    recorded = null;
                }
                if (recorded is null)
                {
                    if (range is null) return AuditPending(response, merge.Written.Id);
                    ExpectPresence(merge.By, MergeAuditPresence(OperationKey(EstateServiceValues.Element(merge.Body))),
                        "the declared target is audited after the checked merge");
                    audit = StartAudit(merge.Configuration, merge.By, range, merge);
                }
            }
            recorded ??= CompleteAudit(audit!, range!);
            ChangeResponse recovered = RecoverAuditAsk(merge.By, recorded);
            return response with { Audit = recovered.Observation, AuditAsk = recovered.Ask, Message = response.Message + " " + recovered.Message };
        }
        catch (Exception exception) when (AuditWriteInterrupted(exception) || exception is ProviderRefusedException)
        {
            return AuditPending(response, merge.Written.Id);
        }
        finally { audit?.InFlight?.Dispose(); }
    }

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
