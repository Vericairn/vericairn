// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>An adapter that can bind the runtime's durable handoff to the last safe point of an effect.</summary>
public interface IEffectHandoffProvider<out TAdapter>
{
    /// <summary>Resolves the endpoint that this adapter will observe and use for the effect.</summary>
    string ResolveEndpoint(string endpoint);

    /// <summary>Returns an adapter for one effect. It calls the handoff once after its own checks and before sending.</summary>
    /// <remarks>A handoff that throws fences the send. The original adapter remains available for observation.</remarks>
    TAdapter WithHandoff(Action handoff);
}
