// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public OperatorCloseCandidatesResponse OperatorCloseCandidates()
    {
        lock (gate)
        {
            // Inspection neither refreshes the live store nor probes signing custody.
            EstateModel model = session.Read();
            var held = new List<OperatorHeldItem>();
            return new(CloseCandidates(model, held), CloseModelProblem(model)) { Held = held };
        }
    }

    /// <inheritdoc />
    public OperatorCloseResponse OperatorClose(OperatorCloseRequest request) => OperatorClose(request, CancellationToken.None);

    /// <inheritdoc />
    public Task<OperatorCloseResponse> OperatorCloseAsync(OperatorCloseRequest request, CancellationToken cancellationToken = default) =>
        ClientOperation.RunSynchronousAsync(nameof(OperatorClose), () => OperatorClose(request, cancellationToken), true, this, cancellationToken);

    /// <summary>Signs the displayed selections, rechecks them, then stores their acceptances as one validated batch.</summary>
    public OperatorCloseResponse OperatorClose(OperatorCloseRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Selection is null || request.Selection.Any(s => s is null || string.IsNullOrWhiteSpace(s.Key)
                || s.WorkOrder is null || s.Result is null || s.Reviews is null || s.Reviews.Any(r => r is null)))
                return new([], new("refused", "Supply the exact selections from operator close's listing.", []));
            // The caller may own mutable lists. Copy them before any presence prompt can yield control.
            OperatorCloseSelection[] selection = [.. request.Selection.Select(s => s with { Reviews = s.Reviews.ToArray() })];
            if (selection.Select(s => s.Key).Distinct(StringComparer.Ordinal).Count() != selection.Length || (!request.All && selection.Length == 0))
                return new([], new("refused", "Select distinct work-order keys, or all of the displayed candidates.", []));

            EstateModel model = session.Load();
            if (Check(model) is Problem refused) return new([], refused);
            if (selection.Length == 0) return new([]);
            var judgment = new RecordDraft("acceptance", request.By, default);
            string? refusal = ResolveSigner(model, judgment, out IRecordSigner? signer, out Problem? presenceRequired);
            if (presenceRequired is not null)
                return new([], presenceRequired);
            if (refusal is not null || signer is null)
                return new([], new("refused", "The operator needs their own admitted signing device on this machine. No unsigned acceptance is allowed.", []));

            // Each acceptance is authored completely, its id and time fixed, before the first signature, so a presence session can list it by
            // exact hash (ID-16).
            DateTimeOffset at = SessionNow();
            RecordDraft[] drafts = [.. selection.Select(item =>
            {
                RecordEnvelope result = model.ById[item.Result.Id];
                JsonElement body = JsonSerializer.SerializeToElement(new
                {
                    statement = "Closed with operator close after inspecting the exact result and passing reviews.",
                    basis = item.Reviews.Select(r => r.Id).Order(StringComparer.Ordinal).ToArray(),
                    self = result.By == request.By,
                });
                return Fixed(new RecordDraft("acceptance", request.By, body, result.Reference), at);
            })];

            // Every acceptance is announced before the first prompt, and each prompt says which of them it signs (FIX-124). From 0.9.4 a
            // presence session covers at most 16 of them by exact hash with one check, a list for each 16, each announced before its own
            // check; while an agent run this machine's worker started is unsettled, each keeps its own (ID-16).
            using IDisposable counted = SessionAction("operator close",
                NeedsPresence(signer, drafts[0], model) ? drafts.Select(d => DescribeRecord(d, model)) : null,
                ExactSession("operator close", "operator close:" + string.Join(",", selection.Select(s => s.Key + "@" + s.Result.Hash)), drafts, redatable: true));
            List<AuthoredRecord> records = [];
            foreach (RecordDraft planned in drafts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RecordDraft draft = SessionDraft(planned);
                (AuthoredRecord? record, Problem? authoringRefusal) = AuthorLocked(draft, model, [signer]);
                if (record is null) return new([], authoringRefusal);
                records.Add(record);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var stored = StoreTogetherLocked(records, "Close the operator's selected finished steps.", null, Check);
            return new(stored.Written, stored.Written.Count > 0 && stored.Problem is not null
                ? stored.Problem with { Code = "reconcile-required", Message = "Some or all selected acceptances were stored, but the batch did not finish. Inspect the returned receipts and original batch journal before retrying; do not repeat stored acceptances." }
                : stored.Problem);

            Problem? Check(EstateModel current)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RequestDeviceRefusal(current) is Problem denied) return denied;
                if (string.IsNullOrWhiteSpace(request.By) || !current.HasRole(request.By, Roles.Operator))
                    return new("denied", "Only an operator can close finished steps.", []);
                if (requestDevice.Value is { Closed: false } device && Standing(current, device.Device)?.Principal != request.By)
                    return new("denied", "An operator command can act only for the requesting device's own principal.", []);
                // From 0.9.4 (FIX-159): the shared acting refusal names the estate's error before anything is signed or stored.
                if (ActingRefusal.BeforeActing(current, "closing the selected steps") is Problem invalid) return invalid;
                List<OperatorCloseItem> candidates = CloseCandidates(current);
                if (request.All && candidates.Count != selection.Length) return CloseConflict();
                foreach (OperatorCloseSelection expected in selection)
                {
                    OperatorCloseItem? actual = candidates.SingleOrDefault(c => c.Key == expected.Key);
                    if (actual is null || actual.WorkOrder != expected.WorkOrder || actual.Result != expected.Result
                        || !actual.Reviews.Select(r => new OperatorClosePin(r.Id, r.Hash)).OrderBy(r => r.Id, StringComparer.Ordinal)
                            .SequenceEqual(expected.Reviews.OrderBy(r => r.Id, StringComparer.Ordinal)))
                        return CloseConflict();
                }
                return null;
            }
        }
    }

    private static Problem CloseConflict() => new("conflict",
        "A selected step changed or is no longer eligible: its work order, latest completed result, complete passing-review basis or acceptance moved. Read operator close again and select the current evidence; nothing was written.", []);

    private static Problem? CloseModelProblem(EstateModel model) => model.Findings.HasErrors
        ? new("rejected", "Resolve the estate's record errors before closing work.", ToFindings(model.Findings, "rejected").Findings) : null;

    /// <summary>
    /// The steps operator close offers. From 0.9.7 (FIX-202), when <paramref name="held"/> is given, each step whose latest result is
    /// not accepted and not offered joins it with what holds it: an incomplete result, a missing review or rendered cut, or a
    /// current review that does not pass.
    /// </summary>
    private List<OperatorCloseItem> CloseCandidates(EstateModel model, List<OperatorHeldItem>? held = null, Lazy<ExposureOrigins>? origins = null)
    {
        origins ??= new(() => runAdmission.Origins(model));
        var results = model.Current("result").Select(r => (Result: r, Order: WorkView.OrderOfResult(model, r)))
            .Where(r => r.Order is not null).GroupBy(r => model.Latest(r.Order!).Id)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Result.At, StringComparer.Ordinal).ThenBy(r => r.Result.Id, StringComparer.Ordinal).Last().Result, StringComparer.Ordinal);
        List<OperatorCloseItem> items = [];
        foreach (RecordEnvelope order in model.Current("work-order").OrderBy(o => EstateModel.BodyString(o, "key"), StringComparer.Ordinal))
        {
            // From 0.9.4 (FIX-141) an acceptance of the work order's current revision recorded after its current result accepts that result
            // too, as acceptances were given before they named a result's exact hash, so it is not offered for signing again.
            if (!results.TryGetValue(order.Id, out RecordEnvelope? result) || (held is null && EstateModel.BodyString(result, "outcome") != "completed")
                || model.OfType("acceptance").Any(a => a.Subject == result.Reference) || EstateStatus.RevisionAcceptance(model, result) is not null) continue;
            string key = EstateModel.BodyString(order, "key")!;
            if (EstateModel.BodyString(result, "outcome") != "completed")
            {
                held!.Add(HeldItem("close:" + key, "close", key, key + " result", result, "outcome", [], null));
                continue;
            }

            // From 0.9.4 (OPS-24, the Reviewer's re-check): a step is offered only when every current review of its exact result passes, at
            // least one; a passing review beside a failed one, or one with findings, such as a passing self-review beside a failed
            // independent review, leaves the step out, for operator close and operator act alike. From 0.9.7 (FIX-202) it is listed as held.
            RecordEnvelope[] current = [.. model.About(result.Id, "review").Where(r => model.IsCurrent(r) && r.Subject == result.Reference).OrderBy(r => r.Id, StringComparer.Ordinal)];
            RecordEnvelope[] failing = [.. current.Where(r => EstateModel.BodyString(r, "outcome") != "pass")];
            if (failing.Length > 0)
            {
                held?.Add(HeldItem("close:" + key, "close", key, key + " result", result, "review", failing, null));
                continue;
            }

            RecordEnvelope[]? basis = PassingReviewBasis(model, result, current, origins);
            if (basis is null || basis.Length == 0)
            {
                held?.Add(HeldItem("close:" + key, "close", key, key + " result", result, "unreviewed", [], null, needsRenderedReview: basis is null));
                continue;
            }

            OperatorCloseReview[] reviews = [.. basis.Select(r => new OperatorCloseReview(r.Id, r.ComputedHash,
                EstateModel.BodyString(r, "independence")!, EstateModel.BodyString(r, "summary")!))];
            items.Add(new(key, new(order.Id, order.ComputedHash), EstateModel.BodyString(order, "exitQuestion")!,
                new(result.Id, result.ComputedHash), EstateModel.BodyString(result, "outcome")!, EstateModel.BodyString(result, "summary")!, reviews));
        }
        return items;
    }
}
