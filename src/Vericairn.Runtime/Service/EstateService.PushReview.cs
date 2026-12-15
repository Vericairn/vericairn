// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record PendingPushStop(ChangeConfiguration Configuration, ChangesPushRequest Request, JsonObject Intent);

    private sealed record PreparedPush(IPushAdapter Adapter, string Directory, PushPlan Plan, string Basis)
    {
        internal void PinHeads(JsonObject target)
        {
            target["base"] = Plan.Base;
            target["remoteHead"] = Plan.RemoteHead ?? string.Empty;
            target["targetHead"] = Plan.TargetHead;
        }

        internal bool Matches(RecordEnvelope stopped)
        {
            JsonElement target = stopped.Body.GetProperty("target");
            return ChangeText(target, "base") == Plan.Base && ChangeText(target, "remoteHead") == (Plan.RemoteHead ?? string.Empty)
                && ChangeText(target, "targetHead") == Plan.TargetHead && ChangeText(target, "basis") == Basis;
        }

        internal byte[]? Render()
        {
            try
            {
                string? text = Adapter.RenderOutgoing(Directory, Plan);
                return string.IsNullOrEmpty(text) || text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))
                    ? null : new UTF8Encoding(false, true).GetBytes(text);
            }
            catch (Exception error) when (error is ProviderRefusedException or IOException or UnauthorizedAccessException or EncoderFallbackException)
            {
                return null;
            }
        }
    }

    private IReadOnlyList<PushCoverage.Covered> PushBases(ChangeConfiguration configuration, string branch, string? kept = null)
    {
        IReadOnlyList<PushCoverage.Covered> covered;
        lock (gate) covered = PushCoverage.Covering(session.Load(), configuration.Repository.Id, configuration.Destination, branch, configuration.Target);
        return kept is null ? covered : [.. covered.Where(candidate => candidate.Operation == kept)];
    }

    private static PreparedPush PreparePush(IPushAdapter adapter, string directory, string remote, ChangeConfiguration configuration,
        ChangesPushRequest request, IReadOnlyList<PushCoverage.Covered> covered, IReadOnlyList<string> recorded)
    {
        PushPlan plan = adapter.Prepare(directory, remote, request.Branch, configuration.Target, request.Head, recorded, request.Worktree);
        if (plan.Head != request.Head || plan.Branch != request.Branch || plan.Target != configuration.Target
            || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead)
            || plan.RemoteHead is { } remoteHead && !Patterns.Commit.IsMatch(remoteHead))
            throw new ProviderRefusedException("The adapter's push plan does not match the requested head and branches.");
        return new(adapter, directory, plan, covered.FirstOrDefault(c => c.Head == plan.Base)?.Operation ?? PushCoverage.MergeBase);
    }

    private ChangeResponse PreparePushStop(PendingPushStop pending)
    {
        (ChangeConfiguration configuration, ChangesPushRequest request, JsonObject intent) = pending;
        JsonElement earlier = EstateServiceValues.Element(intent["exposure"]!.AsObject());
        OutwardEffectInputs? inputs = null;
        ClientOperationActivity.Report("preparing the exact held push");
        try
        {
            IPushAdapter adapter = Providers.PushAdapter ?? throw new ProviderRefusedException("No push adapter is registered.");
            string directory = ChangeClone(configuration);
            string remote = configuration.Provider.PushRemote(configuration.Destination);
            IReadOnlyList<PushCoverage.Covered> covered = PushBases(configuration, request.Branch);
            PreparedPush prepared = PreparePush(adapter, directory, remote, configuration, request, covered, [.. covered.Select(c => c.Head)]);
            JsonObject target = intent["target"]!.AsObject();
            prepared.PinHeads(target);
            target["basis"] = prepared.Basis;
            inputs = ChangeCommitInputs(configuration, request.Head, request.Branch, prepared.Plan.TargetHead, prepared.Plan.RemoteHead);
            RetainPushPayload(target, prepared.Render());
        }
        catch (Exception error) when (error is ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException)
        {
            // The original exposure remains held even when an exact preparation cannot be shown.
        }
        if (ClientOperationActivity.StopRequested)
            return ChangeProblem(DeadlineStopCode, "The deadline passed while preparing the held push. Nothing was dispatched. Run the same command again.");
        lock (gate)
        {
            RequireChangeAuthority(request.By);
            EstateModel model = session.Load();
            RequireCurrentChangeDeclaration(model, configuration);
            Problem? problem = SetOutwardExposure(model, request.By, intent, configuration.Product.Reference, inputs: inputs);
            if (problem is not null && !ChangeExposureProblem(problem))
                return ChangeProblem(problem.Code, problem.Message);
            RetainChangeExposure(earlier, intent["exposure"]!.AsObject());
            MarkMissingPushPayload(intent["target"]!.AsObject());
            return RecordChangeExposureStop(configuration, request.By, intent, openingPayload: null);
        }
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private void HoldPreparedPush(ChangeClaim claim)
    {
        BeforeDispatch(claim, "recording the held push");
        lock (gate)
        {
            RequireChangeAuthority(claim.By);
            RequireCurrentChangeDeclaration(session.Load(), claim.Configuration);
            CheckChangeDispatchExposure(claim);
        }
        throw new ProviderRefusedException("The prepared push needs a new checked attempt before dispatch.");
    }

    private Problem? CheckStandalonePushReview(ChangeClaim claim, EstateModel model, JsonObject intent, Problem? problem)
    {
        if (problem is not null && !ChangeExposureProblem(problem)) return problem;
        if (claim.StoppedIntent is null && !ChangeExposureProblem(problem)) return problem;

        JsonObject target = intent["target"]!.AsObject();
        byte[]? payload = null;
        if (claim.PushPreparation is { } prepared)
        {
            prepared.PinHeads(target);
            target["basis"] = prepared.Basis;
            payload = prepared.Render();
        }

        target.Remove(CutRendering.PushPayloadHash);
        if (payload is not null) target[CutRendering.PushPayloadHash] = ContentHash.Sha256(payload);
        RecordEnvelope? stopped = claim.StoppedIntent;
        bool changed = stopped is not null && (payload is null || !KeepsStoppedTarget(stopped, EstateServiceValues.Element(target)));
        if (stopped is not null && !changed && !WidenedChangeExposure(stopped, intent, retainEarlierFacts: false))
            return problem;

        RetainPushPayload(target, payload);
        MarkMissingPushPayload(target);
        if (stopped is not null)
        {
            RetainChangeExposure(stopped.Body.GetProperty("exposure"), intent["exposure"]!.AsObject());
            intent["identity"] = ReplacementStopIdentity(claim.StopBaseIdentity!, stopped.Id);
            intent["evidence"]!.AsArray().Add(new JsonObject
            {
                ["summary"] = "The outgoing push or its exposure changed after the operator's review.",
                ["hash"] = stopped.ComputedHash, ["location"] = stopped.ExpectedPath,
            });
        }

        // The original attempt keeps its own target facts. The new stop has the fresh preparation and exposure.
        if (stopped is not null)
            claim.Body["target"] = JsonNode.Parse(model.ById[claim.Written.Id].Body.GetProperty("target").GetRawText());
        FinishChange(claim, "known-failure", stopped is null ? OutwardStopMessage(problem!.Code)
            : "The outgoing push or its exposure changed. Render the replacement stop before approving another push.");
        throw new ChangeExposureStopException(RecordChangeExposureStop(claim.Configuration, claim.By, intent, openingPayload: null));
    }

    private void RetainPushPayload(JsonObject target, byte[]? payload)
    {
        if (payload is null) return;
        try { target[CutRendering.PushPayloadHash] = ChangePayload.PutPush(session.Home, session.Manifest.Estate, payload); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            target.Remove(CutRendering.PushPayloadHash);
        }
    }

    // A runtime that predates push rendering cannot preserve this target pin at dispatch.
    private static void MarkMissingPushPayload(JsonObject target)
    {
        if (target[CutRendering.PushPayloadHash] is null) target["pushReview"] = "unavailable";
    }
}
