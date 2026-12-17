// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string StepBasisChangedCode = "operation.step-basis-changed";

    private sealed record StepInspection(GoalStepBasis? Basis, JsonElement? Routing, JsonElement? Brief, JsonElement? Exposure, Problem? Problem)
    {
        public GoalStepResponse Report(GoalStepResponse response, IReadOnlyList<string>? paths = null)
        {
            JsonElement? exposure = Exposure;
            if (Exposure is { } inspected && response.Problem is { } refusal)
            {
                JsonObject report = JsonNode.Parse(inspected.GetRawText())!.AsObject();
                report["verdict"] = refusal.Code;
                exposure = Element(report);
            }

            return response with { Basis = Basis, Routing = Routing, Brief = Brief, Exposure = exposure, PermittedChanges = paths };
        }
    }

    private StepInspection InspectStep(EstateModel model, RecordEnvelope goal, GoalStepRequest request, Taken? step = null, bool includeBasis = true, bool preview = false, Lazy<MachineDeviceInventory>? custody = null, int? previewOffset = null, bool proposal = false, Lazy<RecordEnvelope?>? previewEstateRepository = null)
    {
        NextEligible.Route? route = step?.Route;
        bool launches = route is { State: "agent", Session: null };
        RecordEnvelope? resource = request.Repository is { } repository ? Latest(model, repository, "resource") : null;
        IAgentLauncher? launcher = route?.Launcher is { } launcherName ? Providers.Launcher(launcherName) : null;
        RecordEnvelope? assignment = route?.Assignment;
        JsonElement? brief = assignment?.Body.TryGetProperty("brief", out JsonElement existing) == true ? existing : null;
        if (step is not null && assignment is null && route?.State is "agent" or "person" or "reserved")
        {
            (JsonObject body, _, _) = RoutedStepBody(model, goal, step, request);
            JsonElement draft = Element(body);
            assignment = InspectionAssignment(draft);
            brief = draft.GetProperty("brief");
        }

        string? clone = null;
        string? branch = null;
        string? targetHead = null;
        string? configuration = null;
        Problem? localProblem = null;
        Problem? workspaceContract = null;
        RunBoundaries? boundaries = null;
        if (launches && assignment is not null && step is not null)
        {
            string estate = session.Manifest.Estate;
            if (resource is not null && EstateModel.BodyString(resource, "kind") == "repository")
            {
                clone = model.Chain(resource).Append(request.Repository!).Select(id => RepositoryClones.Find(estate, id)).FirstOrDefault(Directory.Exists);
            }

            if (clone is null)
            {
                localProblem = InspectionProblem("Name a repository resource whose clone is registered on this machine.");
            }

            IWorkspaceProvider? workspaces = Providers.Workspace("git");
            if (workspaces is not null) workspaceContract = RunAdmissionService.WorkspaceContractProblem(workspaces);

            branch = RunAdmissionService.Branch(EstateModel.BodyString(step.Order, "key") ?? step.Order.Id, assignment, RequestedStepBranch(step, request));
            try
            {
                if (launcher is not null && runAdmission.Configuration(launcher, request.Configuration) is { } selected
                    && selected.Launcher == launcher.Launcher && (request.Configuration is null || request.Configuration == selected.Name))
                {
                    JsonObject cap = AgentRuns.CapFor(AgentRuns.Of(model, goal), request.WallMinutes);
                    JsonObject selection = RunSelection.Resolve(selected, launcher.ExecutionCapabilities,
                        RunSelection.Sources(model, goal, assignment), request.Execution, Element(cap));
                    boundaries = RunBoundaries.FromSelection(selection).ForAssignment(model, assignment, default);
                    var store = new WorkerConfigurationStore();
                    configuration = includeBasis ? StepHash(new
                    {
                        selected, request.By, request.Settings, request.Execution, request.Allocation, request.WallMinutes,
                        request.Search, request.ContextPackage, request.Repository, branch, request.Base,
                        setup = store.ReadSetup(launcher.Launcher, resource is null ? [] : model.Chain(resource)),
                        workspaceRoot = store.ReadWorkspaceRoot(),
                        workspaceProvider = workspaces?.Descriptor,
                        adapter = store.ReadAdapter(),
                    }) : null;
                }
                else if (includeBasis || proposal)
                {
                    localProblem ??= InspectionProblem("A matching explicit launcher configuration could not be established.");
                }
            }
            catch (ProviderRefusedException exception)
            {
                localProblem ??= InspectionProblem(exception.Message);
            }
        }

        JsonElement? exposure = null;
        Problem? exposureProblem = null;
        if (step is not null)
        {
            RecordEnvelope subject = assignment ?? InspectionAssignment(Element(new JsonObject
            {
                ["step"] = step.Step is { } selectedStep ? new JsonObject { ["key"] = selectedStep.Step.Key, ["instance"] = selectedStep.Instance } : null,
                ["brief"] = new JsonObject
                {
                    ["sources"] = JsonSerializer.SerializeToNode(step.Step?.Inputs.Where(input => input.Projection is null).Select(input => input.Carrier?.Reference), ProtocolJson.Options),
                },
            }));
            RunExposure facts = runAdmission.Exposure(model, subject, step.Order, goal, resource, launcher, clone, branch, request.Base, launches: launches, boundaries: boundaries, custody: launches ? custody?.Value : null, declaredStep: proposal ? step.Step?.Step ?? step.Standing?.Step : null,
                previewEstateRepository: previewEstateRepository);
            if (proposal)
                facts.Labels = [.. facts.Labels, "draft plan; dispatch requires activation and a fresh goal step check"];
            if (launches)
                facts.Labels = [.. facts.Labels, "launcher tool inventory is unprobed until launch preflight"];
            bool unprobed = preview && launches && clone is null;
            if (unprobed)
                facts.Labels = [.. facts.Labels, "Run goal step --check with the intended repository and configuration for the launch verdict."];
            targetHead = facts.WorkspaceBase;
            workspaceContract ??= facts.WorkspaceContractProblem;
            if (launches && facts.CheckoutProblem is string checkoutProblem)
                localProblem ??= InspectionProblem($"The workspace could not be prepared: {checkoutProblem}");
            if (launches && targetHead is null)
                localProblem ??= InspectionProblem("The target workspace's committed head could not be established.");
            Problem? runEffects = preview ? facts.PreviewRefusal : facts.Refusal;
            if (includeBasis && launches && request.Search is { Count: > 0 })
            {
                facts.Read("optional context sources", "requested context search", unknown: true, unprobed: true);
            }
            Problem? verdict = null;
            if (route?.Session is not null && facts.Reads)
            {
                Problem? stop = runEffects;
                exposureProblem = new Problem(stop?.Code ?? "operation.exposure",
                    "A live session cannot carry a step whose exposure reads. Use a launched run or review the exact inputs." + (stop is null ? string.Empty : " " + stop.Message),
                    stop?.Findings ?? (preview ? [] : facts.Findings("operation.exposure")));
                verdict = exposureProblem;
            }
            else if (proposal && route?.State == "effect")
            {
                exposureProblem = verdict = facts.OutwardEffect().Stop;
            }
            else if (launches)
            {
                Problem? custodyProblem = RunAdmissionService.CustodyProblem(model, goal.Id, route!.Principal!, facts.Custody);
                IReadOnlyList<string> budget = proposal
                    ? AgentRuns.StartRefusals(model, goal, route.Assignment?.Id, Element(AgentRuns.CapFor(AgentRuns.Of(model, goal), request.WallMinutes)))
                        .Where(refusal => refusal.Code != "operation.fenced").Select(refusal => refusal.Message).ToArray()
                    : route.Budget;
                Problem? budgetProblem = budget.Count > 0 ? InspectionProblem(string.Join(" ", budget)) : null;
                verdict = workspaceContract ?? (preview || proposal
                    ? runEffects ?? custodyProblem ?? budgetProblem ?? localProblem
                    : localProblem ?? budgetProblem ?? runEffects ?? custodyProblem);
                // Dispatch validates the repository and checkout before it can check that checkout's instruction files.
                Problem? dispatchProblem = clone is null || facts.CheckoutProblem is not null ? null : runEffects ?? custodyProblem;
                exposureProblem = request.Check ? verdict : workspaceContract ?? dispatchProblem;
            }

            if (!includeBasis && !preview && !proposal) return new(null, null, null, null, exposureProblem);
            if (unprobed) exposureProblem = null;
            JsonObject report = preview ? facts.Card(unprobed ? "unprobed" : verdict?.Code ?? "pass", previewOffset) : facts.Document;
            if (!preview) report["verdict"] = verdict?.Code ?? "pass";
            exposure = Element(report);
        }

        JsonElement? routing = includeBasis || proposal ? DescribeRoute() : null;
        if (!includeBasis) return new(null, routing, proposal ? brief : null, exposure, exposureProblem);

        var grants = new SortedDictionary<string, string>(StringComparer.Ordinal);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var principals = new HashSet<string>(StringComparer.Ordinal) { request.By };
        if (route?.Principal is { } principal) principals.Add(principal);
        foreach (Routing.Candidate candidate in route?.Candidates ?? []) principals.Add(candidate.Principal);
        foreach (RecordEnvelope grant in model.Current("authority").Where(grant => principals.Contains(EstateModel.BodyString(grant, "grantee") ?? string.Empty)
            && !EstateModel.Expired(grant, now) && model.CountingRecords.Contains(grant)))
        {
            grants[model.Chain(grant)[0]] = grant.ComputedHash;
        }

        var sources = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var records = new Queue<RecordEnvelope>();
        records.Enqueue(goal);
        if (resource is not null) records.Enqueue(resource);
        if (step is not null) records.Enqueue(step.Order);
        if (route?.Assignment is { } held) records.Enqueue(held);
        if (route?.Ask is { } ask) records.Enqueue(ask);
        if (route?.Request is { } reserved) records.Enqueue(reserved);
        foreach (string principalId in principals)
        {
            if (model.CurrentPrincipal(principalId) is { } current) records.Enqueue(current);
        }
        foreach (FlowPosition.Input input in step?.Step?.Inputs ?? [])
        {
            if (input.Carrier is { } carrier) records.Enqueue(carrier);
        }
        if (step?.Review is { } review) records.Enqueue(review.Subject);
        if (step?.Flow?.Flow?.Pin is { } pin) sources["flow " + pin.Id + "@" + pin.Version] = pin.Hash;
        if (brief is { } draftBrief)
        {
            sources["assignment brief"] = StepHash(draftBrief);
            foreach (string dependency in Strings(draftBrief, "after"))
            {
                if (model.ById.TryGetValue(dependency, out RecordEnvelope? earlier)) records.Enqueue(earlier);
            }
        }
        EnqueueReferences(brief ?? default);
        EnqueueReferences(exposure ?? default);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (records.TryDequeue(out RecordEnvelope? record))
        {
            if (!seen.Add(record.Id)) continue;
            RecordEnvelope latest = model.Latest(record);
            sources[record.Type + " " + model.Chain(record)[0]] = latest.ComputedHash;
            if (record.Id != latest.Id)
            {
                sources["pinned " + record.Type + " " + record.Id] = record.ComputedHash;
                records.Enqueue(latest);
            }

            EnqueueReferences(record.Body);
            if (record.Subject is { } subject && model.ById.TryGetValue(subject.Id, out RecordEnvelope? named)) records.Enqueue(named);
        }
        if (routing is JsonElement routed) sources["routing"] = StepHash(routed);
        if (exposure is JsonElement derived) sources["exposure"] = StepHash(derived);

        string? roster = route?.Source.Roster?.ComputedHash ?? (route?.Source.Description == "the goal's own roles" ? goal.ComputedHash : null);
        return new StepInspection(new GoalStepBasis(roster, grants, sources, targetHead, configuration), routing, brief, exposure, exposureProblem);

        JsonElement? DescribeRoute() => route is null ? null : JsonSerializer.SerializeToElement(new
        {
            step!.Key, route.State, route.Principal, route.Launcher, route.Session,
            route.Role, route.Reserved, route.Candidates, route.Budget, route.Reason,
        }, ProtocolJson.Options);

        RecordEnvelope InspectionAssignment(JsonElement draft) =>
            new("assignment", "00000000000000000000000000", RecordParser.FormatTimestamp(DateTimeOffset.UnixEpoch), request.By, step!.Order.Reference,
                null, draft, StepHash(draft), StepHash(draft), [], session.Manifest.RecordFormat);

        void EnqueueReferences(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (JsonElement item in value.EnumerateArray()) EnqueueReferences(item);
                    break;
                case JsonValueKind.Object:
                    if (RunExposure.Text(value, "id") is string id && model.ById.TryGetValue(id, out RecordEnvelope? named)
                        && RunExposure.Text(value, "type") == named.Type)
                    {
                        records.Enqueue(named);
                        break;
                    }
                    foreach (JsonProperty property in value.EnumerateObject()) EnqueueReferences(property.Value);
                    break;
            }
        }
    }

    private static Problem InspectionProblem(string message) => new("refused", message + " Nothing was recorded or dispatched.", []);

    private static string StepHash<T>(T value) =>
        ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(value, ProtocolJson.Options)));

    private static GoalStepResponse? ChangedStepBasis(GoalStepBasis? expected, StepInspection inspection, string goal, string? key, NextEligible.Route? route)
    {
        if (expected is null) return null;
        if (expected is not { Grants: not null, SourceRevisions: not null })
            return inspection.Report(StepProblem(goal, "refused", "Supply a complete basis from goal step --check. Nothing was recorded.", key, route));

        var changed = new List<string>();
        GoalStepBasis actual = inspection.Basis!;
        if (expected.Roster != actual.Roster) changed.Add("roster");
        Compare("grant", expected.Grants, actual.Grants);
        Compare("source revision", expected.SourceRevisions, actual.SourceRevisions);
        if (expected.TargetHead != actual.TargetHead) changed.Add("target head");
        if (expected.Configuration != actual.Configuration) changed.Add("configuration");
        if (changed.Count == 0) return null;

        string message = "Goal step check dependencies changed: " + string.Join(", ", changed) + ". Rerun goal step --check. Nothing was recorded or dispatched.";
        var problem = new Problem(StepBasisChangedCode, message,
            changed.Select(name => new FindingDto("info", StepBasisChangedCode, name, "Dependency changed since the check.")).ToArray());
        return inspection.Report(new GoalStepResponse(goal, "none", message, false, key, route?.State, route?.Principal, Problem: problem))
            with { ChangedDependencies = changed };

        void Compare(string kind, IReadOnlyDictionary<string, string> previous, IReadOnlyDictionary<string, string> current)
        {
            foreach (string name in previous.Keys.Union(current.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                if (!previous.TryGetValue(name, out string? wanted) || !current.TryGetValue(name, out string? observed) || wanted != observed)
                    changed.Add(kind + " " + name);
            }
        }
    }

    private static Problem? StepPathProblem(EstateModel model, RecordEnvelope goal, Taken step, FlowStep routedStep,
        out IReadOnlyList<string>? permitted)
    {
        IReadOnlyList<string> paths = FlowPermissions.For(model, goal, step.Order, routedStep);
        permitted = paths.Count > 0 ? paths : FlowPermissions.Prose(step.Order);
        if (step.Route.State != "agent") return null;
        if (step.Route.Assignment is { } previous)
        {
            if (FlowPermissions.Carried(paths, previous) is not { } carried)
                return new Problem(FlowPermissions.Code, FlowPermissions.HeldMessage(previous, routedStep.Key), []);
            permitted = carried;
            return null;
        }
        return paths.Count == 0 ? new Problem(FlowPermissions.Code, FlowPermissions.Message(step.Standing is null ? step.Key : routedStep.Key), []) : null;
    }

    private (JsonObject Body, IReadOnlyList<string> Notices, IReadOnlyList<string> Held) RoutedStepBody(
        EstateModel model, RecordEnvelope goal, Taken step, GoalStepRequest request)
    {
        const string scoped = "the repositories its scope names, on a work branch, named without machine paths";
        string via = step.Route.State != "agent" ? "ask" : step.Route.Session is null ? "run" : "session";
        string where = via != "ask" && request.Repository is { } id && Latest(model, id, "resource") is { } resource
            ? $"{EstateModel.BodyString(resource, "name") ?? resource.Id}, a work branch"
            : via == "run" ? "the step's repository, a work branch" : scoped;
        return Sequence(model, Routed(model, goal, step, where, via), request.Repository, step.Key, step.Order);
    }

    private static string? RequestedStepBranch(Taken step, GoalStepRequest request) =>
        request.Branch ?? (step.Occurrence is StandingAgents.Occurrence occurrence ? OccurrenceBranch(step.Order, occurrence) : null);
}
