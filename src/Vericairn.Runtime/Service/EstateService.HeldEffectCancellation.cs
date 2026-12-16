// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private string? EffectCancellationProblem(EstateModel model, RecordEnvelope stop, string by, EffectDisposition disposition)
    {
        if (Providers.UnclassifiedEffectStop(stop)) return EffectReviewPolicy.CommandLineWithPack;
        if (!disposition.Cancellable) return disposition.Reason;
        IEffectReviewProvider? declaration = Providers.DeclaredEffectReview(stop);
        if (declaration is null && RequiresEffectReview(stop))
            return "Restore the Domain Pack's verified cancellation policy before canceling this held effect.";
        return declaration?.CancellationProblem(model, stop) ?? declaration?.DescribeStop(model, stop, by)?.CancellationProblem;
    }

    private (string? Command, string? Wait) HeldEffectCancellation(EstateModel model, RecordEnvelope stop,
        string by, EffectDisposition state, string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return (null, null);
        if (EffectCancellationProblem(model, stop, by, state) is { } recovery) return (null, recovery);
        if (CloseModelProblem(model) is not null)
            return (null, "Resolve the estate's record errors before canceling the held effect.");

        const string wait = "Use the addressed operator's admitted signing session to cancel the held effect, or leave it waiting.";
        if (session.IsReadOnly || McpActive || RunEnvironment.IsRunProcess || runMcpTicket.Value is not null
            || !model.HasRole(by, Roles.Operator) || !GoalRules.IsPerson(model, by)
            || requestDevice.Value is not { Closed: false } request
            || Standing(model, request.Device) is not { Admission: "admitted" } standing || standing.Principal != by
            || standing.Profiles.Contains("token", StringComparer.Ordinal) || RequestDeviceRefusal(model) is not null)
            return (null, wait);

        // Authentication and local authoring can use different devices. Verify the prospective signer without asking it to sign.
        string? signer = request.Signing is not null ? request.Device : HeldSigner(new RecordDraft("operation", by, default), model).Device;
        if (signer is null) return (null, wait);
        return runAdmission.Origins(model).AtWrite(by, [request.Device, signer]).Count == 0
            ? (command, null)
            : (null, "Reconcile the open reading run before canceling the held effect from this signing session.");
    }
}
