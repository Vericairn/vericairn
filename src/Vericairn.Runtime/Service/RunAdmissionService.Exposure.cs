// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

internal sealed partial class RunAdmissionService
{
    internal RunExposure Exposure(EstateModel model, RecordEnvelope assignment, RecordEnvelope order, RecordEnvelope? goal,
        RecordEnvelope? resource, IAgentLauncher? launcher, string? clone = null, string? branch = null, string? @base = null, JsonElement context = default, bool launches = true, RunBoundaries? boundaries = null, HarnessConfinement? confinement = null, IReadOnlyList<RunComponent>? inventory = null, MachineDeviceInventory? custody = null, FlowStep? declaredStep = null, Lazy<RecordEnvelope?>? previewEstateRepository = null)
    {
        if (boundaries is null)
        {
            IEnumerable<JsonElement> policies = goal is null ? [] : RunSelection.Sources(model, goal, assignment).Select(source => source.Policy);
            if (launcher is not null && Configuration(launcher, null) is { } configuration)
                policies = policies.Prepend(configuration.Policy);
            boundaries = RunBoundaries.Resolve(policies).ForAssignment(model, assignment, context);
        }
        var exposure = new RunExposure
        {
            Labels = ["inference destination is governed by execution policy", "dependency restores and unregistered outside text are not inventoried"],
        };
        RecordEnvelope? estateRepository = previewEstateRepository is null ? EstateRepository(model) : previewEstateRepository.Value;
        string? estateVisibility = estateRepository is null ? null : EstateModel.BodyString(estateRepository, "visibility");
        bool unknownEstate = estateVisibility is null or "n/a";
        if (boundaries.RecordReach == "estate" && estateVisibility != "public")
            exposure.Hold("estate records", estateRepository?.Reference.ToString() ?? "estate repository identity", unknownEstate, unprobed: estateRepository is null);
        string? visibility = resource is null ? null : EstateModel.BodyString(resource, "visibility");
        if (visibility != "public")
            exposure.Hold("workspace paths", resource?.Reference.ToString() ?? "workspace repository identity", visibility is null or "n/a", unprobed: resource is null);

        ExposureOrigins origins = Origins(model);
        exposure.FromRecords(model, origins, estateVisibility != "public", unknownEstate, assignment, order, goal, context);
        FlowRuns.StepRef? step = FlowRuns.StepOf(assignment);
        RecordEnvelope? flow = declaredStep is not null ? goal : step is null ? null : FlowRuns.RunOf(model, order);
        if (flow is not null && (declaredStep ?? FlowRuns.Resolve(model, flow).Flow?.Step(step!.Key)) is FlowStep declaration)
        {
            string source = $"{flow.Reference} step {step?.ToString() ?? declaration.Key}";
            if (declaration.Reserved == "use-credential") exposure.Hold("reserved credential use", source);
            if (declaration.Kind is "effect" or "exchange") exposure.Send("outward step effect", source);
            JsonElement effect = RunExposure.Child(declaration.Element, "effect");
            JsonElement exchange = RunExposure.Child(declaration.Element, "exchange");
            if (RunExposure.Text(effect, "route") == "browser"
                || RunExposure.Text(RunExposure.Child(exchange, "export"), "route") == "browser"
                || RunExposure.Text(RunExposure.Child(exchange, "intake"), "route") == "browser")
            {
                exposure.Hold("browser sign-in", source, unknown: true, unprobed: true);
                exposure.Read("browser tools", source);
                exposure.Send("browser tools", source);
            }
        }
        if (!launches) return exposure;

        if (model.Manifest!.RecordFormat < 3)
            exposure.InstructionReviewUnavailable = "Repository instruction reviews require record format 3. Use the target release's command line to preview vericairn estate upgrade --to 0.9.5 --check, then apply the upgrade as the operator with --by <operator-id> and --one-way if the plan requires it. Record the instruction reviews after upgrading.";


        string? agent = model.Manifest!.RecordFormat >= 3 ? EstateModel.BodyString(assignment, "contributor") : null;
        exposure.RunDevice = agent is null ? null : RunMcpBinding.SelectDevice(model, agent);
        if (exposure.RunDevice is null && (boundaries.RecordReach == "brief" || boundaries.Triage))
            exposure.Restriction = new Problem(boundaries.Triage ? "operation.triage-scope" : "operation.exposure-unknown",
                "A run with this scope needs an admitted run device held by this worker.", []);

        string launcherSource = launcher is null ? "launcher has not been selected" : $"{launcher.Launcher} launcher";
        bool shellless = boundaries.Shellless(launcher);
        bool confinedReads = confinement?.Reads == true && (shellless || confinement.Commands);
        if (confinedReads)
            exposure.Absent("holds", "same-user file reach", confinement!.Qualification.Reference.ToString());
        else
            exposure.Hold("same-user file reach", launcherSource + " has no qualifying exact-version confinement probe", unknown: true, unprobed: true);
        if (boundaries.Triage && (visibility != "public" || RetrievalAdmission.NamedCredentials(model, assignment.Body, order.Body, goal?.Body ?? default, context).Count > 0
            || AssignmentType.PermitsRetrieval(assignment) || exposure.Sends))
            exposure.Restriction = new Problem("operation.triage-scope", "Triage requires a public workspace, no credential or web tool, and no outward effect.", []);
        else if (boundaries.ToolSet == "retrieval" && !AssignmentType.PermitsRetrieval(assignment))
            exposure.Restriction = new Problem("operation.exposure-unknown", "The retrieval tool set requires retrieval permission in the exact assignment brief.", []);
        else if (exposure.Restriction is null && launcher is IHarnessConfinementProbe { DiagnosticOnly: true }
            && (boundaries.ToolSet is "edit" or "retrieval" || boundaries.ToolSet != "standard" && !shellless))
        {
            exposure.Restriction = new Problem(boundaries.Triage ? "operation.triage-scope" : "operation.exposure-unknown",
                "The selected tool set needs a confinement qualification. " + HarnessConfinementRecord.DiagnosticLimitation, []);
        }
        else if (exposure.Restriction is null && ((boundaries.ToolSet == "edit" && confinement?.Writes != true)
            || boundaries.ToolSet != "standard" && !shellless && confinement?.FullyConfined != true))
        {
            exposure.ProbeCanResolveRestriction = true;
            exposure.Restriction = new Problem(boundaries.Triage ? "operation.triage-scope" : "operation.exposure-unknown",
                "The selected tool set needs an exact-version confinement qualification for its file writes or command channels.", []);
        }
        switch (shellless || confinement?.Commands == true ? false : launcher?.StandardToolsSend)
        {
            case true: exposure.Send("unconfined command tools", launcherSource); break;
            case false: exposure.Absent("sends", "standard tool outward channels", launcherSource); break;
            default: exposure.Send("standard tool outward channels", launcherSource, unknown: true, unprobed: true); break;
        }
        if (boundaries.ToolSet == "retrieval")
        {
            exposure.Read("web tools", assignment.Reference.ToString());
            exposure.Send("web tools", assignment.Reference.ToString());
        }

        foreach (RunComponent component in inventory ?? [])
        {
            if (component.Kind != "tool" || !component.Destinations.Contains(RetrievalAdmission.Destination, StringComparer.Ordinal)) continue;
            string source = $"{launcherSource} tool {component.Id} at {component.Hash}";
            exposure.Read("web tools", source);
            exposure.Send("web tools", source);
        }

        bool workspaceIsEstate = resource is not null && (previewEstateRepository is null
            ? IsEstateRepository(model, resource)
            : IsEstateRepository(model, resource, estateRepository));
        bool diskReads = !confinedReads || workspaceIsEstate;
        foreach (RecordEnvelope record in diskReads ? model.CountingRecords : [])
        {
            var recordOrigins = origins.Of(record).Where(origin => origin.Reads).ToArray();
            bool original = RunExposure.OutsideOriginal(record);
            if (!original && recordOrigins.Length == 0) continue;
            if (origins.Cut(record) is { } cut) exposure.Handoff(cut);
            else
                exposure.Read("outside text on disk", record.Reference.ToString(), unknown: !original && recordOrigins.All(origin => origin.Unknown));
        }
        if (!confinedReads) ProgressExposure.ReadDiskNotes(session.Live, model, origins, exposure);

        if (!confinedReads)
        {
            foreach (AgentRuns.Run earlier in AgentRuns.All(model))
            {
                var directory = new RunDirectory(session.Manifest.Estate, earlier.Id);
                switch (RunSources.HasRetainedOriginals(directory))
                {
                    case true: exposure.Read("retained outside text on disk", earlier.Intent.Reference.ToString()); break;
                    case null: exposure.Read("retained outside text on disk", earlier.Intent.Reference.ToString(), unknown: true, unprobed: true); break;
                }
            }
        }

        if (resource is null || clone is null || branch is null || Providers.Workspace("git") is not { } workspace)
        {
            exposure.Read("workspace commit history", resource?.Reference.ToString() ?? "workspace repository identity", unknown: true, unprobed: true);
            exposure.UnknownInstructions(resource?.Reference.ToString() ?? "workspace repository identity",
                "Identify the repository resource and register a clone whose origin or root matches it before starting the run.");
        }
        else
        {
            (string path, string root) = Workspace(session.Manifest.Estate, branch);
            WorkspaceHistory history = workspace.CheckHistory(clone, branch, @base, path, root, ConfigurationReviews(model, resource.Id));
            exposure.WorkspaceBase = history.Head;
            exposure.CheckoutProblem = history.CheckoutProblem;
            if (history.MissingCheckHistory)
                exposure.WorkspaceContractProblem = WorkspaceContractMissing(workspace, nameof(IWorkspaceProvider.CheckHistory));
            else if (history is { Problem: null, Head: not null, ReadInstructionFiles: null })
                exposure.WorkspaceContractProblem = WorkspaceContractMissing(workspace, nameof(WorkspaceHistory.ReadInstructionFiles));
            else if (UsesDefaultInstructionCheck(workspace))
                exposure.WorkspaceContractProblem = WorkspaceContractMissing(workspace, nameof(IWorkspaceProvider.CheckPreparedInstructions));
            else
                CheckInstructions(model, resource, history, exposure, origins);
            var coverage = RepositoryCommitCoverage.Check(model, resource, history, review => origins.CanCut(review, history));
            string source = resource.Reference.ToString();
            if (coverage.Problem is not null)
                exposure.Read("workspace commit history", source, unknown: true, unprobed: history.Head is null);
            else if (coverage.Uncovered.Count > 0)
                exposure.Read("uncovered workspace commits", $"{source} at {history.Head}");
            else
                exposure.Absent("reads", "uncovered workspace commits", $"{source} at {history.Head}");
            foreach (RecordEnvelope review in coverage.Reviews) exposure.Handoff(review);
            foreach (RecordEnvelope observation in coverage.Observations) exposure.Handoff(observation);
        }

        bool confinedCustody = confinement?.BlocksSigning(shellless) == true;
        exposure.CaptureCustody(custody ?? MachineDeviceInventory.Read(session.Home), confinement is not null, confinedCustody);
        exposure.PriorReconciliations = origins.ReconciliationsBy(exposure.MachineDevices);

        return exposure;
    }

    internal RunExposure ProposalInputs(EstateModel model, RecordEnvelope goal, RecordEnvelope? estateRepository)
    {
        string? visibility = estateRepository is null ? null : EstateModel.BodyString(estateRepository, "visibility");
        var exposure = new RunExposure();
        exposure.FromRecords(model, Origins(model), visibility != "public", visibility is null or "n/a", goal, goal, goal, default);
        return exposure;
    }

    internal bool PublicEstate(EstateModel model) =>
        EstateRepository(model) is { } resource && EstateModel.BodyString(resource, "visibility") == "public";

    internal bool IsEstateRepository(EstateModel model, RecordEnvelope resource) =>
        IsEstateRepository(model, resource, EstateRepository(model));

    private static bool IsEstateRepository(EstateModel model, RecordEnvelope resource, RecordEnvelope? estate) =>
        estate is not null && model.Chain(estate).Contains(resource.Id, StringComparer.Ordinal);

    // Share one identity observation among the exposure cards of a goal preview.
    internal Lazy<RecordEnvelope?> PreviewEstateRepository(EstateModel model) => new(() => EstateRepository(model, identityOnly: true));

    private RecordEnvelope? EstateRepository(EstateModel model, bool identityOnly = false)
    {
        RecordEnvelope[] estateResources = [];
        try
        {
            ISourceAdapter? source = Providers.Source("git");
            if (identityOnly && source is ISourceRepositoryIdentity identity)
                estateResources = RetrievalAdmission.EstateResources(model, identity.InspectIdentity(session.Root));
            else if (source?.Inspect(session.Root) is { } estate)
                estateResources = RetrievalAdmission.EstateResources(model, estate);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // An unobserved estate resource cannot establish public visibility.
        }

        return estateResources.Length == 1 ? estateResources[0] : null;
    }

    internal ExposureOrigins Origins(EstateModel model)
    {
        var keys = new Lazy<HashSet<string>>(() => session.Live.MetaKeys(ProgressExposure.WritePrefix).ToHashSet(StringComparer.Ordinal));
        // Checks of a prospective effect's signer need run intervals, but do not derive the origin of any stored write.
        var sessionWrites = new Lazy<IReadOnlySet<string>?>(() => observeUnlaunchedWrites?.Invoke());
        var receipts = new Dictionary<RecordEnvelope, ExposureWriteReceipts.Receipt?>(ReferenceEqualityComparer.Instance);
        ExposureWriteReceipts.Receipt? ReceiptFor(RecordEnvelope record)
        {
            if (!receipts.TryGetValue(record, out ExposureWriteReceipts.Receipt? receipt))
                receipts[record] = receipt = ExposureWriteReceipts.Read(session.Home, session.Manifest.Estate, record);
            return receipt;
        }

        return new(model, record => ReceiptFor(record)?.Stamp, record => ReceiptFor(record)?.SupervisedExit,
            device => recordAccess.ReportedPresence(model, device))
        {
            IsUnlaunchedWrite = record => sessionWrites.Value?.Contains(ExposureOrigins.SessionWriteKey(record)) == true,
            SettlementsSeenAtWrite = record => ReceiptFor(record)?.Settlements ?? [],
            RenderedAtWrite = record => (ReceiptFor(record)?.RenderedDevice, ReceiptFor(record)?.RenderedHash),
            RenderCutHash = (record, history) => CutRendering.Render(model, CutRendering.DraftOf(record), workspace: null,
                session.Objects.Read, path => GeneratedDocumentVerification.ReadFile(session.Root, path), history,
                new(Providers, session.Home, session.Manifest.Estate)
                {
                    ReadEvidence = readCutEvidence,
                    References = ReleaseCoordinationService.ReviewReferences,
                })?.Hash,
            WrittenEvidence = record =>
            {
                if (ReceiptFor(record) is { } receipt) return receipt.Evidence;
                string key = ProgressExposure.WriteKey(record);
                return keys.Value.Contains(key) ? ProgressExposure.ReadWrites(session.Live, key) : [];
            },
        };
    }

    private RunExposure Exposure(EstateModel model, RunPlan plan, IAgentLauncher launcher, string? @base, HarnessConfinement? confinement = null, IReadOnlyList<RunComponent>? inventory = null, MachineDeviceInventory? custody = null)
    {
        RecordEnvelope assignment = model.Latest(plan.Assignment);
        RecordEnvelope order = WorkView.OrderOfAssignment(model, assignment) is { } pinned ? model.Latest(pinned) : assignment;
        return Exposure(model, assignment, order, AgentRuns.GoalAt(model, plan.Goal), Latest(model, plan.Resource, "resource"),
            launcher, plan.ClonePath, plan.Branch, @base, plan.Context, boundaries: RunBoundaries.FromSelection(plan.Selection), confinement: confinement, inventory: inventory, custody: custody);
    }

    // Both admission passes and the check use this verdict. Additional admission evidence belongs here.
    internal static Problem? AdmissionProblem(EstateModel model, string goal, string agent, RunExposure exposure) =>
        exposure.Refusal ?? CustodyProblem(model, goal, agent, exposure.Custody);

    internal static Problem? CustodyProblem(EstateModel model, string goal, string agent, MachineDeviceInventory? custody = null)
    {
        IReadOnlyList<(string Device, string Reason)> exposed = (custody ?? MachineDeviceInventory.Read()).Refusals(model, agent);
        return exposed.Count == 0 ? null : new Problem("refused", CustodyRefusal(goal, exposed) + " Nothing was recorded.", []);
    }

    private static Problem ExposureChanged(RunExposure exposure, string? detail = null) =>
        new("operation.exposure-unknown", "Exposure sources or the prepared checkout changed before intent. Check the updated sources and start a new admission. " + detail,
            exposure.Findings("operation.exposure-unknown"));

    private static RunResponse ExposureResponse(string run, Problem problem) =>
        new(run, "not-started", problem.Message + " Nothing was recorded.", false, Problem: problem);

    internal static string Branch(string key, RecordEnvelope assignment, string? requested = null) =>
        string.IsNullOrWhiteSpace(requested)
            ? "work/" + Slug(FlowRuns.StepOf(assignment) is FlowRuns.StepRef step ? $"{key}-{step.Key}{(step.Instance is null ? "" : "-" + step.Instance)}" : key).ToLowerInvariant()
            : requested.Trim();

    internal static (string Path, string Root) Workspace(string estate, string branch)
    {
        string? configuredRoot = new WorkerConfigurationStore().ReadWorkspaceRoot();
        string root = configuredRoot ?? Path.Combine(VericairnHome.Path(), "estates", estate, "workspaces");
        string path = configuredRoot is null ? Path.Combine(root, Slug(branch)) : Path.Combine(root, estate, Slug(branch));
        return (path, root);
    }
}
