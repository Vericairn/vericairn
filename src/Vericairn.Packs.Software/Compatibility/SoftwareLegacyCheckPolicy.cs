// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Changes;

// Linked with the shared checked API to preserve its original single-repository contract.
internal sealed partial record CheckedChangeFacade
{
    internal const string LegacyStatusContext = SoftwareCheckedChangeDeclaration.StatusContext;

    private static partial ICheckedChangeCheckPolicy? CompatibilityPolicy(ProductChangeDeclaration declaration) =>
        declaration.IsLegacy && !declaration.RequiredChecks.Contains(LegacyStatusContext, StringComparer.Ordinal)
            ? LegacyCheckPolicy.Instance : null;

    // The installed policy reads the same approval. An unmarked historical one leaves the host status required.
    internal static partial bool WaivesTargetRules(ProductChangeDeclaration declaration) =>
        declaration.Settings.IsLooser(SoftwareCheckedChangeDeclaration.HostStatusSetting, estate: null)
        && declaration.Settings.Relaxations.Any(approval => approval.Setting == SoftwareCheckedChangeDeclaration.HostStatusSetting);

    private sealed class LegacyCheckPolicy : ICheckedChangeCheckPolicy
    {
        internal static LegacyCheckPolicy Instance { get; } = new();

        public void RequireDeclaration(ProductChangeDeclaration declaration) { }

        public IReadOnlyList<ChangeCheck> FilterHeadChecks(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool queued) =>
            checks;

        public IReadOnlyList<string> RefuseHead(ProductChangeDeclaration declaration, string head, IReadOnlyList<ChangeCheck> checks, bool complete) =>
            ChangeGate.Refusals(head, declaration.RequiredChecks, checks, complete);

        public string? ValidateTarget(EstateService.ChangeConfiguration configuration, bool queued) => null;

        public string? QueueEvidence(EstateService.ChangeConfiguration configuration, PullRequestObservation pull, string? targetHead, bool auditTarget) => null;

        public CheckedChangeTargetObservation ObserveTarget(EstateService.ChangeConfiguration configuration, bool queued, string commit) =>
            new(queued ? configuration.Provider.ObserveQueuedTarget(configuration.Destination, configuration.Target, commit)
                : configuration.Provider.ObserveTarget(configuration.Destination, configuration.Target, commit));

        public IReadOnlyList<string> RefuseTarget(ProductChangeDeclaration declaration, bool queued, string head,
            IReadOnlyList<ChangeCheck> checks, string? qualifiedCheck) =>
            queued ? ChangeGate.QueuedRefusals(head, declaration.RequiredChecks, checks, complete: true)
                : ChangeGate.Refusals(head, declaration.RequiredChecks, checks, complete: true);
    }
}
