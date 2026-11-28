// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Sdk;

namespace Vericairn.Daemon.Tests;

public sealed partial class WritePresenceApiTests
{
    public static TheoryData<string> LocalNetworkJudgments => new(JudgmentWrites);

    [Theory]
    [MemberData(nameof(LocalNetworkJudgments))]
    public async Task LocalNetworkJudgmentsReturnTheStructuredRefusalWhenTheRuntimeHoldsPresence(string operation)
    {
        using var fixture = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords step = fixture.Add("READY-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(fixture, "Continue?", "Continue with the reviewed work.");
        (string path, object request, _, HttpStatusCode status) = Draft(fixture, step, ask, operation);
        using var phone = new WritePresenceSigner(fixture.Estate, fixture.Api, "none", charterPresence: null, holdKey: false);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Api, "desktop", charterPresence: null);

        await AssertLocalNetworkRefusal(fixture.Estate, fixture.Api, phone, desktop, path, request, status);
    }

    [Fact]
    public async Task TheSdkReceivesTheStructuredRefusalForADirectLocalNetworkAcceptance()
    {
        using var fixture = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords step = fixture.Add("READY-1");
        RecordEnvelope ask = OperatorAnswerTests.Ask(fixture, "Continue?", "Continue with the reviewed work.");
        (_, object request, _, _) = Draft(fixture, step, ask, "record-acceptance");
        using var phone = new WritePresenceSigner(fixture.Estate, fixture.Api, "none", charterPresence: null, holdKey: false);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Api, "desktop", charterPresence: null);
        var requesting = new AuthenticatedDevice(phone.Device, fixture.Estate.OperatorId, phone.PublicKey, LocalNetwork: true);
        using HttpClient http = Client(fixture.Estate, fixture.Api, requesting);
        using var sdk = new VericairnClient(http);
        int before = fixture.Estate.Load().Records.Count;

        WriteOutcome refused = await sdk.NewRecordAsync(Assert.IsType<NewRecordRequest>(request), TestContext.Current.CancellationToken);

        Assert.Equal("presence-required", refused.Problem?.Code);
        Assert.Null(refused.Written);
        Assert.Equal(before, fixture.Estate.Load().Records.Count);
    }

    [Fact]
    public async Task AnOlderUnattendedKeyDoesNotLetThePhoneAskTheDesktopToSignADecision()
    {
        using var fixture = new OperatorCloseFixture(device: false);
        string by = fixture.Estate.OperatorId;
        var files = new FileKeyStore(Path.Combine(fixture.Estate.Root, "runtime-keys"));
        string unattended = Ulid.NewUlid(fixture.Estate.Clock.AddSeconds(1)).Value;
        var body = DeviceRecords.Body(by, "Unattended desktop", "other", files.Kind,
            RecordSigning.EncodePublicKey(files.Create(unattended)), ["embedded"], fixture.Estate.RecordFormat, "none");
        fixture.Estate.Add("device", by, body.ToJsonString(), id: unattended, signer: new StoreSigner(files, unattended));
        fixture.Api.KeyStores = [files];
        WriteOutcome admission = fixture.Api.DeviceAdmit(new(unattended, by, "Test first authority."));
        Assert.True(admission.Ok, admission.Problem?.Message);
        using var phone = new WritePresenceSigner(fixture.Estate, fixture.Api, "none", charterPresence: null, holdKey: false);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Api, "desktop", charterPresence: null);
        Assert.True(string.CompareOrdinal(unattended, desktop.Device) < 0);
        fixture.Api.KeyStores = [files, .. fixture.Api.KeyStores!];
        Assert.Null(fixture.Api.PresenceRefusal(by));

        var request = new NewRecordRequest("decision", by, DecisionBody(by));
        await AssertLocalNetworkRefusal(fixture.Estate, fixture.Api, phone, desktop, "/v1/records", request, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task TheLocalNetworkGuidedDecisionReturnsTheStructuredRefusalBeforeSigningPins()
    {
        using var fixture = new DecisionFixture();
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Service, "desktop", charterPresence: null);
        using var phone = new WritePresenceSigner(fixture.Estate, fixture.Service, "none", charterPresence: null, holdKey: false);

        await AssertLocalNetworkRefusal(fixture.Estate, fixture.Service, phone, desktop, "/v1/decisions/new", fixture.Request, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public Task TheLocalNetworkOperatorRecordReturnsTheStructuredRefusalBeforeCarryingAnAcceptance() =>
        OperatorRecordTests.AcceptanceFixture.RunAsync(async (estate, api, request) =>
        {
            using var desktop = new WritePresenceSigner(estate, api, "desktop", charterPresence: null);
            using var phone = new WritePresenceSigner(estate, api, "none", charterPresence: null, holdKey: false);

            await AssertLocalNetworkRefusal(estate, api, phone, desktop, "/v1/operator/record", request, HttpStatusCode.OK);
        });

    [Fact]
    public async Task ALocalNetworkJudgmentStillCannotPromptAfterTheRequestEnds()
    {
        using var fixture = new OperatorCloseFixture();
        using var phone = new WritePresenceSigner(fixture.Estate, fixture.Api, "none", charterPresence: null, holdKey: false);
        using var desktop = new WritePresenceSigner(fixture.Estate, fixture.Api, "desktop", charterPresence: null);
        string by = fixture.Estate.OperatorId;
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<WriteOutcome> writing;
        using (fixture.Api.ForDeviceRequest(phone.Device, phone.PublicKey, "local-network", null, requireUnattendedSigner: true))
        {
            writing = Task.Run(async () =>
            {
                await pending.Task;
                return fixture.Api.NewRecord(new("decision", by, DecisionBody(by)));
            });
        }

        pending.SetResult();
        WriteOutcome refused = await writing;

        Assert.Equal("presence-required", refused.Problem?.Code);
        Assert.Contains(phone.Device, refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(refused.Written);
        Assert.Equal(0, desktop.Signatures);
        Assert.Empty(fixture.Estate.Load().OfType("decision"));
    }

    private static async Task AssertLocalNetworkRefusal(TestEstate estate, EstateService api, WritePresenceSigner phone, WritePresenceSigner desktop,
        string path, object request, HttpStatusCode status)
    {
        var requesting = new AuthenticatedDevice(phone.Device, estate.OperatorId, phone.PublicKey, LocalNetwork: true);
        using HttpClient http = Client(estate, api, requesting);
        HashSet<string> before = estate.Load().Records.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
        int beforeSignatures = desktop.Signatures;

        using JsonDocument reply = await Post(http, path, request, status);

        Problem problem = Assert.IsType<Problem>(reply.RootElement.GetProperty("problem").Deserialize<Problem>(ProtocolJson.Options));
        Assert.Equal("presence-required", problem.Code);
        Assert.Contains(phone.Device, problem.Message, StringComparison.Ordinal);
        Assert.Contains("sign", problem.Message, StringComparison.OrdinalIgnoreCase);
        Assert.All(estate.Load().Records, record => Assert.Contains(record.Id, before));
        Assert.Equal(beforeSignatures, desktop.Signatures);
        LocalNetworkWrite ledger = Assert.Single(LocalNetworkLedger.Read(estate.Root));
        Assert.Equal((phone.Device, "failed", (string?)null), (ledger.Device, ledger.State, ledger.Record));
    }
}
