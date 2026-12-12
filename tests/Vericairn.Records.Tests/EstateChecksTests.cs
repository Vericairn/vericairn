// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Signing;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

public class EstateChecksTests
{
    [Fact]
    public void WritingTokenIsAllowedOnlyInItsValidatedSchemaSlot()
    {
        var body = new JsonObject { ["code"] = "writing.spacing", ["token"] = "Open311" };
        var record = new JsonObject { ["format"] = RecordEnvelope.Format3, ["type"] = "writing-exception", ["body"] = body };
        Finding[] Scan() => EstateChecks.Content("records/writing-exception/example.json", Encoding.UTF8.GetBytes(record.ToJsonString())).ToArray();
        Assert.DoesNotContain(Scan(), f => f.Code == "secrets.key");
        body["nested"] = new JsonObject { ["token"] = "Open311" };
        Assert.Contains(Scan(), f => f.Code == "secrets.key");
        body.Remove("nested");
        record["type"] = "work-order";
        Assert.Contains(Scan(), f => f.Code == "secrets.key");
        record["type"] = "writing-exception";
        body["code"] = "another.code";
        Assert.Contains(Scan(), f => f.Code == "secrets.key");
        body["code"] = "writing.spacing";
        body["token"] = "two words";
        Assert.Contains(Scan(), f => f.Code == "secrets.key");
    }

    // A P-256 point constructed to put credential-shaped text in its X coordinate; no private key is held.
    private static readonly string CredentialShapedPublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE-sk-" + new string('A', 38) + "DZrnyCellqU8jjRt1fHctacx_j8F9Xxky9PbD1b4SpNg";
    private static readonly string CredentialShapedSignature = "-sk-" + new string('A', 82);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyValidatedRecordKeyAndSignatureValuesAreExemptFromCredentialScanning(bool indented)
    {
        Assert.True(RecordSigning.IsPublicKey(CredentialShapedPublicKey));
        Assert.True(RecordSigning.IsSignature(CredentialShapedSignature));
        var record = new JsonObject
        {
            ["type"] = "device",
            ["body"] = new JsonObject { ["publicKey"] = CredentialShapedPublicKey },
            ["signatures"] = new JsonArray(new JsonObject { ["signature"] = CredentialShapedSignature }),
        };
        byte[] Bytes() => Encoding.UTF8.GetBytes(record.ToJsonString(new JsonSerializerOptions { WriteIndented = indented }));
        const string Location = "records/device/2026-10/test.json";
        Assert.DoesNotContain(EstateChecks.Content(Location, Bytes()), f => f.Code == "secrets.pattern");

        // Even on the same line, ordinary values and similarly named fields remain scanned.
        foreach (string value in new[] { CredentialShapedPublicKey, CredentialShapedSignature })
        {
            foreach (JsonObject target in new[] { record, record["body"]!.AsObject(), record["signatures"]![0]!.AsObject() })
            {
                target["note"] = value;
                Assert.Contains(EstateChecks.Content(Location, Bytes()), f => f.Code == "secrets.pattern");
                target.Remove("note");
            }
            record["body"]!["nested"] = new JsonObject { ["publicKey"] = value, ["signature"] = value };
            Assert.Contains(EstateChecks.Content(Location, Bytes()), f => f.Code == "secrets.pattern");
            record["body"]!.AsObject().Remove("nested");
        }

        Assert.Contains(EstateChecks.Content("docs/example.json", Bytes()), f => f.Code == "secrets.pattern");
        record["type"] = "work-order";
        Assert.Contains(EstateChecks.Content(Location, Bytes()), f => f.Code == "secrets.pattern");
        record["type"] = "device";
        record["body"]!["publicKey"] = CredentialShapedSignature;
        Assert.Contains(EstateChecks.Content(Location, Bytes()), f => f.Code == "secrets.pattern");
        record["body"]!["publicKey"] = CredentialShapedPublicKey;
        record["signatures"]![0]!["signature"] = CredentialShapedPublicKey;
        Assert.Contains(EstateChecks.Content(Location, Bytes()), f => f.Code == "secrets.pattern");
    }

    [Fact]
    public void CleanEstatePassesChecks()
    {
        using var estate = new TestEstate();
        FindingList checks = EstateChecks.Run(estate.Load());
        Assert.False(checks.HasErrors, string.Join("\n", checks));
    }

    [Fact]
    public void AdmissionWalkKeepsRecordPrefixFindingsWithoutOpeningUnrelatedRecordContents()
    {
        using var estate = new TestEstate();
        EstateModel model = estate.Load();
        const string record = "records/work-order/2026-10/new.json";
        const string sidecar = record + ".orig/note.txt";
        const string unrelated = "records/work-order/2026-10/unrelated.txt";
        foreach (string path in new[] { sidecar, unrelated })
        {
            estate.WriteFile(path, string.Empty);
            File.WriteAllBytes(Path.Combine(estate.Root, path), [0xff]);
        }

        FindingList full = EstateChecks.Run(model);
        var opened = new List<string>();
        FindingList admission = EstateChecks.Run(model, null, opened.Add, [record]);
        Assert.Equal(full.Where(f => f.Location.StartsWith(record, StringComparison.Ordinal)),
            admission.Where(f => f.Location.StartsWith(record, StringComparison.Ordinal)));
        Assert.Contains(admission, f => f.Location == sidecar && f.Code == "layout.encoding");
        Assert.Contains(full, f => f.Location == unrelated && f.Code == "layout.encoding");
        Assert.Contains(sidecar, opened);
        Assert.DoesNotContain(unrelated, opened);
    }

    [Theory]
    [InlineData("events.db", 1, "layout.unexpected")]
    [InlineData("events.db-shm", 1, "layout.unexpected")]
    [InlineData("events.db-wal", 1, "layout.unexpected")]
    [InlineData("events.key", 1, "layout.unexpected")]
    [InlineData("presence-sessions.jsonl", 1, "layout.unexpected")]
    [InlineData("docs/large.bin", EstateLayout.MaxFileBytes + 1, "layout.size")]
    [InlineData("docs/large.md", EstateLayout.MaxFileBytes + 1, "layout.size")]
    [InlineData("docs/.DS_Store", 1, "layout.residue")]
    [InlineData("objects/wrong-name", 1, "objects.name")]
    public void LayoutChecksMetadataWithoutOpeningFileContents(string path, long length, string code)
    {
        using var estate = new TestEstate();
        EstateModel model = estate.Load();
        estate.WriteFile(path, "");
        // Windows rejects a byte reader that does not share write access. On Unix the anchored reader honors an exclusive lock.
        FileShare share = OperatingSystem.IsWindows() ? FileShare.Read : FileShare.None;
        using var writer = new FileStream(Path.Combine(estate.Root, path), FileMode.Open, FileAccess.Write, share);
        writer.SetLength(length);

        Assert.Contains(EstateChecks.Run(model), finding => finding.Code == code && finding.Location == path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LayoutRechecksTheSizeOfAnOpenedFile(bool isObject)
    {
        using var estate = new TestEstate();
        const string Content = "Small fixture\n";
        string path = isObject
            ? "objects/" + ContentHash.Sha256(Encoding.UTF8.GetBytes(Content))[ContentHash.Prefix.Length..]
            : "docs/growing.md";
        long limit = isObject ? EstateLayout.MaxObjectBytes : EstateLayout.MaxFileBytes;
        estate.WriteFile(path, Content);
        EstateModel model = estate.Load();

        FindingList checks = EstateChecks.Run(model, ignoredTopLevel: null, beforeContentOpen: relative =>
        {
            if (relative != path) return;
            using var writer = new FileStream(Path.Combine(estate.Root, path), FileMode.Open, FileAccess.Write);
            writer.Position = limit;
            writer.WriteByte(0);
        });

        Finding finding = Assert.Single(checks, finding => finding.Location == path);
        Assert.Equal("layout.size", finding.Code);
    }

    [Fact]
    public void ObservedTopLevelExclusionsSkipOnlyUnexpectedEntries()
    {
        using var estate = new TestEstate();
        estate.WriteFile(".DS_Store", "residue");
        estate.WriteFile("cache/output.txt", "ignored\r\n");
        var ignored = new HashSet<string>(StringComparer.Ordinal) { ".DS_Store", "cache" };
        Assert.Empty(EstateChecks.Run(estate.Load(), ignored));

        estate.WriteFile("unexpected.txt", "still checked\n");
        Finding unexpected = Assert.Single(EstateChecks.Run(estate.Load(), ignored));
        Assert.Equal("layout.unexpected", unexpected.Code);
        Assert.Equal("unexpected.txt", unexpected.Location);
    }

    [Fact]
    public void AdapterExclusionsCannotHideEstateContent()
    {
        using var estate = new TestEstate();
        estate.WriteFile(".gitignore", "*\n");
        string[] text = ["records/invalid.json", "design/plan.md", "docs/guide.md", "estate/extra.json", "README.md", ".gitignore"];
        foreach (string path in text)
        {
            estate.WriteFile(path, string.Empty);
            File.WriteAllBytes(Path.Combine(estate.Root, path), [0xff]);
        }
        estate.WriteFile("objects/" + new string('a', 64), "wrong content");
        var ignored = EstateLayout.AllowedTopLevel.ToHashSet(StringComparer.Ordinal);
        EstateModel model = estate.Load();
        FindingList checks = EstateChecks.Run(model, ignored);
        Assert.True(model.Findings.HasErrors);
        foreach (string path in text)
            Assert.Contains(checks, f => f.Code == "layout.encoding" && f.Location == path);
        Assert.Contains(checks, f => f.Code == "objects.hash");
    }

    [Theory]
    [InlineData("records", "Records")]
    [InlineData("design", "Design")]
    [InlineData("objects", "Objects")]
    public void DifferentlyCasedEstatePathsCannotBeExcluded(string directory, string alias)
    {
        using var estate = new TestEstate();
        estate.WriteFile(directory + "/example.txt", "checked\r\n");
        Directory.Move(Path.Combine(estate.Root, directory), Path.Combine(estate.Root, "temporary"));
        Directory.Move(Path.Combine(estate.Root, "temporary"), Path.Combine(estate.Root, alias));
        var ignored = new HashSet<string>(StringComparer.Ordinal) { alias };
        FindingList checks = EstateChecks.Run(estate.Load(), ignored);
        Assert.Contains(checks, f => f.Code == "layout.unexpected" && f.Location == alias);
        Assert.Contains(checks, f => f.Code == "layout.line-endings" && f.Location == alias + "/example.txt");
    }

    [Fact]
    public void WithoutAnAdapterObservationIgnoreFilesDoNotChangeTheCheck()
    {
        using var estate = new TestEstate();
        estate.WriteFile(".gitignore", ".DS_Store\nunexpected.txt\n");
        estate.WriteFile(".DS_Store", "residue");
        estate.WriteFile("unexpected.txt", "still checked\n");
        FindingList checks = EstateChecks.Run(estate.Load());
        Assert.Contains(checks, f => f.Code == "layout.unexpected" && f.Location == ".DS_Store");
        Assert.Contains(checks, f => f.Code == "layout.residue" && f.Location == ".DS_Store");
        Assert.Contains(checks, f => f.Code == "layout.unexpected" && f.Location == "unexpected.txt");
    }

    [Fact]
    public void AbsolutePathsSecretsAndStrayFilesAreReported()
    {
        using var estate = new TestEstate();
        estate.WriteFile("docs/notes.md", "See /Users/someone/project for details.\n");
        estate.WriteFile("design/plan.md", "token: ghp_ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghij123456\n");
        estate.WriteFile("scratch/output.log", "noise\n");
        FindingList checks = EstateChecks.Run(estate.Load());
        Assert.Contains(checks, f => f.Code == "portability.absolute-path" && f.Location == "docs/notes.md:1");
        Assert.Contains(checks, f => f.Code == "secrets.pattern" && f.Location == "design/plan.md:1");
        Assert.Contains(checks, f => f.Code == "layout.unexpected" && f.Location == "scratch");
    }

    [Fact]
    public void TheOwnersAgentInstructionFilesAreAllowedAtTheRootAndScannedAsText()
    {
        // CODE-70 (decision 01M75VAP1SRTZGN118WNNWG8SP, issue #346): agent tools look for their instructions where they start.
        using var estate = new TestEstate();
        estate.WriteFile("AGENTS.md", "# Working in this estate\n\nRead [the generated orientation](docs/vericairn-orientation/AGENTS.md).\n");
        estate.WriteFile("CLAUDE.md", "Read `AGENTS.md`.\n");
        estate.WriteFile("GEMINI.md", "Read `AGENTS.md`.\n");
        FindingList checks = EstateChecks.Run(estate.Load());
        Assert.False(checks.HasErrors, string.Join("\n", checks));
        Assert.Empty(checks);

        // Owner-written, they are still checked as README.md is.
        File.WriteAllBytes(Path.Combine(estate.Root, "AGENTS.md"), [0xff]);
        estate.WriteFile("GEMINI.md", "Read `AGENTS.md`.\r\n");
        checks = EstateChecks.Run(estate.Load());
        Assert.Contains(checks, f => f.Code == "layout.encoding" && f.Location == "AGENTS.md");
        Assert.Contains(checks, f => f.Code == "layout.line-endings" && f.Location == "GEMINI.md");
        Assert.DoesNotContain(checks, f => f.Code == "layout.unexpected");
    }

    [Theory]
    [InlineData("CURRENT.md")]
    [InlineData("AGENTS.override.md")]
    [InlineData("agents.md")]
    [InlineData("Claude.md")]
    [InlineData("AGENTS.txt")]
    [InlineData("AGENTS")]
    public void EveryOtherRootEntryStaysUnexpected(string name)
    {
        using var estate = new TestEstate();
        estate.WriteFile(name, "Instructions.\n");
        FindingList checks = EstateChecks.Run(estate.Load());
        Assert.Contains(checks, f => f.Code == "layout.unexpected" && f.Location == name);
    }

    [Fact]
    public void AnInstructionFileNameIsAllowedOnlyForAFileAtTheRoot()
    {
        using var estate = new TestEstate();
        estate.WriteFile("CLAUDE.md/notes.md", "A directory, not the owner's file.\n");
        estate.WriteFile("docs/AGENTS.md", "Owner instructions kept in docs, as before.\n");
        FindingList checks = EstateChecks.Run(estate.Load());
        Finding unexpected = Assert.Single(checks, f => f.Code == "layout.unexpected");
        Assert.Equal("CLAUDE.md", unexpected.Location);
    }

    [Fact]
    public void AMailmapAtTheRootIsGitMetadataBesideGitattributes()
    {
        // A .mailmap shows one author in git's own views of the history; like .gitattributes it is allowed at the root and scanned as text.
        using var estate = new TestEstate();
        estate.WriteFile(".gitattributes", "* text=auto eol=lf\n");
        estate.WriteFile(".mailmap", "Test Operator <operator@example.invalid>\nTest Operator <operator@example.invalid> <old@example.invalid>\n");
        FindingList checks = EstateChecks.Run(estate.Load());
        Assert.False(checks.HasErrors, string.Join("\n", checks));
        Assert.DoesNotContain(checks, f => f.Location.StartsWith(".mailmap", StringComparison.Ordinal));

        estate.WriteFile(".mailmap", "Test Operator <operator@example.invalid> /Users/someone/mailmap\r\n");
        checks = EstateChecks.Run(estate.Load());
        Assert.Contains(checks, f => f.Code == "portability.absolute-path" && f.Location == ".mailmap:1");
        Assert.Contains(checks, f => f.Code == "layout.line-endings" && f.Location == ".mailmap");
        Assert.DoesNotContain(checks, f => f.Code == "layout.unexpected");
    }

    [Fact]
    public void DocumentRevisionsDetectDrift()
    {
        using var estate = new TestEstate();
        estate.WriteFile("design/master.md", "# Master\n");
        string hash = ContentHash.Sha256File(Path.Combine(estate.Root, "design", "master.md"));
        estate.Add("document-revision", estate.BuilderId, $$"""{"path":"design/master.md","title":"Master","hash":"{{hash}}","bytes":9,"mediaType":"text/markdown","revision":1,"summary":"First."}""");
        Assert.DoesNotContain(EstateChecks.Run(estate.Load()), f => f.Code == "document.drift");
        estate.WriteFile("design/master.md", "# Master (edited)\n");
        string now = ContentHash.Sha256File(Path.Combine(estate.Root, "design", "master.md"));
        RecordEnvelope pin = Assert.Single(estate.Load().Current("document-revision"));
        Finding drift = Assert.Single(EstateChecks.Run(estate.Load()), f => f.Code == "document.drift");
        Assert.Equal(Severity.Error, drift.Severity);
        Assert.Equal("design/master.md", drift.Location);
        Assert.Equal($"The file changed after revision record {pin.Id} pinned it. The revision pinned {hash}; the file now has {now}. "
            + "Record a new document-revision that supersedes it.", drift.Message);
    }

    [Fact]
    public void AnAuthoredContentDriftSaysBothDigestsCoverTheAuthoredContent()
    {
        // FIX-157: a document whose revision history is generated pins its authored content, so the finding says what the two
        // labeled digests cover; neither is the digest of the whole file.
        using TestEstate estate = RevisionConversionHistoryTests.RecordedFixture();
        const string path = "design/example.md";
        string full = Path.Combine(estate.Root, path);
        estate.WriteFile(path, File.ReadAllText(full).Replace("Body.", "Changed body.", StringComparison.Ordinal));
        EstateModel model = estate.Load();
        RecordEnvelope pin = Assert.Single(model.Current("document-revision"));
        Assert.True(RevisionLines.IsAuthored(pin));
        string pinned = EstateModel.BodyString(pin, "hash")!;
        string now = ContentHash.Sha256(RevisionLines.AuthoredContent(File.ReadAllBytes(full)));
        Assert.NotEqual(ContentHash.Sha256File(full), now);
        Finding drift = Assert.Single(EstateChecks.Run(model), f => f.Code == "document.drift");
        Assert.Equal(Severity.Error, drift.Severity);
        Assert.Equal(path, drift.Location);
        Assert.Equal($"The file changed after revision record {pin.Id} pinned it. The revision pinned {pinned}; the file now has {now}. "
            + "Both digests cover the authored content, not the generated revision history. "
            + "Record a new document-revision that supersedes it.", drift.Message);
    }

    [Fact]
    public void ARetiredDocumentMayBeRemovedWithoutBeingMissing()
    {
        using var estate = new TestEstate();
        estate.WriteFile("docs/temp.md", "temporary\n");
        string hash = ContentHash.Sha256File(Path.Combine(estate.Root, "docs", "temp.md"));
        estate.Add("document-revision", estate.BuilderId, $$"""{"path":"docs/temp.md","title":"Temp","hash":"{{hash}}","bytes":10,"mediaType":"text/markdown","revision":1,"summary":"Temporary."}""");
        RecordEnvelope pending = estate.Add("retirement", estate.BuilderId, """{"path":"docs/temp.md","reason":"Working document.","condition":"When accepted."}""");
        File.Delete(Path.Combine(estate.Root, "docs", "temp.md"));
        Assert.Contains(EstateChecks.Run(estate.Load()), f => f.Code == "document.missing");
        estate.Add("retirement", estate.BuilderId, """{"path":"docs/temp.md","reason":"Working document.","condition":"When accepted.","retiredAt":"2026-10-13T16:00:00Z"}""", supersedes: pending.Id);
        FindingList checks = EstateChecks.Run(estate.Load());
        Assert.DoesNotContain(checks, f => f.Code == "document.missing");
        Assert.Contains(checks, f => f.Code == "document.retired");
    }

    [Fact]
    public void RetirementsAreEnforced()
    {
        using var estate = new TestEstate();
        estate.WriteFile("docs/bootstrap-notes.md", "temporary\n");
        RecordEnvelope pending = estate.Add("retirement", estate.BuilderId, """{"path":"docs/bootstrap-notes.md","reason":"Bootstrap notes.","condition":"When the CLI exists."}""");
        Assert.Contains(EstateChecks.Run(estate.Load()), f => f.Code == "retirement.pending");
        estate.Add("retirement", estate.BuilderId, """{"path":"docs/bootstrap-notes.md","reason":"Bootstrap notes.","condition":"When the CLI exists.","retiredAt":"2026-10-13T13:00:00Z"}""", supersedes: pending.Id);
        Assert.Contains(EstateChecks.Run(estate.Load()), f => f.Code == "retirement.present");
        File.Delete(Path.Combine(estate.Root, "docs", "bootstrap-notes.md"));
        Assert.DoesNotContain(EstateChecks.Run(estate.Load()), f => f.Code.StartsWith("retirement.", StringComparison.Ordinal));
    }

    [Fact]
    public void WordsRunIntoNumbersAreFlaggedButIdentifiersAreNot()
    {
        using var estate = new TestEstate();
        estate.WriteFile("docs/notes.md", "On October13 we saved checkpoint2693.\nThe hash sha256:abc and `code42` and version 0.1.0 and net10.0 and base64 are fine; M0 and 01M4TV are keys.\n");
        FindingList checks = EstateChecks.Run(estate.Load());
        var spacing = checks.Where(f => f.Code == "writing.spacing").ToList();
        Assert.Equal(2, spacing.Count);
        Assert.All(spacing, f => Assert.Equal("docs/notes.md:1", f.Location));
    }

    [Fact]
    public void StatusJsonIsCanonicalAndStable()
    {
        using var estate = new TestEstate();
        EstateModel model = estate.Load();
        string first = EstateStatus.RenderJson(model, EstateChecks.Run(model));
        string second = EstateStatus.RenderJson(estate.Load(), EstateChecks.Run(model));
        Assert.Equal(first, second);
        Assert.EndsWith("}\n", first, StringComparison.Ordinal);
    }
}
