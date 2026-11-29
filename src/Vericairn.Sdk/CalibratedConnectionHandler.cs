// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Sockets;
using Vericairn.Protocol;

namespace Vericairn.Sdk;

// Signs before HTTP dispatch, using a sample from the proven stream handed to the HTTP pool.
internal sealed class CalibratedConnectionHandler(
    Func<CancellationToken, ValueTask<Stream>> connect, PairedRuntimeClock clock, TimeSpan connectTimeout,
    TimeProvider timeProvider, Action<HttpRequestMessage, byte[], DateTimeOffset> sign) : HttpMessageHandler
{
    private readonly SemaphoreSlim dispatch = new(1);
    private readonly object poolLock = new();
    private Pool? pool = new(connect, connectTimeout);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        Pool selected;
        DateTimeOffset signedAt;
        await dispatch.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!clock.Current)
            {
                Stream proved = await CalibrateAsync(cancellationToken).ConfigureAwait(false);
                var ready = new Pool(connect, connectTimeout, proved);
                Pool? previous;
                lock (poolLock)
                {
                    previous = pool;
                    if (previous is not null) pool = ready;
                }

                // A fresh pool takes the proven stream for its first connection even after sleep, when an earlier
                // connection might still be idle. Retiring the old pool lets its active HTTP/1.1 responses finish.
                if (previous is null) ready.Dispose();
                else previous.Dispose();
            }

            signedAt = clock.Now;
            lock (poolLock)
            {
                ObjectDisposedException.ThrowIf(pool is null, this);
                selected = pool.Retain();
            }
        }
        finally
        {
            dispatch.Release();
        }

        using Pool retained = selected;
        cancellationToken.ThrowIfCancellationRequested();
        sign(request, body, signedAt);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await retained.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.InnerException is RuntimeConnectionException { ClockDiagnostic: true } diagnostic)
        {
            throw new ClientUnavailableException(false, diagnostic.Message, diagnostic);
        }
    }

    private async ValueTask<Stream> CalibrateAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource? limit = connectTimeout == Timeout.InfiniteTimeSpan ? null : new(connectTimeout, timeProvider);
        using CancellationTokenSource? proof = limit is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            return await connect(proof?.Token ?? cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (limit?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            throw new ClientTimeoutException(false, exception);
        }
        catch (RuntimeConnectionException exception) when (exception.State == ConnectionStates.Denied)
        {
            throw new ClientRefusedException(exception.Message, exception);
        }
        catch (RuntimeConnectionException diagnostic) when (diagnostic.ClockDiagnostic)
        {
            throw new ClientUnavailableException(false, diagnostic.Message, diagnostic);
        }
        catch (Exception exception) when (exception is RuntimeConnectionException or SocketException or IOException)
        {
            throw new ClientUnavailableException(false, exception);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Pool? retired;
            lock (poolLock)
            {
                retired = pool;
                pool = null;
            }
            retired?.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class Pool : IDisposable
    {
        private readonly HttpMessageInvoker invoker;
        private Stream? ready;
        private int references = 1;

        internal Pool(Func<CancellationToken, ValueTask<Stream>> connect, TimeSpan connectTimeout, Stream? ready = null)
        {
            this.ready = ready;
            invoker = new HttpMessageInvoker(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectTimeout = connectTimeout,
                ConnectCallback = (_, token) => Interlocked.Exchange(ref this.ready, null) is { } stream
                    ? ValueTask.FromResult(stream)
                    : connect(token),
            });
        }

        internal Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            invoker.SendAsync(request, cancellationToken);

        // A rotation can retire the pool while a request is starting or waiting for response headers.
        internal Pool Retain()
        {
            Interlocked.Increment(ref references);
            return this;
        }

        public void Dispose()
        {
            if (Interlocked.Decrement(ref references) != 0) return;
            invoker.Dispose();
            Interlocked.Exchange(ref ready, null)?.Dispose();
        }
    }
}
