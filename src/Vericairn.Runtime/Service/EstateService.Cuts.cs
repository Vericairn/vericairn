// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record RenderedCut(string Device, string Hash, bool Remote = false);

    private sealed class CutWriteRefusal(string message) : InvalidOperationException(message);
    private static readonly IReadOnlySet<string> CutHashField = new HashSet<string>(StringComparer.Ordinal) { CutRendering.Field };

    private readonly ConditionalWeakTable<RecordEnvelope, RenderedCut> renderedCuts = new();
    private readonly AsyncLocal<RenderedCut?> deviceRenderedCut = new();

    // The embedded desktop command supplies its own rendering surface. Other machine-local callers
    // can still record judgments. A signed record alone never establishes that a device rendered it.
    internal Func<string, string, bool>? RenderedCutReview { get; set; }

    internal CutRendering? RenderCut(EstateModel model, RecordDraft draft) =>
        ReadCut(model, draft).Rendering;

    private CutRead ReadCut(EstateModel model, RecordDraft draft, int maximumBytes = EffectReviewMaterialPins.MaximumCustodyBytes) =>
        CutRendering.Read(model, draft, workspace: null, session.Objects.Read,
            path => GeneratedDocumentVerification.ReadFile(Root, path),
            effectReviews: new(Providers, session.Home, session.Manifest.Estate, maximumBytes)
            {
                MissingHistoricalDeclaration = HistoricalEffectDeclarationMissing,
                ReadEvidence = ReadCutEvidence,
                References = ReleaseCoordinationService.ReviewReferences,
            });

    private SplitObjectContent ReadCutEvidence(string hash) => SplitObject.Read(hash, new BasisObjects(this), ReleaseBasisBound);

    private static bool CutDevice(RecordEnvelope device, bool remote) =>
        (EstateModel.BodyString(device, "platform"), EstateModel.BodyString(device, "custody")) switch
        {
            ("macos", SecureEnclaveCustody.Kind) => !remote,
            ("ios", DeviceKeyStores.IosSecureEnclaveKind) => remote,
            ("android", DeviceKeyStores.AndroidKeystoreKind) => remote,
            _ => false,
        };

    private bool CanRenderOn(EstateModel model, string device, string by, bool remote) =>
        model.ById.TryGetValue(device, out RecordEnvelope? record) && record.Type == "device"
        && CutDevice(model.Latest(record), remote) && IsVerifiedPresenceSigner(model, device, by);

    private static bool CanCarryCut(EstateModel model, RecordDraft draft) =>
        (draft.Format ?? model.Manifest?.RecordFormat ?? 0) >= 3 && GoalRules.IsPerson(model, draft.By)
        && CutRendering.IsCut(draft.Type, draft.Body, draft.Supersedes)
        && (draft.Type != "decision" || BodyText(draft.Body, "decidedBy") == draft.By);

    private static string? RecordedCutHash(RecordDraft draft) => BodyText(draft.Body, CutRendering.Field);

    private static RecordDraft WithCutHash(RecordDraft draft, CutRendering rendering)
    {
        JsonObject body = JsonNode.Parse(draft.Body.GetRawText())!.AsObject();
        body[CutRendering.Field] = rendering.Hash;
        return draft with { Body = JsonSerializer.SerializeToElement(body) };
    }

    private (RecordDraft Draft, CutRendering? Rendering, Problem? Problem) RenderCutDraft(EstateModel model,
        RecordDraft draft, bool eligible, bool remote)
    {
        JsonElement stated = CutRendering.Property(draft.Body, CutRendering.Field);
        bool explicitlyRequested = stated.ValueKind != JsonValueKind.Undefined;
        var judged = CutRendering.JudgedEffect(model, draft);
        IEffectReviewProvider? provider = null;
        EffectReviewPolicy? policy = null;
        if (judged is { } effect)
        {
            if (UnclassifiedEffectStop(effect.Operation))
                return (draft, null, new("refused", EffectReviewPolicy.CommandLineWithPack, []));
            if (EffectReviewPolicy.PreparationRefusal(effect.Operation) is { } preparation)
                return (draft, null, new("refused", preparation, []));
            provider = ReviewProviderFor(effect.Operation);
            policy = provider?.Policy(effect.Operation);
            if (policy is null && RequiresEffectReview(effect.Operation))
                return (draft, null, new("refused", "The Domain Pack for the exact effect review is unavailable.", []));
            if (policy is not null && BodyText(effect.Request.Body, "to") != draft.By)
                return (draft, null, new("refused", "Only the addressed operator can judge the exact effect.", []));
            if (policy is not null && EffectApprovalProblem(model, draft.By, new(effect.Request, effect.Operation, provider)) is { } unavailable)
                return (draft, null, unavailable);
            if (remote && policy?.LocalReviewMessage is { } message)
                return (draft, null, new("refused", message, []));
            if (policy is not null && !eligible)
                return (draft, null, new("refused", policy.PresenceRequiredMessage, []));
        }
        if (!CanCarryCut(model, draft) || !eligible && !explicitlyRequested) return (draft, null, null);
        if (remote && CutRendering.NeedsDesktopRepositoryReview(draft))
            return (draft, null, new("refused", "This cut needs repository material. Render and sign it on the runtime's Mac. Remote repository review is planned under DESIGN-70 and CODE-20.", []));

        CutRead read = ReadCut(model, draft);
        CutRendering? rendering = read.Rendering;
        if (rendering is null)
        {
            if (policy is not null && provider is not null && judged is { } held)
            {
                EffectReviewStop? disposition = DescribeHeldEffect(model, draft.By, new(held.Request, held.Operation, provider));
                (string? cancel, string? wait) = HeldEffectCancellation(model, held.Operation, draft.By, DispositionOf(model, held.Operation), disposition?.Cancel);
                string message = "Exact review unavailable. " + read.Problem;
                return (draft, null, new("refused", message + (cancel is not null ? "\n" + cancel : wait is not null ? " " + wait : ""), []));
            }
            return (draft, null, new("refused", "The complete cut could not be rendered from its exact records, files or custody objects.", []));
        }

        if (explicitlyRequested && stated.ValueKind == JsonValueKind.String && stated.GetString() != rendering.Hash
            && !MatchesRangePreview(stated.GetString(), rendering))
            return (draft, null, CutChanged());

        // Let schema validation report malformed fields instead of replacing them.
        if (explicitlyRequested && stated.ValueKind != JsonValueKind.String) return (draft, null, null);
        return (WithCutHash(draft, rendering), eligible ? rendering : null, null);
    }

    // The existing sources render-review command returns the hash of the patch preview by itself.
    // Accept it as an expected patch when originating a review. The signed hash covers the whole judgment.
    private static bool MatchesRangePreview(string? expected, CutRendering rendering) =>
        CutRendering.Property(rendering.Document, "repository") is { ValueKind: JsonValueKind.Object } repository
        && expected == ContentHash.Sha256(CanonicalJson.SerializeUtf8(repository));

    private static bool MatchesAuthoredBody(RecordEnvelope record, JsonElement requested)
    {
        IReadOnlySet<string>? excluded = CutRendering.IsCut(record) ? CutHashField : null;
        return CanonicalJson.Serialize(record.Body, excluded) == CanonicalJson.Serialize(requested, excluded);
    }

    private static Problem CutChanged() =>
        new("conflict", "The canonical rendering changed. Render the exact cut again before signing.", []);

    private Problem? PreparedCutProblem(EstateModel model, PreparedRecord plan, string signer, string? acknowledged)
    {
        string? expected = RecordedCutHash(plan.Draft);
        if (expected is null && acknowledged is null) return null;
        if (expected is null || expected != acknowledged || plan.SigningDevice != signer
            || !CanRenderOn(model, signer, plan.Draft.By, remote: true))
            return new("refused", "The signing device must acknowledge the exact rendering prepared for it before signing this cut.", []);
        return CurrentCutProblem(model, plan.Draft, new(signer, expected, Remote: true));
    }

    private Problem? CurrentCutProblem(EstateModel model, RecordDraft draft, RenderedCut rendered)
    {
        if (!CanRenderOn(model, rendered.Device, draft.By, rendered.Remote))
            return new("refused", "The signing device is no longer eligible to render and sign this cut.", []);
        var (_, current, problem) = RenderCutDraft(model, draft, eligible: true, remote: rendered.Remote);
        return problem ?? (current?.Hash == rendered.Hash ? null : CutChanged());
    }
}
