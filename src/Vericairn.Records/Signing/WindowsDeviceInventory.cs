// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Vericairn.Records.Signing;

/// <summary>Queries key names from CNG providers without opening a key or requesting user interaction.</summary>
internal static class WindowsDeviceInventory
{
    private const int Silent = 0x40;
    private const int MachineKey = 0x20;
    private const uint NoMoreItems = 0x8009002a;
    private const uint NoSmartCard = 0x8010000c;
    private const uint NoCardService = 0x8010001d;
    private const uint CardServiceStopped = 0x8010001e;
    private const uint NoReaders = 0x8010002e;
    private const uint DeviceNotFound = 0x80090035;
    private const uint NotSupported = 0x80090029;
    private const uint BadFlags = 0x80090009;
    private const string Kind = "windows-cng";
    internal const string DeviceNamePrefix = "vericairn-device-";

    [SupportedOSPlatform("windows")]
    internal static NativeDeviceInventory Read()
    {
        try
        {
            if (NCryptEnumStorageProviders(out int count, out IntPtr providers, Silent) != 0)
                return new([], [Kind]);
            try
            {
                var names = new List<string?>();
                for (int index = 0; index < count; index++)
                {
                    // The two NCryptProviderName pointers refer to the name and its descriptive comment.
                    names.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(providers, index * 2 * IntPtr.Size)));
                }
                return Inspect(names, ReadProvider);
            }
            finally
            {
                Free(providers);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return new([], [Kind]);
        }
    }

    internal static NativeDeviceInventory Inspect(IEnumerable<string?> providers, Func<string, (bool Readable, IReadOnlyList<string?> Names)> read)
    {
        var keys = new HashSet<LocalDeviceKey>();
        var unavailable = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? name in providers)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                unavailable.Add(Kind);
                continue;
            }

            (bool readable, IReadOnlyList<string?> names) = read(name);
            if (!readable) unavailable.Add($"{Kind} provider '{name}'");
            foreach (string? key in names)
            {
                if (NativeDeviceInventory.NamedDevice(key, DeviceNamePrefix) is string device)
                    keys.Add(new(device, Kind));
            }
        }
        return new([.. keys], [.. unavailable]);
    }

    private static (bool Readable, IReadOnlyList<string?> Names) ReadProvider(string name)
    {
        uint status = NCryptOpenStorageProvider(out IntPtr provider, name, 0);
        if (status != 0) return (Absent(status, name), []);
        try
        {
            var keys = new List<string?>();
            bool user = ReadKeys(provider, name, Silent, keys);
            bool machine = ReadKeys(provider, name, Silent | MachineKey, keys);
            return (user && machine, keys);
        }
        finally
        {
            _ = NCryptFreeObject(provider);
        }
    }

    private static bool ReadKeys(IntPtr provider, string providerName, int flags, List<string?> keys)
    {
        IntPtr state = IntPtr.Zero;
        try
        {
            while (true)
            {
                uint status = NCryptEnumKeys(provider, IntPtr.Zero, out IntPtr key, ref state, flags);
                try
                {
                    if (status != 0) return status == NoMoreItems || Absent(status, providerName)
                        || ((flags & MachineKey) != 0 && status is NotSupported or BadFlags);
                    if (key == IntPtr.Zero) return false;

                    // The first field of NCryptKeyName gives the name.
                    string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(key));
                    if (name is null) return false;
                    keys.Add(name);
                }
                finally
                {
                    Free(key);
                }
            }
        }
        finally
        {
            Free(state);
        }
    }

    private static bool Absent(uint status, string provider) =>
        provider == "Microsoft Smart Card Key Storage Provider" && status is NoSmartCard or NoCardService or CardServiceStopped or NoReaders
        || provider == "Microsoft Platform Crypto Provider" && status is DeviceNotFound or NotSupported;

    private static void Free(IntPtr buffer)
    {
        if (buffer != IntPtr.Zero) _ = NCryptFreeBuffer(buffer);
    }

#pragma warning disable SYSLIB1054 // Native handles and strings use runtime marshalling.
    [DllImport("ncrypt.dll")]
    private static extern uint NCryptEnumStorageProviders(out int count, out IntPtr providers, int flags);

    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint NCryptOpenStorageProvider(out IntPtr provider, string name, int flags);

    [DllImport("ncrypt.dll")]
    private static extern uint NCryptEnumKeys(IntPtr provider, IntPtr scope, out IntPtr key, ref IntPtr state, int flags);

    [DllImport("ncrypt.dll")]
    private static extern uint NCryptFreeBuffer(IntPtr buffer);

    [DllImport("ncrypt.dll")]
    private static extern uint NCryptFreeObject(IntPtr handle);
#pragma warning restore SYSLIB1054
}
