// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Estate;

/// <summary>Where an estate's per-machine state lives: computed the same way by the runtime that owns it and by the clients that look for its daemon.</summary>
public static class EstateLocations
{
    /// <summary>The live store of an estate on this machine: per user, never inside the repository; a local-only estate has one, a repository-synced one has one per clone.</summary>
    public static string LiveStorePath(string root, string estateId, string profile) => LiveStorePath(root, estateId, profile, VericairnHome.Path());

    /// <summary>The live store of an estate under a given Vericairn home: a test runs two homes on one working tree in one process.</summary>
    internal static string LiveStorePath(string root, string estateId, string profile, string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(estateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        string key = profile == "local-only" ? "local" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root))))[..16];
        return Path.Combine(home, "estates", estateId, key, "live.db");
    }

    /// <summary>The clones of an estate's repositories registered on this machine, shared by every clone of the estate here: machine configuration, never a record.</summary>
    public static string ClonesPath(string estateId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(estateId);
        return Path.Combine(VericairnHome.Path(), "estates", estateId, "clones.json");
    }

    /// <summary>The file a daemon publishes its endpoint in, beside the estate's live store.</summary>
    public static string EndpointFilePath(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var findings = new Model.FindingList();
        EstateManifest manifest = EstateManifest.Load(Path.GetFullPath(root), findings) ?? throw new InvalidOperationException(string.Join("; ", findings.Select(f => f.Message)));
        return EndpointFilePath(root, manifest.Estate, manifest.Profile, VericairnHome.Path());
    }

    internal static string EndpointFilePath(string root, string estateId, string profile, string home) =>
        Path.Combine(Path.GetDirectoryName(LiveStorePath(root, estateId, profile, home))!, "daemon.json");
}
