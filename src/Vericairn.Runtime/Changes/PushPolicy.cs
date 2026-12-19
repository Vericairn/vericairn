// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Changes;

internal static class PushPolicy
{
    private const string Unavailable = "The push policy could not read the exact push range and committed head.";

    internal static string? Check(IPushPolicySource? source, string directory, PushPlan plan, ProductChangeDeclaration? declaration)
    {
        if (source is null) return Unavailable;
        try { return source.CheckPushPolicy(directory, plan, declaration?.Entry ?? default); }
        catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException or IOException or UnauthorizedAccessException)
        { return Unavailable; }
    }
}
