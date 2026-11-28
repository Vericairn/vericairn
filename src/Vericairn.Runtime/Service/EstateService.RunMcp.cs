// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private readonly AsyncLocal<string?> runMcpTicket = new();

    /// <summary>Binds a local MCP request to an active run or rejects the supplied capability.</summary>
    public IDisposable? ForRunMcp(string ticket)
    {
        if (string.IsNullOrEmpty(ticket) || DescribeRunMcp(ticket) is not { } bound) return null;
        return EnterRunMcp(ticket, bound.Binding);
    }

    /// <summary>Validates a local daemon request and restricts the routes a narrow run server can call.</summary>
    public (IDisposable? Scope, Problem? Problem) ForRunMcpOperation(string ticket, string operation)
    {
        if (DescribeRunMcp(ticket) is not { } bound)
            return (null, new("mcp.binding", "The run MCP binding is invalid or has ended.", []));
        bool reads = operation.StartsWith("GET ", StringComparison.Ordinal)
            || operation is "POST /v1/search" or "POST /v1/search/replay" or "POST /v1/resources/read" or "POST /v1/events/select"
                or "POST /v1/context/prepare" or "POST /v1/context/brief" or "POST /v1/overlaps/preview"
                or "POST /v1/releases/check" or "POST /v1/goals/{id}/step/check" or "POST /v1/templates/render";
        if (!reads && RunMcpBinding.Triage(bound.Run))
            return (null, new("operation.triage-scope", "This operation is unavailable to triage.", []));
        if (!reads && operation is not ("POST /v1/work/attempt" or "POST /v1/work/progress" or "POST /v1/work/result"
            or "POST /v1/work/review" or "POST /v1/work/amend" or "POST /v1/standing/outputs" or "POST /v1/documents/{id}/reviews"
            or "POST /v1/goals" or "POST /v1/goals/{id}/activate" or "POST /v1/goals/{id}/step" or "POST /v1/goals/{id}/decide"
            or "POST /v1/prompts" or "POST /v1/prompts/use" or "POST /v1/prompts/copy" or "POST /v1/prompts/preferences"
            or "POST /v1/estate-policies" or "POST /v1/estate-policies/{key}/revisions" or "POST /v1/estate-policies/{key}/retire"
            or "POST /v1/estate-policies/{key}/exceptions" or "POST /v1/estate-policies/{key}/exceptions/{id}/revoke"
            or "POST /v1/writing-exceptions" or "POST /v1/writing-exceptions/{id}/remove"))
            return (null, new("mcp.binding", "This operation is unavailable to a bound MCP server.", []));
        if (RunMcpBinding.BriefOnly(bound.Run) && operation is not ("GET /v1/health" or "GET /v1/devices" or "GET /v1/records/{id}"
            or "GET /v1/context/original/{pin}"
            or "POST /v1/resources/read" or "POST /v1/work/attempt" or "POST /v1/work/result" or "POST /v1/work/progress"))
            return (null, new("mcp.record-reach", "This operation is outside the run's brief.", []));
        return (EnterRunMcp(ticket, bound.Binding), null);
    }

    private RunMcpScope EnterRunMcp(string ticket, RunMcpBinding binding)
    {
        IDisposable mcp = ForMcpRequest(binding.Run, binding.Principal, binding.Device);
        string? previous = runMcpTicket.Value;
        runMcpTicket.Value = ticket;
        return new RunMcpScope(runMcpTicket, previous, mcp);
    }

    internal (RunMcpBinding Binding, AgentRuns.Run Run)? DescribeRunMcp(string ticket)
    {
        lock (gate) return RunMcpBinding.Authenticate(session.Load(), session.Manifest.Estate, ticket);
    }

    private Problem? RunMcpWriteProblem(EstateModel model, RecordDraft draft)
    {
        if (runMcpTicket.Value is not string ticket) return null;
        if (RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket) is not { } bound || bound.Binding.Principal != draft.By)
            return new("mcp.binding", "The run MCP binding is invalid, settled or belongs to another principal.", []);
        if (RunMcpBinding.Triage(bound.Run) && draft.Type != "triage")
            return new("operation.triage-scope", "Triage is permitted to write only a triage result.", []);
        if (!RunMcpBinding.BriefOnly(bound.Run)) return null;
        var directory = WorkerOptions.OpenRunDirectory(session.Manifest.Estate, bound.Run.Id);
        if (draft.Type == "attempt" && draft.Subject?.Id == bound.Run.Assignment
            || draft.Type is "result" or "work-progress" && draft.Subject is { } attempt && RunMcpBinding.OwnWrite(directory, attempt.Id, attempt.Hash))
            return null;
        return new("mcp.record-reach", "The write is outside the run's brief.", []);
    }

    private bool RunMcpCanRead(EstateModel model, RecordEnvelope record)
    {
        if (runMcpTicket.Value is not string ticket) return true;
        if (RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket) is not { } bound) return false;
        if (!RunMcpBinding.BriefOnly(bound.Run)) return true;
        var directory = WorkerOptions.OpenRunDirectory(session.Manifest.Estate, bound.Run.Id);
        return RunMcpBinding.OwnWrite(directory, record.Id, record.ComputedHash)
            || RunMcpBinding.PinnedRecord(directory, bound.Run, record.Id, record.ComputedHash);
    }

    private bool RunMcpCanReadResource(EstateModel model, ResourceRequest request)
    {
        if (runMcpTicket.Value is not string ticket) return true;
        if (RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket) is not { } bound) return false;
        return !RunMcpBinding.BriefOnly(bound.Run) || request.Kind == "record";
    }

    private bool RunMcpCanReadPin(EstateModel model, string pin)
    {
        if (runMcpTicket.Value is not string ticket) return true;
        if (RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket) is not { } bound) return false;
        return !RunMcpBinding.BriefOnly(bound.Run) || RunMcpBinding.PinnedOriginal(WorkerOptions.OpenRunDirectory(session.Manifest.Estate, bound.Run.Id), bound.Run, pin);
    }

    private sealed class RunMcpScope(AsyncLocal<string?> current, string? previous, IDisposable mcp) : IDisposable
    {
        public void Dispose()
        {
            current.Value = previous;
            mcp.Dispose();
        }
    }
}
