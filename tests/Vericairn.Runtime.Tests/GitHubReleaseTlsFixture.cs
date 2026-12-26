// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

internal sealed class GitHubReleaseTlsFixture : IDisposable
{
    private const string Repository = "example/widget";
    private const string Tag = "v1";
    private const string Name = "artifact.txt";
    private const string AssetPath = "/signed/asset";
    private const string MetadataRequest = $"GET /repos/{Repository}/releases/tags/{Tag} HTTP/1.1";
    private const string AssetRequest = $"GET /repos/{Repository}/releases/assets/1 HTTP/1.1";
    private static readonly byte[] Payload = "release evidence"u8.ToArray();

    private readonly string[] logins = ["fixture-" + Guid.NewGuid().ToString("N"), "fixture-" + Guid.NewGuid().ToString("N")];
    private readonly string query = "?signature=" + Guid.NewGuid().ToString("N");
    private readonly X509Certificate2 certificate;
    private readonly SslStreamCertificateContext serverCertificate;
    private readonly CancellationTokenSource deadline;
    private readonly ConcurrentQueue<Task> connections = new();
    private int loginReads;

    internal GitHubReleaseTlsFixture(CancellationToken cancellationToken)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=release-transport-fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        X509Certificate2 generated = request.CreateSelfSigned(now.AddMinutes(-5), now.AddMinutes(5));
        certificate = PrepareServerCertificate(generated, OperatingSystem.IsWindows(), ReloadServerCertificate);
        try
        {
            serverCertificate = SslStreamCertificateContext.Create(certificate, additionalCertificates: null, offline: true);
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
        deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
    }

    internal static X509Certificate2 PrepareServerCertificate(X509Certificate2 generated, bool windows,
        Func<X509Certificate2, X509KeyStorageFlags, X509Certificate2> reload)
    {
        if (!windows) return generated;

        // Schannel runs the handshake out of process and needs a key it can open.
        // The default import stores the fixture key for the lifetime of the certificate.
        using (generated)
            return reload(generated, X509KeyStorageFlags.DefaultKeySet);
    }

    private static X509Certificate2 ReloadServerCertificate(X509Certificate2 certificate, X509KeyStorageFlags flags)
    {
        byte[] pfx = certificate.Export(X509ContentType.Pkcs12);
        try { return X509CertificateLoader.LoadPkcs12(pfx, null, flags); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    internal ProcessResult ReadLogin(ProcessStartInfo _)
    {
        int index = Interlocked.Increment(ref loginReads) - 1;
        Assert.True(index < logins.Length, "The fixture was asked for more than two API logins.");
        return new(ProcessOutcome.Exited, true, 0, logins[index] + "\n", string.Empty);
    }

    internal bool TrustCertificate(object sender, X509Certificate? remote, X509Chain? chain, SslPolicyErrors errors) =>
        remote is not null && certificate.GetCertHash(HashAlgorithmName.SHA256).AsSpan().SequenceEqual(remote.GetCertHash(HashAlgorithmName.SHA256));

    internal ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var upstream = new Pipe();
        var downstream = new Pipe();
        var peer = new DuplexStream(upstream.Reader.AsStream(), downstream.Writer.AsStream());
        connections.Enqueue(ServeAsync(peer, context.DnsEndPoint.Host));
        return ValueTask.FromResult<Stream>(new DuplexStream(downstream.Reader.AsStream(), upstream.Writer.AsStream()));
    }

    internal async Task VerifyAsync(GitHubReleaseProvider provider)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GitHubReleaseProvider.AuthoritiesSetting] = GitHubReleaseProvider.DefaultAuthorities,
        };
        byte[]? actual;
        IReadOnlyList<ProviderRedirect> redirects;
        try
        {
            actual = provider.ReadAsset(Repository, Tag, Name, settings, out redirects);
        }
        finally
        {
            await Task.WhenAll(connections).WaitAsync(deadline.Token);
        }

        Assert.True(actual is not null && actual.AsSpan().SequenceEqual(Payload), "The redirected evidence did not match the fixture bytes.");
        Assert.Equal(2, loginReads);
        Assert.Equal(3, connections.Count);
        Assert.True(redirects.Count == 1 &&
            redirects[0] == new ProviderRedirect("https://" + GitHubReleaseProvider.ApiHost, "https://" + GitHubReleaseProvider.AssetHost, 302),
            "The provider must retain only the two redirect authorities and status.");
    }

    private async Task ServeAsync(Stream wire, string host)
    {
        await using var tls = new SslStream(wire);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = serverCertificate }, deadline.Token);
        using var reader = new StreamReader(tls, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        string? request = await reader.ReadLineAsync(deadline.Token);
        bool api = host == GitHubReleaseProvider.ApiHost;
        string? expectedLogin = request switch { MetadataRequest => logins[0], AssetRequest => logins[1], _ => null };
        int loginHeaders = 0;
        bool matchedLogin = false;
        while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } header)
        {
            const string prefix = "Authorization: ";
            if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            loginHeaders++;
            matchedLogin = expectedLogin is not null && header.AsSpan(prefix.Length).SequenceEqual("Bearer " + expectedLogin);
        }

        Assert.True(api ? loginHeaders == 1 && matchedLogin : loginHeaders == 0,
            "Each API request must carry its own fixture login, and a storage request must carry none.");
        if (!api)
        {
            Assert.True(host == GitHubReleaseProvider.AssetHost && request == $"GET {AssetPath}{query} HTTP/1.1",
                "The signed storage request did not preserve the fixture resource and query.");
            await ReplyAsync(tls, Payload);
            return;
        }

        switch (request)
        {
            case MetadataRequest:
                await ReplyAsync(tls, JsonSerializer.SerializeToUtf8Bytes(new
                {
                    tag_name = Tag,
                    assets = new[] { new { id = 1, size = Payload.Length, state = "uploaded", name = Name, digest = ContentHash.Sha256(Payload) } },
                }));
                break;
            case AssetRequest:
                byte[] redirect = Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nContent-Length: 0\r\nConnection: close\r\nLocation: https://{GitHubReleaseProvider.AssetHost}{AssetPath}{query}\r\n\r\n");
                await tls.WriteAsync(redirect, deadline.Token);
                break;
            default:
                Assert.Fail("The fixture received an unexpected API request.");
                break;
        }
    }

    private async ValueTask ReplyAsync(SslStream tls, byte[] body)
    {
        byte[] headers = Encoding.ASCII.GetBytes(FormattableString.Invariant($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
        await tls.WriteAsync(headers, deadline.Token);
        await tls.WriteAsync(body, deadline.Token);
    }

    public void Dispose()
    {
        deadline.Dispose();
        certificate.Dispose();
    }

    private sealed class DuplexStream(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => read.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            read.ReadAsync(buffer, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => write.Write(buffer);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            write.WriteAsync(buffer, cancellationToken);
        public override void Flush() => write.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => write.FlushAsync(cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                read.Dispose();
                write.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
