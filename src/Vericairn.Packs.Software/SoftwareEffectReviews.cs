// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software.Compatibility;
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
        RegisterCheckedCompatibility(registry);
        registry.RegisterEffectHold(StandalonePush);
        registry.RegisterIfAbsent(Opening);
    }

    /// <summary>Declares review material and policy for existing checked change records in an embedded host.</summary>
    /// <remarks>Hosts that only need historical checked reviews can install these declarations independently of
    /// standalone preparation. These declarations supply no standalone transport.</remarks>
    public static void RegisterCheckedCompatibility(ProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.CheckedChangeSupport ??= ChangeExposure.Instance;
        foreach (IEffectReviewProvider historical in CheckedEffectCompatibility.Reviews)
            registry.RegisterHistoricalEffectReview(historical);
    }
}
