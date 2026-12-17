// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private string? EffectCancellationProblem(EstateModel model, RecordEnvelope stop, string by, EffectDisposition disposition)
    {
        if (UnclassifiedEffectStop(stop)) return EffectReviewPolicy.CommandLineWithPack;
        if (!disposition.Cancellable) return disposition.Reason;
        IEffectReviewProvider? declaration = Providers.DeclaredEffectReview(stop);
        if (declaration is null && RequiresEffectReview(stop))
            return "Restore the Domain Pack's verified cancellation policy before canceling this held effect.";
        string? prerequisite = declaration?.CancellationProblem(model, stop) ?? declaration?.DescribeStop(model, stop, by)?.CancellationProblem;
        if (prerequisite is not null) return prerequisite;
        return disposition.Evidence == EffectAttemptState.NeverDispatched
            ? null : (disposition with { State = EffectState.UnverifiedEvidence }).Reason;
    }

    private (string? Command, string? Wait) HeldEffectCancellation(EstateModel model, RecordEnvelope stop,
        string by, EffectDisposition state, string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return (null, null);
        if (EffectCancellationProblem(model, stop, by, state) is { } recovery) return (null, recovery);
        if (CloseModelProblem(model) is not null)
            return (null, "Resolve the estate's record errors before canceling the held effect.");

        const string wait = "Use the addressed operator's admitted signing session to cancel the held effect, or leave it waiting.";
        RequestDeviceScope? request = requestDevice.Value is { Closed: false } device ? device : null;
        if (McpActive || RunEnvironment.IsRunProcess || runMcpTicket.Value is not null || ActorRefusal(model, by) is not null
            || session.IsReadOnly && PresenceProfile != EmbeddedProfile
            || (request is null ? PresenceProfile is not (EmbeddedProfile or LocalSocketProfile)
                : Standing(model, request.Device) is not { Admission: "admitted" } standing || standing.Principal != by
                    || standing.Profiles.Contains("token", StringComparer.Ordinal) || RequestDeviceRefusal(model) is not null))
            return (null, wait);

        // Authentication and local authoring can use different devices. Verify the prospective signer without asking it to sign.
        string? signer = request?.Signing is not null ? request.Device : LocalHeldEffectSigner(model, by);
        if (signer is null) return (null, wait);
        string[] devices = request is null ? [signer] : [request.Device, signer];
        return runAdmission.Origins(model).AtWrite(by, devices).Count == 0
            ? (command, null)
            : (null, "Reconcile the open reading run before canceling the held effect from this signing session.");
    }

    private string? LocalHeldEffectSigner(EstateModel model, string by)
    {
        // Match the normal local writer's device selection and check its current key without prompting or signing.
        try
        {
            if (ResolveSigner(model, new RecordDraft("operation", by, default), out IRecordSigner? candidate) is not null
                || candidate is not StoreSigner signer || Standing(model, signer.DeviceId) is not { Admission: "admitted" } standing
                || standing.Principal != by || signer.Store.PublicKey(signer.KeyId) is not { } key
                || RecordSigning.EncodePublicKey(key) != standing.PublicKey)
                return null;
            return signer.DeviceId;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}
