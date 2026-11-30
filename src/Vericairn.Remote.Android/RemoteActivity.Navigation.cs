// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote.Android;

public sealed partial class RemoteActivity
{
    /// <inheritdoc />
    protected override void OnStart()
    {
        base.OnStart();
        RemoteApp.ResumeConnection();
    }
}
