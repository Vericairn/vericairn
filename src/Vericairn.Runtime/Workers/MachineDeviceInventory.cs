// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Workers;

/// <summary>Finds the keys accessible to this worker's operating-system user and joins them to known device identities.</summary>
internal sealed class MachineDeviceInventory
{
    // Stand-ins for the user profile and platform metadata. Runtime test scopes are isolated even when other classes run in parallel.
    internal static readonly AsyncLocal<Func<NativeDeviceInventory>?> NativeSource = new();
    internal static readonly AsyncLocal<string?> Profile = new();

    private static string InventoryDirectory(string home) => Path.Combine(home, "device-inventory");
    private const int ProfileEntryLimit = 16_384;
    private const int MetadataEntryLimit = 4096;

    // Test sources replace the roots and platform metadata together. A scoped home never falls
    // through to the machine-default registry, profile or stores.
    internal sealed record Source(string? ProfileRoot, string? RegistryHome, string? DefaultHome, Func<NativeDeviceInventory> Platform);
    internal static readonly AsyncLocal<Source?> SourceOverride = new();
    private static readonly NativeDeviceInventory EmptyNative = new([], []);

    private static Source CurrentSource() => SourceOverride.Value ?? (VericairnHome.Scoped() is not null
        ? new(Profile.Value, null, null, NativeSource.Value ?? (() => EmptyNative))
        : new(Profile.Value ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            VericairnHome.PlatformDefaultPath(), VericairnHome.DefaultPath(), NativeSource.Value ?? NativeDeviceInventory.Read));

    private static string RegisteredHomes(string registryHome) => Path.Combine(InventoryDirectory(registryHome), "homes");

    internal static void RegisterHome(string home)
    {
        if (CurrentSource().RegistryHome is not string registryHome || PathComparer.Equals(home, registryHome)) return;
        byte[] bytes = Encoding.UTF8.GetBytes(home);
        string name = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string registry = RegisteredHomes(registryHome);
        try
        {
            if (ReadableMetadata(Path.Combine(registry, name), 32768) && File.ReadAllBytes(Path.Combine(registry, name)).AsSpan().SequenceEqual(bytes)) return;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
        string directory = OwnerOnlyState.CreateDirectory(registry, registryHome);
        ReplaceOwnerOnly(directory, name, bytes);
    }

    internal static void Remember(string device, bool person, bool presence, string kind)
    {
        try
        {
            string home = VericairnHome.Path();
            string directory = OwnerOnlyState.CreateDirectory(InventoryDirectory(home), home);
            string custody = person ? (presence ? "presence" : "person") : "other";
            ReplaceOwnerOnly(directory, device, Encoding.ASCII.GetBytes(custody + " " + kind));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The physical key still counts. With no owner evidence, only a known presence key can pass the guard.
        }
    }

    private static void ReplaceOwnerOnly(string directory, string name, byte[] content)
    {
        string pending = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        try
        {
            OwnerOnlyState.WriteAllBytes(pending, content);
            File.Move(pending, Path.Combine(directory, name), overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, DirectorySnapshot> directories = new(PathComparer);
    private readonly HashSet<HeldKey> held = [];
    private readonly Dictionary<string, List<(string Role, string? Kind)>> remembered = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<(string Device, string Path)>> aliases = new(StringComparer.Ordinal);
    private readonly string home;
    private readonly Source source;
    private NativeDeviceInventory native;
    private sealed record HeldKey(string Device, string Kind, string? Path = null);
    private sealed record DirectorySnapshot(DateTime Changed, FileAttributes Attributes, UnixFileMode? Access, string[] Entries);

    private MachineDeviceInventory(string home, Source source)
    {
        this.home = home;
        this.source = source;
        native = source.Platform();
    }

    internal static MachineDeviceInventory Read() => Read(VericairnHome.Path());

    internal static MachineDeviceInventory Read(string home)
    {
        var inventory = new MachineDeviceInventory(home, CurrentSource());
        inventory.Refresh();
        return inventory;
    }

    // Reuse directory listings while their change metadata matches. Native stores have no portable
    // change token, so dispatch rereads only their metadata, without repeating the full file walk.
    internal void Refresh(bool platform = false)
    {
        held.Clear();
        remembered.Clear();
        unavailable.Clear();
        aliases.Clear();
        var homes = new HashSet<string>(PathComparer) { home };
        if (source.RegistryHome is string registryHome)
        {
            homes.Add(registryHome);
            ReadRegisteredHomes(registryHome, homes);
        }
        if (source.DefaultHome is string defaultHome) homes.Add(defaultHome);
        if (!string.IsNullOrEmpty(source.ProfileRoot)) DiscoverHomes(source.ProfileRoot, homes);
        foreach (string candidate in homes)
            ReadHome(candidate);

        if (platform) native = source.Platform();
        unavailable.UnionWith(native.Unavailable);
        foreach (LocalDeviceKey key in native.Keys)
        {
            if (key.Kind == "windows-cng" && aliases.TryGetValue(key.Device, out var identities))
                held.UnionWith(identities.Select(alias => new HeldKey(alias.Device, key.Kind, alias.Path)));
            else
                held.Add(new(key.Device, key.Kind));
        }
    }

    private void DiscoverHomes(string profile, HashSet<string> homes)
    {
        var pending = new Stack<string>();
        var visited = new HashSet<string>(PathComparer);
        pending.Push(profile);
        int remaining = ProfileEntryLimit;
        while (pending.TryPop(out string? directory))
        {
            if (!visited.Add(directory) || homes.Contains(directory)) continue;
            string[] entries = Entries(directory, remaining + 1);
            remaining -= entries.Length;
            if (remaining < 0)
            {
                unavailable.Add($"file key directories under '{profile}' (discovery exceeded {ProfileEntryLimit} entries)");
                return;
            }
            foreach (string entry in entries)
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.Directory) != 0 && PathComparer.Equals(Path.GetFileName(entry), "keys"))
                    {
                        homes.Add(directory);
                    }
                    else if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        // A link can name a home on another volume. Inspect that home, without walking the linked volume.
                        if (Directory.ResolveLinkTarget(entry, returnFinalTarget: true) is { } target
                            && (target.Attributes & FileAttributes.Directory) != 0)
                            homes.Add(target.FullName);
                    }
                    else if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                    }
                }
                catch (Exception exception) when (exception is DirectoryNotFoundException or FileNotFoundException) { }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    unavailable.Add($"file key directory '{entry}'");
                }
            }
        }
    }

    private string[] Entries(string directory, int maximum)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(directory);
            DateTime changed = Directory.GetLastWriteTimeUtc(directory);
            UnixFileMode? access = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(directory);
            if (!directories.TryGetValue(directory, out DirectorySnapshot? snapshot) ||
                snapshot.Changed != changed || snapshot.Attributes != attributes || snapshot.Access != access)
            {
                string[] entries = Directory.EnumerateFileSystemEntries(directory).Take(maximum).ToArray();
                snapshot = new(changed, attributes, access, entries);
                // A truncated enumeration must not be cached as the complete directory.
                if (entries.Length < maximum) directories[directory] = snapshot;
                else directories.Remove(directory);
            }
            return snapshot.Entries;
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException or FileNotFoundException)
        {
            directories.Remove(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            directories.Remove(directory);
            unavailable.Add($"file key directory '{directory}'");
        }
        return [];
    }

    internal IReadOnlyList<string> Held => held.Select(key => key.Device).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    internal IReadOnlyList<(string Device, string Reason)> Refusals(EstateModel model, string agent)
    {
        var keys = held.ToLookup(key => key.Device, StringComparer.Ordinal);
        var known = model.Current("device").ToLookup(device => model.Chain(device)[0], StringComparer.Ordinal);
        var refusals = CustodyGuard.Exposed(model, CustodyGuard.GuardedPeople(model, agent),
            (identity, requiresPresence) => keys[identity].FirstOrDefault(key => !requiresPresence || !DeviceKeyStores.PresenceKinds.Contains(key.Kind))?.Kind,
            Environment.UserName, (identity, kind) => keys[identity].Where(key => key.Kind == kind).Select(key => key.Path).OfType<string>()).ToList();
        foreach (HeldKey key in held.OrderBy(key => key.Device, StringComparer.Ordinal).ThenBy(key => key.Kind, StringComparer.Ordinal))
        {
            if (known[key.Device].Any(recorded =>
                model.CurrentPrincipal(EstateModel.BodyString(recorded, "principal") ?? "") is { } principal
                && EstateModel.BodyString(principal, "kind") is "human" or "agent" or "service"))
                continue;

            var evidence = remembered.GetValueOrDefault(key.Device)?.Where(entry => entry.Kind is null || entry.Kind == key.Kind)
                .Select(entry => entry.Role).Distinct(StringComparer.Ordinal).ToArray() ?? [];
            if (evidence is ["other"] || (evidence is ["presence"] && DeviceKeyStores.PresenceKinds.Contains(key.Kind)))
                continue;

            string reason = evidence.Contains("person") || evidence.Contains("presence")
                ? "belongs to a person and can sign unattended" : "has no verified owner and may be able to sign as a person unattended";
            string location = key.Path is null ? "" : $" at '{key.Path}'";
            refusals.Add((key.Device, $"Device {key.Device} in {key.Kind} custody{location} {reason}. Move the key into verified presence-enforcing custody or run the worker as a user that cannot use it."));
        }
        foreach (string custody in unavailable.Order(StringComparer.Ordinal))
        {
            string remedy = custody.StartsWith("linux-secret-service", StringComparison.Ordinal)
                ? "Restore access to the Secret Service session bus and its item metadata, and install gdbus if it is missing."
                : custody.StartsWith("windows-cng", StringComparison.Ordinal)
                    ? "Restore read access to the CNG provider for this operating-system account."
                    : "Restore read access to that store or directory.";
            refusals.Add(("unknown", $"The worker could not inventory {custody}. {remedy} You can also use a separate operating-system account with a smaller profile and accessible custody stores."));
        }
        return refusals;
    }

    private void ReadRegisteredHomes(string registryHome, HashSet<string> homes)
    {
        try
        {
            foreach (string path in MetadataEntries(RegisteredHomes(registryHome)))
            {
                string name = Path.GetFileName(path);
                if (name.Length != 64) continue; // A pending atomic replacement has a shorter name.
                if (!ReadableMetadata(path, 32768))
                {
                    unavailable.Add($"registered key directory list at '{RegisteredHomes(registryHome)}'");
                    continue;
                }
                string home = File.ReadAllText(path);
                if (Path.IsPathFullyQualified(home) && Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(home))) == name)
                    homes.Add(home);
                else
                    unavailable.Add($"registered key directory list at '{RegisteredHomes(registryHome)}'");
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            unavailable.Add($"registered key directory list at '{RegisteredHomes(registryHome)}'");
        }
    }

    private IEnumerable<string> MetadataEntries(string directory)
    {
        string[] entries = Entries(directory, MetadataEntryLimit + 1);
        if (entries.Length > MetadataEntryLimit)
            unavailable.Add($"file key metadata at '{directory}' (inventory exceeded {MetadataEntryLimit} entries)");
        return entries.Take(MetadataEntryLimit);
    }

    private static bool ReadableMetadata(string path, int maximumLength) =>
        OwnerOnlyState.IsOwnRegularFile(path) != false && new FileInfo(path).Length <= maximumLength
        && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & ~OwnerOnlyState.FileMode) == 0);

    private void ReadHome(string home)
    {
        string directory = Path.Combine(home, "keys");
        try
        {
            foreach (string path in MetadataEntries(directory))
            {
                string device = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
                if (!Ulid.IsValid(device)) continue;
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    // The signer accepts these paths. Test the name without reading a PKCS#8 key or a wrapped blob.
                    case ".p8": held.Add(new(device, "file-owner-only", path)); break;
                    case ".se" when OperatingSystem.IsMacOS() || VericairnHome.Scoped() is not null:
                        held.Add(new(device, SecureEnclaveCustody.Kind, path));
                        break;
                    case ".cng" when OperatingSystem.IsWindows() || VericairnHome.Scoped() is not null:
                        ReadAlias(path, device);
                        break;
                }
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            unavailable.Add($"file key directory '{directory}'");
        }

        try
        {
            foreach (string path in MetadataEntries(InventoryDirectory(home)))
            {
                string device = Path.GetFileName(path);
                if (!Ulid.IsValid(device) || !ReadableMetadata(path, 64)) continue;
                string[] fields = File.ReadAllText(path).Split(' ');
                if (fields.Length is 1 or 2 && fields[0] is "person" or "presence" or "other")
                {
                    if (!remembered.TryGetValue(device, out var evidence))
                        remembered.Add(device, evidence = []);
                    evidence.Add((fields[0], fields.Length == 2 ? fields[1] : null));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable classification never hides a key that the inventories report.
        }
    }

    private void ReadAlias(string path, string device)
    {
        // A CNG alias names its key by ULID. CNG itself proves whether that key still exists.
        if (!ReadableMetadata(path, 64))
        {
            unavailable.Add($"Windows CNG key alias '{path}'");
            return;
        }
        string key = File.ReadAllText(path).Trim();
        if (!Ulid.IsValid(key))
        {
            unavailable.Add($"Windows CNG key alias '{path}'");
            return;
        }
        if (!aliases.TryGetValue(key, out var devices)) aliases.Add(key, devices = []);
        devices.Add((device, path));
    }

}
