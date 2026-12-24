// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

internal sealed partial class ReleaseCoordinationService
{
    private Problem? CheckCarriedReleaseEvidence(ResumeRelease resume, ReleasePolicyAssessment fresh, IReadOnlyList<string> documents)
    {
        // A held intent can retain several snapshots from preparation. The last is the basis at the stop. The exact closure
        // already binds the stop and every retained pin rendered to the operator.
        string? pin = RunExposure.Items(RunExposure.Child(resume.Stop.Body, "evidence"))
            .Select(item => ReleasePin(item, "hash")).LastOrDefault(ContentHash.IsValid);
        if (pin is null || readReleaseBasis(pin) is not { Problem: null, Withheld: false, Evidence: { } approved })
            return new("release.evidence", "The approved release evidence is unavailable at its exact retained hash. Recover the evidence or obtain a fresh rendered review.", []);

        if (!approved.Documents.Order(StringComparer.Ordinal).SequenceEqual(documents.Order(StringComparer.Ordinal), StringComparer.Ordinal)
            || !approved.Objects.Select(item => (item.Hash, item.Available)).SequenceEqual(fresh.Basis.Objects.Select(item => (item.Hash, item.Available)))
            || ComparableCarriedPolicy(approved.Policies) != ComparableCarriedPolicy(fresh.View))
            return new("release.evidence", "The carried release evidence changed after review. Review a fresh rendering before dispatch.", []);

        return null;
    }

    private static string ComparableCarriedPolicy(PolicyResponse policies)
    {
        // The basis records the whole estate and its clock for replay. A release approval carries the evidence used by
        // policy and duty judgments, including exact source inventories and referenced records. The stop, its approval
        // and the runtime's subsequent reservation naturally change the full replay envelope.
        return PolicyBasis.Canonical(new
        {
            policies.Basis.Submission,
            policies.Basis.Repositories,
            policies.Basis.Implementations,
            Policies = policies.Policies.Select(record => new { record.Id, record.Hash }),
            Exceptions = policies.Exceptions.Select(record => new { record.Id, record.Hash }),
            policies.Rules,
            policies.Requirements,
            policies.ReleaseCadences,
            policies.Diagnostics,
            policies.Complete,
            policies.Holds,
            // Match the ordinary admission comparison. A finding's prose and elapsed counters describe its evaluation.
            Findings = policies.Findings.Select(finding => finding with
            {
                Basis = "",
                AsOf = null,
                Actual = "",
                Required = "",
                NextAction = "",
                Duty = finding.Duty is { } duty ? duty with { LateSeconds = 0 } : null,
            }),
        });
    }
}
