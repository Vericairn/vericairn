// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;

namespace Vericairn.Runtime.Providers;

/// <summary>An applicable provider policy for the exact planned effect, with diagnostics safe to return to the caller.</summary>
/// <param name="Stage">The activity to report before reading the evidence.</param>
/// <param name="CheckedRefusalCode">The problem code for a refused checked push.</param>
/// <param name="GuardRefusalCode">The problem code for a refused guarded push.</param>
/// <param name="RefusalSummary">The portable reason to write to a checked push's operation record.</param>
/// <param name="UnavailableMessage">The portable detail to return when the evidence cannot be read.</param>
/// <param name="ReadAndCheck">Reads and checks the exact prepared plan in the selected clone. Returns null on success,
/// or a portable refusal detail. An incomplete evidence read must refuse.</param>
public sealed record PushPolicyCheck(string Stage, string CheckedRefusalCode, string GuardRefusalCode,
    string RefusalSummary, string UnavailableMessage, Func<string, PushPlan, string?> ReadAndCheck);

/// <summary>Says, before a push has its commit, what the push policy can already read. An adapter without it leaves that to the push.</summary>
internal interface IPushPolicyBasis
{
    /// <summary>
    /// The plan of a new branch that starts at the checked-out head and adds no file that the policy reads, as the remote shows its target now.
    /// Null when the policy has nothing to say of that head, or when the plan cannot be known here.
    /// </summary>
    PushPlan? PlanFromHead(string directory, string remote, string target, ProductChangeDeclaration declaration);
}

/// <summary>An optional policy capability on a registered push adapter.</summary>
public interface IPushPolicySource
{
    /// <summary>Selects the policy using the resolved destination and the validated declaration, which may be absent for a guard.
    /// Returns null when no policy applies. Evidence reads belong in <see cref="PushPolicyCheck.ReadAndCheck"/>.</summary>
    /// <param name="destination">The resolved destination of the push.</param>
    /// <param name="declaration">The selected checked-change declaration, if any.</param>
    /// <param name="appliedRelaxation">The approved setting that exempts this push from the policy, if any.</param>
    PushPolicyCheck? PolicyForPush(string destination, ProductChangeDeclaration? declaration, out string? appliedRelaxation);
}
