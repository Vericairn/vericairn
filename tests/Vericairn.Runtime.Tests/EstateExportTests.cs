// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Portability;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

public sealed class EstateExportTests : IDisposable
{
    private readonly string scratch = Directory.CreateTempSubdirectory("vericairn-export-tests-").FullName;

    [Theory]
    [InlineData("docs/probe.md")]
    [InlineData(EstateExport.InventoryEntry)]
    [InlineData(EstateExport.SummaryEntry)]
    public void DuplicateArchiveMemberRestoresNothingAndNamesTheDuplicate(string duplicate)
    {
        string archive = WriteExport([("docs/probe.md", "verified bytes")]);
        using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            WriteEntry(zip, duplicate, "unverified replacement bytes"u8.ToArray());
        }

        InvalidOperationException exception = AssertRefused(archive, "export.entry-duplicate", duplicate);
        Assert.Contains(duplicate, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateInventoryPathRestoresNothing()
    {
        var inventory = new JsonArray(Item("docs/probe.md", "verified bytes"), Item("docs/probe.md", "verified bytes"));
        string archive = WriteExport([("docs/probe.md", "verified bytes")], inventory);
        AssertRefused(archive, "export.inventory-duplicate", "docs/probe.md");
    }

    [Theory]
    [InlineData("docs/probe.md", "docs/PROBE.md")]
    [InlineData("docs/probe.md", "DOCS/probe.md")]
    [InlineData("docs/probe.md", "docs\\probe.md")]
    [InlineData("docs", "docs/probe.md")]
    [InlineData("docs/probe.md", "docs")]
    [InlineData("docs/", "DOCS/")]
    [InlineData("export/EXPORT.json", "docs/probe.md")]
    public void DestinationPathCollisionRestoresNothing(string first, string second)
    {
        string archive = WriteExport([(first, first.EndsWith('/') ? "" : "first bytes"), (second, second.EndsWith('/') ? "" : "second bytes")]);
        AssertRefused(archive, "export.path-collision");
    }

    [Theory]
    [InlineData("docs/caf\u00e9.md", "docs/cafe\u0301.md")]
    [InlineData("caf\u00e9/first.md", "cafe\u0301/second.md")]
    [InlineData("docs/\u00c9.md", "docs/e\u0301.md")]
    [InlineData("docs/\uac00.md", "docs/\u1100\u1161.md")]
    [InlineData("docs/a\u0301\u0327.md", "docs/a\u0327\u0301.md")]
    public void MacUnicodeNormalizationCollisionRestoresNothing(string first, string second)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "macOS filesystems identify canonically equivalent Unicode names.");
        string archive = WriteExport([(first, "first bytes"), (second, "second bytes")]);
        AssertRefused(archive, "export.path-collision");
    }

    [Theory]
    [InlineData("docs/probe.md", "docs/probe.md.")]
    [InlineData("docs/probe.md", "docs/probe.md ")]
    [InlineData("docs/probe.md", "docs./probe.md")]
    public void WindowsTrimmedPathCollisionRestoresNothing(string first, string second)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows trims trailing dots and spaces from path components.");
        string archive = WriteExport([(first, "first bytes"), (second, "second bytes")]);
        AssertRefused(archive, "export.path-collision");
    }

    [Theory]
    [InlineData("docs/CON.txt")]
    [InlineData("docs/CON .txt")]
    [InlineData("docs/LPT\u00b2.log")]
    [InlineData("docs/aux")]
    public void WindowsDeviceNameRestoresNothing(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows device names are not ordinary file targets.");
        string archive = WriteExport([("docs/first.md", "verified first"), (path, "device bytes")]);
        AssertRefused(archive, "export.entry-path", path);
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("docs/../escape.md")]
    [InlineData("/escape.md")]
    [InlineData("docs//probe.md")]
    [InlineData("docs/./probe.md")]
    [InlineData("docs\\probe.md")]
    [InlineData("docs/probe.md:stream")]
    [InlineData("docs//")]
    public void UnsafePathIsRefusedBeforeEvenTheFirstVerifiedMemberIsWritten(string path)
    {
        string archive = WriteExport([("docs/first.md", "verified first"), (path, "unsafe last")]);
        AssertRefused(archive, "export.entry-path", path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnlistedOrHashMismatchedMemberRestoresNothing(bool listed)
    {
        var inventory = new JsonArray(Item("docs/first.md", "verified first"));
        if (listed)
        {
            inventory.Add(Item("docs/last.md", "expected bytes"));
        }

        string archive = WriteExport([("docs/first.md", "verified first"), ("docs/last.md", "unverified bytes")], inventory);
        AssertRefused(archive, listed ? "export.entry-hash" : "export.entry-unlisted", "docs/last.md");
    }

    [Theory]
    [InlineData("docs/probe.md", "verified payload bytes")]
    [InlineData(EstateExport.InventoryEntry, "\"path\":\"docs/probe.md\"")]
    public void DamagedEntryIsReportedBeforeRestoringAnything(string path, string storedBytes)
    {
        string archive = WriteExport([("docs/first.md", "verified first"), ("docs/probe.md", "verified payload bytes")]);
        byte[] bytes = File.ReadAllBytes(archive);
        int offset = bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(storedBytes));
        Assert.True(offset >= 0);
        // Change the stored data without updating the ZIP checksum or the inventory.
        bytes[offset] ^= 1;
        File.WriteAllBytes(archive, bytes);

        AssertRefused(archive, "export.entry-data", path);
    }

    [Theory]
    [InlineData("docs/probe.md", false)]
    [InlineData("docs/probe.md", true)]
    [InlineData(EstateExport.SummaryEntry, false)]
    [InlineData(EstateExport.InventoryEntry, true)]
    [InlineData("docs/", false)]
    [InlineData("docs/", true)]
    public void DamagedZipHeadersAreRefusedWithTheSameFinding(string path, bool encrypted)
    {
        (string Path, string Content)[] payload = [("docs/probe.md", "verified payload bytes")];
        string archive = WriteExport([.. payload, ("docs/", "")], new JsonArray(Item(payload[0].Path, payload[0].Content)));
        byte[] bytes = File.ReadAllBytes(archive);
        (int local, int central) = ExportArchiveFixture.MemberHeaders(bytes, path);
        if (encrypted)
        {
            bytes[local + 6] |= 1;
            bytes[central + 8] |= 1;
        }
        else
        {
            bytes[local + 14] ^= 1;
            bytes[central + 16] ^= 1;
        }
        File.WriteAllBytes(archive, bytes);

        AssertRefused(archive, "export.entry-data", path);
    }

    [Fact]
    public void ZipChecksumMatchesTheStandardVectors()
    {
        Assert.Equal(0u, ExportZip.Crc32([]));
        Assert.Equal(0xcbf43926u, ExportZip.Crc32("123456789"u8));
    }

    [Fact]
    public void ZipChecksumMatchesTheByteWiseCalculationOverRandomInputs()
    {
        var random = new Random(188);
        byte[] bytes = new byte[1024 * 1024 + 8];
        random.NextBytes(bytes);
        var byteWiseTable = new uint[256];
        for (uint index = 0; index < byteWiseTable.Length; index++)
        {
            uint remainder = index;
            for (int bit = 0; bit < 8; bit++)
            {
                remainder = (remainder >> 1) ^ ((remainder & 1) == 0 ? 0 : 0xedb88320u);
            }
            byteWiseTable[index] = remainder;
        }

        for (int offset = 0; offset < 8; offset++)
        {
            for (int length = 0; length < 64; length++)
            {
                AssertSameChecksum(bytes.AsSpan(offset, length));
            }
        }

        for (int sample = 0; sample < 64; sample++)
        {
            int offset = random.Next(8);
            int length = random.Next(64, bytes.Length - offset + 1);
            AssertSameChecksum(bytes.AsSpan(offset, length));
        }
        AssertSameChecksum(bytes);

        void AssertSameChecksum(ReadOnlySpan<byte> input)
        {
            // Keep the previous byte-wise algorithm as the reference.
            uint crc = uint.MaxValue;
            foreach (byte value in input)
            {
                crc = (crc >> 8) ^ byteWiseTable[(crc ^ value) & 0xff];
            }

            Assert.Equal(~crc, ExportZip.Crc32(input));
        }
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public void ZipEntryReadChecksTheChecksumAcrossChunks(CompressionLevel level)
    {
        const string path = "docs/chunked.bin";
        byte[] bytes = new byte[3 * 8192 + 5];
        new Random(188).NextBytes(bytes);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream output = zip.CreateEntry(path, level).Open();
            for (int offset = 0; offset < bytes.Length; offset += 1003)
            {
                output.Write(bytes.AsSpan(offset, Math.Min(1003, bytes.Length - offset)));
            }
        }

        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Equal(bytes, ExportZip.ReadEntry(zip.GetEntry(path)!));
        }

        byte[] archive = buffer.ToArray();
        int central = ExportArchiveFixture.MemberHeaders(archive, path).Central;
        archive[central + 16] ^= 1;
        using var damaged = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        Assert.Null(ExportZip.ReadEntry(damaged.GetEntry(path)!));
    }

    [Fact]
    public void InvalidZipIsReportedBeforeRestoringAnything()
    {
        string archive = Path.Combine(scratch, "unreadable.zip");
        File.WriteAllText(archive, "Not a ZIP archive.");

        AssertRefused(archive, "export.format", archive);
    }

    [Theory]
    [InlineData(EstateExport.SummaryEntry, "{")]
    [InlineData(EstateExport.SummaryEntry, """{"format":"vericairn.export/1"}""")]
    [InlineData(EstateExport.SummaryEntry, """{"format":"vericairn.export/1","id":null}""")]
    [InlineData(EstateExport.InventoryEntry, "[")]
    [InlineData(EstateExport.InventoryEntry, "{}")]
    [InlineData(EstateExport.InventoryEntry, """[{"path":"docs/probe.md","bytes":5}]""")]
    [InlineData(EstateExport.InventoryEntry, """[{"path":"docs/probe.md","hash":"hash","bytes":"5"}]""")]
    [InlineData(EstateExport.InventoryEntry, """[{"path":"docs/probe.md","hash":"hash","bytes":9223372036854775808}]""")]
    [InlineData(EstateExport.InventoryEntry, """[{"path":"docs/probe.md","hash":"hash","bytes":5,"mode":33261}]""")]
    [InlineData(EstateExport.InventoryEntry, """[{"path":"docs/probe.md","hash":"hash","bytes":5,"mode":null}]""")]
    [InlineData(EstateExport.InventoryEntry, """[{"path":"docs/probe.md","hash":"hash","bytes":-1}]""")]
    [InlineData(EstateExport.InventoryEntry, """[{"path":"docs/probe.md","hash":"not-a-digest","bytes":5}]""")]
    public void MalformedMetadataRestoresNothing(string member, string replacement)
    {
        replacement = replacement.Replace("\"hash\":\"hash\"", $"\"hash\":\"{ContentHash.Sha256("bytes"u8)}\"", StringComparison.Ordinal);
        string archive = WriteExport([("docs/probe.md", "bytes")], metadataOverride: (member, replacement));

        AssertRefused(archive, "export.format", member);
    }

    [Theory]
    [InlineData("id", "\"\"")]
    [InlineData("records", "-1")]
    [InlineData("createdAt", "\"next week\"")]
    [InlineData("profile", "\"unknown\"")]
    [InlineData("inventoryHash", "\"not-a-digest\"")]
    public void InvalidSummaryValueRestoresNothing(string field, string value)
    {
        string archive = WriteExport([("docs/probe.md", "bytes")]);
        RewriteSummary(archive, summary => summary[field] = JsonNode.Parse(value));

        AssertRefused(archive, "export.format", EstateExport.SummaryEntry);
    }

    [Theory]
    [InlineData(EstateExport.SummaryEntry)]
    [InlineData(EstateExport.InventoryEntry)]
    public void ShortDeflatedMetadataRestoresNothing(string member)
    {
        string archive = WriteRealExport();
        byte[] bytes = File.ReadAllBytes(archive);
        (int local, int central) = ExportArchiveFixture.MemberHeaders(bytes, member);
        Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(central + 10))); // Deflate.
        int compressedSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(central + 20));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(local + 18), compressedSize / 2);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(central + 20), compressedSize / 2);
        File.WriteAllBytes(archive, bytes);

        AssertRefused(archive, "export.format", member);
    }

    [Fact]
    public void SeededBitFlipsEitherRestoreVerifiedBytesOrRefuseBeforeWriting()
    {
        string archive = WriteRealExport();
        string damaged = Path.Combine(scratch, "bit-flip.zip");
        string destination = Path.Combine(scratch, "restored");
        byte[] original = File.ReadAllBytes(archive);
        byte[] bytes = (byte[])original.Clone();
        (string recordPath, JsonObject record) = Inventory(archive).First(item => item.Key.StartsWith("records/", StringComparison.Ordinal));
        string expectedRecordHash = record["hash"]!.GetValue<string>();
        var random = new Random(188);
        int restored = 0, rejected = 0;
        for (int attempt = 0; attempt < 3200; attempt++)
        {
            int offset = random.Next(bytes.Length);
            bytes[offset] ^= (byte)(1 << random.Next(8));
            File.WriteAllBytes(damaged, bytes);
            bytes[offset] = original[offset];

            (ExportSummary? summary, FindingList verify) = EstateExport.Verify(damaged);
            (ExportSummary? result, FindingList restore) = EstateExport.TryRestore(damaged, destination);
            Assert.Equal(verify.Select(f => (f.Code, f.Location)), restore.Select(f => (f.Code, f.Location)));
            if (verify.HasErrors)
            {
                Assert.False(Directory.Exists(destination), $"Mutation {attempt} at byte {offset} wrote into the destination.");
                rejected++;
                continue;
            }

            Assert.NotNull(summary);
            Assert.Equal(summary, result);
            Assert.Equal(expectedRecordHash, ContentHash.Sha256(File.ReadAllBytes(Path.Combine(destination, recordPath))));
            Directory.Delete(destination, recursive: true);
            restored++;
        }

        Assert.True(restored > 0 && rejected > 0);
    }

    [Fact]
    public void RestoreOpensTheArchiveOnceAndNeverWritesMembersFromAReplacement()
    {
        string archive = WriteExport([("docs/probe.md", "verified bytes")]);
        string replacement = WriteExport([("docs/probe.md", "unverified replacement"), ("docs/unlisted.md", "never verified")]);
        string destination = Path.Combine(scratch, "restored");
        int opens = 0;

        EstateExport.Restore(archive, destination, path => ZipFile.OpenRead(++opens == 1 ? path : replacement));

        Assert.Equal("verified bytes", File.ReadAllText(Path.Combine(destination, "docs", "probe.md")));
        Assert.False(File.Exists(Path.Combine(destination, "docs", "unlisted.md")));
        Assert.Equal(1, opens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BytesChangedInTheOpenedArchiveLeaveOnlyEarlierFiles(bool earlierFile)
    {
        string content = new('a', 64);
        (string Path, string Content)[] members = earlierFile
            ? [("docs/first.md", "verified first"), ("docs/probe.md", content), ("docs/last.md", "verified last")]
            : [("docs/probe.md", content), ("docs/last.md", "verified last")];
        string archive = WriteExport(members);
        byte[] bytes = File.ReadAllBytes(archive);
        int offset = bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(content));
        Assert.True(offset >= 0);
        string destination = Path.Combine(scratch, "restored");
        bool changed = false;

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => EstateExport.Restore(archive, destination,
            _ => new ZipArchive(new ObservedStream(bytes, () =>
            {
                if (!changed && Directory.Exists(destination))
                {
                    bytes.AsSpan(offset, content.Length).Fill((byte)'b');
                    changed = true;
                }
            }), ZipArchiveMode.Read)));

        Assert.True(changed);
        Assert.Contains("'docs/probe.md' no longer matches the inventory.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("The destination, any directories created for this restore, and any files already restored remain.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Retry with a fresh export into an empty directory.", exception.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(destination, "docs", "probe.md")));
        Assert.False(File.Exists(Path.Combine(destination, "docs", "last.md")));
        if (earlierFile)
        {
            Assert.Equal("verified first", File.ReadAllText(Path.Combine(destination, "docs", "first.md")));
        }
        else
        {
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        }
    }

    [Fact]
    public void TargetCreatedDuringExtractionIsNeverOverwritten()
    {
        string archive = WriteExport([("docs/probe.md", "verified bytes")]);
        byte[] bytes = File.ReadAllBytes(archive);
        string destination = Path.Combine(scratch, "restored");
        string target = Path.Combine(destination, "docs", "probe.md");
        bool created = false;

        Assert.Throws<IOException>(() => EstateExport.Restore(archive, destination,
            _ => new ZipArchive(new ObservedStream(bytes, () =>
            {
                if (!created && Directory.Exists(destination))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllText(target, "concurrent creator");
                    created = true;
                }
            }), ZipArchiveMode.Read)));

        Assert.True(created);
        Assert.Equal("concurrent creator", File.ReadAllText(target));
    }

    [Fact]
    public void ValidMembersRestoreExactlyAndMetadataAndDirectoryEntriesAreNotExtracted()
    {
        string archive = WriteExport([("docs/", ""), ("docs/probe.md", "verified bytes"), (".mailmap", "mailmap bytes"), ("docs/caf\u00e9-\U0001f9ed.md", "Unicode name")],
            new JsonArray(Item("docs/probe.md", "verified bytes"), Item(".mailmap", "mailmap bytes"), Item("docs/caf\u00e9-\U0001f9ed.md", "Unicode name")));
        string destination = Path.Combine(scratch, "restored");
        EstateExport.Restore(archive, destination);

        Assert.Equal("verified bytes", File.ReadAllText(Path.Combine(destination, "docs", "probe.md")));
        Assert.Equal("mailmap bytes", File.ReadAllText(Path.Combine(destination, ".mailmap")));
        Assert.Equal("Unicode name", File.ReadAllText(Path.Combine(destination, "docs", "caf\u00e9-\U0001f9ed.md")));
        Assert.Equal(3, Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Count());
        Assert.False(Directory.Exists(Path.Combine(destination, "export")));
    }

    [Fact]
    public void RecordedModesRestoreTheExecutableBitWithIdenticalBytes()
    {
        string archive = WriteExport([("bootstrap", "#!/bin/sh\necho bootstrap\n"), ("docs/probe.md", "verified bytes")],
            new JsonArray(Item("bootstrap", "#!/bin/sh\necho bootstrap\n", "100755"), Item("docs/probe.md", "verified bytes", "100644")));
        string destination = Path.Combine(scratch, "restored");

        EstateExport.Restore(archive, destination);

        string script = Path.Combine(destination, "bootstrap"), document = Path.Combine(destination, "docs", "probe.md");
        Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes("#!/bin/sh\necho bootstrap\n")), ContentHash.Sha256(File.ReadAllBytes(script)));
        Assert.Equal(ContentHash.Sha256("verified bytes"u8.ToArray()), ContentHash.Sha256(File.ReadAllBytes(document)));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserExecute, File.GetUnixFileMode(script) & UnixFileMode.UserExecute);
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(document) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute));
        }
    }

    [Fact]
    public void ExportWithoutModesFromAnEarlierReleaseRestoresAsBefore()
    {
        // Exports written before 0.9.3 list only path, bytes and hash for each member.
        string archive = WriteExport([("bootstrap", "#!/bin/sh\n"), ("docs/probe.md", "verified bytes")]);
        string destination = Path.Combine(scratch, "restored");
        EstateExport.Restore(archive, destination);

        Assert.Equal("#!/bin/sh\n", File.ReadAllText(Path.Combine(destination, "bootstrap")));
        Assert.Equal("verified bytes", File.ReadAllText(Path.Combine(destination, "docs", "probe.md")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(Path.Combine(destination, "bootstrap")) & UnixFileMode.UserExecute);
        }
    }

    [Theory]
    [InlineData("\"120000\"")]
    [InlineData("\"040000\"")]
    [InlineData("\"104755\"")]
    [InlineData("\"100777\"")]
    [InlineData("\"755\"")]
    public void ModeOtherThanARegularFileRestoresNothing(string mode)
    {
        JsonObject item = Item("docs/link.md", "target.md");
        item["mode"] = JsonNode.Parse(mode);
        string archive = WriteExport([("docs/first.md", "verified first"), ("docs/link.md", "target.md")], new JsonArray(Item("docs/first.md", "verified first", "100644"), item));
        InvalidOperationException exception = AssertRefused(archive, "export.entry-mode", "docs/link.md");
        Assert.Contains("never creates a link", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateRefusalLeavesAnExistingEmptyDestinationEmpty()
    {
        string archive = WriteExport([("docs/probe.md", "verified bytes"), ("docs/probe.md", "replacement")],
            new JsonArray(Item("docs/probe.md", "verified bytes")));
        string destination = Path.Combine(scratch, "restored");
        Directory.CreateDirectory(destination);
        Assert.Throws<InvalidOperationException>(() => EstateExport.Restore(archive, destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public void ExistingDestinationContentIsUntouched()
    {
        string archive = WriteExport([("docs/probe.md", "verified bytes")]);
        string destination = Path.Combine(scratch, "restored");
        Directory.CreateDirectory(destination);
        string existing = Path.Combine(destination, "existing.md");
        File.WriteAllText(existing, "keep");
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => EstateExport.Restore(archive, destination));
        Assert.Contains("destination must be empty", exception.Message, StringComparison.Ordinal);
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
    }

    [Theory]
    [InlineData(0xa000 << 16)] // Unix symlink type in the high word.
    [InlineData((int)FileAttributes.ReparsePoint)] // Windows reparse point in the low word.
    public void LinkedArchiveMemberIsRefusedWithoutPrintingItsTarget(int attributes)
    {
        const string path = "estate/linked";
        const string outside = "fixture-outside-target";
        string archive = WriteExport([("docs/first.md", "verified first"), (path, outside)]);
        using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update))
            zip.GetEntry(path)!.ExternalAttributes = attributes;

        InvalidOperationException refusal = AssertRefused(archive, "export.entry-link", path);
        Assert.DoesNotContain(outside, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LinkedRestoreDestinationIsRefusedWithoutWritingOutside()
    {
        string archive = WriteExport([("estate/manifest.json", "{}")]);
        string destination = Path.Combine(scratch, "restored");
        string outside = Directory.CreateDirectory(Path.Combine(scratch, "fixture-outside-target")).FullName;
        DirectoryLink(destination, outside);

        IOException refusal = Assert.ThrowsAny<IOException>(() => EstateExport.Restore(archive, destination));
        Assert.Contains("\"restored\"", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(outside, refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Fact]
    public void LinkedDirectoryInsertedDuringRestoreIsRefusedWithoutWritingOutside()
    {
        string archive = WriteExport([("estate/manifest.json", "{}")]);
        byte[] bytes = File.ReadAllBytes(archive);
        string destination = Path.Combine(scratch, "restored");
        string outside = Directory.CreateDirectory(Path.Combine(scratch, "fixture-outside-target")).FullName;
        string stagedLink = Path.Combine(scratch, "link");
        DirectoryLink(stagedLink, outside);
        bool linked = false;

        IOException refusal = Assert.ThrowsAny<IOException>(() => EstateExport.Restore(archive, destination,
            _ => new ZipArchive(new ObservedStream(bytes, () =>
            {
                if (!linked && Directory.Exists(destination))
                {
                    Directory.Move(stagedLink, Path.Combine(destination, "estate"));
                    linked = true;
                }
            }), ZipArchiveMode.Read)));

        Assert.True(linked);
        Assert.Contains("\"estate\"", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(outside, refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Theory]
    [InlineData("objects")]
    [InlineData("estate")]
    public void LinkedEstateDirectoryRefusesExportBeforePublishingArchive(string name)
    {
        using var estate = new TestEstate();
        using EstateSession session = EstateSession.Open(estate.Root);
        string path = Path.Combine(estate.Root, name);
        string outside = Path.Combine(scratch, "fixture-outside-target");
        if (Directory.Exists(path)) Directory.Move(path, outside);
        else Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "fixture-outside-member"), "outside bytes");
        DirectoryLink(path, outside);
        string archive = Path.Combine(scratch, "export.zip");

        IOException refusal = Assert.ThrowsAny<IOException>(() => EstateExport.Write(session, archive));
        Assert.Contains($"\"{name}\"", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(outside, refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-outside-member", refusal.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(archive));
    }

    // FIX-135 (decision 01M7B8GEH9SAGM03HD6FKFV1DA): the owner's agent instruction files at the root travel with the export, each with
    // its bytes and mode, and the restore writes them back exactly.
    [Fact]
    public void OwnerInstructionFilesPresentAtTheRootRestoreExactlyAsExported()
    {
        using var estate = new TestEstate();
        string[] names = [.. EstateLayout.OwnerInstructionFiles.Order(StringComparer.Ordinal)];
        string pointer = names.First(name => name != "AGENTS.md"), absent = names.Last(name => name != "AGENTS.md" && name != pointer);
        byte[] agents = "# Working in this estate\n\nThese are the owner's instructions for agents working in this estate.\n"u8.ToArray();
        byte[] pointing = "Read `AGENTS.md`.\n"u8.ToArray();
        File.WriteAllBytes(Path.Combine(estate.Root, "AGENTS.md"), agents);
        File.WriteAllBytes(Path.Combine(estate.Root, pointer), pointing);
        if (!OperatingSystem.IsWindows())
        {
            // One executable, so the mode is seen to travel; the other stays an ordinary file.
            File.SetUnixFileMode(Path.Combine(estate.Root, pointer), File.GetUnixFileMode(Path.Combine(estate.Root, pointer)) | UnixFileMode.UserExecute);
        }

        string archive = Path.Combine(scratch, "estate-export.zip");
        using (EstateSession session = EstateSession.Open(estate.Root))
        {
            EstateExport.Write(session, archive);
        }

        Dictionary<string, JsonObject> listed = Inventory(archive);
        Assert.Equal(ContentHash.Sha256(agents), listed["AGENTS.md"]["hash"]!.GetValue<string>());
        Assert.Equal(agents.Length, listed["AGENTS.md"]["bytes"]!.GetValue<long>());
        Assert.Equal("100644", listed["AGENTS.md"]["mode"]!.GetValue<string>());
        Assert.Equal(ContentHash.Sha256(pointing), listed[pointer]["hash"]!.GetValue<string>());
        Assert.Equal(OperatingSystem.IsWindows() ? "100644" : "100755", listed[pointer]["mode"]!.GetValue<string>());
        Assert.False(listed.ContainsKey(absent));

        string destination = Path.Combine(scratch, "restored");
        EstateExport.Restore(archive, destination);
        Assert.Equal(agents, File.ReadAllBytes(Path.Combine(destination, "AGENTS.md")));
        Assert.Equal(pointing, File.ReadAllBytes(Path.Combine(destination, pointer)));
        Assert.False(File.Exists(Path.Combine(destination, absent)));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(Path.Combine(destination, "AGENTS.md")) & UnixFileMode.UserExecute);
            Assert.Equal(UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(destination, pointer)) & UnixFileMode.UserExecute);
        }

        Assert.DoesNotContain(EstateChecks.Run(EstateLoader.Load(destination)), f => f.Code is "layout.unexpected" or "layout.symlink");
    }

    [Fact]
    public void AnEstateWithoutOwnerInstructionFilesExportsNoneAndADifferentlyCasedFileIsNotTheOwners()
    {
        using var estate = new TestEstate();
        File.WriteAllText(Path.Combine(estate.Root, "agents.md"), "Not one of the owner's instruction files.\n");
        string archive = Path.Combine(scratch, "estate-export.zip");
        using (EstateSession session = EstateSession.Open(estate.Root))
        {
            EstateExport.Write(session, archive);
        }

        Assert.DoesNotContain(Inventory(archive).Keys, path => EstateLayout.OwnerInstructionFiles.Contains(path, StringComparer.OrdinalIgnoreCase));
        string destination = Path.Combine(scratch, "restored");
        EstateExport.Restore(archive, destination);
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(destination).Select(Path.GetFileName), name => EstateLayout.OwnerInstructionFiles.Contains(name!, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void ALinkInPlaceOfAnOwnerInstructionFileRefusesTheExportAndWritesNothing()
    {
        using var estate = new TestEstate();
        string outside = Path.Combine(scratch, "outside.md");
        File.WriteAllText(outside, "Bytes from outside the estate.\n");
        try
        {
            File.CreateSymbolicLink(Path.Combine(estate.Root, "AGENTS.md"), outside);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account cannot create a symbolic link.");
        }

        string archive = Path.Combine(scratch, "estate-export.zip");
        using EstateSession session = EstateSession.Open(estate.Root);
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => EstateExport.Write(session, archive));
        Assert.Contains("AGENTS.md at the estate root is a link", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Nothing was written", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(archive));
    }

    [Fact]
    public async Task AFifoInPlaceOfAnOwnerInstructionFileRefusesTheExportWithoutOpeningIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A FIFO is not a file in a Windows directory.");
        using var estate = new TestEstate();
        string fifo = Path.Combine(estate.Root, "AGENTS.md");
        Assert.SkipUnless(MakeFifo(fifo), "This system cannot make a FIFO.");
        string archive = Path.Combine(scratch, "estate-export.zip");
        using EstateSession session = EstateSession.Open(estate.Root);

        // Opening the FIFO would wait for a writer; the ceiling only detects that hang, and a writer then releases it.
        Task<Exception?> export = Task.Run(() => Record.Exception(() => EstateExport.Write(session, archive)), TestContext.Current.CancellationToken);
        bool finished = await TestTiming.CompletesAsync(export, TestContext.Current.CancellationToken);
        if (!finished)
        {
            await using var writer = new FileStream(fifo, FileMode.Open, FileAccess.Write);
        }

        Assert.True(finished, "The export opened the FIFO and waited for a writer.");
        InvalidOperationException refused = Assert.IsType<InvalidOperationException>(await export);
        Assert.Contains("AGENTS.md at the estate root is not a regular file", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Nothing was written", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(archive));
    }

    [Fact]
    public void AnOwnerInstructionFileListedAsALinkRestoresNothing()
    {
        string archive = WriteExport([("AGENTS.md", "elsewhere.md")], new JsonArray(Item("AGENTS.md", "elsewhere.md", "120000")));
        InvalidOperationException exception = AssertRefused(archive, "export.entry-mode", "AGENTS.md");
        Assert.Contains("never creates a link", exception.Message, StringComparison.Ordinal);
    }

    public void Dispose() => TestDirectoryCleanup.Delete(scratch);

    private InvalidOperationException AssertRefused(string archive, string code, string? path = null)
    {
        string destination = Path.Combine(scratch, "restored");
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => EstateExport.Restore(archive, destination));
        Assert.False(Directory.Exists(destination), "A rejected export must not create the destination or restore any member.");
        (_, FindingList findings) = EstateExport.Verify(archive);
        Finding? finding = findings.FirstOrDefault(f => f.Code == code && (path is null || f.Location == path));
        Assert.NotNull(finding);
        Assert.Contains(finding.Message, exception.Message, StringComparison.Ordinal);
        return exception;
    }

    private string WriteExport((string Path, string Content)[] members, JsonArray? inventory = null, (string Member, string Content)? metadataOverride = null)
    {
        string path = Path.Combine(scratch, Guid.NewGuid().ToString("N") + ".zip");
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, string content) in members)
        {
            WriteEntry(zip, name, Encoding.UTF8.GetBytes(content));
        }

        inventory ??= new JsonArray(members.Select(m => (JsonNode)Item(m.Path, m.Content)).ToArray());
        byte[] inventoryBytes = Encoding.UTF8.GetBytes(metadataOverride is { Member: EstateExport.InventoryEntry } replacement
            ? replacement.Content : inventory.ToJsonString());
        WriteEntry(zip, EstateExport.InventoryEntry, inventoryBytes);
        var summary = new JsonObject
        {
            ["format"] = "vericairn.export/1",
            ["id"] = "test-export",
            ["estate"] = "test-estate",
            ["createdAt"] = "2026-10-17T00:00:00Z",
            ["profile"] = "repository-synced",
            ["records"] = 0,
            ["objects"] = 0,
            ["documents"] = members.Length,
            ["inventoryHash"] = ContentHash.Sha256(inventoryBytes),
        };
        WriteEntry(zip, EstateExport.SummaryEntry, Encoding.UTF8.GetBytes(metadataOverride is { Member: EstateExport.SummaryEntry } description
            ? description.Content : summary.ToJsonString()));
        return path;
    }

    private string WriteRealExport()
    {
        string? repository = AppContext.BaseDirectory;
        while (repository is not null && !File.Exists(Path.Combine(repository, "Vericairn.slnx")))
        {
            repository = Path.GetDirectoryName(repository);
        }

        Assert.NotNull(repository);
        string fixture = Path.Combine(repository, "tests", "fixtures", "format-1-estate");
        using EstateSession session = EstateSession.Open(fixture, readOnly: true);
        string archive = Path.Combine(scratch, "estate-export.zip");
        EstateExport.Write(session, archive);
        RewriteSummary(archive, summary =>
        {
            // Freeze the only two values generated per export so the same seed visits the same archive bytes.
            summary["createdAt"] = "2026-01-01T00:00:00Z";
            summary["id"] = session.Manifest.Estate;
        });
        return archive;
    }

    private static void RewriteSummary(string archive, Action<JsonObject> change)
    {
        using ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        using Stream stream = zip.GetEntry(EstateExport.SummaryEntry)!.Open();
        JsonObject summary = JsonNode.Parse(stream)!.AsObject();
        change(summary);
        stream.SetLength(0);
        stream.Position = 0;
        stream.Write(Encoding.UTF8.GetBytes(summary.ToJsonString()));
    }

    private static bool MakeFifo(string path)
    {
        try
        {
            using Process? made = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { path }, RedirectStandardError = true, UseShellExecute = false });
            if (made is null) return false;
            made.WaitForExit();
            return made.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    internal static void DirectoryLink(string name, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(name, target);
            return;
        }

        TestPrerequisites.RequireExecutable("cmd.exe", "/d", "/c", "ver");
        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            Arguments = "/d /v:off /c mklink /J \"%VERICAIRN_TEST_JUNCTION%\" \"%VERICAIRN_TEST_TARGET%\"",
        };
        start.Environment["VERICAIRN_TEST_JUNCTION"] = name;
        start.Environment["VERICAIRN_TEST_TARGET"] = target;
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(TestTiming.HangTimeoutMilliseconds), "The junction fixture process did not exit.");
        Assert.SkipWhen(process.ExitCode != 0, "This account or the test filesystem cannot create a directory junction. " + output.Trim());
    }

    private static Dictionary<string, JsonObject> Inventory(string archive)
    {
        using ZipArchive zip = ZipFile.OpenRead(archive);
        using Stream stream = zip.GetEntry(EstateExport.InventoryEntry)!.Open();
        return JsonNode.Parse(stream)!.AsArray().Select(item => item!.AsObject()).ToDictionary(item => item["path"]!.GetValue<string>(), StringComparer.Ordinal);
    }

    private static JsonObject Item(string path, string content, string? mode = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        var item = new JsonObject { ["path"] = path, ["bytes"] = bytes.Length, ["hash"] = ContentHash.Sha256(bytes) };
        if (mode is not null)
        {
            item["mode"] = mode;
        }

        return item;
    }

    private static void WriteEntry(ZipArchive zip, string path, byte[] bytes)
    {
        using Stream stream = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
        stream.Write(bytes);
    }

    private sealed class ObservedStream(byte[] bytes, Action beforeRead) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            beforeRead();
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            beforeRead();
            return base.Read(buffer);
        }
    }
}
