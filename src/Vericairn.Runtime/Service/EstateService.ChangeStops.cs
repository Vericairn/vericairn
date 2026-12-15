// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using Requests = Vericairn.Records.Estate.OperatorRequests;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record OpeningPayload(string Title, string Body);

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
                RequireResumableChange(model.Latest(stopped));
                RequireChangeStopApproval(model, stopped, request.By);
            }

            JsonElement target = stopped.Body.GetProperty("target");
            string product = ChangeText(target, "product")!;
            string head = ChangeText(target, "head")!;
            string? branch = ChangeText(target, "branch");
            switch (EstateModel.BodyString(stopped, "action"))
            {
                case "change-push":
                    string? worktree;
                    lock (gate) worktree = session.Live.Meta(StoppedWorktreeKey(stopped.Id));
                    return ChangesPush(new(product, branch!, head, request.By) { Worktree = worktree }, stopped.Id);
                case "change-open":
                    string? hash = ChangeText(target, "contentHash");
                    byte[]? bytes = hash is null ? null : ChangePayload.ReadOpening(session.Home, session.Manifest.Estate, hash);
                    if (bytes is null || JsonSerializer.Deserialize<OpeningPayload>(bytes) is not { Title: not null, Body: not null } payload)
                        return ChangeProblem("The exact stopped opening payload is unavailable. Cancel the intent before preparing a new opening.");
                    return ChangesOpen(new(product, branch!, head, payload.Title, payload.Body, request.By), stopped.Id);
                default:
                    return ChangesMerge(new(product, ChangeText(target, "pullRequest")!, head, request.By), stopped.Id);
            }
        }
        catch (ProviderRefusedException error) { return ChangeProblem(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ObjectCorruptedException)
        {
            return ChangeProblem("The pinned change or its exact opening payload could not be read.");
        }
    }

    private ChangeResponse CancelStoppedChange(RecordEnvelope current, string by, string reason)
    {
        if (EstateModel.BodyString(current, "status") == "canceled")
            return ChangePriorRefusal(current, "The stopped intent was already canceled.");
        JsonObject body = JsonNode.Parse(current.Body.GetRawText())!.AsObject();
        body["status"] = "canceled";
        body["reconciliation"] = reason;
        body["observed"] = new JsonObject { ["summary"] = "The operator canceled the stopped intent before dispatch.", ["at"] = Now() };
        WriteOutcome canceled = NewRecord(new("operation", by, EstateServiceValues.Element(body), current.Subject!.ToString(), current.Id));
        if (canceled.Written is not { } written) return ChangeProblem(canceled.Problem!.Code, canceled.Problem.Message);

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
        RecordEnvelope? root = OperatorRequestType.StopRequestRoots(model, stopped)
            .Where(candidate => model.Counts(candidate) && candidate.By == stopped.By && EstateModel.BodyString(candidate, "askedBy") == stopped.By
                && EstateModel.BodyString(candidate, "to") == reviewer)
            .OrderBy(candidate => candidate.At, StringComparer.Ordinal).ThenBy(candidate => candidate.Id, StringComparer.Ordinal).FirstOrDefault();
        if (root is not null && model.Latest(root) is { } request && model.Counts(request))
        {
            ExposureOrigins origins = runAdmission.Origins(model);
            RecordEnvelope? approval = Requests.Closures(model, request).FirstOrDefault(close =>
                close.Type == "operator-request-close" && close.By == reviewer && close.Subject == request.Reference
                && EstateModel.BodyString(close, "outcome") == "done" && model.HasRoleAt(close.By, Roles.Operator, close)
                && origins.CanCut(close));
            if (approval is not null) return approval;
        }
        throw new ProviderRefusedException("The addressed operator must close the exact request as done after rendering it and signing with verified presence on this runtime.");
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

    private static void RequireResumableChange(RecordEnvelope current)
    {
        if (EstateModel.BodyString(current, "status") is not ("not-started" or "known-failure")
            || EstateModel.BodyString(current, "dispatchedAt") is not null)
            throw new ProviderRefusedException("This stopped intent was canceled or has already entered dispatch. Observe the recorded operation for its outcome.");
    }

    private ChangeClaim ClaimStoppedChange(EstateModel model, ChangeConfiguration configuration, string by, string identity,
        string action, string name, string head, string stoppedOperation, byte[]? openingPayload, string? reconciliation)
    {
        RecordEnvelope stopped = FindStoppedChange(model, stoppedOperation);
        RecordEnvelope current = model.Latest(stopped);
        bool retry = OperatorReviewStop(stopped) && EstateModel.BodyString(current, "status") == "known-failure"
            && EstateModel.BodyString(current, "dispatchedAt") is not null && !string.IsNullOrWhiteSpace(reconciliation);
        if (!retry) RequireResumableChange(current);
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

    private static string ReplacementStopIdentity(string identity, string earlierId) => identity + ":exposure:" + earlierId;

    private static string BaseStopIdentity(RecordEnvelope stopped)
    {
        string identity = EstateModel.BodyString(stopped, "identity")!;
        int replacement = identity.IndexOf(":exposure:", StringComparison.Ordinal);
        return replacement < 0 ? identity : identity[..replacement];
    }

    private static RecordEnvelope LatestChangeStop(EstateModel model, string identity, RecordEnvelope stopped)
    {
        var stops = model.OfType("operation").Where(candidate => OutwardExposure.IsStop(candidate)
            && EstateModel.BodyString(candidate, "identity")?.StartsWith(ReplacementStopIdentity(identity, ""), StringComparison.Ordinal) == true)
            .ToLookup(candidate => EstateModel.BodyString(candidate, "identity"));
        // The signed operation identities are unique. Also bound the walk when inspecting invalid imported records.
        var visited = new HashSet<string>(StringComparer.Ordinal) { stopped.Id };
        while (stops[ReplacementStopIdentity(identity, stopped.Id)].FirstOrDefault(next => visited.Add(next.Id)) is { } next)
            stopped = next;
        return stopped;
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
        && runAdmission.Origins(model).ObservedWithoutExposure(cancellation);

    private static bool KeepsStoppedTarget(RecordEnvelope stopped, JsonElement target) =>
        stopped.Body.GetProperty("target").EnumerateObject().All(pin =>
            target.TryGetProperty(pin.Name, out JsonElement value) && JsonElement.DeepEquals(pin.Value, value));

    private static RecordEnvelope? UnresolvedChange(EstateModel model, ChangeConfiguration configuration, string action,
        string name, string identity, string? stoppedIdentity = null) =>
        model.Current("operation").FirstOrDefault(candidate => EstateModel.BodyString(candidate, "action") == action
            && !MergeRangeStop(candidate) && EstateModel.BodyString(candidate, "identity") is { } candidateIdentity
            && candidateIdentity != identity && candidateIdentity != stoppedIdentity
            && EstateModel.BodyString(candidate, "status") is "not-started" or "dispatched" or "uncertain"
            && candidate.Body.TryGetProperty("target", out JsonElement target)
            && (ChangeText(target, "repository") == configuration.Repository.Id
                || EstateModel.BodyString(candidate, "provider") == configuration.Provider.Provider
                    && string.Equals(ChangeText(target, "destination"), configuration.Destination, StringComparison.OrdinalIgnoreCase))
            && ChangeText(target, action == "change-merge" ? "pullRequest" : "branch") == name);
}
