// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Vericairn.Records.Identity;

namespace Vericairn.Records.Signing;

/// <summary>Reads signing item attributes from the macOS keychains, without returning key bytes or asking for presence.</summary>
internal static class MacDeviceInventory
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Kind = "macos-keychain";
    private const int ItemNotFound = -25300;
    private const int MissingEntitlement = -34018;
    private const uint Utf8 = 0x08000100;
    private static readonly Lazy<IntPtr> security = new(() => NativeLibrary.Load(Security));
    private static readonly Lazy<IntPtr> coreFoundation = new(() => NativeLibrary.Load(CoreFoundation));
    private static readonly string[] prefixes = ["Vericairn device key ", "vericairn-device-", "com.vericairn.device.", "com.vericairn.remote.device.", "com.vericairn.remote.presence."];

    [SupportedOSPlatform("macos")]
    internal static NativeDeviceInventory Read()
    {
        var keys = new HashSet<LocalDeviceKey>();
        bool complete = true;
        try
        {
            foreach (bool dataProtection in new[] { false, true })
            {
                complete &= ReadItems(keys, "kSecClassKey", dataProtection);
                complete &= ReadItems(keys, "kSecClassGenericPassword", dataProtection);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            complete = false;
        }
        return new([.. keys], complete ? [] : [Kind]);
    }

    private static bool ReadItems(HashSet<LocalDeviceKey> keys, string kind, bool dataProtection)
    {
        IntPtr query = CFDictionaryCreateMutable(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero);
        if (query == IntPtr.Zero) return false;
        try
        {
            AddConstant(query, "kSecClass", kind);
            AddConstant(query, "kSecMatchLimit", "kSecMatchLimitAll");
            AddConstant(query, "kSecUseAuthenticationUI", "kSecUseAuthenticationUIFail");
            IntPtr yes = Constant(coreFoundation.Value, "kCFBooleanTrue");
            CFDictionarySetValue(query, Attribute("kSecReturnAttributes"), yes);
            if (dataProtection)
                CFDictionarySetValue(query, Attribute("kSecUseDataProtectionKeychain"), yes);
            if (kind == "kSecClassKey")
                AddConstant(query, "kSecAttrKeyClass", "kSecAttrKeyClassPrivate");

            int status = SecItemCopyMatching(query, out IntPtr result);
            try
            {
                // Data-protection groups to which this process has no entitlement are not usable by this process.
                if (status == ItemNotFound || dataProtection && status == MissingEntitlement) return true;
                if (status != 0 || result == IntPtr.Zero) return false;
                if (CFGetTypeID(result) == CFDictionaryGetTypeID())
                {
                    AddItem(keys, result);
                    return true;
                }
                if (CFGetTypeID(result) != CFArrayGetTypeID()) return false;
                nint count = CFArrayGetCount(result);
                for (nint index = 0; index < count; index++)
                {
                    IntPtr item = CFArrayGetValueAtIndex(result, index);
                    if (item == IntPtr.Zero || CFGetTypeID(item) != CFDictionaryGetTypeID()) return false;
                    AddItem(keys, item);
                }
                return true;
            }
            finally
            {
                if (result != IntPtr.Zero) CFRelease(result);
            }
        }
        finally
        {
            CFRelease(query);
        }
    }

    private static void AddItem(HashSet<LocalDeviceKey> keys, IntPtr item)
    {
        string? device = DeviceFromAttributes(
            Text(item, "kSecAttrService"),
            Text(item, "kSecAttrAccount"),
            Text(item, "kSecAttrLabel"),
            Text(item, "kSecAttrApplicationTag"));
        if (device is not null) keys.Add(new(device, Kind));
    }

    internal static string? DeviceFromAttributes(string? service, string? account, string? label, string? tag)
    {
        if (service is not null && (service.Equals("vericairn", StringComparison.OrdinalIgnoreCase)
            || service.Equals("com.vericairn.device", StringComparison.OrdinalIgnoreCase)) && Ulid.IsValid(account))
            return account;
        return new[] { service, account, label, tag }.SelectMany(name => prefixes.Select(prefix => NativeDeviceInventory.NamedDevice(name, prefix)))
            .FirstOrDefault(device => device is not null);
    }

    private static string? Text(IntPtr dictionary, string name)
    {
        IntPtr value = CFDictionaryGetValue(dictionary, Attribute(name));
        if (value == IntPtr.Zero) return null;
        nuint type = CFGetTypeID(value);
        if (type == CFStringGetTypeID())
        {
            byte[] buffer = new byte[512];
            return CFStringGetCString(value, buffer, buffer.Length, Utf8) ? Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0)) : null;
        }
        if (type != CFDataGetTypeID() || CFDataGetLength(value) is not (> 0 and <= 512)) return null;
        byte[] bytes = new byte[(int)CFDataGetLength(value)];
        Marshal.Copy(CFDataGetBytePtr(value), bytes, 0, bytes.Length);
        return Encoding.UTF8.GetString(bytes);
    }

    private static IntPtr Constant(IntPtr library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
    private static IntPtr Attribute(string name) => Constant(security.Value, name);
    private static void AddConstant(IntPtr query, string name, string value) => CFDictionarySetValue(query, Attribute(name), Attribute(value));

#pragma warning disable SYSLIB1054 // CoreFoundation values are native references and byte buffers.
    [DllImport(Security)]
    private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keyCallbacks, IntPtr valueCallbacks);

    [DllImport(CoreFoundation)]
    private static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);

    [DllImport(CoreFoundation)]
    private static extern nuint CFGetTypeID(IntPtr value);

    [DllImport(CoreFoundation)]
    private static extern nuint CFDictionaryGetTypeID();

    [DllImport(CoreFoundation)]
    private static extern nuint CFArrayGetTypeID();

    [DllImport(CoreFoundation)]
    private static extern nint CFArrayGetCount(IntPtr array);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);

    [DllImport(CoreFoundation)]
    private static extern nuint CFStringGetTypeID();

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFStringGetCString(IntPtr value, [Out] byte[] buffer, nint size, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern nuint CFDataGetTypeID();

    [DllImport(CoreFoundation)]
    private static extern nint CFDataGetLength(IntPtr data);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDataGetBytePtr(IntPtr data);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);
#pragma warning restore SYSLIB1054
}
