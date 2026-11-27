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
    private static string RegisteredHomes => Path.Combine(InventoryDirectory(VericairnHome.PlatformDefaultPath()), "homes");

    internal static void Remember(string device, bool person, bool presence, string kind)
    {
        try
        {
            string home = VericairnHome.Path();
            string directory = OwnerOnlyState.CreateDirectory(InventoryDirectory(home), home);
            string custody = person ? (presence ? "presence" : "person") : "other";
            ReplaceOwnerOnly(directory, device, Encoding.ASCII.GetBytes(custody + " " + kind));
            if (VericairnHome.Scoped() is null && home != VericairnHome.PlatformDefaultPath())
            {
                byte[] pathBytes = Encoding.UTF8.GetBytes(home);
                string registry = OwnerOnlyState.CreateDirectory(RegisteredHomes, VericairnHome.PlatformDefaultPath());
                string name = Convert.ToHexStringLower(SHA256.HashData(pathBytes));
                ReplaceOwnerOnly(registry, name, pathBytes);
            }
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

    private readonly HashSet<LocalDeviceKey> held = [];
    private readonly Dictionary<string, List<(string Role, string? Kind)>> remembered = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> aliases = new(StringComparer.Ordinal);

    internal static MachineDeviceInventory Read()
    {
        var inventory = new MachineDeviceInventory();
        string home = VericairnHome.Path();
        var homes = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { home };
        bool scoped = VericairnHome.Scoped() is not null;
        if (!scoped)
        {
            homes.Add(VericairnHome.DefaultPath());
            homes.Add(VericairnHome.PlatformDefaultPath());
            inventory.ReadRegisteredHomes(homes);
        }

        string? profile = Profile.Value ?? (scoped ? null : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!string.IsNullOrEmpty(profile))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            try
            {
                foreach (string keys in Directory.EnumerateDirectories(profile, "keys", options))
                    homes.Add(Path.GetDirectoryName(keys)!);
            }
            catch (DirectoryNotFoundException) when (!Directory.Exists(profile)) { }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                inventory.unavailable.Add("file key directories");
            }
        }

        foreach (string candidate in homes)
            inventory.ReadHome(candidate);
        NativeDeviceInventory native = NativeSource.Value?.Invoke() ?? (scoped ? new([], []) : NativeDeviceInventory.Read());
        inventory.unavailable.UnionWith(native.Unavailable);
        foreach (LocalDeviceKey key in native.Keys)
        {
            if (key.Kind == "windows-cng" && inventory.aliases.TryGetValue(key.Device, out var identities))
                inventory.held.UnionWith(identities.Select(identity => new LocalDeviceKey(identity, key.Kind)));
            else
                inventory.held.Add(key);
        }
        return inventory;
    }

    internal IReadOnlyList<string> Held => held.Select(key => key.Device).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    internal IReadOnlyList<(string Device, string Reason)> Refusals(EstateModel model, string agent)
    {
        var kinds = held.ToLookup(key => key.Device, key => key.Kind, StringComparer.Ordinal);
        var known = model.Current("device").ToLookup(device => model.Chain(device)[0], StringComparer.Ordinal);
        var refusals = CustodyGuard.Exposed(model, CustodyGuard.GuardedPeople(model, agent),
            (identity, requiresPresence) => kinds[identity].FirstOrDefault(kind => !requiresPresence || !DeviceKeyStores.PresenceKinds.Contains(kind)),
            Environment.UserName).ToList();
        foreach (LocalDeviceKey key in held.OrderBy(key => key.Device, StringComparer.Ordinal).ThenBy(key => key.Kind, StringComparer.Ordinal))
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
            refusals.Add((key.Device, $"Device {key.Device} in {key.Kind} custody {reason}. Move the key into verified presence-enforcing custody or run the worker as a user that cannot use it."));
        }
        foreach (string custody in unavailable.Order(StringComparer.Ordinal))
            refusals.Add(("unknown", $"The worker could not inventory {custody}. It cannot establish which keys can sign unattended on this machine."));
        return refusals;
    }

    private void ReadRegisteredHomes(HashSet<string> homes)
    {
        try
        {
            foreach (string path in Directory.EnumerateFiles(RegisteredHomes))
            {
                string name = Path.GetFileName(path);
                if (name.Length != 64) continue; // A pending atomic replacement has a shorter name.
                if (!ReadableMetadata(path, 32768))
                {
                    unavailable.Add("registered key directories");
                    continue;
                }
                string home = File.ReadAllText(path);
                if (Path.IsPathFullyQualified(home) && Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(home))) == name)
                    homes.Add(home);
                else
                    unavailable.Add("registered key directories");
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            unavailable.Add("registered key directories");
        }
    }

    private static bool ReadableMetadata(string path, int maximumLength) =>
        OwnerOnlyState.IsOwnRegularFile(path) != false && new FileInfo(path).Length <= maximumLength
        && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & ~OwnerOnlyState.FileMode) == 0);

    private void ReadHome(string home)
    {
        string directory = Path.Combine(home, "keys");
        try
        {
            foreach (string path in Directory.EnumerateFiles(directory))
            {
                string device = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
                if (!Ulid.IsValid(device)) continue;
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    // The signer accepts these paths. Test the name without reading a PKCS#8 key or a wrapped blob.
                    case ".p8": held.Add(new(device, "file-owner-only")); break;
                    case ".se" when OperatingSystem.IsMacOS() || VericairnHome.Scoped() is not null:
                        held.Add(new(device, SecureEnclaveCustody.Kind));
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
            unavailable.Add("file key directories");
        }

        try
        {
            foreach (string path in Directory.EnumerateFiles(InventoryDirectory(home)))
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
            unavailable.Add("Windows CNG key aliases");
            return;
        }
        string key = File.ReadAllText(path).Trim();
        if (!Ulid.IsValid(key))
        {
            unavailable.Add("Windows CNG key aliases");
            return;
        }
        if (!aliases.TryGetValue(key, out var devices)) aliases.Add(key, devices = new(StringComparer.Ordinal));
        devices.Add(device);
    }

}
