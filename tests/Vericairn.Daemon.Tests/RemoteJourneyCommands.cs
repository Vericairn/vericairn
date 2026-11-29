// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.CompilerServices;
using Vericairn.Presentation;

namespace Vericairn.Daemon.Tests;

internal static class RemoteJourneyCommands
{
    internal static async Task ExecuteWithinJourneyAsync(this AsyncCommand command,
        [CallerArgumentExpression(nameof(command))] string commandName = "")
    {
        Assert.True(await TestTiming.CompletesAsync(command.ExecuteAsync(), TestContext.Current.CancellationToken),
            $"Timed out waiting for {commandName} to complete in the Remote journey.");
    }
}
