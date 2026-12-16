// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Requests = Vericairn.Records.Estate.OperatorRequests;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record OpeningPayload(string Title, string Body);

    private enum CheckedResumeRoute { Opening, Merge }

    private static CheckedResumeRoute? CheckedResumeFor(RecordEnvelope stopped) =>
        EstateModel.BodyString(stopped, "action") switch
        {
            "change-open" => CheckedResumeRoute.Opening,
            "change-merge" => CheckedResumeRoute.Merge,
            _ => null,
        };

    private ChangeResponse ResumeStoppedChange(ChangesObserveRequest request)
    {
        if (request.Cancel is not null) return ChangeProblem("Choose either cancellation or resumption.");
        try
        {
            RecordEnvelope stopped;
            lock (gate)
            {
                EstateModel model = session.Load();
                RequireChangeStopOperator(model, request.By);
                stopped = FindStoppedChange(model, request.Operation);
                if (OperatorReviewStop(stopped))
                    throw new ProviderRefusedException("Resume the original operator record command for this action review.");
                if (DuplicateChangeStopRequests(model, stopped) is { } problem)
                    return ChangeProblem(problem.Code, problem.Message) with { Problem = problem };
                RequireChangeAuthority(request.By);
                RecordEnvelope? requestRecord = CurrentOutwardStopRequest(model, stopped, request.By);
                if (WantsExactEffectReview(stopped) && (requestRecord is null
                    || HeldEffectFor(model, requestRecord) is not { } exact
                    || DescribeHeldEffect(model, request.By, exact) is not { Resume.Length: > 0, PreviewWhileHeld: false, Reconcile: null }))
                {
                    RecordEnvelope currentStop = LatestEffectStop(model, stopped);
                    return HeldChangeResponse(model, currentStop);
                }
                RequireResumableChange(model, stopped);
                RequireChangeStopApproval(model, stopped, request.By);
            }

            JsonElement target = stopped.Body.GetProperty("target");
            string product = ChangeText(target, "product")!;
            string head = ChangeText(target, "head")!;
            string? branch = ChangeText(target, "branch");
            switch (CheckedResumeFor(stopped))
            {
                case CheckedResumeRoute.Opening:
                    string? hash = ChangeText(target, "contentHash");
                    byte[]? bytes = hash is null ? null : ChangePayload.ReadOpening(session.Home, session.Manifest.Estate, hash);
                    if (bytes is null || JsonSerializer.Deserialize<OpeningPayload>(bytes) is not { Title: not null, Body: not null } payload)
                        return ChangeProblem("The exact stopped opening payload is unavailable. Cancel the intent before preparing a new opening.");
                    return ChangesOpen(new(product, branch!, head, payload.Title, payload.Body, request.By), stopped.Id);
                case CheckedResumeRoute.Merge:
                    return ChangesMerge(new(product, ChangeText(target, "pullRequest")!, head, request.By), stopped.Id);
                default:
                    return ChangeProblem("This stopped effect has no checked resume route.");
            }
        }
        catch (ProviderRefusedException error) { return ChangeProblem(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ObjectCorruptedException)
        {
            return ChangeProblem("The pinned change or its exact opening payload could not be read.");
        }
    }

    private ChangeResponse CancelStoppedChange(EffectDisposition disposition, string by, string reason)
    {
        if (!disposition.Cancellable) return ChangeDispositionResponse(disposition);
        RecordEnvelope current = disposition.Current;
        JsonObject body = JsonNode.Parse(current.Body.GetRawText())!.AsObject();
        body["status"] = "canceled";
        body["reconciliation"] = reason;
        body["observed"] = new JsonObject { ["summary"] = "The operator canceled the stopped intent before dispatch.", ["at"] = Now() };
        WriteOutcome canceled = Write(new("operation", by, EstateServiceValues.Element(body), current.Subject, current.Id));
        if (canceled.Written is not { } written) return ChangeProblem(canceled.Problem!.Code, canceled.Problem.Message);

        EffectDisposition stored = DispositionOf(session.Load(), disposition.Stop);
        if (stored.State != EffectState.Canceled) return ChangeDispositionResponse(stored);
        JsonElement target = current.Body.GetProperty("target");
        return new(EstateModel.BodyString(current, "identity")!, "canceled", "The operator canceled the stopped intent before dispatch.", true,
            written, Head: ChangeText(target, "head"), PullRequest: ChangeText(target, "pullRequest"));
    }

    private static Problem? DuplicateChangeStopRequests(EstateModel model, RecordEnvelope stopped)
    {
        HashSet<string> requests = OperatorRequestType.StopRequestRoots(model, stopped).Select(request => request.ExpectedPath).ToHashSet(StringComparer.Ordinal);
        FindingDto[] duplicates = [.. model.Findings.Where(finding => finding.Code == OperatorRequestType.DuplicateStop && requests.Contains(finding.Location))
            .Select(finding => new FindingDto("error", finding.Code, finding.Location, finding.Message))];
        return duplicates.Length == 0 ? null : new(OperatorRequestType.DuplicateStop,
            "More than one operator request pins this stopped operation. Resolve the duplicate reported by estate check before resuming.", duplicates);
    }

    // Called under the runtime gate both when the operator claims a stop and when the same release is checked before dispatch.
    private RecordEnvelope RequireChangeStopApproval(EstateModel model, RecordEnvelope stopped, string by)
    {
        RequireChangeStopOperator(model, by);
        if (MergeRangeStop(stopped))
            throw new ProviderRefusedException("This merge is waiting for a review of the exact incoming range. Record the range review before retrying the merge.");
        if (DuplicateChangeStopRequests(model, stopped) is { } duplicate)
            throw new ProviderRefusedException(duplicate.Message);
        string? reviewer = by;
        if (OperatorReviewStop(stopped))
        {
            if (stopped.By != by) throw new ProviderRefusedException("Resume the reviewed operator action as its original author.");
            reviewer = model.CurrentEstate is { } estate ? EstateModel.BodyString(estate, "operator") : null;
        }
        return CurrentOutwardStopApproval(model, stopped, reviewer, requireUsableRoute: true)
            ?? throw new ProviderRefusedException("The addressed operator must close the exact request as done after rendering it and signing with verified presence on this runtime.");
    }

    private static RecordEnvelope? CurrentOutwardStopRequest(EstateModel model, RecordEnvelope stopped, string? reviewer)
    {
        RecordEnvelope[] roots = [.. OperatorRequestType.StopRequestRoots(model, stopped).Where(model.Counts)];
        if (roots.Length != 1 || DuplicateChangeStopRequests(model, stopped) is not null) return null;
        RecordEnvelope root = roots[0];
        RecordEnvelope request = model.Latest(root);
        return root.By == stopped.By && EstateModel.BodyString(root, "askedBy") == stopped.By
            && model.Counts(request) && request.Subject == stopped.Reference
            && EstateModel.BodyString(request, "to") == reviewer ? request : null;
    }

    internal RecordEnvelope? CurrentOutwardStopApproval(EstateModel model, RecordEnvelope stopped, string? reviewer, bool requireUsableRoute = false,
        Func<RecordEnvelope, string?>? render = null)
    {
        if (!requireUsableRoute && WantsExactEffectReview(stopped)
            && (!CurrentUndispatchedEffect(model, stopped) || EffectRenderingInvalidated(model, stopped))) return null;
        if (reviewer is null || CurrentOutwardStopRequest(model, stopped, reviewer) is not { } request) return null;
        if (requireUsableRoute && HeldEffectFor(model, request) is { } exact)
        {
            if (EffectApprovalProblem(model, reviewer, exact) is { } refused)
                throw new ProviderRefusedException(refused.Message);
            if (ReadHeldEffect(model, reviewer, request, complete: true).Problem is { } unavailable)
                throw new ProviderRefusedException(unavailable);
        }

        ExposureOrigins origins = runAdmission.Origins(model);
        return Requests.Closures(model, request).FirstOrDefault(close =>
            close.Type == "operator-request-close" && close.By == reviewer && close.Subject == request.Reference
            && EstateModel.BodyString(close, "outcome") == "done" && model.HasRoleAt(close.By, Roles.Operator, close)
            && origins.CanCut(close, history: null, render));
    }

    private void RequireChangeStopOperator(EstateModel model, string by)
    {
        if (!model.HasRole(by, Roles.Operator) || !GoalRules.IsPerson(model, by)
            || McpActive || RunEnvironment.IsRunProcess || runMcpTicket.Value is not null)
            throw new ProviderRefusedException("Only a human operator acting outside an agent session can resume a stopped change.");
    }

    private static RecordEnvelope FindStoppedChange(EstateModel model, string id)
    {
        if (Ulid.IsValid(id) && model.ById.TryGetValue(id, out RecordEnvelope? stopped)
            && ChangeOperationRulesForRuntime(stopped) && OutwardExposure.IsStop(stopped))
            return stopped;
        throw new ProviderRefusedException("Name the exact stopped push, opening or merge intent.");
    }

    private void RequireResumableChange(EstateModel model, RecordEnvelope stopped)
    {
        EffectDisposition disposition = DispositionOf(model, stopped);
        if (disposition.State != EffectState.Active) throw new ProviderRefusedException(disposition.Reason);
    }

    private ChangeClaim ClaimStoppedChange(EstateModel model, ChangeConfiguration configuration, string by, string identity,
        string action, string name, string head, string stoppedOperation, byte[]? openingPayload, string? reconciliation)
    {
        RecordEnvelope stopped = FindStoppedChange(model, stoppedOperation);
        RecordEnvelope current = model.Latest(stopped);
        bool retry = OperatorReviewStop(stopped) && EstateModel.BodyString(current, "status") == "known-failure"
            && EstateModel.BodyString(current, "dispatchedAt") is not null && !string.IsNullOrWhiteSpace(reconciliation);
        if (!retry) RequireResumableChange(model, stopped);
        string stoppedIdentity = EstateModel.BodyString(stopped, "identity")!;
        if (changeEffects.Contains(stoppedIdentity) || changeEffects.Contains(identity))
            throw new ProviderRefusedException("This effect is already in progress.");
        RecordEnvelope latestStop = LatestChangeStop(model, identity, stopped);
        if (latestStop.Reference != stopped.Reference)
            throw new ProviderRefusedException($"The exposure changed after review. Review and resume the new stop {latestStop.Id}.");
        // Dispatch-time stops have their own line because the first intent already records a passing verdict.
        if (stoppedIdentity != identity)
        {
            string prefix = ReplacementStopIdentity(identity, "");
            string earlierId = stoppedIdentity.StartsWith(prefix, StringComparison.Ordinal) ? stoppedIdentity[prefix.Length..] : "";
            if (!model.ById.TryGetValue(earlierId, out RecordEnvelope? earlier) || earlier.Supersedes is not null
                || !EffectStopIdentity.KeepsPredecessor(stopped, earlier, checkedBaseIdentity: identity)
                || !ChangeOperationRulesForRuntime(earlier)
                || EstateModel.BodyString(model.Latest(earlier), "status") != "known-failure"
                || !(EstateModel.BodyString(earlier, "identity") == identity
                    || OutwardExposure.IsStop(earlier) && EstateModel.BodyString(earlier, "identity")?.StartsWith(prefix, StringComparison.Ordinal) == true))
                throw new ProviderRefusedException("The stopped attempt no longer matches the original change.");
        }

        JsonObject pins = ChangeIntent(configuration, action, stoppedIdentity, head)["target"]!.AsObject();
        pins[action == "change-merge" ? "pullRequest" : "branch"] = name;
        if (openingPayload is not null) pins["contentHash"] = ContentHash.Sha256(openingPayload);
        JsonElement heldTarget = stopped.Body.GetProperty("target");
        if (!heldTarget.TryGetProperty("declaration", out _))
        {
            pins.Remove("declaration");
            pins.Remove("declarationHash");
        }
        if (EstateModel.BodyString(stopped, "action") != action || EstateModel.BodyString(stopped, "provider") != configuration.Provider.Provider
            || pins.Any(pin => ChangeText(heldTarget, pin.Key) != pin.Value!.GetValue<string>()))
            throw new ProviderRefusedException("The stopped change's declaration or payload no longer matches its exact pins.");
        if (UnresolvedChange(model, configuration, action, name, identity, stoppedIdentity) is not null)
            throw new ProviderRefusedException("Another unresolved intent names this branch or pull request. Reconcile it before resuming.");
        RecordEnvelope approval = RequireChangeStopApproval(model, stopped, by);
        JsonObject body = JsonNode.Parse(current.Body.GetRawText())!.AsObject();
        RecordWritten written = new(current.ExpectedPath, current.Id, current.ComputedHash);
        if (retry)
        {
            body["status"] = "uncertain";
            body["dispatchedAt"] = Now();
            body["reconciliation"] = reconciliation;
            WriteOutcome attempt = NewRecord(new("operation", by, EstateServiceValues.Element(body), current.Subject!.ToString(), current.Id));
            written = attempt.Written ?? throw new ChangeWriteException(attempt.Problem!);
        }
        else if (EstateModel.BodyString(current, "status") == "known-failure")
            body["reconciliation"] = "The earlier attempt failed before dispatch. The operator's reviewed stop still pins this intent.";
        return new(configuration, by, body, written)
            { StoppedIntent = stopped, StopApproval = approval, StopBaseIdentity = identity, OpeningPayload = openingPayload, PriorAttempt = retry ? current : null };
    }

    private static string ReplacementStopIdentity(string identity, string earlierId) => EffectStopIdentity.Replacement(identity, earlierId);

    private static RecordEnvelope LatestChangeStop(EstateModel model, string identity, RecordEnvelope stopped) =>
        EffectStopIdentity.Latest(model, identity, stopped);

    // Called while storing a cancellation with the current model under the working tree's write lock.
    private string? StoppedChangeCancellationWriteProblem(EstateModel model, RecordEnvelope cancellation)
    {
        if (CheckedChangeUpgrade.CheckedWriteProblem(model) is { } recovery) return recovery;
        if (ActingRefusal.BeforeActing(model, "canceling the held effect") is { } invalid) return invalid.Message;
        RecordEnvelope previous = model.ById[cancellation.Supersedes!];
        RecordEnvelope stop = model.ById[model.Chain(previous)[0]];
        return model.Latest(previous).Reference != previous.Reference
            || !DispositionOf(model, stop).Cancellable
            ? "The stopped effect changed before its cancellation could be stored. Refresh the held items."
            : null;
    }

    private static bool IsStoppedChangeCancellation(EstateModel model, RecordEnvelope cancellation) =>
        ChangeOperationRulesForRuntime(cancellation)
        && EstateModel.BodyString(cancellation, "status") == "canceled"
        && EstateModel.BodyString(cancellation, "dispatchedAt") is null
        && cancellation.Supersedes is { } previous && model.ById.TryGetValue(previous, out RecordEnvelope? prior)
        && OutwardExposure.IsStop(model.ById[model.Chain(prior)[0]]);

    private bool ObservedChangeCancellation(EstateModel model, RecordEnvelope cancellation) =>
        IsStoppedChangeCancellation(model, cancellation)
        && model.HasRoleAt(cancellation.By, Roles.Operator, cancellation) && GoalRules.IsPerson(model, cancellation.By)
        && model.Counts(cancellation) && !model.Findings.Any(finding => finding.Severity == Severity.Error
            && (finding.Location == cancellation.ExpectedPath || finding.Location.StartsWith(cancellation.ExpectedPath + "#", StringComparison.Ordinal)))
        && !EffectStopIdentity.MayHaveDispatched(model, cancellation)
        && runAdmission.Origins(model).ObservedWithoutExposure(cancellation);

    private static bool KeepsStoppedTarget(RecordEnvelope stopped, JsonElement target) =>
        stopped.Body.GetProperty("target").EnumerateObject().All(pin =>
            target.TryGetProperty(pin.Name, out JsonElement value) && JsonElement.DeepEquals(pin.Value, value));

    private bool ReviewedEffectMayHaveDispatched(EstateModel model, RecordEnvelope operation)
    {
        RecordEnvelope root = model.ById[model.Chain(operation)[0]];
        return OutwardExposure.IsStop(root) && WantsExactEffectReview(root)
            && DispositionOf(model, root).State == EffectState.PossibleDispatch;
    }

    private bool ReservesChange(EstateModel model, RecordEnvelope revision)
    {
        RecordEnvelope root = model.ById[model.Chain(revision)[0]];
        if (OutwardExposure.IsStop(root)) return DispositionOf(model, root).Holds;
        string? status = EstateModel.BodyString(revision, "status");
        return status is "not-started" or "dispatched" or "uncertain"
            || status != "observed-success" && EstateModel.BodyString(root, "action") is { } action
            && Providers.EffectHold(action)?.RequiresHold(root.Body) == true
            && EffectStopIdentity.MayHaveDispatched(model, revision);
    }

    private RecordEnvelope? UnresolvedChange(EstateModel model, ChangeConfiguration configuration, string action,
        string name, string identity, string? stoppedIdentity = null) =>
        model.Current("operation").FirstOrDefault(candidate => EstateModel.BodyString(candidate, "action") == action
            && !MergeRangeStop(candidate) && EstateModel.BodyString(candidate, "identity") is { } candidateIdentity
            && candidateIdentity != identity && candidateIdentity != stoppedIdentity
            && candidate.Body.TryGetProperty("target", out JsonElement target)
            && (ChangeText(target, "repository") == configuration.Repository.Id
                || EstateModel.BodyString(candidate, "provider") == configuration.Provider.Provider
                    && string.Equals(ChangeText(target, "destination"), configuration.Destination, StringComparison.OrdinalIgnoreCase))
            && ChangeText(target, action == "change-merge" ? "pullRequest" : "branch") == name
            && ReservesChange(model, candidate));
}
