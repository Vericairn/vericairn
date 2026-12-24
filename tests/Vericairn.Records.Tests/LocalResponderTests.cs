// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;

namespace Vericairn.Records.Tests;

/// <summary>The stand-in server that launch tests use keeps serving, whatever a client before did.</summary>
public class LocalResponderTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task APipeServesTheNextClientAfterOthersLeftBeforeItWaited(int early)
    {
        TestPrerequisites.RequireLocalIpc();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string name = "vc-responder-" + Guid.NewGuid().ToString("N")[..12];
        var left = new ConcurrentQueue<bool>();
        // Between the creation of a pipe and the wait for its client, a client connects and closes. On Windows that wait then fails.
        using LocalResponder responder = LocalResponder.OnPipe(name, _ => "{}"u8.ToArray(), beforeWait: () =>
        {
            if (left.Count >= early) return;
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut);
            client.Connect(TestTiming.HangTimeoutMilliseconds);
            left.Enqueue(client.IsConnected);
        });

        string answer = await AskAsync(name, "/after", cancellationToken);

        Assert.StartsWith("HTTP/1.1 200 OK", answer, StringComparison.Ordinal);
        // Each early client is noted before the wait that counts it, so a settled count holds them all.
        Assert.True(await responder.SettledAsync(early + 1, TestTiming.HangTimeout, cancellationToken), "The clients that left early were not counted.");
        Assert.Equal(Enumerable.Repeat(true, early), left);
        Assert.Equal(early + 1, responder.Connections);
        Assert.Equal(["/after"], responder.Requests);
    }

    private static async Task<string> AskAsync(string name, string path, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TestTiming.HangTimeout);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(limit.Token);
        await client.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: local\r\n\r\n"), limit.Token);
        await client.FlushAsync(limit.Token);
        byte[] buffer = new byte[4096];
        int length = await client.ReadAsync(buffer, limit.Token);
        return Encoding.ASCII.GetString(buffer, 0, length);
    }
}
