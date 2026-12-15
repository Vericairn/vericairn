// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

internal sealed partial class PushEffectReview : IEffectReviewProvider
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
            using var custody = new FileObjectStore(ChangePayload.PushDirectory(home, estate));
            if (custody.Read(hash) is not { } bytes)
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
