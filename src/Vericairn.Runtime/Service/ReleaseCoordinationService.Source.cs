// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

internal sealed partial class ReleaseCoordinationService
{
    private Problem? SetReleaseExposure(EstateModel model, string by, JsonObject intent, RecordReference subject, RecordEnvelope? prior,
        ProviderDescriptor descriptor, string destination, string? commit, IReleaseAdmissionCheck? releaseCheck)
    {
        (EffectReviewExposure? preparation, Problem? problem) = PackReleaseExposure(intent, destination, commit);
        if (problem is not null) return problem;
        string version = intent["target"]!["version"]!.GetValue<string>();
        var inputs = releaseCheck?.EffectInputs(model, session, version, commit, ReleaseRepositories(model, descriptor, destination), Providers);
        return setPreparedOutwardExposure(model, by, intent, subject, prior, inputs, preparation);
    }

    private (EffectReviewExposure? Exposure, Problem? Problem) PackReleaseExposure(JsonObject intent, string destination, string? commit)
    {
        if (Providers.Release(intent["provider"]!.GetValue<string>()) is not { } provider) return (null, null);
        var target = Element(intent["target"]!.AsObject());
        string version = target.GetProperty("version").GetString()!;
        try { return (provider.ReleaseExposure(DispatchFor(destination, ReleaseSettings(target), version, commit)), null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ProviderRefusedException)
        {
            return (null, new("release.source-unavailable", "The Domain Pack could not verify the exact carried source. Restore its evidence and check the release again.", []));
        }
    }
}
