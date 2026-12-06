// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Text;
using Foundation;
using ObjCRuntime;
using Security;
using Vericairn.Records.Signing;

namespace Vericairn.Remote.iOS;

/// <summary>
/// Device keys generated inside this iPhone's or iPad's Secure Enclave: P-256, usable only on this device while it is unlocked,
/// never exported, never in a backup. Signing never exposes key bytes; the Secure Enclave signs the digest it is given. The request
/// store's keys sign without asking; the presence store's keys need the owner's presence (Face ID, Touch ID or the passcode) at every
/// signature, enforced by the Secure Enclave's access control, and exist only while the device has a passcode.
/// </summary>
public sealed class SecureEnclaveDeviceKeyStore : IAppDeviceKeyStore
{
    private readonly string tagPrefix;
    private readonly bool presence;

    /// <summary>The request store: keys that sign every request without asking for presence.</summary>
    public SecureEnclaveDeviceKeyStore()
        : this(presence: false)
    {
    }

    /// <summary>The request store, or with <paramref name="presence"/> the presence store, whose keys are kept apart under their own tags.</summary>
    public SecureEnclaveDeviceKeyStore(bool presence)
    {
        this.presence = presence;
        tagPrefix = presence ? "com.vericairn.remote.presence." : "com.vericairn.remote.device.";
    }

    /// <inheritdoc />
    public string Kind => DeviceKeyStores.IosSecureEnclaveKind;

    /// <inheritdoc />
    public bool Has(string deviceId)
    {
        using SecKey? key = Find(deviceId);
        return key is not null;
    }

    /// <inheritdoc />
    public byte[] Create(string deviceId)
    {
        if (Has(deviceId)) throw new InvalidOperationException($"This device already holds a key for device {deviceId}.");
        using var access = presence
            ? new SecAccessControl(SecAccessible.WhenPasscodeSetThisDeviceOnly, SecAccessControlCreateFlags.PrivateKeyUsage | SecAccessControlCreateFlags.UserPresence)
            : new SecAccessControl(SecAccessible.WhenUnlockedThisDeviceOnly, SecAccessControlCreateFlags.PrivateKeyUsage);
        var parameters = new SecKeyGenerationParameters
        {
            KeyType = SecKeyType.ECSecPrimeRandom,
            KeySizeInBits = 256,
            TokenID = SecTokenID.SecureEnclave,
            PrivateKeyAttrs = new SecKeyParameters { IsPermanent = true, ApplicationTag = Tag(deviceId), AccessControl = access },
        };
        using SecKey key = SecKey.CreateRandomKey(parameters, out NSError? error)
            ?? throw new InvalidOperationException($"The Secure Enclave did not create the key: {error?.LocalizedDescription ?? "no reason given"}.");
        return PublicKeyOf(key);
    }

    /// <inheritdoc />
    public byte[]? PublicKey(string deviceId)
    {
        using SecKey? key = Find(deviceId);
        return key is null ? null : PublicKeyOf(key);
    }

    /// <inheritdoc />
    public byte[] Sign(string deviceId, ReadOnlySpan<byte> digest)
    {
        if (digest.Length != 32) throw new ArgumentException("A device signs a 32-byte digest.", nameof(digest));
        // The system's presence prompt blocks the signing thread until the person answers, so it is never the interface's thread.
        if (presence && NSThread.IsMain) throw new InvalidOperationException("A presence key does not sign on the interface's thread.");
        using SecKey key = Find(deviceId) ?? throw new InvalidOperationException($"This device holds no key for device {deviceId}.");
        using NSData data = NSData.FromArray(digest.ToArray());
        // From 0.9.5 (REMOTE-16): a presence prompt starts only as a step of the signing review that asked for it, and its answer
        // completes the signature only while that review is live. The system call blocks for the prompt, so it runs just after the
        // start step rather than inside it; iOS cancels its own prompt when Remote leaves the foreground, and a revocation while the
        // prompt is up discards what it returns.
        using var nativePresence = new RemoteNativePresence(static () => { });
        if (presence && !nativePresence.TryStart(static () => { })) throw new InvalidOperationException(RemoteNativePresence.StoppedMessage);
        using NSData signature = key.CreateSignature(SecKeyAlgorithm.EcdsaSignatureDigestX962Sha256, data, out NSError? error)
            ?? throw new InvalidOperationException($"The Secure Enclave did not sign: {error?.LocalizedDescription ?? "no reason given"}.");
        byte[] signed = PhoneKeyEncoding.P1363FromDer(signature.ToArray());
        if (presence && !nativePresence.TryComplete(static () => { })) throw new InvalidOperationException(RemoteNativePresence.StoppedMessage);
        return signed;
    }

    /// <inheritdoc />
    public void Remove(string deviceId)
    {
        using var query = new SecRecord(SecKind.Key) { ApplicationTag = Tag(deviceId), KeyClass = SecKeyClass.Private };
        SecStatusCode status = SecKeyChain.Remove(query);
        if (status is not (SecStatusCode.Success or SecStatusCode.ItemNotFound)) throw new InvalidOperationException($"The key of device {deviceId} was not removed: {status}.");
    }

    /// <inheritdoc />
    public void RemoveAll()
    {
        // Ask for keychain metadata only. QueryAsRecord also requests key data, which Secure Enclave keys do not export.
        using var record = new SecRecord(SecKind.Key) { KeyClass = SecKeyClass.Private };
        using NSDictionary parameters = record.ToDictionary();
        using var query = NSMutableDictionary.FromDictionary(parameters);
        IntPtr security = Dlfcn.dlopen(Constants.SecurityLibrary, 0);
        if (security == IntPtr.Zero) throw new InvalidOperationException("Could not open the Keychain to clear Remote's keys.");
        try
        {
            using var enabled = NSNumber.FromBoolean(true);
            query[SecurityConstant("kSecReturnAttributes")] = enabled;
            query[SecurityConstant("kSecMatchLimit")] = SecurityConstant("kSecMatchLimitAll");
            NSString applicationTagKey = SecurityConstant("kSecAttrApplicationTag");
            SecStatusCode status = SecItemCopyMatching(query.Handle, out IntPtr result);
            if (status == SecStatusCode.ItemNotFound) return;
            if (status != SecStatusCode.Success) throw new InvalidOperationException($"The Keychain could not list Remote's keys: {status}.");
            using NSArray items = Runtime.GetNSObject<NSArray>(result, owns: true)
                ?? throw new InvalidOperationException("The Keychain did not return the requested key attributes.");
            for (nuint index = 0; index < items.Count; index++)
            {
                if (items.GetItem<NSDictionary>(index)?[applicationTagKey] is not NSData tag) continue;
                string applicationTag = Encoding.UTF8.GetString(tag.ToArray());
                if (applicationTag.StartsWith(tagPrefix, StringComparison.Ordinal))
                    Remove(applicationTag[tagPrefix.Length..]);
            }
        }
        finally { _ = Dlfcn.dlclose(security); }

        NSString SecurityConstant(string name) => Dlfcn.GetStringConstant(security, name)
            ?? throw new InvalidOperationException($"Keychain metadata constant {name} was unavailable.");
    }

    [DllImport(Constants.SecurityLibrary)]
    private static extern SecStatusCode SecItemCopyMatching(IntPtr query, out IntPtr result);

    /// <summary>Rotating a phone's key is not built yet: pair the phone again instead.</summary>
    public void Promote(string keyId, string deviceId) =>
        throw new NotSupportedException("Rotating a phone's device key is not built yet; pair the phone again, and revoke the old device.");

    private NSData Tag(string deviceId) => NSData.FromString(tagPrefix + deviceId, NSStringEncoding.UTF8);

    private SecKey? Find(string deviceId)
    {
        using var query = new SecRecord(SecKind.Key) { ApplicationTag = Tag(deviceId), KeyClass = SecKeyClass.Private };
        return SecKeyChain.QueryAsConcreteType(query, out SecStatusCode status) is SecKey key && status == SecStatusCode.Success ? key : null;
    }

    private static byte[] PublicKeyOf(SecKey privateKey)
    {
        using SecKey publicKey = privateKey.GetPublicKey() ?? throw new InvalidOperationException("The Secure Enclave gave no public key.");
        using NSData point = publicKey.GetExternalRepresentation(out NSError? error)
            ?? throw new InvalidOperationException($"The public key could not be read: {error?.LocalizedDescription ?? "no reason given"}.");
        return PhoneKeyEncoding.SubjectPublicKeyInfo(point.ToArray());
    }
}
