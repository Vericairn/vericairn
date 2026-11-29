// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class DeviceSigningTests
{
    [Theory]
    [InlineData("decision", true)]
    [InlineData("acceptance", true)]
    [InlineData("decision", false)]
    public void LocalJudgmentChoosesTheNewerVerifiedKeyOnlyWhenRequired(string type, bool requirePresence)
    {
        using var estate = new TestEstate(3);
        NewRecordRequest judgment = PresenceDraft(estate, type);
        if (requirePresence) RequirePerSignature(estate);
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        (string verified, RecordingCustody desktop) = EnrollLocalPresenceSigner(estate, service);
        Assert.True(StringComparer.Ordinal.Compare(authority.Device, verified) < 0);

        WriteOutcome written = service.NewRecord(judgment);

        Assert.True(written.Ok, written.Problem?.Message);
        Assert.Equal(requirePresence ? verified : authority.Device,
            Assert.Single(estate.Load().ById[written.Written!.Id].Signatures).Device);
        Assert.Equal(requirePresence ? 2 : 1, desktop.Reasons.Count);
    }

    [Fact]
    public void AFlowDecisionAnnouncesOnlyTheSignatureFromTheNewerPresenceKey()
    {
        using var fixture = new GoalDecisionPresenceFixture();
        TestEstate estate = fixture.Estate;
        EstateService service = fixture.Api;
        RequirePerSignature(estate);
        (string verified, RecordingCustody desktop) = EnrollLocalPresenceSigner(estate, service);
        long cursor = service.PresencePrompts(new()).Cursor;

        WriteOutcome result = service.GoalDecide(fixture.Goal.Id,
            new(estate.OperatorId, "gate", ["ship"], "The lyrics are ready.", [fixture.Evidence.Id]));

        Assert.True(result.Ok, result.Problem?.Message);
        RecordEnvelope decided = estate.Load().ById[result.Written!.Id];
        Assert.Equal(verified, Assert.Single(decided.Signatures).Device);
        Assert.Equal(2, desktop.Reasons.Count);
        PresenceNotice announced = Assert.Single(service.PresencePrompts(new(cursor)).Notices, notice => notice.Kind == "announced");
        Assert.Equal("the decision of step gate", Assert.Single(announced.Signatures).Key);
    }

    [Fact]
    public void MissingVerifiedLocalSignerNamesEveryHeldAdmittedKey()
    {
        using var estate = new TestEstate(3);
        NewRecordRequest judgment = PresenceDraft(estate, "decision");
        RequirePerSignature(estate);
        using EstateService service = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, service);
        WriteOutcome second = service.DeviceCreate(new(estate.OperatorId, "Second unattended device", "file"));
        Assert.True(second.Ok, second.Problem?.Message);
        Assert.True(service.DeviceAdmit(new(second.Written!.Id, estate.OperatorId, "Admit the second unattended device.")).Ok);

        WriteOutcome refused = service.NewRecord(judgment);

        AssertPresenceRefusal(refused.Problem, authority.Device);
        Assert.Contains(second.Written.Id, refused.Problem!.Message, StringComparison.Ordinal);
        Assert.Empty(estate.Load().OfType("decision"));
    }

    private static (string Device, RecordingCustody Custody) EnrollLocalPresenceSigner(TestEstate estate, EstateService service)
    {
        var desktop = new RecordingCustody(Path.Combine(estate.Root, "desktop-keys"));
        string verified = Ulid.NewUlid().Value;
        string publicKey = RecordSigning.EncodePublicKey(desktop.Create(verified));
        var body = DeviceRecords.Body(estate.OperatorId, "Test desktop", "macos", desktop.Kind,
            publicKey, Profiles, 3, "required");
        estate.SetClock(DateTimeOffset.UtcNow);
        estate.Add("device", estate.OperatorId, body.ToJsonString(), id: verified, signer: new StoreSigner(desktop, verified));
        WriteOutcome admitted = service.DeviceAdmit(new(verified, estate.OperatorId, "Admit the newer presence device."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);
        service.KeyStores = [desktop, .. service.KeyStores ?? DeviceKeyStores.All()];
        return (verified, desktop);
    }
}
