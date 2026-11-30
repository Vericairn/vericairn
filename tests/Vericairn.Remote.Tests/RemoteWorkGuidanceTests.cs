// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Remote.Tests;

public sealed class RemoteWorkGuidanceTests
{
    [Fact]
    public void WorkGuidanceStatesTheCurrentLimitOnClarifications()
    {
        Assert.Contains("Sending clarifications to running attempts is unavailable in Remote.", RemoteViewModel.WorkLater, StringComparison.Ordinal);
        Assert.DoesNotContain("0.9.1", RemoteViewModel.WorkLater, StringComparison.Ordinal);
    }
}
