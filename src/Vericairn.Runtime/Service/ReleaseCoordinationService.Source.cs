// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

internal sealed partial class ReleaseCoordinationService
{
    private IReadOnlySet<string> ReleaseSourceRepositories(EstateModel model, ProviderDescriptor descriptor, string destination) =>
        Providers.ReleaseSource?.Invoke(descriptor)?.Resources(model, descriptor, destination) ?? new HashSet<string>(StringComparer.Ordinal);

    private void CheckReleaseSources(EstateModel model, ReleaseSubmitRequest request, string? commit, ProviderDescriptor descriptor,
        string destination, ReleasePolicyAssessment assessment, List<FindingDto> objections, JsonObject intent)
    {
        ReleaseSourcePolicy? source = Providers.ReleaseSource?.Invoke(descriptor);
        if (source is not null)
            source.Check(model, request, commit, descriptor, destination, assessment, objections);

        (EffectReviewExposure? exposure, Problem? problem) = PackReleaseExposure(intent, destination, commit);
        if (problem is not null)
            objections.Add(new("error", problem.Code, "release-source", problem.Message));
        else if (model.Manifest?.RecordFormat >= 3 && source is null && exposure is null)
            objections.Add(new("error", "release.source-contract", "release-source", "The release provider has no installed Domain Pack source evidence. Install the declared pack or prepare through a provider that verifies its exact source."));
    }

    private Problem? SetReleaseExposure(EstateModel model, string by, JsonObject intent, RecordReference subject, RecordEnvelope? prior,
        ProviderDescriptor descriptor, string destination, string? commit)
    {
        (EffectReviewExposure? preparation, Problem? problem) = PackReleaseExposure(intent, destination, commit);
        if (problem is not null) return problem;
        string version = intent["target"]!["version"]!.GetValue<string>();
        var inputs = Providers.ReleaseSource?.Invoke(descriptor)?.ReadExposure(model, session.Home, session.Manifest.Estate, descriptor, destination, commit, version);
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
