// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Packs.Software.Compatibility;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview : IEffectReviewProvider,
    IEffectReviewPreparer<(EstateService Service, EstateService.ChangeConfiguration Configuration, ChangesPushRequest Request)>
{
    private static readonly EffectReviewPolicy Presence = new(
        "Review the held push's exact outgoing commits and payload on the runtime's Mac.",
        "Open the held push rendering from the runtime's Mac.");
    private const string MaterialName = "Outgoing commit range and payload";
    private const string PreparationUnavailable = "The exact outgoing material could not be rendered during preparation.";
    private const string InspectionUnavailable = "The push adapter could not inspect the exact outgoing material. "
        + "Check the adapter and registered checkout before preparing the held push again.";
    private const string EndpointUnavailable = "The host could not resolve the declared receiving repository. "
        + "Check the repository declaration and provider availability, then prepare the held push again.";
    private const string LinkedCheckoutGuidance =
        "Select a registered linked checkout at the recorded branch and head, then recover the held push with --worktree.";
    private const string CloneCheckoutGuidance = "Check out the recorded branch at the recorded head in the registered clone, "
        + "or select a registered linked checkout at that branch and head with --worktree, then recover the held push.";
    private const string CheckoutCheckUnavailable =
        "Restore the registered push adapter's read-only checkout check before preparing the held push again.";

    private sealed record Inspection(IPushAdapter Adapter, PushReviewInspector Read, PushReviewCheckout? Checkout);
    private volatile Inspection? inspection;

    internal void DeclareInspection(IPushAdapter adapter, PushReviewInspector read, PushReviewCheckout? checkout) =>
        inspection = new(adapter, read, checkout);

    public string Action => PushReviewPins.Action;

    public bool RequiresHold(JsonElement intent) => PushReviewPins.IsStandaloneIntent(intent);

    public bool IsRenderOnly(JsonElement intent) => RequiresHold(intent);

    public EffectReviewPolicy? Policy(RecordEnvelope operation) =>
        PushReviewPins.IsStandaloneStop(operation) ? Presence : null;

    public EffectReviewRequest? DescribeRequest(RecordEnvelope operation) => PushReviewPins.IsStandaloneStop(operation)
        ? new("Review the stopped push's exact outgoing commits and payload",
            "Inspect the retained range, destination and exposure facts.", "The standalone push stays held.")
        : null;

    public string? CancellationProblem(EstateModel model, RecordEnvelope operation) =>
        CheckedChangeUpgrade.CheckedWriteProblem(model);

    public EffectReviewRecovery CheckRepreparation(EstateService service, EstateModel model, RecordEnvelope operation, string? localSource = null)
    {
        try
        {
            EstateService.ChangeConfiguration configuration = service.HeldChangePreparationConfiguration(model, operation);
            if (inspection is not { } installed || !ReferenceEquals(service.Providers.PushAdapter, installed.Adapter))
                return new(null, "Restore the registered push adapter's read-only inspector before preparing the held push again.");
            string directory = service.ChangeClone(configuration);
            if (installed.Checkout is not { } resolve) return new(null, CheckoutCheckUnavailable);
            JsonElement target = operation.Body.GetProperty("target");
            string? branch = Text(target, "branch");
            string? head = Text(target, "head");
            bool needsLinkedCheckout = EffectReviewPolicy.RequiresLocalSource(operation);
            if (needsLinkedCheckout || localSource is not null && !SameCheckout(directory, localSource))
            {
                string? checkout = branch is not null && head is not null ? resolve(directory, branch, head, localSource) : null;
                return checkout is null || needsLinkedCheckout && SameCheckout(directory, checkout)
                    ? new(null, LinkedCheckoutGuidance) : new(checkout);
            }
            // Preparation from the registered clone itself requires its recorded branch and checked-out head at the exact head.
            // Recovery applies the same check before it offers or records a replacement, and prepares from the clone again.
            return branch is not null && head is not null && resolve(directory, branch, head, directory) is { } clone
                && SameCheckout(directory, clone) ? new(null) : new(null, CloneCheckoutGuidance);
        }
        catch (ProviderRefusedException error) { return new(null, error.SharedSummary ?? error.Message); }
        catch (Exception) { return new(null, "The pinned provider, repository declaration or registered checkout could not be verified."); }
    }

    public EffectReviewMaterial Read(EstateModel model, string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
        CheckedEffectCompatibility.Read(model, operation, Read(home, estate, operation, judging, maximumBytes));

    public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes)
    {
        if (!judging || !PushReviewPins.IsStandaloneStop(operation)) return EffectReviewMaterial.Empty;

        JsonElement target = operation.Body.GetProperty("target");
        if (Text(target, PushReviewPins.PayloadHash) is not { } hash)
            return Unavailable(EffectReviewPolicy.PreparationRefusal(operation) ?? PreparationUnavailable);
        if (!ContentHash.IsValid(hash))
            return Unavailable("The stopped push has an invalid custody digest.");
        if (!CompletePins(target))
            return Unavailable("The stopped push does not pin the complete outgoing range and effective destination.");

        try
        {
            if (PushReviewCustody.Read(home, estate, hash, Math.Min(maximumBytes, EffectReviewPolicy.MaximumCustodyBytes)) is not { } bytes)
                return Unavailable("The exact outgoing material could not be rendered because the retained payload is missing from custody.");
            var file = new EffectReviewFile(MaterialName, hash, bytes);
            return file.VerifiedText() is null
                ? Unavailable("The retained outgoing material cannot be rendered as review text.")
                : new([], [file]);
        }
        catch (ObjectCorruptedException)
        {
            return Unavailable("The retained outgoing material is corrupt.");
        }
        catch (Exception error) when (error is IOException and not ObjectReadLimitException or UnauthorizedAccessException)
        {
            return Unavailable("The retained outgoing material could not be read from custody.");
        }
    }

    public EffectReviewPreparation Prepare(string home, string estate,
        (EstateService Service, EstateService.ChangeConfiguration Configuration, ChangesPushRequest Request) input)
    {
        (EstateService service, EstateService.ChangeConfiguration configuration, ChangesPushRequest request) = input;
        if (inspection is not { } installed || !ReferenceEquals(service.Providers.PushAdapter, installed.Adapter))
            return new(null, "The registered push adapter has no read-only review capability.");
        // Once determined, a linked source stays pinned through any later preparation failure, so recovery verifies it again.
        bool linkedCheckout = false;
        try
        {
            string directory = service.ChangeClone(configuration);
            linkedCheckout = request.Worktree is { } checkout && Directory.Exists(checkout) && !SameCheckout(directory, checkout);
            string destination;
            try { destination = configuration.Provider.PushRemote(configuration.Destination); }
            catch (Exception)
            {
                // Endpoint lookup belongs to the read-only preparation, including failures in a third-party host.
                return new(null, EndpointUnavailable) { LocalSourceRequired = linkedCheckout };
            }
            var bases = PushCoverage.Covering(service.Session.Load(), configuration.Repository.Id,
                configuration.Destination, request.Branch, configuration.Target);
            EffectReviewPreparation prepared = PrepareOutgoing(home, estate, installed.Adapter, installed.Read, directory, destination,
                configuration.Target, request, bases);
            prepared = prepared with { LocalSourceRequired = linkedCheckout };
            if (prepared.Pins?["targetHead"]?.GetValue<string>() is not { } targetHead) return prepared;
            string? remoteHead = prepared.Pins["remoteHead"]?.GetValue<string>();
            return prepared with { Exposure = ChangeExposure.Prepare(service, configuration, request.Head,
                request.Branch, targetHead, string.IsNullOrEmpty(remoteHead) ? null : remoteHead) };
        }
        catch (ProviderRefusedException error)
        {
            return new(null, error.SharedSummary ?? PreparationUnavailable) { LocalSourceRequired = linkedCheckout };
        }
        catch (Exception)
        {
            return new(null, PreparationUnavailable) { LocalSourceRequired = linkedCheckout };
        }
    }

    private static bool SameCheckout(string directory, string checkout) =>
        string.Equals(WorkspacePaths.Canonical(directory), WorkspacePaths.Canonical(checkout),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static EffectReviewPreparation PrepareOutgoing(string home, string estate, IPushAdapter adapter, PushReviewInspector inspector,
        string directory, string endpoint, string target, ChangesPushRequest request, IReadOnlyList<PushCoverage.Covered> bases)
    {
        string destination;
        bool local;
        (PushPlan Plan, string? ReceiverIdentity, string Text) inspection;
        string[] recorded = [.. bases.Select(item => item.Head)];
        try
        {
            destination = adapter is IEffectHandoffProvider<IPushAdapter> boundary ? boundary.ResolveEndpoint(endpoint) : endpoint;
            local = Path.IsPathFullyQualified(destination);
            if (destination.Any(c => char.IsControl(c) || char.IsSurrogate(c))
                || !local && !HttpsDestination(destination))
                return new(null, PreparationUnavailable);

            if (inspector(directory, destination, request.Branch, target, request.Head,
                recorded, request.Worktree) is not { } material)
                return new(null, PreparationUnavailable);
            inspection = material;
        }
        catch (ProviderRefusedException error) { return new(null, error.SharedSummary ?? InspectionUnavailable); }
        catch (Exception)
        {
            // An adapter failure cannot lose the stop or place its exception text in a signed record.
            return new(null, InspectionUnavailable);
        }

        try
        {
            (PushPlan plan, string? identity, string text) = inspection;
            if (plan is null || plan.Head != request.Head || plan.Branch != request.Branch || plan.Target != target
                || !Patterns.Commit.IsMatch(plan.Base) || !Patterns.Commit.IsMatch(plan.TargetHead)
                || plan.RemoteHead is { } topicHead && !Patterns.Commit.IsMatch(topicHead)
                || string.IsNullOrEmpty(text) || text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                return new(null, PreparationUnavailable);

            string? receiver = ReceiverPin(destination, identity);
            if (local && receiver is null) return new(null, PreparationUnavailable);
            string evidence = receiver is null ? "" : $"Receiver identity digest: {receiver}\n";
            string heading = $"Receiving repository: {destination}\n{evidence}\n";
            var encoding = new UTF8Encoding(false, true);
            int headingBytes = encoding.GetByteCount(heading);
            int textBytes = encoding.GetByteCount(text);
            if (textBytes > EffectReviewPolicy.MaximumCustodyBytes - headingBytes)
                return new(null, EffectReviewPolicy.ExportCustodyLimitMessage);
            byte[] bytes = new byte[headingBytes + textBytes];
            encoding.GetBytes(heading, bytes);
            encoding.GetBytes(text, bytes.AsSpan(headingBytes));
            string basis = bases.FirstOrDefault(item => item.Head == plan.Base)?.Operation ?? PushCoverage.MergeBase;
            string payload = PushReviewCustody.Put(home, estate, bytes);
            var pins = new JsonObject
            {
                ["base"] = plan.Base,
                ["remoteHead"] = plan.RemoteHead ?? string.Empty,
                ["targetHead"] = plan.TargetHead,
                ["basis"] = basis,
                [PushReviewPins.EffectiveDestination] = local ? receiver : destination,
                [PushReviewPins.ReceiverIdentityVersion] = local ? PushReviewPins.LocalIdentityVersion
                    : receiver is null ? PushReviewPins.HostedAddressVersion : PushReviewPins.HostedIdentityVersion,
                [PushReviewPins.PayloadHash] = payload,
            };
            if (!local && receiver is not null) pins[PushReviewPins.ProviderRepository] = receiver;
            return new(pins) { Material = new([], [new(MaterialName, payload, bytes.Length)]) };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(null, PreparationUnavailable);
        }
    }

    private static bool HttpsDestination(string destination) =>
        Uri.TryCreate(destination, UriKind.Absolute, out Uri? endpoint) && endpoint.Scheme == Uri.UriSchemeHttps
        && endpoint.Host.Length != 0 && endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0
        && endpoint.Fragment.Length == 0 && !destination.Any(c => char.IsWhiteSpace(c) || c == '\\');

    private static string? ReceiverPin(string destination, string? identity) =>
        string.IsNullOrWhiteSpace(identity) || identity == destination
        || identity.Any(c => char.IsControl(c) || char.IsSurrogate(c)) || HttpsDestination(identity)
        ? null : ContentHash.Sha256(Encoding.UTF8.GetBytes(identity));

    private static bool CompletePins(JsonElement target) =>
        Text(target, "head") is string head && Patterns.Commit.IsMatch(head)
        && Text(target, "base") is string @base && Patterns.Commit.IsMatch(@base)
        && Text(target, "targetHead") is string targetHead && Patterns.Commit.IsMatch(targetHead)
        && Text(target, "remoteHead") is string topicHead && (topicHead.Length == 0 || Patterns.Commit.IsMatch(topicHead))
        && !string.IsNullOrWhiteSpace(Text(target, "branch"))
        && !string.IsNullOrWhiteSpace(Text(target, "target"))
        && !string.IsNullOrWhiteSpace(Text(target, "basis"))
        && !string.IsNullOrWhiteSpace(Text(target, "destination"))
        && !string.IsNullOrWhiteSpace(Text(target, PushReviewPins.EffectiveDestination));

    private static string? Text(JsonElement body, string field) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(field, out JsonElement value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static EffectReviewMaterial Unavailable(string problem) => new([], [], problem);
}
