// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Identity;

namespace Vericairn.Workbench.Tests;

public sealed class ReleaseRecoveryWorkspaceTests
{
    [Fact]
    public async Task ReviewOpensTheExactRenderingAndResumeUsesOnlyTheApprovedStop()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var page = new ReleaseWorkspace([], []);
        string actor = Ulid.NewUlid().Value;
        string approval = Ulid.NewUlid().Value;
        string stop = Ulid.NewUlid().Value;
        string hash = "sha256:" + new string('a', 64);
        var recovery = new ReleaseRecovery(stop, approval, "verified-non-dispatch", "review") { RequestHash = hash };
        DestinationRow destination = new("fixture:destination:v0.9.7", "0.9.7", "destination", stop, "not-started", null, null, null,
            "intent recorded", "held", "none", "no candidate recorded", "fixture", Ulid.NewUlid().Value)
        {
            ExposureStop = new("Held release", "The release has been held for review.") { Recovery = recovery },
        };
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        var transport = (RecoveryApi)api;
        transport.Response = new(destination.Identity, "not-started", "Held for exact review.", true)
        {
            Recovery = recovery with { Rendering = JsonSerializer.SerializeToElement(new { workflow = "release.yml", reference = "main" }) },
        };

        page.Selected = destination;
        Assert.False(page.CanPreviewRecovery);
        Assert.True(page.NeedsRecoveryHandoff);
        page.CanDispatchHere = true;
        Assert.True(page.CanPreviewRecovery);
        Assert.False(page.CanResumeRelease);
        await page.ResumeReleaseAsync(api, actor, token);
        Assert.Empty(transport.Requests);

        await page.PreviewRecoveryAsync(api, actor, token);
        ReleaseObserveRequest preview = Assert.Single(transport.Requests);
        Assert.True(preview.PreviewRecovery);
        Assert.Null(preview.Resume);
        Assert.Equal((destination.Product, destination.Provider, destination.Repository), (preview.Product, preview.Provider, preview.Repository));
        Assert.Contains("release.yml", page.RecoveryPreview, StringComparison.Ordinal);
        Assert.Contains($"operator done {approval} --expected {hash}", page.RecoveryPreview, StringComparison.Ordinal);

        page.Selected = destination with { ExposureStop = destination.ExposureStop! with { Recovery = recovery with { NextAction = "resume" } } };
        Assert.Empty(page.RecoveryPreview);
        Assert.True(page.CanResumeRelease);

        page.CanDispatchHere = false;
        await page.ResumeReleaseAsync(api, actor, token);
        Assert.Single(transport.Requests);
        page.CanDispatchHere = true;
        page.CancelReason = "Discarded form text";
        page.Qualified = "osx-arm64";
        await page.ResumeReleaseAsync(api, actor, token);
        ReleaseObserveRequest resume = transport.Requests[1];
        Assert.Equal(stop, resume.Resume);
        Assert.Equal((destination.Product, destination.Provider, destination.Repository), (resume.Product, resume.Provider, resume.Repository));
        Assert.False(resume.PreviewRecovery);
        Assert.Null(resume.Cancel);
        Assert.Null(resume.Qualified);
    }

    [Fact]
    public async Task APreviewForAnotherStopDoesNotRevealItsRendering()
    {
        var page = new ReleaseWorkspace([], []);
        const string stop = "selected-stop";
        page.Selected = new("fixture:destination:v0.9.7", "0.9.7", "destination", stop, "not-started", null, null, null,
            "intent recorded", "held", "none", "no candidate recorded", "fixture", "product")
        {
            ExposureStop = new("Held release", "The original release holds.") { Recovery = new(stop, null, "possible-dispatch", "reconcile") },
        };
        IEstateApi api = DispatchProxy.Create<IEstateApi, RecoveryApi>();
        ((RecoveryApi)api).Response = new("fixture:destination:v0.9.7", "not-started", "A different stop became current.", true)
        {
            Recovery = new("different-stop", "different-request", "verified-non-dispatch", "review")
            {
                Rendering = JsonSerializer.SerializeToElement(new { workflow = "different-workflow.yml" }),
            },
        };

        await page.PreviewRecoveryAsync(api, "operator", TestContext.Current.CancellationToken);
        Assert.False(page.CanResumeRelease);
        Assert.Contains("selected stop changed", page.RecoveryPreview, StringComparison.Ordinal);
        Assert.DoesNotContain("different-workflow", page.RecoveryPreview, StringComparison.Ordinal);
    }

    public class RecoveryApi : DispatchProxy
    {
        internal ReleaseResponse Response { get; set; } = null!;
        internal List<ReleaseObserveRequest> Requests { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Assert.Equal(nameof(IEstateApi.ReleaseObserveAsync), targetMethod?.Name);
            Requests.Add(Assert.IsType<ReleaseObserveRequest>(args![0]));
            return Task.FromResult(Response);
        }
    }
}
