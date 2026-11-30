// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Identity;

namespace Vericairn.Records.Signing;

internal readonly record struct LocalDeviceKey(string Device, string Kind);

/// <summary>Device names reported by the platform's stores, without retrieving key material or prompting for access.</summary>
internal sealed record NativeDeviceInventory(IReadOnlyList<LocalDeviceKey> Keys, IReadOnlyList<string> Unavailable)
{
    internal static NativeDeviceInventory Read() =>
        OperatingSystem.IsMacOS() ? MacDeviceInventory.Read() :
        OperatingSystem.IsWindows() ? WindowsDeviceInventory.Read() :
        OperatingSystem.IsLinux() ? LinuxDeviceInventory.Read() : new([], []);

    internal static string? NamedDevice(string? name, string prefix) =>
        name is not null && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && Ulid.IsValid(name[prefix.Length..]) ? name[prefix.Length..] : null;
}
