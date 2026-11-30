// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public class RuntimePublicBindConfigurationTests
{
    private const string BindProblem = "The public bind port must match the published port.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfigureRefusesAnUnrelatedChangeBeforeSavingAnInvalidPublicBind(bool json)
    {
        using var estate = new TestEstate(3);
        string path = SaveMismatchedBind(estate, out _);
        byte[] before = File.ReadAllBytes(path);
        string[] arguments = ["--estate", estate.Root, "runtime", "configure", "--mcp", "on"];

        CliHarness.Outcome result = CliHarness.Run(json ? ["--json", .. arguments] : arguments);

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.NotEqual(0, result.Code);
        Assert.Contains(BindProblem, result.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StatusWarnsAboutAnInvalidPublicBindWhenNoDaemonIsServing(bool json)
    {
        using var estate = new TestEstate(3);
        SaveMismatchedBind(estate, out _);
        string[] arguments = ["--estate", estate.Root, "runtime", "status"];

        CliHarness.Outcome result = CliHarness.Ok(json ? ["--json", .. arguments] : arguments);

        Assert.StartsWith("warning: ", result.Err, StringComparison.Ordinal);
        Assert.Contains(BindProblem, result.Err, StringComparison.Ordinal);
        if (json)
        {
            Assert.Equal("embedded", result.Json.GetProperty("mode").GetString());
            Assert.Equal(JsonValueKind.Null, result.Json.GetProperty("publicEndpoint").ValueKind);
        }
        else
        {
            Assert.Contains("no daemon is serving", result.Out, StringComparison.Ordinal);
            Assert.DoesNotContain("public MCP is configured", result.Out, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ConfigureCanRepairThePersistedPublicBind()
    {
        TestPrerequisites.RequireTlsCertificates();
        using var estate = new TestEstate(3);
        string path = SaveMismatchedBind(estate, out McpPublicEndpoint endpoint);
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        File.WriteAllText(endpoint.CertificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(endpoint.KeyPath, key.ExportPkcs8PrivateKeyPem());
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(endpoint.KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        CliHarness.Outcome repaired = CliHarness.Ok("--estate", estate.Root, "runtime", "configure", "--public-bind", "127.0.0.1:8443");

        Assert.Contains("bound to 127.0.0.1:8443", repaired.Out, StringComparison.Ordinal);
        RuntimeSettings saved = RuntimeSettings.Load(Path.GetDirectoryName(path)!);
        Assert.Equal(endpoint with { Bind = "127.0.0.1:8443" }, saved.PublicEndpoint);
        Assert.False(saved.Mcp);
    }

    private static string SaveMismatchedBind(TestEstate estate, out McpPublicEndpoint endpoint)
    {
        // Initialize the CLI fixture's scratch home before selecting the settings path.
        CliHarness.Ok("--estate", estate.Root, "runtime", "status");
        string directory = Path.GetDirectoryName(DaemonHost.EndpointFilePath(estate.Root))!;
        endpoint = new McpPublicEndpoint("localhost:8443", Path.Combine(estate.Root, "public.pem"),
            Path.Combine(estate.Root, "key.pem"), "127.0.0.1:8444");
        new RuntimeSettings { PublicEndpoint = endpoint }.Save(directory);
        return Path.Combine(directory, RuntimeSettings.FileName);
    }
}
