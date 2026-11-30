// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteCutSigningTests(HeadlessFixture fixture)
{
    private const string CompleteText = "The complete approval material is visible on this phone.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheExactRenderingIsShownBeforePresenceCanSign(bool approve)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        JsonElement rendering = Render();
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, RenderPreparedCut = _ => rendering };

        await fixture.UiAsync(async () =>
        {
            var model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Proceed with this exact material.");
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            int signatures = connections.PresenceKeys.Signatures;
            var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.HasCutReview) && model.HasCutReview) visible.TrySetResult();
            };

            Task signing = model.SubmitDecisionCommand.ExecuteAsync();
            try
            {
                Task first = await Task.WhenAny(visible.Task, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(visible.Task, first);
                var material = view.FindControl<SelectableTextBlock>("CutReviewMaterial");
                Assert.NotNull(material);
                Assert.True(material.IsEffectivelyVisible);
                Assert.Equal(CanonicalJson.SerializePretty(rendering), material.Text);
                Assert.Equal(signatures, connections.PresenceKeys.Signatures);
                Assert.Equal(0, connections.SignedWrites);
                await (approve ? model.ConfirmCutReviewCommand : model.CancelCutReviewCommand).ExecuteAsync();
            }
            finally
            {
                window.Close();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }

            Assert.Equal(signatures + (approve ? 1 : 0), connections.PresenceKeys.Signatures);
            Assert.Equal(approve ? 1 : 0, connections.SignedWrites);
            Assert.False(model.HasCutReview);
            if (approve)
            {
                Assert.Equal("completed", model.Decision!.State);
                JsonElement body = model.Decision.Prepared!.Record.GetProperty("body");
                Assert.Equal(ContentHash.Sha256(CanonicalJson.SerializeUtf8(rendering)), body.GetProperty("renderedHash").GetString());
            }
            return true;
        });
    }

    [Theory]
    [InlineData("changed-rendering")]
    [InlineData("other-device")]
    [InlineData("repository")]
    [InlineData("binary")]
    public async Task UnrenderableOrMismatchedApprovalNeverReachesTheKey(string defect)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = _ => defect switch
            {
                "repository" => RenderWithRepository(),
                "binary" => Render("A binary payload with a \0 byte."),
                _ => Render(),
            },
            ChangePrepared = plan => defect switch
            {
                "changed-rendering" => plan with { CutRendering = Render("The payload was changed.") },
                "other-device" => plan with { SigningDevice = estate.BuilderId },
                _ => plan,
            },
        };

        await fixture.UiAsync(async () =>
        {
            var model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            await RemoteDecisionSeed.Open(model, ask);
            RemoteDecisionSeed.Ready(model, "Proceed only with the exact material.");
            int signatures = connections.PresenceKeys.Signatures;

            await model.SubmitDecisionCommand.ExecuteAsync().WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);

            Assert.Equal(signatures, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.False(model.HasCutReview);
            Assert.Contains("Continue in Workbench", model.DecisionMessage, StringComparison.Ordinal);
            return true;
        });
    }

    [Theory]
    [InlineData("reviewed")]
    [InlineData("no-review")]
    [InlineData("wrong-device")]
    [InlineData("changed-rendering")]
    public async Task SdkOnlySignsAndAcknowledgesAnExactReviewedRendering(string scenario)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        string device = Ulid.NewUlid().Value;
        var keys = new PresenceKeyStandIn(estate.Root);
        keys.Create(device);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        var request = new NewRecordRequest("review", estate.OperatorId,
            JsonSerializer.SerializeToElement(new { independence = "operator", outcome = "pass", summary = "The exact ask was read.", findings = Array.Empty<string>() }));
        JsonElement rendering = Render();
        string hash = ContentHash.Sha256(CanonicalJson.SerializeUtf8(rendering));
        JsonObject body = JsonNode.Parse(request.Body.GetRawText())!.AsObject();
        body["renderedHash"] = hash;
        AuthoredRecord authored = RecordAuthor.Create(new("review", request.By, JsonSerializer.SerializeToElement(body), ask.Reference, Format: 3));
        using JsonDocument unsigned = JsonDocument.Parse(authored.Bytes);
        RecordEnvelope envelope = authored.Envelope;

        IEstateApi api = DispatchProxy.Create<IEstateApi, SigningApi>();
        var state = (SigningApi)api;
        state.Plan = new("plan", envelope.Id, envelope.At, envelope.ComputedHash, envelope.At, unsigned.RootElement.Clone())
        {
            CutRendering = scenario == "changed-rendering" ? Render("Changed words.") : rendering,
            SigningDevice = scenario == "wrong-device" ? Ulid.NewUlid().Value : device,
        };
        int reviews = 0;
        bool Review(RecordPrepared shown)
        {
            reviews++;
            return shown.CutRendering is not null;
        }

        WriteOutcome written = await DeviceSignedRecords.WriteWithPresenceAsync(api, request, keys, device, scenario == "no-review" ? null : Review,
            cancellationToken: TestContext.Current.CancellationToken);

        if (scenario == "reviewed")
        {
            Assert.Equal(1, reviews);
            Assert.Equal(1, keys.Signatures);
            Assert.Equal((device, hash), (state.Submitted?.Device, state.Submitted?.RenderedHash));
            Assert.NotNull(written.Written);
        }
        else
        {
            Assert.Equal(0, reviews);
            Assert.Equal(0, keys.Signatures);
            Assert.Null(state.Submitted);
            Assert.Equal("refused", written.Problem?.Code);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1852", Justification = "DispatchProxy generates a subclass at runtime.")]
    public class SigningApi : DispatchProxy
    {
        internal RecordPrepared Plan { get; set; } = null!;
        internal SignedRecordRequest? Submitted { get; private set; }

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IEstateApi.PrepareRecordAsync))
                return Task.FromResult(new RecordPrepareResponse(true, Plan));
            if (targetMethod?.Name == nameof(IEstateApi.NewSignedRecordAsync))
            {
                Submitted = (SignedRecordRequest)args![0]!;
                return Task.FromResult(new WriteOutcome(new RecordWritten("fixture", Plan.Id, Plan.Hash), null));
            }
            throw new InvalidOperationException("Unexpected operation " + targetMethod?.Name);
        }
    }

    private static JsonElement Render(string text = CompleteText) => JsonSerializer.SerializeToElement(new
    {
        format = "vericairn.cut-rendering/1",
        files = new[] { new { name = "approval.txt", hash = ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(text)), text } },
        records = Array.Empty<object>(),
        repository = (object?)null,
    });

    private static JsonElement RenderWithRepository() => JsonSerializer.SerializeToElement(new
    {
        format = "vericairn.cut-rendering/1",
        files = Array.Empty<object>(),
        records = Array.Empty<object>(),
        repository = new { diff = CompleteText },
    });
}
