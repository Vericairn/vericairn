// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Changes;

internal static class PushPolicy
{
    internal static string? Check(PushPolicyCheck policy, string directory, PushPlan plan)
    {
        try { return policy.ReadAndCheck(directory, plan); }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException)
        { return policy.UnavailableMessage; }
    }
}
