// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Providers;

/// <summary>A Domain Pack's approval policy for an effect that requires a separate rendered judgment.</summary>
/// <param name="LocalReviewMessage">Instruction when the pack requires a local surface, or null when a qualified remote surface may render the effect.</param>
/// <param name="PresenceRequiredMessage">Instruction for a signer without a qualified rendering and presence surface.</param>
public sealed record EffectReviewPolicy(string? LocalReviewMessage, string PresenceRequiredMessage)
{
    /// <summary>The target field that requires the effect's review provider to be installed before judgment.</summary>
    public const string RequiredField = "effectReview";

    internal static bool IsRequired(RecordEnvelope operation) =>
        operation.Body.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.Object
        && target.TryGetProperty(RequiredField, out var required) && required.ValueKind == JsonValueKind.String
        && required.ValueEquals("required");
}

/// <summary>Operator-facing dispositions an installed pack supplies for the exact stop.</summary>
/// <param name="Title">A bounded description of the held effect.</param>
/// <param name="Resume">The command to resume after a verified approval.</param>
/// <param name="Cancel">The command to cancel the held effect.</param>
/// <param name="ReviewProblem">A reason that a previous review no longer applies to this operation.</param>
public sealed record EffectReviewStop(string Title, string Resume, string Cancel, string? ReviewProblem = null);

/// <summary>A labeled exact byte sequence and the digest verified when it joins the canonical rendering.</summary>
public sealed record EffectReviewFile(string Name, string Hash, byte[] Bytes)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Returns renderable text after verifying the digest and permitted text encoding.</summary>
    public string? VerifiedText()
    {
        if (!ContentHash.IsValid(Hash) || ContentHash.Sha256(Bytes) != Hash) return null;
        try
        {
            string text = StrictUtf8.GetString(Bytes);
            return text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}

/// <summary>Additional record pins and carried files for an effect, or the reason its material is unavailable.</summary>
public sealed record EffectReviewMaterial(IReadOnlyList<RecordReference> Records, IReadOnlyList<EffectReviewFile> Files, string? Problem = null)
{
    /// <summary>The pack has no material to add for this operation and judgment.</summary>
    public static EffectReviewMaterial Empty { get; } = new([], []);
}

/// <summary>Supplies a Domain Pack effect's review pins, rendering and operator routes by its recorded action.</summary>
public interface IEffectReviewProvider
{
    /// <summary>The exact operation action this provider handles.</summary>
    string Action { get; }

    /// <summary>Returns the policy for an operation that requires a separate rendered judgment, when applicable.</summary>
    EffectReviewPolicy? Policy(RecordEnvelope operation);

    /// <summary>Reads the material pinned by the signed operation from the pack's custody.</summary>
    /// <param name="home">The runtime's machine-local state directory.</param>
    /// <param name="estate">The estate identity in machine-local custody.</param>
    /// <param name="operation">The exact operation addressed by the request.</param>
    /// <param name="judging">Whether the draft judges the effect, as opposed to recording a dismissal.</param>
    EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging);

    /// <summary>Returns a verified availability issue for the held review, or null when material is available.</summary>
    string? ReviewProblem(string home, string estate, RecordEnvelope operation) => Read(home, estate, operation, judging: true).Problem;

    /// <summary>Describes the effect and its applicable operator routes when the pack exposes a held review.</summary>
    EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by) => null;
}

/// <summary>The installed effect review providers and the local custody for one estate.</summary>
internal sealed record EffectReviewContext(ProviderRegistry Providers, string Home, string Estate);
