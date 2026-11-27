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

    internal static JsonObject Create(JsonObject identity, string platform, IReadOnlyDictionary<string, string> outcomes)
    {
        var record = new JsonObject { ["platform"] = platform };
        foreach (string channel in Channels) record[channel] = outcomes[channel];
        var custody = new JsonObject();
        foreach (string key in KeyCustodies(platform)) custody[key] = outcomes["keyCustody." + key];
        record["keyCustody"] = custody;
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
        string? digest = confinement.Hash("probeDigest", true);
        confinement.NoOtherKeys();
        if (digest is not null && identity.Has("launcher") && identity.Has("version") && identity.Has("probes")
            && Digest(identity.Element, confinement.Element) != digest)
        {
            confinement.Error("harness-qualification.confinement-digest", "probeDigest",
                "The confinement digest must bind its outcomes to this harness version, platform and qualification probes.");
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
