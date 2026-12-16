// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>Registry entry point for the Software Domain Pack's exact effect reviews.</summary>
public static class SoftwareEffectReviews
{
    private static readonly PushEffectReview StandalonePush = new();
    private static readonly OpeningEffectReview Opening = new();

    /// <summary>Installs the Software Domain Pack's review providers and declares the standalone push hold.</summary>
    public static void Register(ProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        RegisterExposure(registry);
        registry.RegisterEffectHold(StandalonePush);
        registry.RegisterIfAbsent(Opening);
    }

    internal static void RegisterExposure(ProviderRegistry registry) =>
        registry.CheckedChangeExposure ??= ChangeExposure.Instance;
}
