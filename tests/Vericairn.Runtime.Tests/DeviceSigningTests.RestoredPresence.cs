// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Portability;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed partial class DeviceSigningTests
{
    [Fact]
    public void RestorePreservesAHistoricalDecisionSignedByADeclaredDevice()
    {
        using var estate = new TestEstate(3);
        using EstateService source = EstateService.Open(estate.Root);
        PairingAuthority authority = Authority(estate, source);
        using var evidence = new SyntheticAndroidAttestation();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string device = PairSigningDevice(estate, source, authority, evidence, key, "declared");
        estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(1));
        NewRecordRequest draft = PresenceDraft(estate, "decision");
        RecordEnvelope historical = estate.Add(draft.Type, draft.By, draft.Body.GetRawText(), signer: new FixtureSigner(device, key));
        RequirePerSignature(estate);

        DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-restored-presence-");
        try
        {
            string archive = Path.Combine(scratch.FullName, "estate.zip");
            string destination = Path.Combine(scratch.FullName, "restored");
            EstateExport.Write(source.Session, archive);
            EstateExport.Restore(archive, destination);
            using EstateService restored = EstateService.Open(destination);

            EstateModel model = restored.Session.Load();
            Assert.Equal("per-signature", EstateType.PresencePolicy(model));
            Assert.Equal("declared", Assert.Single(restored.Devices(), row => row.Id == device).Presence);
            Assert.Empty(restored.Validate().Findings);
            RecordEnvelope decision = model.ById[historical.Id];
            Assert.Equal(historical.ComputedHash, decision.ComputedHash);
            Assert.Equal(Assert.Single(historical.Signatures), Assert.Single(decision.Signatures));
            Assert.True(SignatureChecks.Counts(model, decision));
            Assert.NotNull(restored.Decision(decision.Id));
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }
}
