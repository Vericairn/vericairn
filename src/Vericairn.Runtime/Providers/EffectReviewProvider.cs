// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Providers;

/// <summary>A Domain Pack's approval policy for an effect that requires a separate rendered judgment.</summary>
/// <param name="LocalReviewMessage">Instruction when the pack requires a local surface, or null when a qualified remote surface may render the effect.</param>
/// <param name="PresenceRequiredMessage">Instruction for a signer without a qualified rendering and presence surface.</param>
public sealed record EffectReviewPolicy(string? LocalReviewMessage, string PresenceRequiredMessage)
{
    /// <summary>The total custody byte budget of the complete signed effect review.</summary>
    public const int MaximumCustodyBytes = 8 * 1024 * 1024;

    internal const string ExportCustodyLimitMessage = "The exact effect custody material exceeds the signed export limit.";

    /// <summary>The target field that requires the effect's review provider to be installed before judgment.</summary>
    public const string RequiredField = "effectReview";

    /// <summary>A bounded reason supplied by the pack when preparation cannot offer a checked route.</summary>
    public const string PreparationProblemField = "effectReviewProblem";

    internal const string ConflictingDeclarationsMessage = "The Domain Pack review declarations conflict. Resolve the registrations and refresh the held items.";
    internal const string CommandLineWithPack = OperatorHeldItem.CommandLineWithPackGuidance;

    internal const string RequestDestinationField = OperatorRequestType.EffectRequestDestination;
    internal const string LocalSourceField = "effectReviewLocalSource";
    internal const string RenderOnlyField = "effectReviewRenderOnly";
    internal const string InitialHoldField = "effectReviewInitialHold";
    internal const string ReviewedExitField = "effectReviewExit";
    internal const string EvidenceRequiredField = "effectReviewAuthoritativeEvidence";
    internal const string PreparationHashField = "effectPreparationHash";
    internal const string MaterialHashField = "effectReviewMaterialHash";
    internal const string MaterialBytesField = "effectReviewMaterialBytes";
    internal const string PredecessorField = OutwardExposure.PredecessorField;
    internal const string PredecessorHashField = OutwardExposure.PredecessorHashField;
    internal const string UnavailableField = "effectReviewUnavailable";
    internal const string InvalidatedField = "effectReviewInvalidated";
    internal const string InvalidatedMessage =
        "The earlier rendering was invalidated during checked replacement. Nothing was dispatched.";

    internal static string? PreparationRefusal(RecordEnvelope operation)
    {
        if (!operation.Body.TryGetProperty("target", out JsonElement target) || target.ValueKind != JsonValueKind.Object)
            return null;
        if (target.TryGetProperty(PreparationProblemField, out JsonElement problem) && problem.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(problem.GetString()))
            return problem.GetString();
        return Flag(target, UnavailableField) ? "The exact effect material was unavailable during preparation." : null;
    }

    internal static bool ApprovalInvalidated(RecordEnvelope current) =>
        Flag(current.Body.GetProperty("target"), InvalidatedField);

    /// <summary>Whether recovery must select an eligible local source of the kind used in the original preparation.</summary>
    public static bool RequiresLocalSource(RecordEnvelope operation) =>
        Flag(RunExposure.Child(operation.Body, "target"), LocalSourceField);

    internal static bool IsRenderOnly(RecordEnvelope operation)
    {
        JsonElement target = RunExposure.Child(operation.Body, "target");
        return Flag(target, RenderOnlyField) || Flag(target, "effectReviewHold");
    }

    internal static string? PinnedExit(RecordEnvelope operation) =>
        RunExposure.Text(RunExposure.Child(operation.Body, "target"), ReviewedExitField);

    internal static bool RequiresAuthoritativeEvidence(RecordEnvelope operation) =>
        Flag(RunExposure.Child(operation.Body, "target"), EvidenceRequiredField);

    private static bool Flag(JsonElement target, string name) =>
        target.ValueKind == JsonValueKind.Object && target.TryGetProperty(name, out JsonElement field)
        && field.ValueKind == JsonValueKind.String && field.ValueEquals("true");

    internal static bool IsRequired(RecordEnvelope operation) =>
        operation.Body.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.Object
        && target.TryGetProperty(RequiredField, out var required) && required.ValueKind == JsonValueKind.String
        && required.ValueEquals("required");
}

/// <summary>Operator-facing dispositions an installed pack supplies for the exact stop.</summary>
/// <param name="Title">A bounded description of the held effect.</param>
/// <param name="Resume">The command to resume after a verified approval.</param>
/// <param name="Cancel">The command to cancel the held effect.</param>
/// <param name="ReviewProblem">A reason that the effect remains held or an exact judgment cannot be used.</param>
/// <param name="Reconcile">The command to observe the original provider after possible dispatch, an empty string when reconciliation
/// is required without an available command, or null when there is no reconciliation hold.</param>
/// <param name="PreviewWhileHeld">Whether an addressed operator may inspect the retained material when approval and resume are unavailable.</param>
public sealed record EffectReviewStop(string Title, string? Resume, string? Cancel, string? ReviewProblem = null,
    string? Reconcile = null, bool PreviewWhileHeld = false)
{
    /// <summary>The checked write's recovery guidance if the cancellation route is currently unavailable.</summary>
    public string? CancellationProblem { get; init; }

    /// <summary>The command that completes interrupted preparation for the exact held effect.</summary>
    public string? Recover { get; init; }
}

/// <summary>The pack's wording for the request addressed to the operator of a held effect.</summary>
public sealed record EffectReviewRequest(string Action, string Recommendation, string Consequence, string? Reason = null);

/// <summary>The local source selected for interrupted preparation, or bounded guidance when its prerequisites are unavailable.</summary>
public sealed record EffectReviewRecovery(string? LocalSource, string? Problem = null);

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

/// <summary>The label, digest and byte length of a file prepared for exact effect review.</summary>
public sealed record EffectReviewFilePin(string Name, string Hash, int Bytes);

/// <summary>The exact records and custody files the pack prepared for the judgment.</summary>
public sealed record EffectReviewInventory(IReadOnlyList<RecordReference> Records, IReadOnlyList<EffectReviewFilePin> Files)
{
    /// <summary>An effect that prepared no additional records or files.</summary>
    public static EffectReviewInventory Empty { get; } = new([], []);
}

/// <summary>Supplies the verified review pins of a domain-specific preparation.</summary>
public interface IEffectReviewPreparer<in TRequest>
{
    /// <summary>Prepares and retains exact review material in the pack's custody.</summary>
    EffectReviewPreparation Prepare(string home, string estate, TRequest request);
}

/// <summary>A verified exposure observation from the carried material that a Domain Pack inspected.</summary>
public sealed record EffectReviewObservation(EffectReviewExposureKind Kind, string Name, string Source,
    EffectReviewExposureState State);

/// <summary>The exposure boundary an observation describes.</summary>
public enum EffectReviewExposureKind
{
    /// <summary>Material the effect holds.</summary>
    Holds,

    /// <summary>Outside text the effect carries or draws from.</summary>
    Reads,
}

/// <summary>The evidence state of an exposure observation.</summary>
public enum EffectReviewExposureState
{
    /// <summary>The evidence establishes that the stated exposure is absent.</summary>
    Absent,

    /// <summary>The evidence establishes that the stated exposure is present.</summary>
    Present,

    /// <summary>The evidence does not establish the exposure state.</summary>
    Unknown,
}

/// <summary>Verified record pins and bounded observations added by exact effect preparation.</summary>
/// <remarks>The runtime resolves the exact record pins and charges their provenance. The pack verifies
/// its observations against its retained material before returning them.</remarks>
public sealed record EffectReviewExposure(IReadOnlyList<RecordReference> Records, IReadOnlyList<EffectReviewObservation> Observations)
{
    /// <summary>Additional observations derived against the estate snapshot that will record the held intent.</summary>
    public Func<EffectReviewEvidenceContext, IReadOnlyList<EffectReviewObservation>>? Observe { get; init; }

    internal static IReadOnlyList<EffectReviewObservation> UnavailableObservations() =>
    [
        new(EffectReviewExposureKind.Holds, "unavailable carried exposure evidence", "effect preparation", EffectReviewExposureState.Unknown),
        new(EffectReviewExposureKind.Reads, "unavailable carried exposure evidence", "effect preparation", EffectReviewExposureState.Unknown),
    ];
}

/// <summary>The verified estate used to charge the prepared effect's carried material.</summary>
public sealed class EffectReviewEvidenceContext
{
    internal EffectReviewEvidenceContext(EstateModel model, ExposureOrigins origins)
    {
        Model = model;
        Origins = origins;
    }

    /// <summary>The estate snapshot at the time the hold is recorded.</summary>
    public EstateModel Model { get; }

    internal ExposureOrigins Origins { get; }
}

/// <summary>Pack-owned pins for the signed target and a safe explanation when preparation is unavailable.</summary>
public sealed record EffectReviewPreparation(JsonObject? Pins, string? Problem = null)
{
    /// <summary>Whether the preparation depends on a local source that recovery must verify again.</summary>
    /// <remarks>Set it as soon as the source is determined, including when preparation then fails, so recovery verifies the same source.</remarks>
    public bool LocalSourceRequired { get; init; }

    /// <summary>The material a judgment must show, as established during preparation.</summary>
    public EffectReviewInventory Material { get; init; } = EffectReviewInventory.Empty;

    /// <summary>Evidence learned during preparation and included in the stopping verdict.</summary>
    public EffectReviewExposure? Exposure { get; init; }
}

/// <summary>Supplies a Domain Pack effect's admission policy, exact review pins, rendering and operator routes by its recorded action.</summary>
/// <remarks>A required initial hold precedes adapter calls. A render-only declaration bars dispatch. An eligible exit consumes verified
/// current approval for its exact request, operation, provider and receiver. The lock serializes approval use, cancellation, and replacement.
/// An eligible successor can recover the exact request while the former audience retains its request and closures. A signed hold's
/// recovery verifies its signature. A counted unsigned hold in a signatures-optional estate stays unsigned: the successor's signed
/// record pins it exactly, and the runtime must hold independent never-dispatched evidence for that exact record. The requester stays
/// the author of the first hold in the verified replacement lineage; the recovering operator authors and signs the request and any
/// replacement and is the request's audience. Recovery discovery and every locked recovery writer share one declaration preflight:
/// conflicting registrations or a missing declaration for the action withhold recovery and name what to restore.</remarks>
public interface IEffectReviewProvider
{
    /// <summary>The exact operation action this provider handles.</summary>
    string Action { get; }

    /// <summary>Whether the pack holds this intent before the runtime can call a dispatch adapter.</summary>
    bool RequiresHold(JsonElement intent) => false;

    /// <summary>Whether this held intent bars even a reviewed dispatch. The producer pins this veto in the operation.</summary>
    bool IsRenderOnly(JsonElement intent) => false;

    /// <summary>The stable identifier of the authorized exact reviewed exit, or null. Dispatch rechecks the signed exit pin.</summary>
    string? ReviewedExit(JsonElement intent) => null;

    /// <summary>Validates exact target pins before the runtime prepares a new effect.</summary>
    Problem? ValidateIntent(JsonElement intent) => null;

    /// <summary>Checks the same prerequisites for listing and executing interrupted preparation.</summary>
    /// <remarks>Use the operation's exact pins and read-only checks, including the exact source the original preparation used: the
    /// registered source at its recorded state, or the linked source the operation requires. Return guidance when it is unavailable.
    /// A local source stays with the runtime and is never displayed or persisted. Request-only repair does not invoke this hook and
    /// needs no live preparation prerequisite.</remarks>
    EffectReviewRecovery CheckRepreparation(Service.EstateService service, EstateModel model, RecordEnvelope operation,
        string? localSource = null) => new(null, "The Domain Pack supplies no route for interrupted preparation.");

    /// <summary>Refuses cancellation while the pack's write prerequisites are unavailable.</summary>
    string? CancellationProblem(EstateModel model, RecordEnvelope operation) => null;

    /// <summary>Verifies retained evidence of the successful outcome from the exact original provider and dispatch.</summary>
    /// <remarks>Use bounded local evidence only. The runtime calls this while storing the settlement and again when reading the disposition.</remarks>
    bool VerifySettlement(string home, string estate, EstateModel model, RecordEnvelope operation, RecordEnvelope dispatch,
        RecordEnvelope settlement) => false;

    /// <summary>Authenticates the earlier intent of a hold written before explicit lineage was recorded.</summary>
    RecordEnvelope? FindHistoricalPredecessor(EstateModel model, RecordEnvelope operation) => null;

    /// <summary>Resolves a verified hold that followed an attempt written before explicit lineage was recorded.</summary>
    RecordEnvelope? FindHistoricalStop(EstateModel model, RecordEnvelope attempt, string identity) => null;

    /// <summary>Describes the operator request for this exact operation.</summary>
    EffectReviewRequest? DescribeRequest(RecordEnvelope operation) => null;

    /// <summary>Returns the policy for an operation that requires a separate rendered judgment, when applicable.</summary>
    EffectReviewPolicy? Policy(RecordEnvelope operation);

    /// <summary>Reads the material pinned by the signed operation from the pack's custody.</summary>
    /// <param name="home">The runtime's machine-local state directory.</param>
    /// <param name="estate">The estate identity in machine-local custody.</param>
    /// <param name="operation">The exact operation addressed by the request.</param>
    /// <param name="judging">Whether the draft judges the effect, as opposed to recording a dismissal.</param>
    /// <param name="maximumBytes">The total byte budget of the custody files. Check the bound before allocating.</param>
    /// <exception cref="Objects.ObjectReadLimitException">The material exceeds the supplied custody budget.</exception>
    EffectReviewMaterial Read(string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes);

    /// <summary>Reads the pinned material with the verified estate available for interpreting historical record pins.</summary>
    EffectReviewMaterial Read(EstateModel model, string home, string estate, RecordEnvelope operation, bool judging, int maximumBytes) =>
        Read(home, estate, operation, judging, maximumBytes);

    /// <summary>Describes the effect and its applicable operator routes when the pack exposes a held review.</summary>
    EffectReviewStop? DescribeStop(EstateModel model, RecordEnvelope operation, string by) => null;
}

/// <summary>A retained file named by its exact object reference, or split root reference.</summary>
internal sealed record EffectReviewStoredFile(string Name, string Reference);

/// <summary>Additional exact material that the owning effect route includes in its rendered judgment.</summary>
internal sealed record EffectReviewReferences(IReadOnlyList<RecordReference> Records, IReadOnlyList<EffectReviewStoredFile> Files);

/// <summary>The installed effect review providers and the local custody for one estate.</summary>
internal sealed record EffectReviewContext(ProviderRegistry Providers, string Home, string Estate,
    int MaximumBytes = EffectReviewMaterialPins.MaximumCustodyBytes)
{
    internal Func<RecordEnvelope, bool>? MissingHistoricalDeclaration { get; init; }
    internal Func<string, SplitObjectContent>? ReadEvidence { get; init; }
    internal Func<RecordEnvelope, EffectReviewReferences?>? References { get; init; }
}

internal static class EffectReviewText
{
    internal static string Bounded(string text) =>
        new(text.Take(512).Select(character => char.IsControl(character) ? ' ' : character).ToArray());
}
