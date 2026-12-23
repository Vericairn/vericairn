// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Changes;

// The existing checked API supplies record pins. Its Domain Pack interprets them and owns its payload storage.
internal sealed record CheckedChangeTargetObservation(TargetObservation Observation, string? QualifiedCheck = null);

internal interface ICheckedChangeCheckPolicy
{
    bool RequiresPushHandoff(ProductChangeDeclaration declaration) => false;
    CheckedChangeObservation? PushObservation(ProductChangeDeclaration declaration) => null;
    CheckedChangeRelaxation? CheckRelaxation(ProductChangeDeclaration declaration) => null;
    void RequireDeclaration(ProductChangeDeclaration declaration);
    IReadOnlyList<ChangeCheck> FilterHeadChecks(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool queued);
    IReadOnlyList<string> RefuseHead(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool complete);
    string? ValidateTarget(EstateService.ChangeConfiguration configuration, bool queued);
    string? QueueEvidence(EstateService.ChangeConfiguration configuration, PullRequestObservation pull, string? targetHead);
    CheckedChangeTargetObservation ObserveTarget(EstateService.ChangeConfiguration configuration, bool queued, string commit);
    IReadOnlyList<string> RefuseTarget(ProductChangeDeclaration declaration, bool queued, string head,
        IReadOnlyList<ChangeCheck> checks, string? qualifiedCheck);
}

internal sealed partial record CheckedChangeFacade(
    Func<EstateService, RecordEnvelope, Func<string>, JsonElement, OutwardEffectInputs?> CollectInputs,
    Func<string, string, byte[], string> RetainPayload,
    Func<string, string, string, byte[]?> ReadPayload,
    string RangeHoldReason)
{
    internal ICheckedChangeCheckPolicy? CheckPolicy { get; init; }

    internal static ICheckedChangeCheckPolicy? ResolveCheckPolicy(ProviderRegistry providers, ProductChangeDeclaration declaration,
        IPullRequestProvider? provider = null) => providers.CheckedChanges?.CheckPolicy
        ?? (provider ?? providers.PullRequests(declaration.Provider))?.CheckedChangePolicy
        ?? CompatibilityPolicy(declaration);

    internal static CheckedChangeObservation? ResolvePushObservation(ProviderRegistry providers, EstateService.ChangeConfiguration configuration) =>
        ResolveCheckPolicy(providers, configuration.Declaration, configuration.Provider)?.PushObservation(configuration.Declaration);

    private static partial ICheckedChangeCheckPolicy? CompatibilityPolicy(ProductChangeDeclaration declaration);

    internal static bool IsOperation(RecordEnvelope record) => record.Type == "operation"
        && EstateModel.BodyString(record, "action") is "change-push" or "change-open" or "change-merge";

    // Older checked records can require the pack without a signed effect-review flag.
    internal static bool MissingDeclaration(ProviderRegistry providers, RecordEnvelope operation) =>
        IsOperation(operation) && OutwardExposure.IsStop(operation) && !providers.HasEffectReviewConflict(operation)
        && (providers.CheckedChanges is null || providers.DeclaredEffectReview(operation) is null);

    internal static RecordEnvelope? HistoricalPredecessor(ProviderRegistry providers, EstateModel model, RecordEnvelope operation) =>
        MissingDeclaration(providers, operation) ? EffectStopIdentity.UnclassifiedHistoricalPredecessor(model, operation) : null;
}

// The installed pack declares the optional effect observation and the material its caller records.
internal sealed record CheckedChangeObservation(string Kind, string Label, string ObservedAction, string AfterObservation, int Count,
    string Evidence, string Confirmed, string Unconfirmed, string Warning, Action<IPullRequestProvider, string, string> Send);


// A provider's pack reads and judges its own target evidence. The service retains the resulting record.
internal sealed record CheckedAuditInput(EstateService.ChangeConfiguration Configuration, ChangeAuditScope Scope,
    ChangeAuditRange Range, ILookup<string, string?> Covered, bool RequiresStatus, long AvailableReceiptBytes,
    Func<ChangeAuditRead, long>? MeasureReceipt = null);
