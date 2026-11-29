// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Vericairn.Records.Signing;

/// <summary>Holds a device's private signing key so that signing never exposes the key bytes to the caller.</summary>
public interface IDeviceKeyStore
{
    /// <summary>Custody kind recorded in device records: how strongly the key is held on this platform.</summary>
    string Kind { get; }

    /// <summary>True when this machine holds the key of the device.</summary>
    bool Has(string deviceId);

    /// <summary>Creates a new key for the device and returns its public key as SubjectPublicKeyInfo bytes.</summary>
    byte[] Create(string deviceId);

    /// <summary>The device's public key as SubjectPublicKeyInfo bytes, when held.</summary>
    byte[]? PublicKey(string deviceId);

    /// <summary>Signs a 32-byte digest with the device key (IEEE P1363 fixed-field signature, 64 bytes).</summary>
    byte[] Sign(string deviceId, ReadOnlySpan<byte> digest);

    /// <summary>
    /// From 0.9.3 (FIX-124): signs as <see cref="Sign(string, ReadOnlySpan{byte})"/> does, and a store that asks its owner's presence shows
    /// <paramref name="reason"/> in its prompt: which signature of how many it is and what it signs, held to <see cref="PresenceReason.Text"/>.
    /// A store that asks nobody ignores it.
    /// </summary>
    byte[] Sign(string deviceId, ReadOnlySpan<byte> digest, string reason) => Sign(deviceId, digest);

    /// <summary>
    /// From 0.9.4 (ID-16): signs a record whose compact canonical bytes are <paramref name="content"/> and whose content hash is
    /// <paramref name="digest"/>. A store that reads what it signs, as the Secure Enclave helper's sign-record does, hashes the record itself;
    /// every other store signs the digest as <see cref="Sign(string, ReadOnlySpan{byte}, string)"/> does, or without a reason as
    /// <see cref="Sign(string, ReadOnlySpan{byte})"/> does when none is given.
    /// </summary>
    byte[] SignRecord(string deviceId, ReadOnlySpan<byte> content, ReadOnlySpan<byte> digest, string? reason) => reason is null ? Sign(deviceId, digest) : Sign(deviceId, digest, reason);

    /// <summary>Removes the key; the device record stays and is revoked separately.</summary>
    void Remove(string deviceId);

    /// <summary>
    /// Makes the key held under <paramref name="keyId"/> the key of the device, replacing any it had: a rotation creates the new key
    /// under its revision's id, and once the revision is recorded the key takes the device's place, so lookups stay by identity.
    /// </summary>
    void Promote(string keyId, string deviceId);
}

/// <summary>A device-key store that can clear its own namespace for sign-out on a shared device.</summary>
public interface IAppDeviceKeyStore : IDeviceKeyStore
{
    /// <summary>Removes every device key in this store's namespace, including keys without connection records.</summary>
    void RemoveAll();
}

/// <summary>Chooses the key store for this platform.</summary>
public static class DeviceKeyStores
{
    /// <summary>Custody kinds a device record of record format 1 may claim.</summary>
    public static readonly ImmutableArray<string> Kinds = ["windows-cng", "macos-keychain", "linux-secret-service", "file-owner-only"];

    /// <summary>The custody of a recovery device's key: exported once when it was made, encrypted with its owner's passphrase, and kept off every machine.</summary>
    public const string OfflineKind = "offline";

    /// <summary>The custody of a phone key generated in an iPhone's or iPad's Secure Enclave: usable only on that device while it is unlocked, never exported or backed up.</summary>
    public const string IosSecureEnclaveKind = "ios-secure-enclave";

    /// <summary>The custody of a phone key generated in Android Keystore: never exported; hardware-backed where the device provides it.</summary>
    public const string AndroidKeystoreKind = "android-keystore";

    /// <summary>
    /// Custody kinds a device record of record format 2 may claim: format 1's, the macOS Secure Enclave, a recovery key kept offline, and,
    /// from 0.9.0, a phone's Secure Enclave or Android Keystore.
    /// </summary>
    public static readonly ImmutableArray<string> Format2Kinds = [.. Kinds, SecureEnclaveCustody.Kind, OfflineKind, IosSecureEnclaveKind, AndroidKeystoreKind];

    /// <summary>The longest a store waits for its owner's presence at one signature; clients observe writes for longer (ClientOperation.EffectDeadline).</summary>
    internal static readonly TimeSpan PresenceWait = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Custody kinds that can enforce their owner's presence at every signature: the macOS Secure Enclave and, from 0.9.0, a phone key
    /// made in an iPhone's Secure Enclave with user presence or in Android Keystore with per-use authentication (Remote's presence key).
    /// A phone's request key in the same custody is made without presence and records presence none.
    /// </summary>
    public static readonly ImmutableArray<string> PresenceKinds = [SecureEnclaveCustody.Kind, IosSecureEnclaveKind, AndroidKeystoreKind];

    /// <summary>Whether a new device needs its owner's presence when nobody says: a person's does wherever its custody enforces it; an agent's or a service's never does.</summary>
    public static bool PresenceByDefault(bool person, string custodyKind) => person && PresenceKinds.IndexOf(custodyKind) >= 0;

    /// <summary>
    /// The strongest store this machine offers: CNG on Windows, where no key file exists; on a Mac with a Secure Enclave and the
    /// helper, the enclave (only when <paramref name="enclave"/> allows it, since record format 1 cannot name it); on Linux, the secret
    /// service where one runs; else an owner-only file. A Mac whose helper fails its availability check refuses the choice of custody.
    /// </summary>
    public static IDeviceKeyStore Default(bool presence = false, bool enclave = true)
    {
        if (OperatingSystem.IsWindows())
        {
            return new CngKeyStore();
        }

        if (OperatingSystem.IsMacOS() && enclave && Enclave(presence) is { } secure)
        {
            return secure;
        }

        if (OperatingSystem.IsLinux() && SecretServiceKeyStore.Available())
        {
            return new SecretServiceKeyStore(VericairnHome.Path());
        }

        return new FileKeyStore(VericairnHome.Path());
    }

    /// <summary>A store by custody name: default, cng, secure-enclave, secret-service or file; presence only where the custody enforces it.</summary>
    public static IDeviceKeyStore Named(string? custody, bool presence = false, bool enclave = true)
    {
        IDeviceKeyStore store = custody switch
        {
            null or "" or "default" => Default(presence, enclave),
            "file" or "file-owner-only" => new FileKeyStore(VericairnHome.Path()),
            "cng" or "windows-cng" when OperatingSystem.IsWindows() => new CngKeyStore(),
            "cng" or "windows-cng" => throw new PlatformNotSupportedException("CNG custody exists on Windows only."),
            "secure-enclave" or SecureEnclaveCustody.Kind when OperatingSystem.IsMacOS() && Enclave(presence) is { } secure => secure,
            "secure-enclave" or SecureEnclaveCustody.Kind => throw new PlatformNotSupportedException($"Secure Enclave custody needs a Mac with a Secure Enclave and the {SecureEnclaveCustody.HelperName} helper beside the command line."),
            "secret-service" or SecretServiceCustody.Kind when OperatingSystem.IsLinux() && SecretServiceKeyStore.Available() => new SecretServiceKeyStore(VericairnHome.Path()),
            "secret-service" or SecretServiceCustody.Kind => throw new PlatformNotSupportedException($"Secret-service custody needs Linux with a running secret service and {SecretServiceCustody.Tool} (libsecret)."),
            _ => throw new ArgumentException($"Unknown custody '{custody}'. Use file, secure-enclave on a Mac, secret-service on Linux, or cng on Windows.", nameof(custody)),
        };
        if (presence && PresenceKinds.IndexOf(store.Kind) < 0)
        {
            throw new ArgumentException($"{store.Kind} custody cannot enforce its owner's presence, and custody never claims presence it cannot enforce.", nameof(presence));
        }

        return store;
    }

    [SupportedOSPlatform("macos")]
    private static SecureEnclaveKeyStore? Enclave(bool presence)
    {
        string? helper = SecureEnclaveCustody.HelperPath();
        return SecureEnclaveKeyStore.Probe(helper) switch
        {
            true => new SecureEnclaveKeyStore(VericairnHome.Path(), presence, helper),
            false => null,
            null => throw EnclaveHelperCheck.Refuse(EnclaveHelperReport.FailedAvailability.Description),
        };
    }

    // In-process integration tests supply their own stores, including on Windows where Has queries CNG.
    internal static Func<IReadOnlyList<IDeviceKeyStore>>? AllOverride { get; set; }

    /// <summary>Every store that could hold keys on this machine; a lookup by device asks each in turn, and none of them opens a keyring to answer.</summary>
    public static IReadOnlyList<IDeviceKeyStore> All()
    {
        if (AllOverride is { } stores) return stores();

        if (OperatingSystem.IsWindows())
        {
            return [new CngKeyStore(), new FileKeyStore(VericairnHome.Path())];
        }

        if (OperatingSystem.IsMacOS() && SecureEnclaveCustody.HelperPath() is not null)
        {
            return [new FileKeyStore(VericairnHome.Path()), new SecureEnclaveKeyStore(VericairnHome.Path())];
        }

        if (OperatingSystem.IsLinux())
        {
            return [new FileKeyStore(VericairnHome.Path()), new SecretServiceKeyStore(VericairnHome.Path())];
        }

        return [new FileKeyStore(VericairnHome.Path())];
    }
}

/// <summary>Keys as PKCS#8 files readable by the owner only. The weakest custody: a copied file is usable; recorded as such.</summary>
public sealed class FileKeyStore : IAppDeviceKeyStore
{
    private readonly string directory;

    /// <summary>Creates a store under the given home directory.</summary>
    public FileKeyStore(string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        directory = Path.Combine(home, "keys");
    }

    /// <inheritdoc />
    public string Kind => "file-owner-only";

    /// <inheritdoc />
    public bool Has(string deviceId) => File.Exists(PathOf(deviceId));

    /// <inheritdoc />
    public byte[] Create(string deviceId)
    {
        // The home holding the keys is made owner-only too, as every opening of an estate makes it.
        OwnerOnlyState.CreateDirectory(directory, Path.GetDirectoryName(directory));

        string path = PathOf(deviceId);
        if (File.Exists(path))
        {
            throw new InvalidOperationException($"A key for device {deviceId} already exists here.");
        }

        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] secret = key.ExportPkcs8PrivateKey();
        try
        {
            using (FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(secret);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        return key.ExportSubjectPublicKeyInfo();
    }

    /// <inheritdoc />
    public void Promote(string keyId, string deviceId)
    {
        string from = PathOf(keyId);
        if (!File.Exists(from))
        {
            throw new InvalidOperationException($"This machine holds no key {keyId} to promote.");
        }

        File.Move(from, PathOf(deviceId), overwrite: true);
    }

    /// <inheritdoc />
    public byte[]? PublicKey(string deviceId)
    {
        using ECDsa? key = Load(deviceId);
        return key?.ExportSubjectPublicKeyInfo();
    }

    /// <inheritdoc />
    public byte[] Sign(string deviceId, ReadOnlySpan<byte> digest)
    {
        using ECDsa key = Load(deviceId) ?? throw new InvalidOperationException($"This machine holds no key for device {deviceId}.");
        return key.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <inheritdoc />
    public void Remove(string deviceId)
    {
        string path = PathOf(deviceId);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>Removes every key in this store's directory. Use an app-private home when this serves as an app key store.</summary>
    public void RemoveAll()
    {
        if (!Directory.Exists(directory)) return;
        foreach (string path in Directory.EnumerateFiles(directory, "*.p8"))
            File.Delete(path);
    }

    private ECDsa? Load(string deviceId)
    {
        string path = PathOf(deviceId);
        if (!File.Exists(path))
        {
            return null;
        }

        byte[] secret = File.ReadAllBytes(path);
        try
        {
            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(secret, out _);
            return key;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private string PathOf(string deviceId)
    {
        if (!Identity.Ulid.IsValid(deviceId))
        {
            throw new ArgumentException("A device id is a ULID.", nameof(deviceId));
        }

        return Path.Combine(directory, deviceId + ".p8");
    }
}

/// <summary>Keys in the Windows software key storage provider, non-exportable: no key file exists to copy.</summary>
[SupportedOSPlatform("windows")]
public sealed class CngKeyStore : IDeviceKeyStore
{
    private const string Prefix = WindowsDeviceInventory.DeviceNamePrefix;
    private readonly string aliases;

    /// <summary>Creates the store; rotated devices keep the name of their current key in an alias file under the home directory.</summary>
    public CngKeyStore(string? home = null)
    {
        aliases = Path.Combine(home ?? VericairnHome.Path(), "keys");
    }

    /// <inheritdoc />
    public string Kind => "windows-cng";

    /// <inheritdoc />
    public bool Has(string deviceId) => CngKey.Exists(Name(deviceId), CngProvider.MicrosoftSoftwareKeyStorageProvider);

    /// <inheritdoc />
    public byte[] Create(string deviceId)
    {
        if (Has(deviceId))
        {
            throw new InvalidOperationException($"A key for device {deviceId} already exists here.");
        }

        var parameters = new CngKeyCreationParameters
        {
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing,
            Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
        };
        using CngKey key = CngKey.Create(CngAlgorithm.ECDsaP256, Name(deviceId), parameters);
        using var ecdsa = new ECDsaCng(key);
        return ecdsa.ExportSubjectPublicKeyInfo();
    }

    /// <inheritdoc />
    public byte[]? PublicKey(string deviceId)
    {
        if (!Has(deviceId))
        {
            return null;
        }

        using CngKey key = CngKey.Open(Name(deviceId), CngProvider.MicrosoftSoftwareKeyStorageProvider);
        using var ecdsa = new ECDsaCng(key);
        return ecdsa.ExportSubjectPublicKeyInfo();
    }

    /// <inheritdoc />
    public byte[] Sign(string deviceId, ReadOnlySpan<byte> digest)
    {
        if (!Has(deviceId))
        {
            throw new InvalidOperationException($"This machine holds no key for device {deviceId}.");
        }

        using CngKey key = CngKey.Open(Name(deviceId), CngProvider.MicrosoftSoftwareKeyStorageProvider);
        using var ecdsa = new ECDsaCng(key);
        return ecdsa.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <inheritdoc />
    public void Remove(string deviceId)
    {
        if (Has(deviceId))
        {
            using CngKey key = CngKey.Open(Name(deviceId), CngProvider.MicrosoftSoftwareKeyStorageProvider);
            key.Delete();
        }

        // File.Delete tolerates a missing file but not a missing directory, and a device never rotated has no alias directory.
        string alias = AliasOf(deviceId);
        if (File.Exists(alias))
        {
            File.Delete(alias);
        }
    }

    /// <inheritdoc />
    public void Promote(string keyId, string deviceId)
    {
        string promoted = Prefix + Valid(keyId);
        if (!CngKey.Exists(promoted, CngProvider.MicrosoftSoftwareKeyStorageProvider))
        {
            throw new InvalidOperationException($"This machine holds no key {keyId} to promote.");
        }

        string current = Name(deviceId);
        if (current != promoted && CngKey.Exists(current, CngProvider.MicrosoftSoftwareKeyStorageProvider))
        {
            using CngKey previous = CngKey.Open(current, CngProvider.MicrosoftSoftwareKeyStorageProvider);
            previous.Delete();
        }

        Directory.CreateDirectory(aliases);
        File.WriteAllText(AliasOf(deviceId), keyId);
    }

    /// <summary>The CNG name of a device's current key: its own, or the one its alias names after a rotation.</summary>
    private string Name(string deviceId)
    {
        string alias = AliasOf(deviceId);
        return Prefix + (File.Exists(alias) ? Valid(File.ReadAllText(alias).Trim()) : deviceId);
    }

    private string AliasOf(string deviceId) => Path.Combine(aliases, Valid(deviceId) + ".cng");

    private static string Valid(string deviceId) => Identity.Ulid.IsValid(deviceId) ? deviceId : throw new ArgumentException("A device id is a ULID.", nameof(deviceId));
}
