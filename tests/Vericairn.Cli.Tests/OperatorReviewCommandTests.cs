// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorReviewCommandTests
{
    [Fact]
    public void TheSignedLocalCommandExportsTheCompleteCanonicalRendering()
    {
        const int limit = 512 * 1024;
        using var stop = new StoppedChangeFixture(extraPayloadBytes: limit);
        using var signer = stop.DesktopSigner();
        string[] command = ["--estate", stop.Service.Root, "operator", "act", "--review-request", stop.Request.Id, "--device", signer.Device, "--by", stop.Resume.By];

        using IDisposable local = stop.Service.ForLocalSocketRequest();
        CliHarness.Outcome unsigned = CliHarness.RunWithApi(stop.Service, null, command);
        Assert.Equal(1, unsigned.Code);
        Assert.Empty(unsigned.Out);

        using IDisposable signed = stop.Service.ForDeviceRequest(signer.Device, signer.PublicKey);
        CliHarness.Outcome listed = CliHarness.RunWithApi(stop.Service, null,
            "--estate", stop.Service.Root, "operator", "act", "--ready", "--by", stop.Resume.By);
        Assert.True(listed.Code == 0, listed.Err);
        Assert.Contains($"vericairn operator act --review-request {stop.Request.Id} --device <device-id> --by {stop.Resume.By}",
            listed.Out, StringComparison.Ordinal);
        CliHarness.Outcome canonical = CliHarness.RunWithApi(stop.Service, null, command);
        Assert.True(canonical.Code == 0, canonical.Err);
        byte[] bytes = Encoding.UTF8.GetBytes(canonical.Out);
        Assert.True(bytes.Length > limit);
        string hash = ContentHash.Sha256(bytes);
        Assert.Contains(hash, canonical.Err, StringComparison.Ordinal);

        CliHarness.Outcome envelope = CliHarness.RunWithApi(stop.Service, null, [.. command, "--json"]);
        Assert.True(envelope.Code == 0, envelope.Err);
        JsonElement json = envelope.Json;
        Assert.Equal(stop.Request.ComputedHash, json.GetProperty("request").GetProperty("hash").GetString());
        Assert.Equal(stop.Operation.ComputedHash, json.GetProperty("effect").GetProperty("hash").GetString());
        Assert.Equal(hash, json.GetProperty("hash").GetString());
        Assert.Empty(stop.Service.Records("operator-request-close"));
        Assert.Equal(0, stop.Pushes);
    }
}
