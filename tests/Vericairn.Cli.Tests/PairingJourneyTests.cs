// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

/// <summary>
/// ID-02's exit question through the command line: a second device pairs over the local network with mutual authentication, acts
/// within its admitted scope, keeps working across a certificate rotation, and is refused at once when revoked. The local-network
/// profile listens on 127.0.0.1 only.
/// </summary>
[Collection("cli")]
public class PairingJourneyTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private static readonly string[] PairingBatchTypes = ["device", "admission", "device", "admission"];

    [Fact]
    public void ConnectionsHelpDescribesTheSixteenCharacterPairingCode()
    {
        string help = System.Text.RegularExpressions.Regex.Replace(CliHarness.Ok("connections", "add", "--help").Out, @"\s+", " ");
        Assert.Contains("four groups of four characters (16 in all)", help, StringComparison.Ordinal);
        Assert.DoesNotContain("five groups", help, StringComparison.Ordinal);
    }

    [Fact]
    public void ConnectionListJsonReportsPathWithoutTheRelayTicket()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string device = Ulid.NewUlid().Value;
        string spki = Base64Url.EncodeToString(key.ExportSubjectPublicKeyInfo());
        RelayTicket ticket = RelayProtocol.Issue(key, RelayProtocol.RandomId(), device, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 1);
        var observed = new ConnectionObservation(ConnectionStates.Unavailable, "now", "Runtime unavailable.") { Path = ConnectionPaths.Relayed };
        var connection = new RuntimeConnection(device, "runtime.invalid:7443", "estate", null, spki, device, spki, "principal", null,
            ["local-network", "relay"], "now", Observed: observed) { Relay = new RelayRoute("https://relay.invalid", ticket) };

        JsonElement value = JsonSerializer.SerializeToElement(ConnectionOperations.ConnectionJson(new(connection, observed.State, observed.Message)), ProtocolJson.Options);
        Assert.Equal(ConnectionPaths.Relayed, value.GetProperty("path").GetString());
        Assert.Equal(ConnectionStates.Unavailable, value.GetProperty("state").GetString());
        Assert.DoesNotContain(ticket.Signature, value.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedPairingBatchReportsEveryFinding(bool json)
    {
        using var fixture = new OperatorCloseFixture();
        string operatorId = fixture.Estate.OperatorId;
        string[] profiles = ["local-network"];
        var (authority, issuerProblem) = fixture.Api.PairingIssuer(operatorId, operatorId, profiles);
        Assert.Null(issuerProblem);
        Assert.NotNull(authority);

        PairingPlan plan = fixture.Api.PairingPlan(operatorId, presence: true);
        using ECDsa requestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa presenceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        PairingDevice request = new("Test phone", "ios", "file-owner-only", RecordSigning.EncodePublicKey(requestKey.ExportSubjectPublicKeyInfo()), "none");
        PairingDevice presence = new("Test phone presence", "ios", DeviceKeyStores.IosSecureEnclaveKind, RecordSigning.EncodePublicKey(presenceKey.ExportSubjectPublicKeyInfo()), "declared");
        int before = fixture.Estate.Load().Records.Count;
        string[] proposed = [];
        fixture.Api.BeforeValidatingRecords = records => proposed = [.. records.Select(record => record.Envelope.Type)];

        // Both admissions include this synthetic machine path and fail the same check at distinct locations.
        string localPath = string.Join('/', "", "Users", "example", "pairing");
        var (written, _, _, _) = fixture.Api.PairDevice(plan, profiles, request, Sign(plan.Record, request, requestKey), authority,
            $"See {localPath}/notes.", presence, Sign(plan.PresenceRecord!, presence, presenceKey));
        Assert.False(written.Ok);
        Assert.Equal(PairingBatchTypes, proposed);
        Assert.Equal(before, fixture.Estate.Load().Records.Count);
        Problem problem = Assert.IsType<Problem>(written.Problem);
        Assert.Equal("rejected", problem.Code);
        Assert.Equal(2, problem.Findings.Count);
        Assert.Equal(2, problem.Findings.Select(finding => finding.Location).Distinct(StringComparer.Ordinal).Count());
        Assert.All(problem.Findings, finding => Assert.Equal("portability.absolute-path", finding.Code));

        // The confirmation route sends this problem as the response body.
        byte[] answer = JsonSerializer.SerializeToUtf8Bytes(problem, ProtocolJson.Options);
        PairingException legacy = Assert.IsType<PairingException>(RuntimePairing.ReadRefusal(422, answer, "runtime.invalid:7443", legacy: true, mayHaveEffect: true));
        Assert.Equal(problem.Findings, legacy.Problem?.Findings);
        ClientRefusedException refused = Assert.IsType<ClientRefusedException>(RuntimePairing.ReadRefusal(422, answer, "runtime.invalid:7443", legacy: false, mayHaveEffect: true));
        Problem parsed = Assert.IsType<Problem>(refused.Problem);
        Assert.Equal(problem.Findings, parsed.Findings);

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var command = new ConnectionOperations(new CommandContext(output, error));
        Assert.Equal(CommandContext.Failed, command.ReportPairingRefusal(parsed, json));
        if (json)
        {
            using JsonDocument result = JsonDocument.Parse(output.ToString());
            Assert.False(result.RootElement.GetProperty("ok").GetBoolean());
            Problem body = Assert.IsType<Problem>(result.RootElement.GetProperty("problem").Deserialize<Problem>(ProtocolJson.Options));
            Assert.Equal(problem.Code, body.Code);
            Assert.Equal(problem.Message, body.Message);
            Assert.Equal(problem.Findings, body.Findings);
        }
        else
        {
            Assert.Contains(problem.Message, CliHarness.Unfold(error.ToString()), StringComparison.Ordinal);
            Assert.All(problem.Findings, finding => Assert.Contains(
                $"ERROR {finding.Code} {finding.Location}: {finding.Message}", output.ToString(), StringComparison.Ordinal));
        }

        string Sign(string record, PairingDevice device, ECDsa key)
        {
            var body = DeviceRecords.Body(operatorId, device.Name, device.Platform, device.Custody, device.PublicKey, profiles, plan.Format, device.Presence);
            var draft = DeviceRecords.Draft(operatorId, record, DateTimeOffset.Parse(plan.At, CultureInfo.InvariantCulture), plan.Format, body);
            return Base64Url.EncodeToString(key.SignHash(RecordSigning.Digest(DeviceRecords.Hash(draft)), DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }
    }

    [Fact]
    public async Task ASecondDevicePairsActsWithinItsScopeAndIsRefusedOnceRevoked()
    {
        string root = CliHarness.TempDirectory("pair-estate");
        string home = CliHarness.TempDirectory("pair-home");
        string scratch = CliHarness.TempDirectory("pair-scratch");
        string? previousHome = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, home);
            string op = CliHarness.Ok("--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Pairing journey.", "--operator-name", "Operator", "--organization", "Example", "--commit", Commit).Json.GetProperty("operator").GetString()!;
            string operatorDevice = CliHarness.Ok("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Operator laptop", "--custody", "file").Id;
            CliHarness.Ok("--estate", root, "--json", "devices", "admit", operatorDevice, "--by", op, "--note", "The operator's own laptop.");
            string builder = CliHarness.Ok("--estate", root, "--json", "records", "new", "principal", "--by", op, "--body", CliHarness.WriteJson(scratch, "builder.json", """{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}""")).Id;

            // Nothing listens beyond the local socket and loopback until the operator configures an address, and nothing pairs without a runtime.
            Assert.Contains("the local-network profile is off", CliHarness.Ok("--estate", root, "runtime", "configure").Out, StringComparison.Ordinal);
            Assert.Contains("needs one", CliHarness.Run("--estate", root, "devices", "pair", "--principal", builder, "--by", op).Err, StringComparison.Ordinal);
            Assert.Contains("no port", CliHarness.Run("--estate", root, "runtime", "configure", "--local-network", "127.0.0.1").Err, StringComparison.Ordinal);

            // A wildcard or public address is the operator's explicit choice; a private one needs none. Only configured here: the
            // runtime starts below on loopback, configured last.
            Assert.Contains("--allow-public", CliHarness.Run("--estate", root, "runtime", "configure", "--local-network", "0.0.0.0:7443").Err, StringComparison.Ordinal);
            Assert.Contains("the local-network profile is off", CliHarness.Ok("--estate", root, "runtime", "configure").Out, StringComparison.Ordinal);
            Assert.True(CliHarness.Ok("--estate", root, "--json", "runtime", "configure", "--local-network", "0.0.0.0:7443", "--allow-public").Json.GetProperty("allowPublic").GetBoolean());
            Assert.Contains("allowed with --allow-public", CliHarness.Ok("--estate", root, "runtime", "configure").Out, StringComparison.Ordinal);
            Assert.Contains("--allow-public allows", CliHarness.Run("--estate", root, "runtime", "configure", "--allow-public").Err, StringComparison.Ordinal);
            Assert.False(CliHarness.Ok("--estate", root, "--json", "runtime", "configure", "--local-network", "192.168.1.20:7443").Json.GetProperty("allowPublic").GetBoolean());
            JsonElement loopbackOnly = CliHarness.Ok("--estate", root, "--json", "runtime", "configure", "--local-network", "127.0.0.1:0").Json;
            Assert.Equal("127.0.0.1:0", loopbackOnly.GetProperty("localNetwork").GetString());
            Assert.False(loopbackOnly.GetProperty("allowPublic").GetBoolean());
            Assert.Contains("configured at 127.0.0.1:0", CliHarness.Ok("--estate", root, "runtime", "status").Out, StringComparison.Ordinal);

            CliHarness.RequireDaemonTransport();
            await using DaemonHost host = await DaemonHost.StartAsync(root, options: new DaemonOptions { IdentityStore = new FileKeyStore(home) }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Contains("local network  https://127.0.0.1:", CliHarness.Ok("--estate", root, "runtime", "status").Out, StringComparison.Ordinal);

            // The operator issues a code; on the second device, a mistyped code is refused and the right one pairs it.
            CliHarness.Outcome shown = CliHarness.Ok("--estate", root, "devices", "pair", "--principal", builder, "--by", op);
            Assert.Contains("pairing code  ", shown.Out, StringComparison.Ordinal);
            Assert.Contains("on the new device: vericairn connections add 127.0.0.1:", shown.Out, StringComparison.Ordinal);
            JsonElement issued = CliHarness.Ok("--estate", root, "--json", "devices", "pair", "--principal", builder, "--by", op).Json;
            string code = issued.GetProperty("code").GetString()!;
            string address = issued.GetProperty("address").GetString()!;
            string mistyped = code[..^1] + (code[^1] == '0' ? '1' : '0');
            Assert.Contains("No pairing here matches this code", CliHarness.Run("connections", "add", address, "--code", mistyped, "--name", "Build laptop", "--custody", "file").Err, StringComparison.Ordinal);
            JsonElement added = CliHarness.Ok("--json", "connections", "add", address, "--code", code, "--name", "Build laptop", "--custody", "file").Json;
            Assert.Equal("current", added.GetProperty("state").GetString());
            Assert.Equal(issued.GetProperty("identity").GetString(), added.GetProperty("identity").GetString());
            Assert.Equal(0, added.GetProperty("replaced").GetArrayLength());
            string connection = added.GetProperty("id").GetString()!;
            string device = added.GetProperty("device").GetString()!;
            Assert.Contains("used already", CliHarness.Run("connections", "add", address, "--code", code, "--name", "Another laptop", "--custody", "file").Err, StringComparison.Ordinal);

            // What the device writes over the local network is the builder's, and this machine keeps which device asked for it.
            Assert.Contains("no paired device has written", CliHarness.Ok("--estate", root, "devices", "writes").Out, StringComparison.Ordinal);
            var connections = new Vericairn.Sdk.RuntimeConnections();
            using (Vericairn.Sdk.VericairnClient lan = connections.Connect(connections.Find(connection)!))
            {
                using JsonDocument order = JsonDocument.Parse("""{"key":"W-9","kind":"ordinary","title":"From the laptop","intent":"Over the local network.","scope":["x"],"exitQuestion":"?","inputs":[],"deliverables":["y"]}""");
                Assert.True(lan.NewRecord(new Vericairn.Protocol.NewRecordRequest("work-order", builder, order.RootElement)).Ok);
            }

            JsonElement wrote = Assert.Single(CliHarness.Ok("--estate", root, "--json", "devices", "writes", device).Json.EnumerateArray());
            Assert.Equal(builder, wrote.GetProperty("principal").GetString());
            Assert.Equal("POST /v1/records", wrote.GetProperty("operation").GetString());

            // The runtime recorded the device with its permitted profile and admitted it; the second device lists its connection as current.
            JsonElement row = CliHarness.Ok("--estate", root, "--json", "devices", "list").Json.EnumerateArray().Single(d => d.GetProperty("id").GetString() == device);
            Assert.Equal("admitted", row.GetProperty("admission").GetString());
            Assert.Equal(["local-network"], row.GetProperty("profiles").EnumerateArray().Select(p => p.GetString()));
            Assert.Contains("profiles local-network", CliHarness.Ok("--estate", root, "devices", "list").Out, StringComparison.Ordinal);
            Assert.Equal("current", Listed(connection).GetProperty("state").GetString());
            Assert.Equal("direct", Listed(connection).GetProperty("path").GetString());
            Assert.Contains("current (direct)", CliHarness.Ok("connections", "list").Out, StringComparison.Ordinal);
            Assert.Equal(0, CliHarness.Run("--estate", root, "estate", "check").Code);

            // A rotation keeps the device working without pairing again.
            Assert.Contains("paired devices keep working", CliHarness.Ok("--estate", root, "runtime", "rotate").Out, StringComparison.Ordinal);
            Assert.Equal("current", Listed(connection).GetProperty("state").GetString());

            // Revoked on the runtime's machine: refused at once. Here the laptop's key shares this test's home with the runtime, which
            // signed the laptop's write with it. Give revocation an explicit second after that signed history.
            CliHarness.RevokeAfterRecords(root, new Vericairn.Protocol.RevokeRequest(device, op, "The laptop was lost."));
            JsonElement denied = Listed(connection);
            Assert.Equal("denied", denied.GetProperty("state").GetString());
            Assert.Contains("revoked", denied.GetProperty("message").GetString(), StringComparison.Ordinal);

            // With the runtime stopped, what was last current is cached; the certificate can still be replaced, for the next start.
            await host.StopAsync();
            JsonElement cached = Listed(connection);
            Assert.Equal("cached", cached.GetProperty("state").GetString());
            Assert.Contains("served from the next start", CliHarness.Ok("--estate", root, "runtime", "rotate").Out, StringComparison.Ordinal);

            // Removing the connection forgets the runtime here and revokes nothing on its own.
            Assert.Contains("disconnection is not revocation", CliHarness.Ok("connections", "remove", connection).Out, StringComparison.Ordinal);
            Assert.Equal(0, CliHarness.Ok("--json", "connections", "list").Json.GetArrayLength());
            Assert.Equal(2, CliHarness.Run("connections", "remove", connection).Code);
        }
        finally
        {
            Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, previousHome);
            CliHarness.Delete(root, home, scratch);
        }
    }

    private static JsonElement Listed(string connection) =>
        CliHarness.Ok("--json", "connections", "list").Json.EnumerateArray().Single(c => c.GetProperty("id").GetString() == connection);
}
