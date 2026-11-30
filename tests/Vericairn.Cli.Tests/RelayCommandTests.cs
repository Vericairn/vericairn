// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Signing;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public class RelayCommandTests
{
    [Fact]
    public void RelayUrlPersistsAndAnInvalidUrlDoesNotReplaceIt()
    {
        string root = CliHarness.TempDirectory("relay-estate");
        string home = CliHarness.TempDirectory("relay-home");
        string? previous = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, home);
            new Vericairn.Records.Updates.ReleaseUpdateStore().Configure(false);
            CliHarness.Ok("--estate", root, "estate", "init", "--name", "Relay Test", "--slug", "relay-test", "--purpose", "Relay settings.",
                "--operator-name", "Operator", "--organization", "Example", "--commit", new string('a', 40));
            Assert.Equal(JsonValueKind.Null, Configure().GetProperty("relay").ValueKind);
            Assert.Equal("https://relay.invalid/", Configure("--relay", "https://RELAY.invalid:443").GetProperty("relay").GetString());
            Assert.Contains("HTTPS origin", CliHarness.Run("--estate", root, "runtime", "configure", "--relay", "http://relay.invalid").Err, StringComparison.Ordinal);
            Assert.Equal("https://relay.invalid/", Configure().GetProperty("relay").GetString());
            Assert.Equal(JsonValueKind.Null, Configure("--relay", "off").GetProperty("relay").ValueKind);

            JsonElement Configure(params string[] args) =>
                CliHarness.Ok(["--estate", root, "--json", "runtime", "configure", .. args]).Json;
        }
        finally
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void GatewayConfigurationRequiresTheRelayAndKeepsAcmeOnLoopback()
    {
        string root = CliHarness.TempDirectory("mcp-gateway-estate");
        try
        {
            CliHarness.Ok("--estate", root, "estate", "init", "--name", "Gateway Test", "--slug", "gateway-test",
                "--purpose", "Gateway settings.", "--operator-name", "Operator", "--organization", "Example", "--commit", new string('a', 40));
            Assert.Contains("requires --relay", Run("--mcp-gateway", "gateway.invalid").Err, StringComparison.Ordinal);

            JsonElement configured = Run("--mcp", "on", "--relay", "https://relay.invalid", "--mcp-gateway", "Gateway.Invalid",
                "--mcp-gateway-acme", "8443").Json;
            Assert.Equal("gateway.invalid", configured.GetProperty("mcpGatewayDomain").GetString());
            Assert.Equal(8443, configured.GetProperty("mcpGatewayAcmePort").GetInt32());
            Assert.Contains("loopback port", Run("--mcp-gateway-acme", "192.0.2.1:8443").Err, StringComparison.Ordinal);
            Assert.Contains("does not use --public-bind", Run("--public-bind", "127.0.0.1:443").Err, StringComparison.Ordinal);
            Assert.Contains("requires --relay", Run("--relay", "off").Err, StringComparison.Ordinal);
            Assert.Equal(8443, Run().Json.GetProperty("mcpGatewayAcmePort").GetInt32());
            Assert.Contains("127.0.0.1:8443", CliHarness.Ok("--estate", root, "runtime", "configure").Out, StringComparison.Ordinal);

            JsonElement disabled = Run("--mcp-gateway", "off").Json;
            Assert.Equal(JsonValueKind.Null, disabled.GetProperty("mcpGatewayDomain").ValueKind);
            Assert.Equal(JsonValueKind.Null, disabled.GetProperty("mcpGatewayAcmePort").ValueKind);
            Assert.Equal("https://relay.invalid/", disabled.GetProperty("relay").GetString());

            CliHarness.Outcome Run(params string[] args) =>
                CliHarness.Run(["--estate", root, "--json", "runtime", "configure", .. args]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
