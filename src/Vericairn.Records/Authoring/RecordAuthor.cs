// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Canonical;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Records.Authoring;

/// <summary>What a new record should contain.</summary>
/// <param name="Type">Record type.</param>
/// <param name="By">Authoring principal id.</param>
/// <param name="Body">Type-specific body (an object).</param>
/// <param name="Subject">Optional subject reference.</param>
/// <param name="Supersedes">Optional predecessor id.</param>
/// <param name="At">Authoring time; now when omitted.</param>
/// <param name="Id">Explicit id; generated when omitted (only the root operator principal needs one).</param>
/// <param name="Format">The record format to write; the writer of an estate passes the estate's own format, and format 1 is the default.</param>
public sealed record RecordDraft(string Type, string By, JsonElement Body, RecordReference? Subject = null, string? Supersedes = null, DateTimeOffset? At = null, string? Id = null, long? Format = null)
{
    /// <summary>From 0.9.7 (FIX-201): the bytes the record pins that the estate stores with it, and only when the record is stored.</summary>
    internal ImmutableArray<byte[]> Objects { get; init; } = [];

    /// <summary>From 0.9.7 (CODE-179): whether the runtime's own release submission, resumption or observation prepared the record, and no person or client wrote its body.</summary>
    internal bool Submitted { get; init; }
}

/// <summary>A record ready to be written.</summary>
/// <param name="RelativePath">Where it belongs in the estate repository.</param>
/// <param name="Bytes">Canonical pretty file bytes.</param>
/// <param name="Envelope">The parsed envelope.</param>
public sealed record AuthoredRecord(string RelativePath, byte[] Bytes, RecordEnvelope Envelope)
{
    /// <summary>From 0.9.7 (FIX-201): the bytes the draft pins, stored with the record.</summary>
    internal ImmutableArray<byte[]> Objects { get; init; } = [];
}

/// <summary>Creates records in canonical form with their hash.</summary>
public static class RecordAuthor
{
    /// <summary>Builds the canonical bytes of a new record, signed by the device when a signer is given.</summary>
    public static AuthoredRecord Create(RecordDraft draft, IRecordSigner? signer = null) => Create(draft, signer is null ? [] : [signer]);

    /// <summary>Builds the canonical bytes of a new record signed by every signer, in order; a key rotation is signed by the old key and the new one.</summary>
    public static AuthoredRecord Create(RecordDraft draft, IReadOnlyList<IRecordSigner> signers)
    {
        ArgumentNullException.ThrowIfNull(signers);
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Body.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The body must be a JSON object.", nameof(draft));
        }

        long format = draft.Format ?? RecordFormats.First;
        if (format < RecordFormats.First || format > RecordFormats.Current)
        {
            throw new ArgumentException($"This build writes record formats {RecordFormats.First} to {RecordFormats.Current}, not {format}.", nameof(draft));
        }

        // Times are whole seconds. Generated identifiers increase in this process's generation order, even in one millisecond or
        // during clock rollback. Across processes they are only deterministic tie-breaks, never evidence of causal order.
        DateTimeOffset moment = draft.At ?? DateTimeOffset.UtcNow;
        string at = RecordParser.FormatTimestamp(moment);
        string id = draft.Id ?? Ulid.NewUlid(moment).Value;
        var envelope = new JsonObject
        {
            ["format"] = RecordFormats.Identifier(format),
            ["type"] = draft.Type,
            ["id"] = id,
            ["at"] = at,
            ["by"] = draft.By,
            ["body"] = JsonNode.Parse(draft.Body.GetRawText()),
        };
        if (draft.Subject is not null)
        {
            var subject = new JsonObject { ["type"] = draft.Subject.Type, ["id"] = draft.Subject.Id };
            if (draft.Subject.Hash is not null)
            {
                subject["hash"] = draft.Subject.Hash;
            }

            envelope["subject"] = subject;
        }

        if (draft.Supersedes is not null)
        {
            envelope["supersedes"] = draft.Supersedes;
        }

        byte[] content;
        using (JsonDocument unhashed = JsonDocument.Parse(envelope.ToJsonString()))
        {
            content = CanonicalJson.SerializeUtf8(unhashed.RootElement, RecordParser.HashExcludedKeys);
        }

        string hash = ContentHash.Sha256(content);
        envelope["hash"] = hash;
        if (signers.Count > 0)
        {
            // From 0.9.4 (ID-16) a signer that reads what it signs is handed the record's canonical bytes beside their digest.
            byte[] digest = RecordSigning.Digest(hash);
            envelope["signatures"] = new JsonArray(signers.Select(s => s is IRecordContentSigner reader ? reader.SignRecord(content, digest) : s.Sign(digest))
                .Select(s => (JsonNode)new JsonObject { ["algorithm"] = s.Algorithm, ["device"] = s.Device, ["signature"] = s.Signature }).ToArray());
        }

        byte[] bytes;
        using (JsonDocument hashed = JsonDocument.Parse(envelope.ToJsonString()))
        {
            bytes = CanonicalJson.SerializePrettyUtf8(hashed.RootElement);
        }

        var findings = new FindingList();
        RecordEnvelope parsed = RecordParser.Parse(bytes, "(new record)", findings) ?? throw new InvalidOperationException("The new record is not valid: " + string.Join("; ", findings.Select(f => f.Message)));
        return new AuthoredRecord(parsed.ExpectedPath, bytes, parsed) { Objects = draft.Objects };
    }

    /// <summary>
    /// From 0.9.4 (ID-16): the bytes a record's signatures are over, its compact canonical form without hash and signatures, from its
    /// file bytes; their SHA-256 is its content hash.
    /// </summary>
    public static byte[] ContentBytes(ReadOnlyMemory<byte> bytes)
    {
        using JsonDocument document = CanonicalJson.Parse(bytes);
        return CanonicalJson.SerializeUtf8(document.RootElement, RecordParser.HashExcludedKeys);
    }

    /// <summary>Reformats existing record bytes into canonical pretty form without changing content or hash.</summary>
    public static byte[] Format(ReadOnlyMemory<byte> bytes)
    {
        using JsonDocument document = CanonicalJson.Parse(bytes);
        return CanonicalJson.SerializePrettyUtf8(document.RootElement);
    }

    /// <summary>Writes a new record file; never overwrites.</summary>
    public static string Write(string root, AuthoredRecord record) => Write(root, record, File.WriteAllBytes);

    internal static string Write(string root, AuthoredRecord record, Action<string, byte[]> writeTemporary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(writeTemporary);
        string full = Path.Combine(root, record.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full))
        {
            throw new IOException($"{record.RelativePath} already exists; records are never overwritten.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        // Keep unpublished bytes on the same filesystem for rename, outside the records the loader and checks read.
        // The directory ignores itself even in estates whose root .gitignore does not yet name .vericairn/.
        string staging = Path.Combine(root, ".vericairn", "record-staging");
        Directory.CreateDirectory(staging);
        string ignore = Path.Combine(staging, ".gitignore");
        if (!File.Exists(ignore))
        {
            File.WriteAllText(ignore, "*\n");
        }

        string temporary = Path.Combine(staging, Ulid.NewUlid().Value + ".tmp");
        try
        {
            writeTemporary(temporary, record.Bytes);
            File.Move(temporary, full, overwrite: false);
            return full;
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Residue after a failed cleanup or process termination stays ignored, never a published record.
            }
        }
    }
}
