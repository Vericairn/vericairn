// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class LocalDaemonPublicSurfaceTests
{
    // The local launch adds no public surface to a packable package. These rows name each launch type and member it adds to one,
    // and each must stay invisible outside its assembly. They name nothing else, so an approved API change elsewhere in a package
    // leaves them as they are. The launch adds nothing to the Protocol package.
    [Theory]
    [InlineData("Vericairn.Records", "Vericairn.Records.Processes.DaemonLaunchProcess")]
    [InlineData("Vericairn.Records", "Vericairn.Records.Processes.DaemonLaunchReceipt")]
    [InlineData("Vericairn.Records", "Vericairn.Records.Processes.LocalPeerException")]
    public void LaunchTypesAreNotPublic(string package, string type)
    {
        Type? launch = Package(package).GetType(type);

        Assert.NotNull(launch);
        Assert.False(launch.IsVisible, $"{type} is visible outside {package}.");
    }

    [Theory]
    [InlineData("Vericairn.Sdk", "Vericairn.Sdk.VericairnClient", "ForLaunch")]
    [InlineData("Vericairn.Sdk", "Vericairn.Sdk.VericairnClient", "WithSigner")]
    [InlineData("Vericairn.Sdk", "Vericairn.Sdk.VericairnClient", "launch")]
    [InlineData("Vericairn.Sdk", "Vericairn.Sdk.VericairnClient", ".ctor")]
    [InlineData("Vericairn.Daemon", "Vericairn.Daemon.DaemonOptions", "Launch")]
    [InlineData("Vericairn.Daemon", "Vericairn.Daemon.DaemonHost", "BindLaunchSocket")]
    [InlineData("Vericairn.Daemon", "Vericairn.Daemon.DaemonHost", "KeptSocketEndPoint")]
    public void LaunchMembersAreNotPublic(string package, string type, string member)
    {
        Type? owner = Package(package).GetType(type);
        Assert.NotNull(owner);
        const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.DeclaredOnly;
        // The client's other constructors were public before the launch; the launch adds the one that takes a launched process.
        MemberInfo[] added = [.. owner.GetMember(member, declared).Where(found => found is not ConstructorInfo constructor
            || constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(DaemonLaunchProcess)))];

        Assert.True(added.Length > 0, $"{type} declares no launch member named {member}.");
        Assert.All(added, found => Assert.False(VisibleOutside(found), $"{type} {found} is visible outside {package}."));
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

    private static Assembly Package(string package) => package switch
    {
        "Vericairn.Records" => typeof(DaemonLaunchReceipt).Assembly,
        "Vericairn.Sdk" => typeof(VericairnClient).Assembly,
        "Vericairn.Daemon" => typeof(DaemonOptions).Assembly,
        _ => throw new ArgumentOutOfRangeException(nameof(package), package, "The launch adds nothing to this package."),
    };

    // Another assembly sees a public, protected or protected internal member or nested type; a property through either accessor.
    private static bool VisibleOutside(MemberInfo member) => member switch
    {
        Type nested => nested.IsNestedPublic || nested.IsNestedFamily || nested.IsNestedFamORAssem,
        MethodBase method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly,
        FieldInfo field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly,
        PropertyInfo property => property.GetAccessors(nonPublic: true).Any(VisibleOutside),
        _ => true,
    };
}
