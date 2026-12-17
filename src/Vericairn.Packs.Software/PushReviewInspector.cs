// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Providers;

namespace Vericairn.Packs.Software;

/// <summary>Reads the exact range, receiving repository identity and outgoing payload without preparing transport,
/// transferring objects or updating refs. Returns null when the exact material is unavailable.</summary>
/// <remarks>The pack records unavailable material on failure. Adapter diagnostics and process output stay local.</remarks>
public delegate (PushPlan Plan, string? ReceiverIdentity, string Text)? PushReviewInspector(string directory, string destination,
    string branch, string target, string head, IReadOnlyList<string> recorded, string? worktree);

/// <summary>Read-only selection of the exact registered checkout used to resume held material preparation.</summary>
/// <remarks>When <c>selected</c> names the registered clone itself, apply preparation's own check for the clone: the recorded branch and
/// the checked-out head both name the exact head. Return null when the exact checkout is unavailable.</remarks>
public delegate string? PushReviewCheckout(string directory, string branch, string head, string? selected);
