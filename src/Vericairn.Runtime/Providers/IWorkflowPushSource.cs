// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

internal interface IWorkflowPushSource
{
    /// <summary>Checks the plan's committed head when its range changes workflow policy inputs. Returns a safe refusal or null on success.</summary>
    string? CheckWorkflowPolicy(string directory, PushPlan plan, string allowList);
}
