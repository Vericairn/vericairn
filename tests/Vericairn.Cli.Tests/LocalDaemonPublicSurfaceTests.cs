// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class LocalDaemonPublicSurfaceTests
{
    // Public metadata from a Release build of the Protocol and SDK sources at 633cefd5.
    // An approved package API change can refresh the relevant baseline.
    [Theory]
    [InlineData("Vericairn.Protocol", "755fb7dee8e6b7c3a4e40e12bf46dae513a0dee00cd76dbf04edd730849dd616")]
    [InlineData("Vericairn.Sdk", "5da092d947ca289cc87ef9b48ad026f47fbc026bf476b42e8976583cea91c2ac")]
    public void PackablePublicMembersMatchMain(string package, string baseline)
    {
        Assembly assembly = package == "Vericairn.Protocol" ? typeof(DaemonEndpoint).Assembly : typeof(VericairnClient).Assembly;
        const BindingFlags members = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        IEnumerable<string> lines = assembly.GetExportedTypes().SelectMany(type =>
            new[] { $"type {type.FullName}" }.Concat(type.GetMembers(members).Select(member => $"{type.FullName} {member.MemberType} {member}")));
        string surface = string.Join('\n', lines.Order(StringComparer.Ordinal));

        Assert.Equal(baseline, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(surface))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DaemonJsonMatchesMain(bool installedService)
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate();
        string path = WritePublicationWithLaunchField(estate.Root);
        DaemonEndpoint endpoint = Assert.IsType<DaemonEndpoint>(DaemonDiscovery.Discover(estate.Root));
        using var client = new VericairnClient(endpoint);
        string? invocation = installedService ? Guid.NewGuid().ToString("N") : null;

        DaemonHost.WriteEndpoint(path, client.Endpoint, new DaemonOptions { ServiceInvocation = invocation });

        using JsonDocument publication = JsonDocument.Parse(File.ReadAllBytes(path));
        AssertEndpoint(publication.RootElement, installedService);
        Assert.Equal("fixture-address", publication.RootElement.GetProperty("address").GetString());
        if (installedService)
            Assert.Equal(invocation, publication.RootElement.GetProperty("serviceInvocation").GetString());
    }

    [Fact]
    public void OrdinaryRuntimeStatusJsonMatchesMain()
    {
        CliHarness.EnsureHome();
        using var estate = new TestEstate();
        WritePublicationWithLaunchField(estate.Root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var lifecycle = new DaemonLifecycle(new CommandContext(output, error), endpoint => new HealthResponse(
            ApiVersion.Current, "0.9.7", estate.Estate.Id, estate.Root, "local-only", estate.RecordFormat, endpoint.StartedAt, endpoint.ProcessId));

        Assert.True(lifecycle.RuntimeStatus(estate.Root, json: true) == CommandContext.Clean, error.ToString());

        using JsonDocument status = JsonDocument.Parse(output.ToString());
        AssertProperties(status.RootElement, ["mode", "daemon", "vericairnHome", "localNetwork", "mcp", "publicEndpoint",
            "servingRelease", "pin", "pinnedRelease", "mismatch"]);
        Assert.Equal("daemon", status.RootElement.GetProperty("mode").GetString());
        AssertEndpoint(status.RootElement.GetProperty("daemon"));
    }

    private static string WritePublicationWithLaunchField(string root)
    {
        string path = DaemonHost.EndpointFilePath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var endpoint = new DaemonEndpoint(OperatingSystem.IsWindows() ? "pipe" : "unix", "fixture-address", 12345,
            "2026-12-05T18:00:00Z", root, ApiVersion.Current, new("127.0.0.1", 1234, "fixture-certificate"),
            new("192.0.2.1", 4321, "fixture-identity"))
        {
            VericairnHome = VericairnHome.Path(),
            Mcp = "/mcp",
            McpGateway = "fixture.example",
            PublicMcp = new("https://fixture.example/mcp", "2027-01-01T00:00:00Z"),
            PublicMcpFailure = new("fixture-reason", "fixture-remedy"),
        };
        var publication = JsonSerializer.SerializeToNode(endpoint, ProtocolJson.Options)!.AsObject();
        // Discovery must ignore the launch field from the earlier implementation.
        publication["instanceId"] = Guid.NewGuid();
        File.WriteAllText(path, publication.ToJsonString(ProtocolJson.Options));
        return path;
    }

    private static void AssertEndpoint(JsonElement endpoint, bool installedService = false)
    {
        string[] names = ["kind", "address", "processId", "startedAt", "root", "api", "loopback", "localNetwork",
            "vericairnHome", "mcp", "mcpGateway", "publicMcp", "publicMcpFailure"];
        AssertProperties(endpoint, installedService ? [.. names, "serviceInvocation"] : names);
        AssertProperties(endpoint.GetProperty("loopback"), ["host", "port", "certificate"]);
        AssertProperties(endpoint.GetProperty("localNetwork"), ["host", "port", "identity"]);
        AssertProperties(endpoint.GetProperty("publicMcp"), ["url", "certificateExpiresAt"]);
        AssertProperties(endpoint.GetProperty("publicMcpFailure"), ["reason", "remedy"]);
    }

    private static void AssertProperties(JsonElement json, string[] expected) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal), json.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
}
