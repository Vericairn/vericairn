// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed class ReleaseDispatchJournalTests
{
    [Fact]
    public void CopiedLocalOnlyRootCannotInheritTheOriginalRuntimesNonDispatchProof()
    {
        using var scratch = new TestEstate();
        string originalRoot = Path.Combine(scratch.Root, "original-root");
        string copiedRoot = Path.Combine(scratch.Root, "copied-root");
        string home = Path.Combine(scratch.Root, "machine-state");
        string originalManifest = Path.Combine(originalRoot, EstateLayout.ManifestPath);
        string copiedManifest = Path.Combine(copiedRoot, EstateLayout.ManifestPath);

        var initialization = new EstateInitialization("Local", "local", "Test exact local release custody.", "Operator",
            "Example", null, "Example/vericairn", new string('b', 40), Profile: "local-only");
        PreparedEstate prepared = EstateInitializer.Prepare(originalRoot, initialization);
        Directory.CreateDirectory(Path.GetDirectoryName(originalManifest)!);
        File.WriteAllBytes(originalManifest, prepared.ManifestBytes);

        using EstateService original = EstateService.Open(originalRoot, workerOptions: null, home: home);
        original.Session.Write(prepared.Operator);
        original.Session.Write(prepared.Estate);
        string by = prepared.Operator.Envelope.Id;
        string device = RunEstate.Ok(original.DeviceCreate(new(by, "Fixture operator's device", "file"))).Id;
        RunEstate.Ok(original.DeviceAdmit(new(device, by, "Fixture operator authority.")));
        RecordWritten product = RunEstate.Ok(original.NewRecord(new("product", by, RunEstate.Json("""
            {"name":"Widget","slug":"widget","summary":"A widget.",
             "editions":[{"name":"Community","slug":"community","summary":"Free."}],
             "surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}
            """))));
        original.Providers.Register(new FakeReleaseProvider("fixture-releases"));
        JsonObject intent = ReleaseFlow.IntentBody("fixture-releases", "fixture-destination", new Dictionary<string, string>(),
            "1.0.0", product.Id);
        var exposure = new RunExposure();
        exposure.Hold("fixture material", "private draft");
        exposure.Read("fixture source", "outside review");
        exposure.Send("fixture effect", "release destination");
        intent["exposure"] = exposure.OutwardEffect().Document;
        RecordWritten written = RunEstate.Ok(original.NewRecord(new("operation", by, JsonSerializer.SerializeToElement(intent),
            $"product:{product.Id}:{product.Hash}")));
        RecordEnvelope stop = original.Session.Read().ById[written.Id];
        string identity = EstateModel.BodyString(stop, "identity")!;
        Assert.Single(stop.Signatures);

        var journal = new ReleaseDispatchJournal(original.Session);
        using (original.Session.HoldWriteLock())
            Assert.True(journal.TakeOver(identity, null, stop, hold: true));
        Assert.True(journal.ProvesNeverDispatched(stop, identity));

        // Local-only roots can see the same canonical stores. A second root still has no dispatch proof of its own.
        Directory.CreateDirectory(Path.GetDirectoryName(copiedManifest)!);
        File.Copy(originalManifest, copiedManifest);
        using EstateSession copied = EstateSession.Open(copiedRoot, readOnly: false, home: home);
        Assert.Equal("local-only", copied.Profile);
        Assert.Equal(original.Session.Live.Path, copied.Live.Path);
        RecordEnvelope copiedStop = copied.Read().ById[stop.Id];
        Assert.Equal(stop.Reference, copiedStop.Reference);

        Assert.False(new ReleaseDispatchJournal(copied).ProvesNeverDispatched(copiedStop, identity));
        Assert.True(journal.ProvesNeverDispatched(stop, identity));
    }
}
