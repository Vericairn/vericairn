// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Vericairn.Records.Tests;

/// <summary>
/// A plain HTTP responder that a test serves from its own process at a Unix socket path or a named pipe, standing in for whatever
/// process answers a local address. Each response says it closes its connection, so a client's next request opens a new stream; this
/// end closes once the client has closed its own. It counts the connections it accepts and records each request path it reads; a
/// client that sends nothing leaves no request.
/// </summary>
public sealed class LocalResponder : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Func<string, byte[]?> respond;
    private readonly Socket? listener;
    private readonly ConcurrentBag<Task> answering = [];
    private readonly Task serving;
    private int connections;

    // What a wait for a client throws on Windows when that client has connected and closed already: ERROR_NO_DATA, the pipe is being closed.
    private const int ClientLeftFirst = unchecked((int)0x800700E8);

    private LocalResponder(Func<string, byte[]?> respond, Socket? listener, NamedPipeServerStream? pipe, string? pipeName, Action? beforeWait = null)
    {
        this.respond = respond;
        this.listener = listener;
        serving = listener is not null ? ServeSocketAsync(listener) : ServePipeAsync(pipe!, pipeName!, beforeWait);
    }

    /// <summary>The request paths read, in order, without their query.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>The connections accepted, including those that sent nothing.</summary>
    public int Connections => Volatile.Read(ref connections);

    /// <summary>
    /// Waits until at least the given number of connections were accepted and each has been read to its end, so that
    /// <see cref="Requests"/> holds everything they sent.
    /// </summary>
    public async Task<bool> SettledAsync(int accepted, TimeSpan timeout, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (Connections < accepted || answering.Any(task => !task.IsCompleted))
        {
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(10, cancellationToken);
        }
        return true;
    }

    /// <summary>
    /// Listens at a Unix socket path. The path is bound through a wrapper, so disposing the listener never removes whatever entry
    /// holds that name by then; the test removes its own entries.
    /// </summary>
    public static LocalResponder AtSocket(string path, Func<string, byte[]?> respond)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new KeptEndPoint(new UnixDomainSocketEndPoint(path)));
            socket.Listen(16);
            return new LocalResponder(respond, socket, null, null);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Listens on a named pipe, created before this returns so a client finds the name at once. A test can act between the creation of
    /// each pipe and the wait for its client, the moment in which a client can come and leave unseen.
    /// </summary>
    public static LocalResponder OnPipe(string name, Func<string, byte[]?> respond, Action? beforeWait = null) =>
        new(respond, null, CreatePipe(name), name, beforeWait);

    private static NamedPipeServerStream CreatePipe(string name) =>
        new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    private async Task ServeSocketAsync(Socket socket)
    {
        while (!stop.IsCancellationRequested)
        {
            Socket accepted;
            try { accepted = await socket.AcceptAsync(stop.Token); }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            // Count a connection only once its answer is tracked, so a settled count covers every answer.
            answering.Add(AnswerAsync(new NetworkStream(accepted, ownsSocket: true)));
            Interlocked.Increment(ref connections);
        }
    }

    private async Task ServePipeAsync(NamedPipeServerStream first, string name, Action? beforeWait)
    {
        NamedPipeServerStream? pipe = first;
        while (pipe is not null)
        {
            beforeWait?.Invoke();
            bool connected = true;
            try { await pipe.WaitForConnectionAsync(stop.Token); }
            catch (IOException exception) when (exception.HResult == ClientLeftFirst && !stop.IsCancellationRequested)
            {
                // The client connected and closed before this wait began. It was a connection that sent nothing, and the next client is served.
                await pipe.DisposeAsync();
                connected = false;
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or IOException)
            {
                await pipe.DisposeAsync();
                return;
            }
            if (connected) answering.Add(AnswerAsync(pipe));
            Interlocked.Increment(ref connections);
            try { pipe = stop.IsCancellationRequested ? null : CreatePipe(name); }
            catch (IOException) { pipe = null; }
        }
    }

    private async Task AnswerAsync(Stream stream)
    {
        await using (stream)
        {
            try
            {
                byte[] buffer = new byte[16 * 1024];
                int length = 0;
                while (HeadEnd(buffer, length) < 0)
                {
                    if (length == buffer.Length) return;
                    int read = await stream.ReadAsync(buffer.AsMemory(length), stop.Token);
                    if (read == 0) return;
                    length += read;
                }

                string line = Encoding.ASCII.GetString(buffer, 0, Array.IndexOf(buffer, (byte)'\r'));
                string[] parts = line.Split(' ');
                string path = parts.Length > 1 ? parts[1].Split('?')[0] : string.Empty;
                Requests.Enqueue(path);
                byte[]? body = respond(path);
                string status = body is null ? "404 Not Found" : "200 OK";
                body ??= [];
                byte[] head = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, stop.Token);
                await stream.WriteAsync(body, stop.Token);
                await stream.FlushAsync(stop.Token);

                // Close only once the client has closed its end, as a server that keeps its connections does: the client reads the
                // whole answer while this end is still connected.
                using var linger = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                linger.CancelAfter(TimeSpan.FromSeconds(10));
                byte[] rest = new byte[256];
                while (await stream.ReadAsync(rest, linger.Token) > 0)
                {
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }
    }

    private static int HeadEnd(byte[] buffer, int length) =>
        buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);

    public void Dispose()
    {
        stop.Cancel();
        listener?.Dispose();
        try { Task.WaitAll([serving, .. answering], TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { }
        stop.Dispose();
    }

    // Socket.Dispose removes the bound path of a UnixDomainSocketEndPoint by name; binding through a wrapper keeps the entry.
    private sealed class KeptEndPoint(UnixDomainSocketEndPoint endpoint) : EndPoint
    {
        public override AddressFamily AddressFamily => endpoint.AddressFamily;
        public override SocketAddress Serialize() => endpoint.Serialize();
        public override EndPoint Create(SocketAddress socketAddress) => endpoint.Create(socketAddress);
        public override string ToString() => endpoint.ToString();
    }
}
