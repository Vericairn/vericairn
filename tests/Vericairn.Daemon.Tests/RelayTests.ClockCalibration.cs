// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipelines;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task ClockCalibrationReusesTheProvenStreamAndRefreshLeavesAnActiveResponseOpen()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        TimeSpan skew = TimeSpan.FromMinutes(5);
        DateTimeOffset firstProofTime = time.GetUtcNow() + skew;
        var clock = new PairedRuntimeClock(time);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestStop);
        stopping.CancelAfter(TestTiming.HangTimeout);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var servers = new List<Task>();
        var signedTimes = new ConcurrentQueue<string>();
        int dials = 0;
        try
        {
            using var client = new HttpClient(new CalibratedConnectionHandler(Connect, clock, TimeSpan.FromSeconds(5), time,
                (request, _, signedAt) => request.Headers.Add("X-Test-Clock", Format(signedAt))))
            {
                BaseAddress = new Uri("http://runtime.invalid/"),
            };

            Assert.Equal("ready", await client.GetStringAsync("first", stopping.Token));
            Assert.Equal("ready", await client.GetStringAsync("second", stopping.Token));
            Assert.Equal(1, Volatile.Read(ref dials));

            time.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal("ready", await client.GetStringAsync("after-sleep", stopping.Token));
            Assert.Equal(2, Volatile.Read(ref dials));

            using HttpResponseMessage active = await client.GetAsync("delayed", HttpCompletionOption.ResponseHeadersRead, stopping.Token);
            active.EnsureSuccessStatusCode();
            Assert.Equal(2, Volatile.Read(ref dials));

            time.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal("ready", await client.GetStringAsync("after-another-sleep", stopping.Token));
            Assert.Equal(3, Volatile.Read(ref dials));

            releaseBody.SetResult();
            Assert.Equal("ready", await active.Content.ReadAsStringAsync(stopping.Token));
            Assert.Equal([Format(firstProofTime), Format(firstProofTime), Format(firstProofTime.AddMinutes(1)),
                Format(firstProofTime.AddMinutes(1)), Format(firstProofTime.AddMinutes(2))], signedTimes.ToArray());
        }
        finally
        {
            await stopping.CancelAsync();
            Task[] pending;
            lock (servers)
                pending = [.. servers];
            await Task.WhenAll(pending);
        }

        ValueTask<Stream> Connect(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (servers)
            {
                stopping.Token.ThrowIfCancellationRequested();
                var incoming = new Pipe();
                var outgoing = new Pipe();
                var client = new Wire(incoming.Reader.AsStream(), outgoing.Writer.AsStream());
                var peer = new Wire(outgoing.Reader.AsStream(), incoming.Writer.AsStream());
                servers.Add(RespondAsync(peer));
                Interlocked.Increment(ref dials);
                clock.Observe(time.GetUtcNow() + skew);
                return ValueTask.FromResult<Stream>(client);
            }
        }

        async Task RespondAsync(Stream peer)
        {
            using (peer)
            using (var requests = new StreamReader(peer, leaveOpen: true))
            {
                try
                {
                    while (await requests.ReadLineAsync(stopping.Token) is { } request)
                    {
                        while (await requests.ReadLineAsync(stopping.Token) is { Length: > 0 } header)
                        {
                            const string prefix = "X-Test-Clock: ";
                            if (header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                signedTimes.Enqueue(header[prefix.Length..]);
                        }
                        await peer.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\n"u8.ToArray(), stopping.Token);
                        if (request.StartsWith("GET /delayed ", StringComparison.Ordinal))
                            await releaseBody.Task.WaitAsync(stopping.Token);
                        await peer.WriteAsync("ready"u8.ToArray(), stopping.Token);
                    }
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                }
            }
        }

        static string Format(DateTimeOffset value) => value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
    }
}
