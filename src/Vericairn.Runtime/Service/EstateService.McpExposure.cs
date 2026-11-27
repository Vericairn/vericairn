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
    public IDisposable ForMcpRequest(string? run = null, string? principal = null, string? device = null)
    {
        var request = new McpRequest(this, mcpRequest.Value, run, principal, device);
        mcpRequest.Value = request;
        return request;
    }

    private sealed class McpRequest(EstateService service, McpRequest? previous, string? run, string? principal, string? device) : IDisposable
    {
        internal string? Run { get; } = run;
        internal string? Principal { get; } = principal;
        internal string? Device { get; } = device;
        internal bool Closed { get; private set; }
        internal EstateModel? Model { get; set; }
        internal ExposureOrigins? Origins { get; set; }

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

    private bool McpOwnWrite(EstateModel model, RecordEnvelope record) => McpRun(model) is { } run && run.Principal == record.By
        && RunMcpBinding.OwnWrite(WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id), record.Id, record.ComputedHash);

    private Problem? McpViewProblem(EstateModel model, IEnumerable<RecordEnvelope>? records = null) =>
        McpActive && (records ?? model.Records).Any(record => McpWithholds(model, record))
            ? McpExposure("This view includes outside-derived records.") : null;

    private void RefuseMcpView(EstateModel model, IEnumerable<RecordEnvelope>? records = null)
    {
        if (McpViewProblem(model, records) is { } problem) throw new McpExposureRefusal(problem);
    }

    private Problem? McpWorkViewProtection(EstateModel model, RecordEnvelope order)
    {
        if (!McpActive) return null;
        var related = model.Chain(order).ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<string>(related);
        var bySubject = model.CountingRecords.Where(model.IsCurrent).ToLookup(linked => linked.Subject?.Id, StringComparer.Ordinal);
        while (pending.TryDequeue(out string? subject))
        {
            if (model.ById.TryGetValue(subject, out RecordEnvelope? record) && McpWithholds(model, record))
                return McpExposure("This work view includes outside-derived records.");
            foreach (RecordEnvelope linked in bySubject[subject])
                if (related.Add(linked.Id)) pending.Enqueue(linked.Id);
        }
        return null;
    }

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
        bool holds = ExposureOrigins.Counted(exposure, "holds") || ObservedMcpWrites.HasHeld(directory) || RunExposure.Private(source)
            || McpOrigins(model).Of(source).Any(origin => origin.Holds)
            || !runAdmission.PublicEstate(model);
        if (sends && holds)
            return McpExposure("The run can send and holds private material. This pinned item adds a read of outside text.");

        try
        {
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
        if (ExposureOrigins.Counted(exposure, "sends") && (ExposureOrigins.Counted(exposure, "reads") || ObservedMcpWrites.HasRead(directory)))
            return McpExposure("The pinned item is private, and the run already reads outside text and can send.");
        try { ObservedMcpWrites.MarkHeld(directory); }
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
                session.Live.SetMeta(ExposureOrigins.SessionWriteKey(record), "observed");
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
public sealed class McpExposureRefusal(Problem problem) : UnauthorizedAccessException(problem.Message)
{
    /// <summary>The runtime's exposure refusal.</summary>
    public Problem Problem { get; } = problem;
}
