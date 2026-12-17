// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public OperatorRecordResponse OperatorAbandon(OperatorAbandonRequest request) => OperatorAbandon(request, CancellationToken.None);

    /// <inheritdoc />
    public Task<OperatorRecordResponse> OperatorAbandonAsync(OperatorAbandonRequest request, CancellationToken cancellationToken = default) =>
        ClientOperation.RunSynchronousAsync(nameof(OperatorAbandon), () =>
        {
            using CancellationTokenSource cooperating = ClientOperationActivity.Cooperating(cancellationToken);
            return OperatorAbandon(request, cooperating.Token);
        }, true, this, cancellationToken);

    private OperatorRecordResponse OperatorAbandon(OperatorAbandonRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        const string action = "operator-record";
        lock (gate)
        {
            if (operatorRecordRunning) return OperatorActionBusy(action);
            try
            {
                if (!ValidOperatorIdentity(request.Expected))
                    return Refuse("Supply the action identity shown by vericairn operator unfinished.");
                if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1024 || request.Reason.Any(char.IsControl))
                    return Refuse("Supply a reason on one line, up to 1024 characters.");
                if (requestDevice.Value is { Closed: false } || McpActive || RunEnvironment.IsRunProcess || runMcpTicket.Value is not null)
                    return Refuse("End an unfinished operator action from the local runtime connection.");
                using FileStream? actionLock = TryLockOperatorAction();
                if (actionLock is null) return OperatorActionBusy(action);
                EstateModel model = RequireOperatorRecord(request.By);
                if (!GoalRules.IsPerson(model, request.By)) return Refuse("Only a human operator can end an unfinished operator action.");
                OperatorCheckpoint? checkpoint = OperatorCheckpointLocked(request.Expected);
                if (checkpoint is null) return Refuse("This clone has no checkpoint for the expected operator action.");
                OperatorProgress progress = OperatorProgressLocked(request.Expected, checkpoint);
                if (progress.By != request.By) return Refuse("Only the operator who started this action can end it.");
                string reason = request.Reason.Trim();
                if (checkpoint.Disposition is { } prior)
                    return prior.Reason == reason ? Answer(progress, prior) : Refuse("This action has already ended with a different recorded reason.");
                if (session.Live.Meta(OperatorActive) != request.Expected || checkpoint.Completed is not null)
                    return Refuse("The expected action is no longer this clone's unfinished action.");

                HashSet<string> trail = OperatorTrail(model, new TrailIndex(model), checkpoint);
                // A dispatch revision survives a lost reply. An uncertain retry intent can carry a timestamp before dispatch,
                // so use the dispatch revision or a confirmed success under the original operation identity.
                bool mayHaveDispatched = model.OfType("operation").Any(operation => trail.Contains(operation.ExpectedPath)
                    && EstateModel.BodyString(operation, "action") is "change-push" or "change-open" or "change-merge"
                    && EstateModel.BodyString(operation, "status") is "dispatched" or "observed-success");
                var disposition = new OperatorDisposition(mayHaveDispatched ? "abandoned" : "canceled", reason, request.By, Now(), progress.Stage);
                cancellationToken.ThrowIfCancellationRequested();
                session.Live.SetMetaPair(request.Expected, JsonSerializer.Serialize(checkpoint with { Disposition = disposition }, ProtocolJson.Options), OperatorActive, string.Empty);
                return Answer(progress, disposition);
            }
            catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException or KeyNotFoundException or System.Data.Common.DbException or System.Security.Cryptography.CryptographicException)
            {
                return Refuse(exception is ProviderRefusedException ? exception.Message : "The runtime could not settle the unfinished action.");
            }
        }

        static OperatorRecordResponse Refuse(string message) => new(action, "refused", message, false, "Run vericairn operator unfinished to inspect this clone's current state.");
    }

    private static OperatorRecordResponse Answer(OperatorProgress progress, OperatorDisposition disposition)
    {
        OperatorCheckpoint checkpoint = progress.Checkpoint;
        string message = $"Operator action {checkpoint.Id} {disposition.Status} at stage {disposition.Stage}. Recorded reason: {disposition.Reason}";
        string next = "The clone's unfinished mark is cleared. Existing signed records, local commits and repository effects are retained.";
        if (disposition.Status == "abandoned")
            next += " A dispatched effect may still settle. Inspect the original operation records and reconcile any uncertainty on the host.";
        if (disposition.Stage == "recorded")
            next += " Settle the retained local record and its generated files separately before starting another action from a clean base.";
        else if (checkpoint.Head is not null)
            next += " Use the intended base branch for the next action.";
        return new(progress.Identity, disposition.Status, message, true, next, progress.Record is null ? null :
            new(progress.Record.ExpectedPath, progress.Record.Id, progress.Record.ComputedHash), checkpoint.Branch, checkpoint.Head);
    }

    private static bool ValidOperatorIdentity(string? identity) => identity is not null && identity.StartsWith(OperatorKeyPrefix, StringComparison.Ordinal)
        && identity.Length == OperatorKeyPrefix.Length + 64 && identity[OperatorKeyPrefix.Length..].All(char.IsAsciiHexDigitLower);

    // The service gate covers one runtime. The clone lock also covers a daemon and an embedded command opened on the same clone.
    private FileStream? TryLockOperatorAction()
    {
        string file = Path.Combine(Path.GetDirectoryName(session.Live.Path)!, "operator-action.lock");
        try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException exception) when (exception is not FileNotFoundException and not DirectoryNotFoundException) { return null; }
    }

    private static OperatorRecordResponse OperatorActionBusy(string identity) => new(identity, "busy", "Another operator record command is in progress.", false,
        "Wait for it to stop, then run vericairn operator unfinished again.");
}
