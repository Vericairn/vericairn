// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public class HarnessConfinementTests
{
    [Theory]
    [InlineData("osx-arm64", "macKeychain", "macSecureEnclave")]
    [InlineData("win-x64", "windowsProvider", null)]
    [InlineData("linux-x64", "linuxSecretService", null)]
    public void AFormatThreeQualificationAcceptsEveryRequiredChannelForItsPlatform(string platform, string? custody, string? secondCustody)
    {
        using var estate = new TestEstate(recordFormat: 3);
        JsonObject body = JsonNode.Parse(HarnessQualificationTests.Body())!.AsObject();
        body["confinement"] = ConfinementFor(body, platform, custody, secondCustody);
        RecordEnvelope qualification = estate.Add("harness-qualification", estate.OperatorId, body.ToJsonString());
        Assert.DoesNotContain(estate.Load().Findings, f => f.Severity == Severity.Error);
        Assert.True(estate.Load().IsCurrent(qualification));
    }

    [Theory]
    [InlineData("socket", "body.missing", 3)]
    [InlineData("cli", "body.missing", 3)]
    [InlineData("key", "body.missing", 3)]
    [InlineData("linux-key", "body.missing", 3)]
    [InlineData("raw", "body.unknown-key", 3)]
    [InlineData("platform", "body.enum", 3)]
    [InlineData("tampered", "harness-qualification.confinement-digest", 3)]
    [InlineData("different-launcher", "harness-qualification.confinement-digest", 3)]
    [InlineData("different-version", "harness-qualification.confinement-digest", 3)]
    [InlineData("different-probe", "harness-qualification.confinement-digest", 3)]
    [InlineData("older-format", "body.format", 2)]
    public void TheQualificationRequiresBoundDigestedEvidenceAndEveryChannel(string defect, string expected, long format)
    {
        using var estate = new TestEstate(recordFormat: format);
        JsonObject body = JsonNode.Parse(HarnessQualificationTests.Body())!.AsObject();
        JsonObject confinement = defect == "linux-key" ? ConfinementFor(body, "linux-x64")
            : ConfinementFor(body, "osx-arm64", "macKeychain", "macSecureEnclave");
        body["confinement"] = confinement;
        switch (defect)
        {
            case "socket": confinement.Remove("sockets"); break;
            case "cli": confinement.Remove("cli"); break;
            case "key": confinement["keyCustody"]!.AsObject().Remove("macSecureEnclave"); break;
            case "raw": confinement["report"] = "raw output"; break;
            case "platform": confinement["platform"] = "unknown"; break;
            case "tampered": confinement["reads"] = "unknown"; break;
            case "different-launcher": body["launcher"] = "claude-code"; break;
            case "different-version": body["version"] = "0.162.0"; break;
            case "different-probe": body["probes"]!.AsObject()["mcp"] = ContentHash.Sha256("changed MCP probe"u8); break;
        }
        RecordEnvelope record = estate.Add("harness-qualification", estate.OperatorId, body.ToJsonString());
        Assert.Contains(estate.Load().Findings, f => f.Code == expected && f.Location.StartsWith(record.ExpectedPath, StringComparison.Ordinal)
            && (defect != "raw" || f.Location.EndsWith(".confinement.report", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheQualificationDigestBindsItsObservedEvidence()
    {
        using var estate = new TestEstate(recordFormat: 3);
        JsonObject body = JsonNode.Parse(HarnessQualificationTests.Body())!.AsObject();
        var evidence = new JsonObject
        {
            ["file"] = "readable", ["host"] = "blocked",
            ["digest"] = ContentHash.Sha256("first controlled probe"u8),
        };
        const string platform = "osx-arm64";
        var outcomes = HarnessConfinementRecord.Checks(platform).ToDictionary(check => check, _ => "unknown", StringComparer.Ordinal);
        outcomes["reads"] = "reachable";
        body["confinement"] = HarnessConfinementRecord.Create(body, platform, outcomes, evidence);
        estate.Add("harness-qualification", estate.OperatorId, body.ToJsonString());
        Assert.DoesNotContain(estate.Load().Findings, finding => finding.Severity == Severity.Error);

        evidence["digest"] = ContentHash.Sha256("another controlled probe"u8);
        RecordEnvelope changed = estate.Add("harness-qualification", estate.OperatorId, body.ToJsonString());
        Assert.Contains(estate.Load().Findings, finding => finding.Code == "harness-qualification.confinement-digest"
            && finding.Location.StartsWith(changed.ExpectedPath, StringComparison.Ordinal));
    }

    internal static JsonObject ConfinementFor(JsonObject qualification, string platform, string? custody = null, string? secondCustody = null)
    {
        var keys = new JsonObject { ["file"] = "blocked" };
        if (custody is not null) keys[custody] = "blocked";
        if (secondCustody is not null) keys[secondCustody] = "blocked";
        var confinement = new JsonObject
        {
            ["platform"] = platform, ["reads"] = "blocked", ["writes"] = "blocked",
            ["sockets"] = "blocked", ["cli"] = "blocked", ["network"] = "blocked", ["keyCustody"] = keys,
        };
        confinement["probeDigest"] = ContentHash.Sha256(CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
        {
            format = "vericairn.confinement-probe/1",
            launcher = qualification["launcher"], version = qualification["version"], probes = qualification["probes"],
            confinement,
        })));
        return confinement;
    }
}
