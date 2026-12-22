// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Providers.GitHub;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>An isolated runtime for release verification projections and its own receipt state.</summary>
internal sealed class ReleaseVerificationRuntime : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vc-release-verification-").FullName;
    private readonly ReleaseCommitVerificationFixture flow;

    internal ReleaseVerificationRuntime(ReleaseCommitVerificationFixture flow, IReleaseProvider? provider = null)
    {
        this.flow = flow;
        Service = EstateService.Open(flow.Run.Estate.Root, workerOptions: null, home);
        SetProvider(provider);
        Receipts = new ObservationReceipts(Service.Root, Service.Session.Manifest.Estate, Service.Session.Profile, home);
    }

    internal EstateService Service { get; }

    internal ObservationReceipts Receipts { get; }

    internal void SetProvider(IReleaseProvider? provider)
    {
        var registry = new ProviderRegistry();
        SoftwareVerificationConfirmation.Register(registry, () =>
            provider is GitHubReleaseProvider github ? github.ConfirmVerificationRun : null);
        if (provider is not null) registry.Register(provider);
        Service.Providers = registry;
    }

    internal NextResponse Next() => Assert.IsType<NextResponse>(Service.GoalNext(flow.Run.Goal.Id));

    internal JsonElement Step() => Step(Next());

    internal static JsonElement Step(NextResponse next) =>
        Assert.Single(next.Json.GetProperty("flow").GetProperty("steps").EnumerateArray(),
            step => step.GetProperty("key").GetString() == "release-commit");

    public void Dispose()
    {
        Service.Dispose();
        WorkspaceCleanup.Delete(home);
    }
}
