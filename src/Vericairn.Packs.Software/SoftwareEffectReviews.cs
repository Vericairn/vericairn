// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using Vericairn.Packs.Software.Compatibility;
using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>Registry entry point for the Software Domain Pack's exact effect reviews.</summary>
public static class SoftwareEffectReviews
{
    private static readonly ConditionalWeakTable<ProviderRegistry, PushEffectReview> StandalonePush = new();
    private static readonly OpeningEffectReview Opening = new();

    /// <summary>Installs the Software Domain Pack's review providers and declares the standalone push hold.</summary>
    /// <remarks>Supply the optional inspector from the registry's installed push adapter.
    /// A replacement adapter needs its own declaration. The pack can still read previously retained material.</remarks>
    public static void Register(ProviderRegistry registry, PushReviewInspector? inspectOutgoing = null) =>
        Register(registry, inspectOutgoing, checkout: null);

    /// <summary>Installs the hold, read-only inspector and optional exact checkout resolver for interrupted preparation.</summary>
    public static void Register(ProviderRegistry registry, PushReviewInspector? inspectOutgoing, PushReviewCheckout? checkout)
    {
        ArgumentNullException.ThrowIfNull(registry);
        RegisterCheckedCompatibility(registry);
        registry.ReleaseSource ??= descriptor => descriptor.ServedLocations.Contains("github", StringComparer.Ordinal)
            ? new SoftwareReleaseAdmission() : null;
        PushEffectReview push = StandalonePush.GetValue(registry, static _ => new());
        if (registry.PushAdapter is { } adapter && inspectOutgoing is not null)
            push.DeclareInspection(adapter, inspectOutgoing, checkout);
        registry.RegisterEffectHold(push);
        registry.RegisterIfAbsent(Opening);
    }

    /// <summary>Declares review material and policy for existing checked change records in an embedded host.</summary>
    /// <remarks>Hosts that only need historical checked reviews can install these declarations independently of
    /// standalone preparation. These declarations supply no standalone transport.</remarks>
    public static void RegisterCheckedCompatibility(ProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        SoftwareRepositoryPublication.Register(registry);
        registry.CheckedChanges ??= new(ChangeExposure.ReadCheckedIntent, ChangePayload.PutOpening,
            (home, estate, hash) => ChangePayload.ReadOpening(home, estate, hash), CheckedEffectCompatibility.MergeRangeHoldMessage)
        {
            CheckPolicy = CheckedPushPolicy.Instance,
        };
        foreach (IEffectReviewProvider historical in CheckedEffectCompatibility.Reviews)
            registry.RegisterHistoricalEffectReview(historical);
    }
}
