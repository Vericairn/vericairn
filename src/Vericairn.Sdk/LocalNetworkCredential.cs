// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Vericairn.Protocol;

namespace Vericairn.Sdk;

/// <summary>
/// The TLS client credential of a paired device on the local network, from 0.6.0: a certificate for a fresh P-256 key, under a
/// subject that names no device, issued, ECDSA with SHA-256, by the device's own key wherever that key is held. The runtime accepts
/// it only while the device's current key verifies it, so the key its pairing bound to the device record is what the client proves.
/// The TLS key is made afresh for each credential, which is replaced after a day; the device key signs once per credential. Where
/// the TLS key is held while in use depends on the platform's TLS: see <see cref="KeyStorage"/>.
/// </summary>
public sealed class LocalNetworkCredential : IDisposable
{
    /// <summary>How long a credential is valid.</summary>
    public static TimeSpan Validity { get; } = TimeSpan.FromHours(24);

    /// <summary>The subject and issuer of every credential, which names no device.</summary>
    public const string SubjectName = "CN=vericairn device";

    private static readonly TimeSpan RenewBefore = TimeSpan.FromHours(1);

    private readonly IRequestSigner signer;
    private readonly byte[] publicKey;
    private readonly TimeProvider time;
    private readonly TimeSpan backdate;
    private readonly object gate = new();
    private X509Certificate2? current;
    private X509Certificate2? previous;

    /// <summary>A credential issued by a device's key, whose public key (SubjectPublicKeyInfo) the device record names.</summary>
    public LocalNetworkCredential(IRequestSigner signer, byte[] publicKey)
        : this(signer, publicKey, TimeProvider.System)
    {
    }

    /// <summary>A credential issued by a device's key, renewed by the given clock.</summary>
    public LocalNetworkCredential(IRequestSigner signer, byte[] publicKey, TimeProvider time)
        : this(signer, publicKey, time, TimeSpan.FromMinutes(5))
    {
    }

    internal LocalNetworkCredential(IRequestSigner signer, byte[] publicKey, TimeProvider time, TimeSpan backdate)
    {
        this.signer = signer ?? throw new ArgumentNullException(nameof(signer));
        this.publicKey = publicKey ?? throw new ArgumentNullException(nameof(publicKey));
        this.time = time ?? throw new ArgumentNullException(nameof(time));
        this.backdate = backdate;
    }

    /// <summary>
    /// How a credential's TLS key is loaded for this platform's TLS. On Linux it stays in this process's memory. macOS's TLS uses a
    /// key only from a keychain, so .NET holds it in a temporary keychain file in the user's owner-only temporary directory, which
    /// disposing the certificate deletes; Windows' TLS does not use an ephemeral key, so it is held in the user's key store until the
    /// certificate is disposed. A process that ends without disposing it, in a crash, leaves that file or stored key behind: a key
    /// that authenticates TLS for a day and signs no request.
    /// </summary>
    public static X509KeyStorageFlags KeyStorage => OperatingSystem.IsLinux() ? X509KeyStorageFlags.EphemeralKeySet : X509KeyStorageFlags.DefaultKeySet;

    /// <summary>
    /// The certificate to present now, issued afresh when there is none or it expires within the hour. The one it replaces stays
    /// usable for a handshake that may have begun with it; the one before that is disposed, and its key with it.
    /// </summary>
    public X509Certificate2 Current()
    {
        lock (gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            if (current is null || new DateTimeOffset(current.NotAfter.ToUniversalTime()) - now < RenewBefore)
            {
                X509Certificate2 next = Issue(signer, publicKey, now, backdate);
                previous?.Dispose();
                previous = current;
                current = next;
            }

            return current;
        }
    }

    /// <summary>
    /// Issues a client certificate for a new TLS key, signed by the device's key: the subject and issuer are <see cref="SubjectName"/>,
    /// the validity is a day from a few minutes ago, and its key is usable only for client authentication.
    /// </summary>
    public static X509Certificate2 Issue(IRequestSigner signer, byte[] publicKey, DateTimeOffset now) =>
        Issue(signer, publicKey, now, TimeSpan.FromMinutes(5));

    private static X509Certificate2 Issue(IRequestSigner signer, byte[] publicKey, DateTimeOffset now, TimeSpan backdate)
    {
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(publicKey);
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // The same name for every device: a TLS 1.2 handshake shows the client certificate in clear, and the device is named only
        // inside the connection, by the requests it signs. What ties the certificate to the device is its signature by the device's key.
        var name = new X500DistinguishedName(SubjectName);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false));
        byte[] serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using X509Certificate2 certificate = request.Create(name, new DeviceKeySignature(signer, publicKey), now - backdate, now.Add(Validity), serial);
        using X509Certificate2 withKey = certificate.CopyWithPrivateKey(key);

        // A round trip through PKCS#12 gives the key the form each platform's TLS needs for a client certificate; where that puts
        // the key, in memory, a temporary keychain or the user's key store, is what KeyStorage says. Vericairn writes no file of it.
        byte[] pkcs12 = withKey.Export(X509ContentType.Pkcs12);
        try
        {
            return X509CertificateLoader.LoadPkcs12(pkcs12, null, KeyStorage);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs12);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            current?.Dispose();
            previous?.Dispose();
            current = null;
            previous = null;
        }
    }

    /// <summary>Signs a certificate with the device's key: SHA-256 of the to-be-signed bytes, signed where the key is held, in the DER form X.509 carries.</summary>
    private sealed class DeviceKeySignature(IRequestSigner signer, byte[] publicKey) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm)
        {
            if (hashAlgorithm != HashAlgorithmName.SHA256)
            {
                throw new ArgumentOutOfRangeException(nameof(hashAlgorithm), "A device key signs with SHA-256.");
            }

            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.10045.4.3.2");
            }

            return writer.Encode();
        }

        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm)
        {
            ArgumentNullException.ThrowIfNull(data);
            byte[] signature = signer.Sign(SHA256.HashData(data));
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteInteger(new BigInteger(signature.AsSpan(0, 32), isUnsigned: true, isBigEndian: true));
                writer.WriteInteger(new BigInteger(signature.AsSpan(32, 32), isUnsigned: true, isBigEndian: true));
            }

            return writer.Encode();
        }

        protected override PublicKey BuildPublicKey() => PublicKey.CreateFromSubjectPublicKeyInfo(publicKey, out _);
    }
}
