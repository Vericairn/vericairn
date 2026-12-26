// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Signing;

namespace Vericairn.Cli.Tests;

/// <summary>
/// ID-16 (0.9.4): a release build starts the daemon it launches with the .NET diagnostics channel off, the only configuration .NET reads
/// that switch from. GitHub release requests also require startup file tracing to be off.
/// </summary>
public sealed class DaemonStartTests
{
    [Fact]
    public void TheDetachedDaemonStartsWithoutDiagnosticsOrStartupTracing()
    {
        string root = Path.Combine(Path.GetTempPath(), "estate");
        string[] launcher = ["/opt/vericairn/vericairn"];

        ProcessStartInfo daemon = DaemonLifecycle.DaemonStart(launcher, root);

        Assert.Equal("0", daemon.Environment[PresenceSessionBuild.DiagnosticsVariable]);
        Assert.Equal("0", daemon.Environment["DOTNET_EnableEventPipe"]);
        Assert.Equal(["--estate", Path.GetFullPath(root), "runtime", "serve", "--detached"], daemon.ArgumentList);
        Assert.True(daemon.RedirectStandardInput && daemon.RedirectStandardOutput && daemon.RedirectStandardError);
    }
}
