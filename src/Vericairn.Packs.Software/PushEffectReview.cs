// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview : IEffectReviewProvider, IEffectReviewPreparer<PushEffectPreparation>
{
    private static readonly EffectReviewPolicy Presence = new(
        "Review the held push's exact outgoing commits and payload on the runtime's Mac.",
        "Review and sign the held push with verified presence on the runtime's Mac.");

    public string Action => PushReviewPins.Action;

    public EffectReviewPolicy? Policy(RecordEnvelope operation) =>
        PushReviewPins.IsStandaloneStop(operation) ? Presence : null;

    public EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging)
    {
        if (!judging || !PushReviewPins.IsStandaloneStop(operation)) return EffectReviewMaterial.Empty;

        JsonElement target = operation.Body.GetProperty("target");
        if (Text(target, PushReviewPins.PayloadHash) is not { } hash)
            return Unavailable("The exact outgoing material was unavailable during preparation.");
        if (!ContentHash.IsValid(hash))
            return Unavailable("The stopped push has an invalid custody digest.");
        if (!CompletePins(target))
            return Unavailable("The stopped push does not pin the complete outgoing range and effective destination.");

        try
        {
            if (PushReviewCustody.Read(home, estate, hash) is not { } bytes)
                return Unavailable("The retained outgoing material is missing from custody.");
            var file = new EffectReviewFile("Outgoing commit range and payload", hash, bytes);
            return file.VerifiedText() is null
                ? Unavailable("The retained outgoing material cannot be rendered as review text.")
                : new([], [file]);
        }
        catch (ObjectCorruptedException)
        {
            return Unavailable("The retained outgoing material is corrupt.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Unavailable("The retained outgoing material could not be read from custody.");
        }
    }

    public JsonObject? Retain(string home, string estate, PushEffectPreparation preparation)
    {
        (IPushAdapter adapter, string directory, string destination, string? identity, PushPlan plan, string basis) = preparation;
        try
        {
            if (!adapter.SupportsReviewedPush(directory, destination, plan)) return null;
            string? pin = DestinationPin(destination, identity ?? adapter.IdentifyDestination(directory, destination));
            if (pin is null) return null;
            if (adapter.RenderOutgoing(directory, plan) is not { Length: > 0 } text) return null;
            if (Path.IsPathFullyQualified(destination))
                text = $"Receiving repository: {destination}\nReceiver identity digest: {pin}\n\n{text}";
            if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) return null;
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(text);
            var pins = new JsonObject
            {
                ["base"] = plan.Base,
                ["remoteHead"] = plan.RemoteHead ?? string.Empty,
                ["targetHead"] = plan.TargetHead,
                ["basis"] = basis,
                [PushReviewPins.EffectiveDestination] = pin,
                [PushReviewPins.PayloadHash] = PushReviewCustody.Put(home, estate, bytes),
            };
            if (Path.IsPathFullyQualified(destination)) pins[PushReviewPins.ReceiverIdentityVersion] = "1";
            return pins;
        }
        catch (Exception error) when (error is PushPreparationChangedException or ProviderRefusedException or IOException or UnauthorizedAccessException or EncoderFallbackException)
        {
            return null;
        }
    }

    public bool DestinationMatches(RecordEnvelope operation, string destination, string identity) =>
        DestinationPin(destination, identity) is { } pin
        && (!Path.IsPathFullyQualified(destination) || Text(operation.Body.GetProperty("target"), PushReviewPins.ReceiverIdentityVersion) == "1")
        && Text(operation.Body.GetProperty("target"), PushReviewPins.EffectiveDestination) == pin;

    public bool ObservationMatches(RecordEnvelope operation, JsonElement observation)
    {
        JsonElement target = operation.Body.GetProperty("target");
        return Text(target, "head") is { } head && head == Text(observation, "remoteObserved")
            && Text(target, "targetHead") is { } targetHead && targetHead == Text(observation, "targetHead");
    }

    private static string? DestinationPin(string destination, string identity)
    {
        if (Path.IsPathFullyQualified(destination))
            return string.IsNullOrWhiteSpace(identity) || identity == destination ? null : ContentHash.Sha256(Encoding.UTF8.GetBytes(identity));
        return Uri.TryCreate(destination, UriKind.Absolute, out Uri? endpoint) && endpoint.Scheme == Uri.UriSchemeHttps
            && endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0
            && !destination.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) && identity == destination ? destination : null;
    }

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
        body.TryGetProperty(field, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static EffectReviewMaterial Unavailable(string problem) => new([], [], problem);
}
