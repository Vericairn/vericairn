// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private readonly AsyncLocal<McpRequest?> mcpRequest = new();

    /// <summary>
    /// Identifies an MCP call at the serving boundary. Only the host may pass a run, after authenticating its binding.
    /// A call without a binding is a session, even when its transport authenticated a device.
    /// </summary>
    public IDisposable ForMcpRequest(string? run = null, string? principal = null, string? device = null, string? localSession = null)
    {
        var request = new McpRequest(this, mcpRequest.Value, run, principal, device, localSession);
        mcpRequest.Value = request;
        return request;
    }

    private sealed class McpRequest(EstateService service, McpRequest? previous, string? run, string? principal, string? device, string? localSession) : IDisposable
    {
        private string? progressSession = localSession;

        internal string? Run { get; } = run;
        internal string? Principal { get; } = principal;
        internal string? Device { get; } = device;
        internal string? LocalSession { get; } = localSession;
        internal string ProgressSession => progressSession ??= Guid.NewGuid().ToString("N");
        internal bool Closed { get; private set; }
        internal EstateModel? Model { get; set; }
        internal ExposureOrigins? Origins { get; set; }
        internal EstateModel? ReadView { get; set; }
        internal HashSet<string>? WithheldPaths { get; set; }
        internal HashSet<RecordReference> OwnAttempts { get; } = [];

        internal void RememberAttempt(RecordEnvelope record)
        {
            if (Run is null && record.Type == "attempt") OwnAttempts.Add(record.Reference);
        }

        internal bool OwnsWrite(RecordEnvelope record) => Run is not null && Principal == record.By && Device is not null
            && record.Signatures.Count > 0 && record.Signatures.All(signature => signature.Device == Device);

        public void Dispose()
        {
            Closed = true;
            service.mcpRequest.Value = previous;
        }
    }

    private bool McpActive => mcpRequest.Value is { Closed: false };

    private ExposureOrigins McpOrigins(EstateModel model)
    {
        McpRequest request = mcpRequest.Value!;
        if (request.Model != model)
        {
            request.Model = model;
            request.Origins = runAdmission.Origins(model);
        }
        return request.Origins!;
    }

    private static bool OutsideRecord(ExposureOrigins origins, RecordEnvelope record) =>
        (RunExposure.OutsideOriginal(record) || origins.Of(record).Any(origin => origin.Reads)) && origins.Cut(record) is null;

    private bool McpWithholds(EstateModel model, RecordEnvelope record) =>
        McpActive && OutsideRecord(McpOrigins(model), record);

    private bool McpOwnWrite(EstateModel model, RecordEnvelope record)
    {
        if (McpRun(model) is { } run)
            return run.Principal == record.By && RunMcpBinding.OwnWrite(
                WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id), record.Id, record.ComputedHash);

        McpRequest request = mcpRequest.Value!;
        if (request.Run is not null || record.Type != "attempt"
            || session.Live.Meta(ExposureOrigins.SessionWriteKey(record)) is not { } attribution) return false;
        if (request.OwnAttempts.Contains(record.Reference) || request.LocalSession is { } local && attribution == local) return true;
        return RequestPrincipal(model) == record.By && requestDevice.Value is { Closed: false } device
            && record.Signatures.Any(signature => signature.Device == device.Device);
    }

    private bool McpOwnProgress(EstateModel model, RecordEnvelope record) => McpOwnWrite(model, record)
        || (McpProgressWriter(mcpRequest.Value!, record) is { } writer
            && session.Live.Meta(ExposureOrigins.SessionWriteKey(record)) == writer);

    // The local scope identifies a stdio session. Network MCP can be stateless, so its authenticated signing device identifies the writer.
    private string? McpProgressWriter(McpRequest request, RecordEnvelope record)
    {
        if (request.Run is not null || request.Principal is { } principal && principal != record.By) return null;
        if (requestDevice.Value is { Closed: false } device)
            return record.Signatures.Any(signature => signature.Device == device.Device) ? "device:" + device.Device : null;
        return "session:" + request.ProgressSession;
    }

    // Lists omit outside records and private records that would make a sending run read and hold. Exact reads can
    // return the refusal; only the original-by-pin route is allowed to account for an outside read.
    private bool McpCanServe(EstateModel model, RecordEnvelope record) =>
        !McpWithholds(model, record) && McpAccountPrivateRead(model, record) is null;

    // Read-only reports use the already judged record set. Keep its trust and supersession decisions: a withheld
    // revision must never promote its predecessor to current or give an excluded record authority.
    private EstateModel McpReadView(EstateModel model)
    {
        if (!McpActive) return model;

        RecordEnvelope[] records = model.Records.Where(record => McpCanServe(model, record)).ToArray();
        if (records.Length == model.Records.Count)
        {
            mcpRequest.Value!.ReadView = null;
            mcpRequest.Value!.WithheldPaths = null;
            return model;
        }
        var byId = records.ToDictionary(record => record.Id, StringComparer.Ordinal);
        HashSet<string> withheldPaths = McpWithheldPaths(model, byId);
        var findings = new FindingList();
        foreach (Finding finding in model.Findings.Where(finding => !McpWithheldLocation(withheldPaths, finding.Location)))
            findings.Add(finding);
        var view = new EstateModel(model.Root, records, byId, model.SupersededBy, findings)
        {
            Manifest = model.Manifest,
            ObjectReader = model.ObjectReader,
            FilePaths = model.FilePaths,
            ClosureFileErrors = model.ClosureFileErrors,
            ExcludedClosureFindings = model.ExcludedClosureFindings,
            FindingOrigins = model.FindingOrigins,
            ProposedRecords = model.ProposedRecords,
            VerifyRecordedCut = model.VerifyRecordedCut,
            DescribeHeldOperatorRequest = model.DescribeHeldOperatorRequest,
        };
        HashSet<string> unreadable = records.Where(record => !model.Counts(record))
            .Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
        view.ApplyCounting(model.Trust, unreadable, model.SupersededBy);
        mcpRequest.Value!.ReadView = view;
        mcpRequest.Value!.WithheldPaths = withheldPaths;
        return view;
    }

    private Problem? McpRecordProblem(EstateModel model, RecordEnvelope record) =>
        McpWithholds(model, record) ? McpOutsideRecord(record)
            : McpAccountPrivateRead(model, record);

    private Problem? McpViewProblem(EstateModel model, IEnumerable<RecordEnvelope>? records = null)
    {
        if (!McpActive) return null;
        foreach (RecordEnvelope record in records ?? model.Records)
            if (McpRecordProblem(model, record) is { } problem) return problem;
        return null;
    }

    private void RefuseMcpView(EstateModel model, IEnumerable<RecordEnvelope>? records = null)
    {
        if (McpViewProblem(model, records) is { } problem) throw new McpExposureRefusal(problem);
    }

    private static Problem McpOutsideRecord(RecordEnvelope record) =>
        McpExposure($"Outside-derived source {record.Reference} requires its exact context pin.");

    private FindingList McpChecks(EstateModel judged, EstateModel view, bool forView = false, bool trusted = false)
    {
        if (!McpActive) return ChecksWithBatches(judged, forView, trusted);

        // Machine-local recovery messages and raw writing diagnostics must not expose the withheld originals.
        var checks = new FindingList();
        HashSet<string> withheldPaths = McpWithheldPaths(judged, view.ById);
        FindingList repository = forView ? SharedViewRepositoryChecks(judged) : RepositoryChecks(judged);
        foreach (Finding finding in repository.Where(finding => !McpWithheldLocation(withheldPaths, finding.Location)))
            checks.Add(finding);
        return checks;
    }

    private static HashSet<string> McpWithheldPaths(EstateModel judged, IReadOnlyDictionary<string, RecordEnvelope> visible)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (RecordEnvelope record in judged.Records.Where(record => !visible.ContainsKey(record.Id)))
        {
            paths.Add(record.ExpectedPath);
            if (judged.IsCurrent(record) && record.Type is "living-document" or "document-revision"
                && EstateModel.BodyString(record, "path") is { } path)
                paths.Add(path);
        }
        return paths;
    }

    private static bool McpWithheldLocation(HashSet<string> paths, string location)
    {
        int fragment = location.IndexOf('#', StringComparison.Ordinal);
        string path = fragment < 0 ? location : location[..fragment];
        if (paths.Contains(path)) return true;
        // The text scanner also locates findings by line. Cached suffixes still belong to the record that supplied the bytes.
        int line = path.LastIndexOf(':');
        return line >= 0 && EstateChecks.IsLineSuffix(path.AsSpan(line)) && paths.Contains(path[..line]);
    }

    private Problem? McpWorkViewProtection(EstateModel model, RecordEnvelope order) => McpRecordProblem(model, order);

    private void RefuseMcpWorkView(EstateModel model, RecordEnvelope order)
    {
        if (McpWorkViewProtection(model, order) is { } problem) throw new McpExposureRefusal(problem);
    }

    private AgentRuns.Run? McpRun(EstateModel model)
    {
        if (mcpRequest.Value is not { Closed: false, Run: string id, Principal: string principal, Device: string device }) return null;
        AgentRuns.Run? run = AgentRuns.Find(model, id);
        return run is { InFlight: true } && run.Id == id && run.Principal == principal
            && RunExposure.Text(RunExposure.Child(RunExposure.Child(run.Intent.Body, "execution"), "exposure"), "runDevice") == device
            ? run : null;
    }

    private static Problem McpExposure(string reason) => new("mcp.exposure",
        "mcp.exposure: " + reason + " Use an admitted run and an exact context pin.", []);

    private Problem? McpReadOutside(EstateModel model, RecordEnvelope source)
    {
        AgentRuns.Run? run = McpRun(model);
        if (run is null) return McpExposure("An unlaunched session cannot receive outside text. Its holds, reads and sends are counted as unknown.");
        JsonElement exposure = RunExposure.Child(RunExposure.Child(run.Intent.Body, "execution"), "exposure");
        bool sends = ExposureOrigins.Counted(exposure, "sends");
        RunDirectory directory = WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id);
        try
        {
            using FileStream accounting = ObservedMcpWrites.OpenReadAccounting(directory);
            bool holds = ExposureOrigins.Counted(exposure, "holds") || ObservedMcpWrites.HasHeld(directory) || RunExposure.Private(source)
                || McpOrigins(model).Of(source).Any(origin => origin.Holds) || !runAdmission.PublicEstate(model);
            if (sends && holds)
                return McpExposure($"The run can send and holds private material. Pinned source {source.Reference} adds a read of outside text.");
            ObservedMcpWrites.MarkRead(directory);
            mcpRequest.Value!.Model = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return McpExposure("The runtime cannot keep the run's observed read.");
        }
        return null;
    }

    private Problem? McpAccountPrivateRead(EstateModel model, RecordEnvelope source)
    {
        if (!McpActive || McpRun(model) is not { } run || !RunExposure.Private(source)) return null;
        RunDirectory directory = WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id);
        JsonElement exposure = RunExposure.Child(RunExposure.Child(run.Intent.Body, "execution"), "exposure");
        try
        {
            using FileStream accounting = ObservedMcpWrites.OpenReadAccounting(directory);
            if (ExposureOrigins.Counted(exposure, "sends") && (ExposureOrigins.Counted(exposure, "reads") || ObservedMcpWrites.HasRead(directory)))
                return McpExposure($"Source {source.Reference} is private, and the run already reads outside text and can send.");
            ObservedMcpWrites.MarkHeld(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return McpExposure("The runtime cannot keep the run's observed private read.");
        }
        return null;
    }

    // Keep the attribution at the durable write boundary. Writes produced by a request on behalf of another principal, or using
    // a different signing device, are never observed writes of this run.
    private void ObserveMcpWrite(RecordEnvelope record)
    {
        if (mcpRequest.Value is not { Closed: false } request) return;
        try
        {
            if (request.Run is string run && request.OwnsWrite(record))
                ObservedMcpWrites.Append(WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run), record.Reference);
            else
            {
                string? progressWriter = record.Type == "work-progress" ? McpProgressWriter(request, record) : null;
                session.Live.SetMeta(ExposureOrigins.SessionWriteKey(record), progressWriter ?? request.LocalSession ?? "observed");
                request.RememberAttempt(record);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // The record is already stored. A missing attribution supplies no evidence of a bound agent write.
        }
    }

    private HashSet<string> McpSessionWrites() =>
        session.Live.MetaKeys(ExposureOrigins.SessionWritePrefix).ToHashSet(StringComparer.Ordinal);
}

/// <summary>A serving boundary refused to return outside text.</summary>
public sealed class McpExposureRefusal(Problem problem) : UnauthorizedAccessException(problem.Message), IProblemRefusal
{
    /// <summary>The runtime's exposure refusal.</summary>
    public Problem Problem { get; } = problem;
}
