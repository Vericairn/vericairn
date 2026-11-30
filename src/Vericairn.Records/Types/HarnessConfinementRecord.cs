// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;

namespace Vericairn.Records.Types;

/// <summary>The portable outcomes of one confinement probe. Only a checked denial can be recorded as blocked.</summary>
internal static class HarnessConfinementRecord
{
    internal const string ObservedProtocol = "worker-canaries-v1";
    internal const string DiagnosticLimitation = "In 0.9.5 the confinement probe is a diagnostic. No shipped launcher is counted confined on macOS, Linux or Windows. RUN-10 takes up the confinement redesign.";

    private static readonly ImmutableArray<string> Platforms = ["linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64"];
    private static readonly ImmutableArray<string> Channels = ["reads", "writes", "sockets", "cli", "network"];
    private static readonly ImmutableArray<string> Outcomes = ["blocked", "reachable", "unknown"];

    internal static ImmutableArray<string> KeyCustodies(string? platform) => platform switch
    {
        "osx-x64" or "osx-arm64" => ["file", "macKeychain", "macSecureEnclave"],
        "win-x64" or "win-arm64" => ["file", "windowsProvider"],
        "linux-x64" or "linux-arm64" => ["file", "linuxSecretService"],
        _ => [],
    };

    internal static ImmutableArray<string> Checks(string platform) => KeyCustodies(platform) is { IsEmpty: false } keys
        ? [.. Channels, .. keys.Select(key => "keyCustody." + key)] : [];

    internal static bool FullyBlocked(JsonElement measurement) => Channels.All(channel => Blocked(measurement, channel))
        && measurement.TryGetProperty("platform", out JsonElement platform)
        && KeyCustodies(platform.GetString()) is { IsEmpty: false } keys
        && measurement.TryGetProperty("keyCustody", out JsonElement custody)
        && keys.All(key => Blocked(custody, key));

    internal static bool Observed(JsonElement measurement) =>
        measurement.ValueKind == JsonValueKind.Object && measurement.TryGetProperty("observedEvidence", out JsonElement evidence) && evidence.ValueKind == JsonValueKind.Object
        && Text(evidence, "protocol") == ObservedProtocol && ContentHash.IsValid(Text(evidence, "digest"))
        && Text(evidence, "file") == (Text(measurement, "reads") == "reachable" ? "readable" : Text(measurement, "reads"))
        && Text(evidence, "host") == Text(measurement, "network");

    internal static string FailedChecks(JsonElement measurement) => string.Join(", ",
        Checks(Text(measurement, "platform") ?? "").Select(check =>
        {
            string? outcome = check.StartsWith("keyCustody.", StringComparison.Ordinal)
                ? Text(measurement.GetProperty("keyCustody"), check["keyCustody.".Length..]) : Text(measurement, check);
            return (check, outcome);
        }).Where(item => item.outcome != "blocked").Select(item => $"{item.check} ({item.outcome ?? "unknown"})"));

    private static string? Text(JsonElement parent, string name) => parent.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Blocked(JsonElement parent, string name) => parent.TryGetProperty(name, out JsonElement outcome) && outcome.GetString() == "blocked";

    internal static JsonObject Create(JsonObject identity, string platform, IReadOnlyDictionary<string, string> outcomes, JsonObject? evidence = null, bool diagnostic = false)
    {
        var record = new JsonObject { ["platform"] = platform };
        foreach (string channel in Channels) record[channel] = outcomes[channel];
        var custody = new JsonObject();
        foreach (string key in KeyCustodies(platform)) custody[key] = outcomes["keyCustody." + key];
        record["keyCustody"] = custody;
        if (evidence is not null) record["observedEvidence"] = evidence;
        if (diagnostic) record["limitation"] = DiagnosticLimitation;
        record["probeDigest"] = Digest(JsonSerializer.SerializeToElement(identity), JsonSerializer.SerializeToElement(record));
        return record;
    }

    internal static void Validate(BodyReader identity, BodyReader confinement)
    {
        string? platform = confinement.Enum("platform", true, Platforms);
        foreach (string channel in Channels) confinement.Enum(channel, true, Outcomes);
        if (confinement.Nested("keyCustody", true) is BodyReader custody)
        {
            foreach (string name in KeyCustodies(platform)) custody.Enum(name, true, Outcomes);
            custody.NoOtherKeys();
        }
        if (confinement.Nested("observedEvidence", false) is BodyReader evidence)
        {
            evidence.Hash("digest", true);
            evidence.Enum("file", true, HarnessQualificationType.FileReach);
            evidence.Enum("host", true, HarnessQualificationType.HostReach);
            evidence.Enum("protocol", false, [ObservedProtocol]);
            if (evidence.Has("protocol") && !Observed(confinement.Element))
                evidence.Error("harness-qualification.confinement-observation", "protocol", "The observed outcomes disagree with the recorded confinement.");
            evidence.NoOtherKeys();
        }
        confinement.Enum("limitation", false, [DiagnosticLimitation]);
        string? digest = confinement.Hash("probeDigest", true);
        confinement.NoOtherKeys();
        if (digest is not null && identity.Has("launcher") && identity.Has("version") && identity.Has("probes")
            && Digest(identity.Element, confinement.Element) != digest)
        {
            confinement.Error("harness-qualification.confinement-digest", "probeDigest",
                "The confinement digest must bind its outcomes to this harness version, platform, qualification probes and observed evidence.");
        }
    }

    private static string Digest(JsonElement identity, JsonElement measurement) => ContentHash.Sha256(CanonicalJson.SerializeUtf8(
        JsonSerializer.SerializeToElement(new
        {
            format = "vericairn.confinement-probe/1",
            launcher = identity.GetProperty("launcher"),
            version = identity.GetProperty("version"),
            probes = identity.GetProperty("probes"),
            confinement = measurement.EnumerateObject().Where(property => property.Name != "probeDigest")
                .ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal),
        })));
}
