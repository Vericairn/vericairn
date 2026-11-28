// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public partial class RelayTests
{
    [Fact]
    public async Task ARefusalWithoutProofIsUnavailableAndGivesUpgradeGuidance()
    {
        RuntimeConnectionException failure = await CheckUnprovenResponseAsync("401 Unauthorized");

        Assert.Contains("refused this device without proving its identity", failure.Message, StringComparison.Ordinal);
        Assert.Contains("The device may be revoked", failure.Message, StringComparison.Ordinal);
        Assert.Contains("older than 0.9.5 and should be upgraded", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProofRateLimitIsUnavailableAndSaysToWaitAndRetry()
    {
        RuntimeConnectionException failure = await CheckUnprovenResponseAsync("429 Too Many Requests");

        Assert.Contains("rate limit", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Wait a few seconds and retry", failure.Message, StringComparison.Ordinal);
    }

    private static async Task<RuntimeConnectionException> CheckUnprovenResponseAsync(string status)
    {
        using var home = new Scratch(Directory.CreateTempSubdirectory("vericairn-bare-refusal-"));
        var keys = new FileKeyStore(home.Path);
        string device = Ulid.NewUlid().Value;
        byte[] key = keys.Create(device);
        using ECDsa runtime = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var connection = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", Ulid.NewUlid().Value, null,
            Base64Url.EncodeToString(runtime.ExportSubjectPublicKeyInfo()), device, Base64Url.EncodeToString(key), Ulid.NewUlid().Value, null,
            ["local-network"], "");
        const string unverified = "The response claims this device is revoked.";
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new Problem("denied", unverified, []), ProtocolJson.Options);
        using var incoming = new MemoryStream();
        incoming.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\n\r\n"));
        incoming.Write(body);
        incoming.Position = 0;
        using var sdk = new Wire(incoming, new MemoryStream());
        string certificate = RuntimeIdentityScheme.CertificateFingerprint("Server certificate"u8);
        string client = RuntimeIdentityScheme.CertificateFingerprint("Client certificate"u8);

        RuntimeConnectionException failure = await Assert.ThrowsAsync<RuntimeConnectionException>(() =>
            LocalNetworkTransport.ProveAsync(sdk, connection, new DeviceRequestSigner(keys, device), certificate, client, TestStop));

        Assert.Equal(ConnectionStates.Unavailable, failure.State);
        Assert.DoesNotContain(unverified, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("pairs again", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pair again", failure.Message, StringComparison.OrdinalIgnoreCase);
        return failure;
    }
}
