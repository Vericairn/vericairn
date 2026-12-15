// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>Registry entry point for the Software Domain Pack's exact effect reviews.</summary>
public static class SoftwareEffectReviews
{
    /// <summary>Installs the Software Domain Pack's review providers unless the host already serves an action.</summary>
    public static void Register(ProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.RegisterIfAbsent(new PushEffectReview(registry));
        registry.RegisterIfAbsent(new OpeningEffectReview());
    }
}
