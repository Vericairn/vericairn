// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Text;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Vericairn.Records.Authoring;

/// <summary>Reads Remote's application identity from Android Key Attestation.</summary>
internal static class AndroidAttestationApplication
{
    internal const string KeyDescriptionOid = "1.3.6.1.4.1.11129.2.1.17";

    // A release changes these public certificate fingerprints when it changes the Remote signing keys.
    internal const string ReleaseSignerSha256 = "sha256:e9c29327ae070e48dc78ff5708c8abf51745365cc462e676596c66f4f2a3af9a";
    internal const string DevelopmentSignerSha256 = "sha256:c945e31c969021d7843298af7db187719760a66704431ad387d0344b3a2c2155";

    internal const int ApplicationId = 709;
    private static readonly Asn1Tag ApplicationIdTag = new(TagClass.ContextSpecific, ApplicationId, isConstructed: true);
    private static readonly byte[] RemotePackageUtf8 = Encoding.UTF8.GetBytes(AndroidAttestationEvidence.RemotePackage);

    // The phone needs the same classification before signing its device body. Only the runtime
    // verifies trust in these claims, including the key, challenge, chain and hardware policy.
    internal static bool HasSigner(IReadOnlyList<string> certificates, string digest)
    {
        if (certificates.Count == 0 || certificates[0] is not { Length: > 0 and <= AndroidAttestationEvidence.MaxCertificateText } leafText
            || !Base64Url.IsValid(leafText)) return false;

        try
        {
            using X509Certificate2 leaf = X509CertificateLoader.LoadCertificate(Base64Url.DecodeFromChars(leafText));
            if (leaf.Extensions[KeyDescriptionOid] is not { } extension) return false;
            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER);
            AsnReader description = reader.ReadSequence();
            // Skip the version, security level, key version, key security level, nonce and unique id.
            for (int index = 0; index < 6; index++) description.ReadEncodedValue();
            AsnReader software = description.ReadSequence();
            while (software.HasData)
            {
                Asn1Tag tag = software.PeekTag();
                ReadOnlyMemory<byte> encoded = software.ReadEncodedValue();
                if (tag == ApplicationIdTag)
                    return Read(encoded, out _, out string[] digests) && digests.Contains(digest, StringComparer.Ordinal);
            }
            return false;
        }
        catch (Exception error) when (error is CryptographicException or AsnContentException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool Read(ReadOnlyMemory<byte> encoded, out long packageVersion, out string[] signingDigests)
    {
        packageVersion = 0;
        signingDigests = [];
        var reader = new AsnReader(encoded, AsnEncodingRules.DER);
        AsnReader wrapper = reader.ReadSequence(ApplicationIdTag);
        var embedded = new AsnReader(wrapper.ReadOctetString(), AsnEncodingRules.DER);
        AsnReader application = embedded.ReadSequence();
        AsnReader packages = application.ReadSetOf();
        AsnReader package = packages.ReadSequence();
        if (!package.ReadOctetString().AsSpan().SequenceEqual(RemotePackageUtf8)
            || !package.TryReadInt64(out packageVersion) || packageVersion is < 1 or > 9_007_199_254_740_991) return false;
        package.ThrowIfNotEmpty();
        packages.ThrowIfNotEmpty();

        AsnReader signatures = application.ReadSetOf();
        var digests = new SortedSet<string>(StringComparer.Ordinal);
        while (signatures.HasData)
        {
            byte[] digest = signatures.ReadOctetString();
            if (digest.Length != 32 || digests.Count == AndroidAttestationEvidence.MaxSigningDigests || !digests.Add("sha256:" + Convert.ToHexStringLower(digest))) return false;
        }
        application.ThrowIfNotEmpty();
        embedded.ThrowIfNotEmpty();
        wrapper.ThrowIfNotEmpty();
        reader.ThrowIfNotEmpty();
        signingDigests = digests.ToArray();
        return signingDigests.Length > 0;
    }
}
