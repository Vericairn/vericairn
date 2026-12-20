// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.DocsTool;
using Vericairn.Packs.Software;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Runtime.Providers;

namespace Vericairn.Cli.Tests;

/// <summary>
/// A release's documentation set prepared by the build tooling alone (DOCS-11): assembled from the declared documents, its approved
/// section inserted byte for byte, frozen into the checksum index and described in the release index, each step idempotent and
/// refusing rather than overwriting, and the recent sets reproduced from their own files.
/// </summary>
[Collection("cli")]
[Trait("Journey", "D19-G")]
public class DocsSetPreparationTests
{
    private const string Index = """
        {
          "format": "vericairn.frozen-docs/1",
          "sets": {
            "0.0.9": {
              "README.md": "sha256:0000000000000000000000000000000000000000000000000000000000000000"
            }
          }
        }

        """;

    // The ordinal order the index lists a set's files in: upper case before lower case, a directory's files by their full path.
    private static readonly string[] FrozenOrder = ["README.md", "frameworks/a.md", "guide.md", "manifest.json"];

    [Fact]
    public void AssembleCopiesTheDeclaredGuidesByteForByteAndNeverOverwritesTheOverview()
    {
        string root = CliHarness.TempDirectory("docs-assemble");
        try
        {
            string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, "9.9.9");
            Directory.CreateDirectory(Path.Combine(docs, "frameworks"));
            Directory.CreateDirectory(set);
            byte[] install = Encoding.UTF8.GetBytes("# Install 9.9.9\n\nNo final line break, and ünïcode");
            File.WriteAllBytes(Path.Combine(docs, "install.md"), install);
            File.WriteAllText(Path.Combine(docs, "api-v1.md"), "# API v1\n");
            File.WriteAllText(Path.Combine(docs, "frameworks", "autogen.md"), "# AutoGen\n");
            File.WriteAllText(Path.Combine(docs, "cli-client-outcomes.md"), "# The maintained copy, never copied over the generated one\n");
            string[] declared = ["README.md", "install.md", "api.md", "api-v1.md", "cli-client-outcomes.md", "frameworks/autogen.md", "release-notes.md"];
            string declaration = Path.Combine(releases, "documents.json");
            File.WriteAllText(declaration, JsonSerializer.Serialize(declared));
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = "9.9.9", documents = declared }));
            File.WriteAllText(Path.Combine(set, "cli-client-outcomes.md"), "# Generated\n");

            (int code, string text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: true, keepReferences: true));
            Assert.True(code == 0, text);
            JsonElement result = JsonDocument.Parse(text).RootElement;
            Assert.Equal("pending", result.GetProperty("overview").GetString());
            Assert.Equal(["README.md", "release-notes.md"], result.GetProperty("pending").EnumerateArray().Select(p => p.GetString()!));
            Assert.Equal(install, File.ReadAllBytes(Path.Combine(set, "install.md")));
            Assert.Equal(File.ReadAllBytes(Path.Combine(docs, "api-v1.md")), File.ReadAllBytes(Path.Combine(set, "api.md")));
            Assert.Equal(File.ReadAllBytes(Path.Combine(docs, "api-v1.md")), File.ReadAllBytes(Path.Combine(set, "api-v1.md")));
            Assert.Equal("# AutoGen\n", File.ReadAllText(Path.Combine(set, "frameworks", "autogen.md")));
            Assert.Equal("# Generated\n", File.ReadAllText(Path.Combine(set, "cli-client-outcomes.md")));
            Assert.False(File.Exists(Path.Combine(set, "README.md")));

            // The overview is taken once from a file; the set's own overview is then kept and never overwritten.
            string overview = Path.Combine(root, "overview.md");
            File.WriteAllText(overview, "# Vericairn 9.9.9\n\nThe overview.\n");
            Assert.Equal(0, Tool(() => ReferenceSet.Assemble(set, declaration, json: false, overview: overview, keepReferences: true)).Code);
            Assert.Equal(File.ReadAllBytes(overview), File.ReadAllBytes(Path.Combine(set, "README.md")));
            File.WriteAllText(Path.Combine(set, "README.md"), "# Vericairn 9.9.9\n\nRevised in the set.\n");
            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, overview: overview, keepReferences: true));
            Assert.Equal(2, code);
            Assert.Contains("never overwritten", text, StringComparison.Ordinal);
            Assert.Equal("# Vericairn 9.9.9\n\nRevised in the set.\n", File.ReadAllText(Path.Combine(set, "README.md")));
            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true));
            Assert.True(code == 0, text);
            Assert.Contains("README.md kept", text, StringComparison.Ordinal);
            Assert.Equal("# Vericairn 9.9.9\n\nRevised in the set.\n", File.ReadAllText(Path.Combine(set, "README.md")));

            // Assembling again changes nothing; a revised guide is copied again.
            Dictionary<string, byte[]> before = Snapshot(set);
            Assert.Equal(0, Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true)).Code);
            AssertSame(before, Snapshot(set));
            File.WriteAllText(Path.Combine(docs, "frameworks", "autogen.md"), "# AutoGen, revised\n");
            Assert.Equal(0, Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true)).Code);
            Assert.Equal("# AutoGen, revised\n", File.ReadAllText(Path.Combine(set, "frameworks", "autogen.md")));

            // Every missing guide is named before anything is written.
            File.Delete(Path.Combine(docs, "install.md"));
            File.Delete(Path.Combine(docs, "api-v1.md"));
            File.WriteAllText(Path.Combine(docs, "frameworks", "autogen.md"), "# AutoGen, unread\n");
            before = Snapshot(set);
            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true));
            Assert.Equal(2, code);
            Assert.Contains("install.md, api-v1.md (copied as api.md), api-v1.md", text, StringComparison.Ordinal);
            AssertSame(before, Snapshot(set));

            // Kept references must document this version and these documents; a set is named for its version; a frozen set is never assembled.
            File.WriteAllBytes(Path.Combine(docs, "install.md"), install);
            File.WriteAllText(Path.Combine(docs, "api-v1.md"), "# API v1\n");
            File.WriteAllText(declaration, JsonSerializer.Serialize(declared.Append("extra.md")));
            File.WriteAllText(Path.Combine(docs, "extra.md"), "# Extra\n");
            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true));
            Assert.Equal(2, code);
            Assert.Contains("other documents than the declaration", text, StringComparison.Ordinal);
            File.WriteAllText(declaration, JsonSerializer.Serialize(declared));
            string draft = Path.Combine(releases, "draft");
            Directory.CreateDirectory(draft);
            (code, text) = Tool(() => ReferenceSet.Assemble(draft, declaration, json: false, keepReferences: true));
            Assert.Equal(2, code);
            Assert.Contains("named for its version", text, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index.Replace("\"0.0.9\"", "\"9.9.9\"", StringComparison.Ordinal));
            before = Snapshot(set);
            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true));
            Assert.Equal(2, code);
            Assert.Contains("is frozen", text, StringComparison.Ordinal);
            AssertSame(before, Snapshot(set));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void AssembleGeneratesTheReferencesOnlyForTheBuildsOwnVersionAndAgainChangesNothing()
    {
        string root = CliHarness.TempDirectory("docs-assemble-build");
        try
        {
            string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, ReferenceSet.ReleaseVersion);
            Directory.CreateDirectory(releases);
            string[] declared = ["README.md", "install.md", "cli-reference.md", "cli-client-outcomes.md", "api-reference.md", "record-reference.md", "api.md", "release-notes.md", "llms.txt", "llms-full.txt"];
            string declaration = Path.Combine(releases, "documents.json");
            File.WriteAllText(declaration, JsonSerializer.Serialize(declared));
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            File.WriteAllText(Path.Combine(docs, "install.md"), $"# Install {ReferenceSet.ReleaseVersion}\n");
            File.WriteAllText(Path.Combine(docs, "api-v1.md"), "# API v1\n");
            File.WriteAllText(Path.Combine(docs, "cli-client-outcomes.md"), "# The maintained copy\n");

            string elsewhere = Path.Combine(releases, "0.0.1");
            (int code, string text) = Tool(() => ReferenceSet.Assemble(elsewhere, declaration, json: false));
            Assert.Equal(2, code);
            Assert.Contains($"this build is {ReferenceSet.ReleaseVersion}: set VersionPrefix to 0.0.1", text, StringComparison.Ordinal);
            Assert.False(Directory.Exists(elsewhere));

            (code, text) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false));
            Assert.True(code == 0, text);
            using (JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(set, "manifest.json"))))
            {
                Assert.Equal(ReferenceSet.ReleaseVersion, manifest.RootElement.GetProperty("version").GetString());
                Assert.Equal(declared, manifest.RootElement.GetProperty("documents").EnumerateArray().Select(d => d.GetString()!));
            }

            Assert.Contains("## Interrupted client requests", File.ReadAllText(Path.Combine(set, "cli-client-outcomes.md")), StringComparison.Ordinal);
            Assert.Equal("# API v1\n", File.ReadAllText(Path.Combine(set, "api.md")));
            Assert.False(File.Exists(Path.Combine(set, "api-v1.md")));
            Dictionary<string, byte[]> before = Snapshot(set);
            Assert.Equal(0, Tool(() => ReferenceSet.Assemble(set, declaration, json: false)).Code);
            AssertSame(before, Snapshot(set));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void InsertPlacesTheApprovedSectionByteForByteOnceBeforeItsAnchor()
    {
        string root = CliHarness.TempDirectory("docs-insert");
        try
        {
            string releases = Path.Combine(root, "releases"), set = Path.Combine(releases, "9.9.9");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            string notes = Path.Combine(set, "release-notes.md");
            const string Original = "# Release notes, Vericairn 9.9.9\n\nPrepared from the records.\n\n## What the release contains\n\n- Work.\n";
            File.WriteAllText(notes, Original);
            string section = Path.Combine(root, "security.md");
            byte[] approved = Encoding.UTF8.GetBytes("## Security\n\nVericairn 9.9.9 corrects one weakness — in ünïcode.\n");
            File.WriteAllBytes(section, approved);
            string hash = ContentHash.Sha256(approved);

            (int code, string text) = Tool(() => ReferenceSet.Insert(set, section, json: true, expectedHash: hash));
            Assert.True(code == 0, text);
            Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("inserted").GetBoolean());
            byte[] expected = [.. Encoding.UTF8.GetBytes("# Release notes, Vericairn 9.9.9\n\nPrepared from the records.\n\n"), .. approved, (byte)'\n',
                .. Encoding.UTF8.GetBytes("## What the release contains\n\n- Work.\n")];
            Assert.Equal(expected, File.ReadAllBytes(notes));

            // The same bytes again change nothing; other bytes under the same heading, or unapproved bytes, are refused.
            (code, text) = Tool(() => ReferenceSet.Insert(set, section, json: true));
            Assert.Equal(0, code);
            Assert.False(JsonDocument.Parse(text).RootElement.GetProperty("inserted").GetBoolean());
            Assert.Equal(expected, File.ReadAllBytes(notes));
            File.WriteAllText(section, "## Security\n\nAnother text.\n");
            (code, text) = Tool(() => ReferenceSet.Insert(set, section, json: false));
            Assert.Equal(2, code);
            Assert.Contains("already holds a section headed \"## Security\"", text, StringComparison.Ordinal);
            (code, text) = Tool(() => ReferenceSet.Insert(set, section, json: false, expectedHash: hash));
            Assert.Equal(2, code);
            Assert.Contains("not the approved " + hash, text, StringComparison.Ordinal);
            Assert.Equal(expected, File.ReadAllBytes(notes));

            // A section that ends without a line break, or with a blank line, keeps its bytes and one blank line before the anchor.
            File.WriteAllText(notes, Original);
            File.WriteAllText(section, "## Security\n\nNo final line break.");
            Assert.Equal(0, Tool(() => ReferenceSet.Insert(set, section, json: false)).Code);
            Assert.Contains("\n\n## Security\n\nNo final line break.\n\n## What the release contains\n", File.ReadAllText(notes), StringComparison.Ordinal);
            File.WriteAllText(notes, Original);
            File.WriteAllText(section, "## Security\n\nA final blank line.\n\n");
            Assert.Equal(0, Tool(() => ReferenceSet.Insert(set, section, json: false)).Code);
            Assert.Contains("\n\n## Security\n\nA final blank line.\n\n## What the release contains\n", File.ReadAllText(notes), StringComparison.Ordinal);
            Assert.Equal(0, Tool(() => ReferenceSet.Insert(set, section, json: false)).Code);

            // A missing or repeated anchor, carriage returns, a section without its heading or holding the anchor are refused.
            foreach ((string document, string content, string refusal) in new[]
            {
                ("# Notes\n\nNo anchor.\n", "## Security\n\nText.\n", "has no line \"## What the release contains\""),
                ("# Notes\n\n## What the release contains\n\n## What the release contains\n", "## Security\n\nText.\n", "has 2 lines"),
                (Original, "## Security\r\n\r\nText.\r\n", "carriage returns"),
                (Original, "Security\n\nText.\n", "must begin with its heading line"),
                (Original, "## Security\n\n## What the release contains\n", "holds the anchor line"),
            })
            {
                File.WriteAllText(notes, document);
                File.WriteAllText(section, content);
                (code, text) = Tool(() => ReferenceSet.Insert(set, section, json: false));
                Assert.Equal(2, code);
                Assert.Contains(refusal, text, StringComparison.Ordinal);
                Assert.Equal(document, File.ReadAllText(notes));
            }

            // A frozen set is never changed.
            File.WriteAllText(notes, Original);
            File.WriteAllText(section, "## Security\n\nText.\n");
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index.Replace("\"0.0.9\"", "\"9.9.9\"", StringComparison.Ordinal));
            (code, text) = Tool(() => ReferenceSet.Insert(set, section, json: false));
            Assert.Equal(2, code);
            Assert.Contains("is frozen", text, StringComparison.Ordinal);
            Assert.Equal(Original, File.ReadAllText(notes));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void FreezeIndexesEveryFileOfACompleteSetAndNeverChangesAFrozenOne()
    {
        string root = CliHarness.TempDirectory("docs-freeze");
        try
        {
            string releases = Path.Combine(root, "releases"), set = Path.Combine(releases, "0.1.0");
            Directory.CreateDirectory(Path.Combine(set, "frameworks"));
            string index = Path.Combine(releases, "frozen-sha256.json");
            File.WriteAllText(index, Index);
            File.WriteAllText(Path.Combine(releases, "documents.json"), """["README.md", "guide.md", "frameworks/a.md"]""");
            File.WriteAllText(Path.Combine(set, "manifest.json"), """{"format":"vericairn.docs/1","version":"0.1.0","documents":["README.md","guide.md","frameworks/a.md"]}""");
            File.WriteAllText(Path.Combine(set, "README.md"), "# Vericairn 0.1.0\n");
            File.WriteAllText(Path.Combine(set, "guide.md"), "# Guide\n");
            File.WriteAllText(Path.Combine(set, "frameworks", "a.md"), "# A\n");

            // An incomplete set and a file the set should not hold are refused, and the index is untouched.
            File.WriteAllText(Path.Combine(set, "README.md"), "# Without its version\n");
            (int code, string text) = Tool(() => ReferenceSet.Freeze(set, json: false));
            Assert.Equal(1, code);
            Assert.Contains("Does not name the version 0.1.0", text, StringComparison.Ordinal);
            Assert.Contains("is incomplete, so it is not frozen", text, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(set, "README.md"), "# Vericairn 0.1.0\n");
            File.WriteAllText(Path.Combine(set, ".DS_Store"), "stray");
            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: false));
            Assert.Equal(2, code);
            Assert.Contains("neither declared nor generated: .DS_Store", text, StringComparison.Ordinal);
            File.Delete(Path.Combine(set, ".DS_Store"));
            Assert.Equal(Index, File.ReadAllText(index));

            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: true));
            Assert.True(code == 0, text);
            Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("added").GetBoolean());
            string Entry(string path) => $"      \"{path}\": \"{ContentHash.Sha256File(Path.Combine(set, path))}\"";
            string frozen = Index[..Index.LastIndexOf("\n  }\n}", StringComparison.Ordinal)] + ",\n    \"0.1.0\": {\n"
                + string.Join(",\n", FrozenOrder.Select(Entry)) + "\n    }\n  }\n}\n";
            Assert.Equal(frozen, File.ReadAllText(index));

            // Freezing again changes nothing; a frozen set whose files changed, gained or lost one is refused and the index kept.
            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: true));
            Assert.Equal(0, code);
            Assert.False(JsonDocument.Parse(text).RootElement.GetProperty("added").GetBoolean());
            File.WriteAllText(Path.Combine(set, "guide.md"), "# Guide, edited\n");
            File.WriteAllText(Path.Combine(set, "extra.md"), "# Extra\n");
            File.Delete(Path.Combine(set, "frameworks", "a.md"));
            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: false));
            Assert.Equal(2, code);
            Assert.Contains("frameworks/a.md missing; guide.md changed; extra.md added", text, StringComparison.Ordinal);
            Assert.Equal(frozen, File.ReadAllText(index));

            // A manifest that documents another version than its directory is refused.
            string other = Path.Combine(releases, "0.2.0");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "manifest.json"), """{"format":"vericairn.docs/1","version":"0.1.0","documents":["README.md"]}""");
            File.WriteAllText(Path.Combine(other, "README.md"), "# Vericairn 0.1.0 and 0.2.0\n");
            File.WriteAllText(Path.Combine(root, "readme-only.json"), """["README.md"]""");
            (code, text) = Tool(() => ReferenceSet.Freeze(other, json: false, declaration: Path.Combine(root, "readme-only.json")));
            Assert.Equal(2, code);
            Assert.Contains("documents 0.1.0, not 0.2.0", text, StringComparison.Ordinal);
            Assert.Equal(frozen, File.ReadAllText(index));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void TheLlmsFilesCoverEveryDeclaredDocumentAndTheRootPointsAtTheLatestFrozenSet()
    {
        // DOCS-38: a set that declares llms.txt and llms-full.txt holds them as its documents render them, written before it is
        // frozen; the repository's root llms.txt then points at it, never back at an earlier version.
        string root = CliHarness.TempDirectory("docs-llms");
        try
        {
            string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, "0.1.0");
            Directory.CreateDirectory(Path.Combine(set, "frameworks"));
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            string[] declared = ["README.md", "guide.md", "frameworks/a.md", "api.md", "api-v1.md", "llms.txt", "llms-full.txt"];
            File.WriteAllText(Path.Combine(releases, "documents.json"), JsonSerializer.Serialize(declared));
            File.WriteAllText(Path.Combine(set, "manifest.json"), $$"""{"format":"vericairn.docs/1","version":"0.1.0","documents":{{JsonSerializer.Serialize(declared)}}}""");
            File.WriteAllText(Path.Combine(set, "README.md"), "# Vericairn 0.1.0\n\nThe overview.\n");
            File.WriteAllText(Path.Combine(set, "guide.md"), "Preface without a heading.\n\n# The [operator's] guide\n");
            File.WriteAllText(Path.Combine(set, "frameworks", "a.md"), "# Framework A");
            File.WriteAllText(Path.Combine(set, "api.md"), "# API v1\n");
            File.WriteAllText(Path.Combine(set, "api-v1.md"), "# API v1\n");

            // Without them the set is incomplete and is not frozen.
            (int code, string text) = Tool(() => ReferenceSet.Freeze(set, json: false));
            Assert.Equal(1, code);
            Assert.Contains("llms.txt", text, StringComparison.Ordinal);

            (code, text) = Tool(() => ReferenceSet.Llms(set, json: false));
            Assert.True(code == 0, text);
            Assert.Contains("cover its 5 documents (written)", text, StringComparison.Ordinal);
            Assert.Equal("""
                # Vericairn 0.1.0

                > The documentation set of Vericairn 0.1.0, frozen with the release: its 5 guides, references and release notes, each linked below by its title.

                Links are relative to this file, which is docs/releases/0.1.0/llms.txt in the repository at the release's tag v0.1.0, and the root of vericairn-0.1.0-docs.zip. llms-full.txt holds every document below in one file, in this order.

                ## Documents

                - [Vericairn 0.1.0](README.md)
                - [The \[operator's\] guide](guide.md)
                - [Framework A](frameworks/a.md)
                - [API v1](api.md)
                - [API v1](api-v1.md)

                ## Optional

                - [Every document in one file](llms-full.txt)

                """, File.ReadAllText(Path.Combine(set, "llms.txt")));
            Assert.Equal("""
                # Vericairn 0.1.0, every document in one file

                > The 5 documents llms.txt lists, in its order, each after a line naming its file; a document with the same bytes as an earlier one is named, not repeated.

                <!-- File: README.md -->

                # Vericairn 0.1.0

                The overview.

                <!-- File: guide.md -->

                Preface without a heading.

                # The [operator's] guide

                <!-- File: frameworks/a.md -->

                # Framework A

                <!-- File: api.md -->

                # API v1

                <!-- File: api-v1.md, the same bytes as api.md -->

                """, File.ReadAllText(Path.Combine(set, "llms-full.txt")));
            (code, text) = Tool(() => ReferenceSet.Llms(set, json: true));
            Assert.True(code == 0, text);
            Assert.False(JsonDocument.Parse(text).RootElement.GetProperty("written").GetBoolean());

            // Not frozen yet, so the root is not pointed at it.
            (code, text) = Tool(() => ReferenceSet.PointRoot(set, json: false));
            Assert.Equal(2, code);
            Assert.False(File.Exists(Path.Combine(root, "llms.txt")));

            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: false));
            Assert.True(code == 0, text);
            using (JsonDocument index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(releases, "frozen-sha256.json"))))
            {
                JsonElement frozen = index.RootElement.GetProperty("sets").GetProperty("0.1.0");
                Assert.True(frozen.TryGetProperty("llms.txt", out _) && frozen.TryGetProperty("llms-full.txt", out _));
            }

            // A frozen set's llms files are never written again.
            (code, text) = Tool(() => ReferenceSet.Llms(set, json: false));
            Assert.Equal(2, code);
            Assert.Contains("is frozen", text, StringComparison.Ordinal);

            (code, text) = Tool(() => ReferenceSet.PointRoot(set, json: false));
            Assert.True(code == 0, text);
            string pointer = File.ReadAllText(Path.Combine(root, "llms.txt"));
            Assert.StartsWith("# Vericairn\n\n> Vericairn's documentation, frozen with each release. The current set is 0.1.0's;", pointer, StringComparison.Ordinal);
            Assert.Contains("- [Vericairn 0.1.0](docs/releases/0.1.0/llms.txt): the current set's index", pointer, StringComparison.Ordinal);
            Assert.Contains("- [Vericairn 0.1.0, every document in one file](docs/releases/0.1.0/llms-full.txt)\n", pointer, StringComparison.Ordinal);
            Assert.Contains("- [Every documentation set](docs/releases/README.md)", pointer, StringComparison.Ordinal);
            (code, text) = Tool(() => ReferenceSet.PointRoot(set, json: true));
            Assert.False(JsonDocument.Parse(text).RootElement.GetProperty("written").GetBoolean());

            // A root that points at a later version is left as it is when an earlier line's set is prepared.
            string later = pointer.Replace("0.1.0", "0.2.0", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(root, "llms.txt"), later);
            (code, text) = Tool(() => ReferenceSet.PointRoot(set, json: false));
            Assert.True(code == 0, text);
            Assert.Contains("points at the later 0.2.0", text, StringComparison.Ordinal);
            Assert.Equal(later, File.ReadAllText(Path.Combine(root, "llms.txt")));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void ASetThatDeclaresNoLlmsFilesGetsNoneAndSetsOutsideDocsReleasesNoRootFile()
    {
        string root = CliHarness.TempDirectory("docs-no-llms");
        try
        {
            string releases = Path.Combine(root, "releases"), set = Path.Combine(releases, "0.1.0");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            File.WriteAllText(Path.Combine(releases, "documents.json"), """["README.md"]""");
            File.WriteAllText(Path.Combine(set, "manifest.json"), """{"format":"vericairn.docs/1","version":"0.1.0","documents":["README.md"]}""");
            File.WriteAllText(Path.Combine(set, "README.md"), "# Vericairn 0.1.0\n");
            (int code, string text) = Tool(() => ReferenceSet.Llms(set, json: false));
            Assert.True(code == 0, text);
            Assert.Contains("declares no llms.txt; nothing written", text, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(set, "llms.txt")));
            (code, text) = Tool(() => ReferenceSet.Freeze(set, json: false));
            Assert.True(code == 0, text);
            (code, text) = Tool(() => ReferenceSet.PointRoot(set, json: false));
            Assert.True(code == 0, text);
            Assert.Contains("not under docs/releases", text, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(root, "llms.txt", SearchOption.AllDirectories));
        }
        finally { CliHarness.Delete(root); }
    }

    [Fact]
    public void IndexAddsAFrozenSetsParagraphNewestFirstAndNeverRewritesOne()
    {
        string root = CliHarness.TempDirectory("docs-index");
        try
        {
            string releases = Path.Combine(root, "releases"), set = Path.Combine(releases, "0.1.0");
            Directory.CreateDirectory(set);
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index.Replace("\"0.0.9\": {", "\"0.1.0\": {},\n    \"0.0.9\": {", StringComparison.Ordinal));
            string readme = Path.Combine(releases, "README.md");
            const string Original = "# Release documentation sets\n\nIntro.\n\n## Documentation sets\n\nThe [0.0.9 set](0.0.9/README.md) is earlier.\n\n## What a set holds\n";
            File.WriteAllText(readme, Original);
            string paragraph = Path.Combine(root, "paragraph.md");
            File.WriteAllText(paragraph, "The [0.1.0 set](0.1.0/README.md) is prepared for the next release,\nwith ünïcode across two lines.\n");

            (int code, string text) = Tool(() => ReferenceSet.IndexParagraph(set, paragraph, json: true));
            Assert.True(code == 0, text);
            Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("added").GetBoolean());
            string expected = "# Release documentation sets\n\nIntro.\n\n## Documentation sets\n\nThe [0.1.0 set](0.1.0/README.md) is prepared for the next release,\nwith ünïcode across two lines.\n\nThe [0.0.9 set](0.0.9/README.md) is earlier.\n\n## What a set holds\n";
            Assert.Equal(Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(readme));

            // The same paragraph again changes nothing; other words for the same set are the living-document pass's to write.
            (code, text) = Tool(() => ReferenceSet.IndexParagraph(set, paragraph, json: true));
            Assert.Equal(0, code);
            Assert.False(JsonDocument.Parse(text).RootElement.GetProperty("added").GetBoolean());
            File.WriteAllText(paragraph, "The [0.1.0 set](0.1.0/README.md) is published.\n");
            (code, text) = Tool(() => ReferenceSet.IndexParagraph(set, paragraph, json: false));
            Assert.Equal(2, code);
            Assert.Contains("already describes the 0.1.0 set in other words", text, StringComparison.Ordinal);
            Assert.Equal(expected, File.ReadAllText(readme));

            // An unfrozen set, a paragraph without the set's link or with a blank line, and an index without its heading are refused.
            File.WriteAllText(readme, Original);
            foreach ((string version, string content, string refusal) in new[]
            {
                ("0.2.0", "The [0.2.0 set](0.2.0/README.md) is prepared.\n", "0.2.0 is not frozen"),
                ("0.1.0", "The 0.1.0 set is prepared.\n", "must link the set's overview as [0.1.0 set](0.1.0/README.md)"),
                ("0.1.0", "The [0.1.0 set](0.1.0/README.md) is prepared.\n\nA second paragraph.\n", "must be one paragraph"),
            })
            {
                Directory.CreateDirectory(Path.Combine(releases, version));
                File.WriteAllText(paragraph, content);
                (code, text) = Tool(() => ReferenceSet.IndexParagraph(Path.Combine(releases, version), paragraph, json: false));
                Assert.Equal(2, code);
                Assert.Contains(refusal, text, StringComparison.Ordinal);
                Assert.Equal(Original, File.ReadAllText(readme));
            }

            File.WriteAllText(readme, "# Release documentation sets\n\nNo sets heading.\n");
            File.WriteAllText(paragraph, "The [0.1.0 set](0.1.0/README.md) is prepared.\n");
            (code, text) = Tool(() => ReferenceSet.IndexParagraph(set, paragraph, json: false));
            Assert.Equal(2, code);
            Assert.Contains("has no line \"## Documentation sets\"", text, StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(root); }
    }

    // The recent sets, rebuilt from their own generated files, notes and authored inputs with the commands alone, reproduce every
    // byte of the set, of the checksum index and of the release index. The references and the notes were produced by the build and
    // the estate of their time, which these fixtures keep; the steps reproduced here are the ones the builder took by hand.
    [Theory]
    [InlineData("0.8.3")]
    [InlineData("0.8.4")]
    [InlineData("0.9.0")]
    [InlineData("0.9.1")]
    public void ARecentSetIsReproducedByteForByteFromItsOwnFiles(string version)
    {
        string repository = Repository();
        string committed = Path.Combine(repository, "docs", "releases", version);
        string root = CliHarness.TempDirectory("docs-reproduce-" + version);
        try
        {
            string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, version);
            Directory.CreateDirectory(set);
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(committed, "manifest.json")));
            JsonElement companions = manifest.RootElement.GetProperty("companions");
            string[] declared = [.. manifest.RootElement.GetProperty("documents").EnumerateArray().Select(d => d.GetString()!)];
            var generated = new HashSet<string>(StringComparer.Ordinal) { "manifest.json", manifest.RootElement.GetProperty("referenceInventory").GetString()! };
            foreach (string list in new[] { "inputs", "outputs" })
                generated.UnionWith(companions.GetProperty(list).EnumerateArray().Select(e => e.GetProperty("path").GetString()!));
            File.WriteAllText(Path.Combine(releases, "documents.json"), JsonSerializer.Serialize(declared));
            foreach (string path in generated) Copy(Path.Combine(committed, path), Path.Combine(set, path));
            // The maintained guides as they stood: the set's copies are their bytes, and api.md is a copy of api-v1.md.
            foreach (string name in declared.Where(d => !generated.Contains(d) && d is not ("README.md" or "release-notes.md")).Select(d => d == "api.md" ? "api-v1.md" : d).Distinct())
                Copy(Path.Combine(committed, name), Path.Combine(docs, name));
            Copy(Path.Combine(repository, "docs", "cli-client-outcomes.md"), Path.Combine(docs, "cli-client-outcomes.md"));

            // The notes as rendered, without the operator's approved section, and that section as approved.
            byte[] notes = File.ReadAllBytes(Path.Combine(committed, "release-notes.md"));
            int start = notes.AsSpan().IndexOf("\n## Security\n"u8) + 1, end = notes.AsSpan().IndexOf("\n## What the release contains\n"u8) + 1;
            Assert.True(start > 0 && end > start);
            File.WriteAllBytes(Path.Combine(root, "security.md"), notes[start..end]);
            File.WriteAllBytes(Path.Combine(set, "release-notes.md"), [.. notes[..start], .. notes[end..]]);
            Copy(Path.Combine(committed, "README.md"), Path.Combine(root, "overview.md"));

            // The checksum index as it stood before the set was frozen, and as it stood after; the release index likewise.
            string frozen = File.ReadAllText(Path.Combine(repository, "docs", "releases", "frozen-sha256.json"));
            string[] later = [.. JsonDocument.Parse(frozen).RootElement.GetProperty("sets").EnumerateObject().Select(s => s.Name).SkipWhile(s => s != version).Skip(1)];
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Truncated(frozen, version));
            string expectedIndex = later.Length == 0 ? frozen : Truncated(frozen, later[0]);
            string sets = File.ReadAllText(Path.Combine(repository, "docs", "releases", "README.md"));
            string expectedReadme = later.Aggregate(sets, Without);
            int paragraphStart = expectedReadme.IndexOf($"\nThe [{version} set]({version}/README.md)", StringComparison.Ordinal) + 1;
            File.WriteAllText(Path.Combine(root, "paragraph.md"), expectedReadme[paragraphStart..expectedReadme.IndexOf("\n\n", paragraphStart, StringComparison.Ordinal)] + "\n");
            File.WriteAllText(Path.Combine(releases, "README.md"), Without(expectedReadme, version));

            string overview = Path.Combine(root, "overview.md"), security = Path.Combine(root, "security.md"), paragraph = Path.Combine(root, "paragraph.md");
            (int code, string output) = Tool(() => ReferenceSet.Assemble(set, Path.Combine(releases, "documents.json"), json: false, overview: overview, keepReferences: true));
            Assert.True(code == 0, output);
            (code, output) = Tool(() => ReferenceSet.Insert(set, security, json: false, expectedHash: ContentHash.Sha256File(security)));
            Assert.True(code == 0, output);
            (code, output) = Tool(() => ReferenceSet.Freeze(set, json: false));
            Assert.True(code == 0, output);
            (code, output) = Tool(() => ReferenceSet.IndexParagraph(set, paragraph, json: false));
            Assert.True(code == 0, output);

            AssertSame(Snapshot(committed), Snapshot(set));
            Assert.Equal(expectedIndex, File.ReadAllText(Path.Combine(releases, "frozen-sha256.json")));
            Assert.Equal(expectedReadme, File.ReadAllText(Path.Combine(releases, "README.md")));
        }
        finally { CliHarness.Delete(root); }

        // The index text up to the set before the named one; the named set and every later one removed.
        static string Truncated(string index, string version) =>
            index[..index.IndexOf($",\n    \"{version}\": {{", StringComparison.Ordinal)] + "\n  }\n}\n";

        static string Without(string readme, string version)
        {
            int at = readme.IndexOf($"\nThe [{version} set]({version}/README.md)", StringComparison.Ordinal) + 1;
            Assert.True(at > 0, version);
            return readme[..at] + readme[(readme.IndexOf("\n\n", at, StringComparison.Ordinal) + 2)..];
        }
    }

    [Fact]
    public void PrepareRunsEveryStepForTheBuildsVersionAndAgainChangesNothing()
    {
        string root = CliHarness.TempDirectory("docs-prepare");
        string scratch = CliHarness.TempDirectory("docs-prepare-scratch");
        try
        {
            string estate = Path.Combine(root, "estate");
            Directory.CreateDirectory(estate);
            string op = CliHarness.Ok("--estate", estate, "--json", "estate", "init", "--name", "Example", "--slug", "example", "--purpose", "Release notes.", "--operator-name", "Operator", "--organization", "Example", "--commit", "0123456789abcdef0123456789abcdef01234567").Json.GetProperty("operator").GetString()!;
            string product = CliHarness.Ok("--estate", estate, "--json", "records", "new", "product", "--by", op, "--body", CliHarness.WriteJson(scratch, "product.json", """{"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""")).Id;
            string release = $$"""{"version":"0.0.9","repository":"Example/widget","commit":"0123456789abcdef0123456789abcdef01234567","status":"candidate","artifacts":[{"name":"widget-0.0.9-linux-x64.zip","hash":"sha256:{{new string('1', 64)}}","bytes":10,"platform":"linux-x64"}],"recordFormat":{"reads":[1,2],"writes":2},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}""";
            CliHarness.Outcome candidate = CliHarness.Ok("--estate", estate, "--json", "records", "new", "release", "--by", op, "--subject", $"product:{product}", "--at", "2026-09-01T01:00:00Z", "--body", CliHarness.WriteJson(scratch, "candidate.json", release));
            CliHarness.Ok("--estate", estate, "--json", "records", "new", "acceptance", "--by", op, "--subject", $"release:{candidate.Id}:{candidate.Hash}", "--at", "2026-09-01T01:01:00Z", "--body", CliHarness.WriteJson(scratch, "accept.json", """{"statement":"Accepted 0.0.9.","basis":[],"self":true}"""));
            CliHarness.Ok("--estate", estate, "--json", "records", "new", "release", "--by", op, "--subject", $"product:{product}", "--supersedes", candidate.Id, "--at", "2026-09-01T01:02:00Z", "--body", CliHarness.WriteJson(scratch, "published.json", release.Replace("\"status\":\"candidate\"", "\"status\":\"published\",\"publishedAt\":\"2026-09-01T01:02:00Z\",\"url\":\"https://example.invalid/releases/0.0.9\"", StringComparison.Ordinal)));

            string version = ReferenceSet.ReleaseVersion;
            string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, version);
            Directory.CreateDirectory(Path.Combine(releases, "0.0.9"));
            File.WriteAllText(Path.Combine(releases, "0.0.9", "manifest.json"), """{"format":"vericairn.docs/1","version":"0.0.9","notes":{"from":"2026-08-01T00:00:00Z","to":"2026-09-01T00:30:00Z"}}""");
            string[] declared = ["README.md", "install.md", "cli-reference.md", "cli-client-outcomes.md", "api-reference.md", "record-reference.md", "api.md", "release-notes.md", "llms.txt", "llms-full.txt"];
            string declaration = Path.Combine(releases, "documents.json");
            File.WriteAllText(declaration, JsonSerializer.Serialize(declared));
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            File.WriteAllText(Path.Combine(releases, "README.md"), "# Release documentation sets\n\n## Documentation sets\n\nThe [0.0.9 set](0.0.9/README.md) is earlier.\n");
            File.WriteAllText(Path.Combine(docs, "install.md"), $"# Install {version}\n");
            File.WriteAllText(Path.Combine(docs, "api-v1.md"), "# API v1\n");
            File.WriteAllText(Path.Combine(docs, "cli-client-outcomes.md"), "# The maintained copy\n");
            string overview = CliHarness.WriteJson(scratch, "overview.md", $"# Vericairn {version}\n\nThe overview.\n");
            string security = CliHarness.WriteJson(scratch, "security.md", "## Security\n\nOne correction.\n");
            string paragraph = CliHarness.WriteJson(scratch, "paragraph.md", $"The [{version} set]({version}/README.md) is prepared for the next release.\n");

            // Without the estate the notes cannot be rendered, and nothing is frozen.
            (int code, string text) = Tool(() => ReferenceSet.Prepare(set, declaration, json: false, overview: overview, security: security, paragraph: paragraph));
            Assert.Equal(2, code);
            Assert.Contains("name the estate with --estate", text, StringComparison.Ordinal);
            Assert.Equal(Index, File.ReadAllText(Path.Combine(releases, "frozen-sha256.json")));

            (code, text) = Tool(() => ReferenceSet.Prepare(set, declaration, json: false, estate, "0.0.9", overview: overview, security: security, securityHash: ContentHash.Sha256File(security), paragraph: paragraph));
            Assert.True(code == 0, text);
            string notes = File.ReadAllText(Path.Combine(set, "release-notes.md"));
            Assert.Contains("since the end of the notes of 0.0.9", notes, StringComparison.Ordinal);
            Assert.Contains("\n\n## Security\n\nOne correction.\n\n## What the release contains\n", notes, StringComparison.Ordinal);
            // DOCS-38: the llms files are written after the approved section, so llms-full.txt holds the notes with it, and the
            // repository's root llms.txt points at the frozen set.
            Assert.Contains("- [Install " + version + "](install.md)\n", File.ReadAllText(Path.Combine(set, "llms.txt")), StringComparison.Ordinal);
            Assert.Contains("<!-- File: release-notes.md -->\n\n" + notes, File.ReadAllText(Path.Combine(set, "llms-full.txt")), StringComparison.Ordinal);
            Assert.Contains($"](docs/releases/{version}/llms.txt)", File.ReadAllText(Path.Combine(root, "llms.txt")), StringComparison.Ordinal);
            using (JsonDocument index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(releases, "frozen-sha256.json"))))
                Assert.Equal(Snapshot(set).Keys.Order(StringComparer.Ordinal), index.RootElement.GetProperty("sets").GetProperty(version).EnumerateObject().Select(p => p.Name));
            Assert.Contains($"## Documentation sets\n\nThe [{version} set]({version}/README.md) is prepared for the next release.\n\nThe [0.0.9 set]", File.ReadAllText(Path.Combine(releases, "README.md")), StringComparison.Ordinal);

            // Prepared again, a frozen set is confirmed against its index and described; nothing changes.
            Dictionary<string, byte[]> before = Snapshot(releases);
            (code, text) = Tool(() => ReferenceSet.Prepare(set, declaration, json: false, estate, "0.0.9", overview: overview, security: security, paragraph: paragraph));
            Assert.True(code == 0, text);
            Assert.Contains("already frozen", text, StringComparison.Ordinal);
            AssertSame(before, Snapshot(releases));
        }
        finally { CliHarness.Delete(root, scratch); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FrozenPrepareAndCompareJudgeHandKeptCommitsBeforeDescribingTheSet(bool prepare, bool older)
    {
        // Keep the fixture beneath the build root so the tool reads its own history, with test answers for the commits below.
        string root = Path.Combine(AppContext.BaseDirectory, "frozen-history-" + Guid.NewGuid().ToString("N"));
        Func<string, CommitPublication?>? previous = ReferenceSet.PublicationForTests;
        try
        {
            string version = older ? "0.7.9" : ReferenceSet.ReleaseVersion;
            string releases = Path.Combine(root, "docs", "releases"), set = Path.Combine(releases, version);
            Directory.CreateDirectory(Path.Combine(set, "guides"));
            string published = new('c', 40), unpublished = new('d', 40);
            ReferenceSet.PublicationForTests = id => id == unpublished ? CommitPublication.Unpublished : CommitPublication.Published;

            string[] declared = ["README.md", "guides/guide.md"];
            string declaration = CliHarness.WriteJson(releases, "documents.json", JsonSerializer.Serialize(declared));
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version, commit = published, documents = declared }));
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Vericairn {version}\n\nThis file still names `{unpublished}`.\n");
            File.WriteAllText(Path.Combine(set, "guides", "guide.md"), $"# Guide\n\nThis file also names `{unpublished}`.\n");
            WriteFrozenIndex(set);
            string releaseIndex = CliHarness.WriteJson(releases, "README.md", "# Release documentation sets\n\n## Documentation sets\n");
            string description = $"The [{version} set]({version}/README.md) is prepared.\n";
            string paragraph = CliHarness.WriteJson(root, "paragraph.md", description);
            Dictionary<string, byte[]> before = Snapshot(root);
            Dictionary<string, byte[]> frozen = Snapshot(set);

            (int code, string output) = prepare
                ? Tool(() => ReferenceSet.Prepare(set, declaration, json: false, paragraph: paragraph))
                : Tool(() => ReferenceSet.CompareWithBuild(set, json: false));

            string severity = older ? "WARNING" : "ERROR";
            Assert.Contains($"{severity} docs.commit README.md: Line 3 names commit {unpublished}", output, StringComparison.Ordinal);
            Assert.Contains($"{severity} docs.commit guides/guide.md: Line 3 names commit {unpublished}", output, StringComparison.Ordinal);
            Assert.DoesNotContain("docs.build-commit manifest.json", output, StringComparison.Ordinal);
            if (prepare && older)
            {
                Assert.Equal(0, code);
                Assert.Contains(description, File.ReadAllText(releaseIndex), StringComparison.Ordinal);
                AssertSame(frozen, Snapshot(set));
            }
            else
            {
                Assert.Equal(1, code);
                if (older) Assert.Contains("ERROR docs.version manifest.json:", output, StringComparison.Ordinal);
                AssertSame(before, Snapshot(root));
            }
        }
        finally
        {
            ReferenceSet.PublicationForTests = previous;
            CliHarness.Delete(root);
        }
    }

    [Fact]
    public void StandaloneCompareJudgesAHeldGuideWithOrWithoutAChecksumIndex()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "compare-guide-" + Guid.NewGuid().ToString("N"));
        Func<string, CommitPublication?>? previous = ReferenceSet.PublicationForTests;
        try
        {
            (string set, _) = GenerateSet(root);
            string commit = new('d', 40);
            ReferenceSet.PublicationForTests = id => id == commit ? CommitPublication.Unpublished : CommitPublication.Published;
            (int code, string output) = Tool(() => ReferenceSet.CompareWithBuild(set, json: false));
            Assert.True(code == 0, output);

            WriteGuide(set, $"# Guide\n\nThis copy still names {MixedCase(commit)}.\n");
            string index = WriteFrozenIndex(set);
            AssertRefusal();
            File.Delete(index);
            AssertRefusal();

            void AssertRefusal()
            {
                Dictionary<string, byte[]> before = Snapshot(root);
                (int result, string findings) = Tool(() => ReferenceSet.CompareWithBuild(set, json: false));
                Assert.Contains($"ERROR docs.commit guides/guide.md: Line 3 names commit {commit}", findings, StringComparison.Ordinal);
                Assert.Equal(1, result);
                AssertSame(before, Snapshot(root));
            }
        }
        finally
        {
            ReferenceSet.PublicationForTests = previous;
            CliHarness.Delete(root);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, true, "[![Elsewhere](icon.png)]")]
    [InlineData(false, true, "[Elsewhere `]`]")]
    [InlineData(true, true, """[<span title="]">Elsewhere</span>]""")]
    [InlineData(false, true, """[<span title="]">Elsewhere</span>]""")]
    public void AFrozenSetJudgesTheBareIdAfterAClosedForeignMarkdownLink(bool prepare, bool spaced, string label = "[Elsewhere]")
    {
        string root = CliHarness.TempDirectory("docs-closed-foreign-link");
        ISourceAdapter? previous = Commands.SourceAdapter;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            (string set, string declaration) = GenerateSet(root);
            string commit = new('d', 40), mixed = MixedCase(commit);
            Commands.SourceAdapter = new ReleaseGateSource(commit, publications: (_, ids) => new CommitPublications(
                "https://github.com/example/primary.git", ids.ToDictionary(id => id,
                    id => id == commit ? CommitPublication.Unpublished : CommitPublication.Published, StringComparer.Ordinal)));
            string gap = spaced ? " " : "";
            WriteGuide(set, $"# Guide\n\n{label}({gap}https://github.com/example/foreign/tree/(old)){mixed}\n[Its commit]({gap}https://github.com/example/foreign/tree/(old)/{mixed})\n");
            WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(set);

            (int code, string output) = PrepareOrCompare(set, declaration, prepare);

            Assert.Contains($"ERROR docs.commit guides/guide.md: Line 3 names commit {commit}", output, StringComparison.Ordinal);
            Assert.DoesNotContain("Lines 3 and 4", output, StringComparison.Ordinal);
            Assert.Equal(1, code);
            AssertSame(before, Snapshot(set));
        }
        finally
        {
            Commands.SourceAdapter = previous;
            CliHarness.Delete(root);
        }
    }

    public static TheoryData<string, bool, bool> ForeignLinkCases()
    {
        var cases = new TheoryData<string, bool, bool>();
        foreach (var (name, _, _) in DocumentationLinkCases.ReviewCases(new string('d', 40)))
        {
            cases.Add(name, true, false);
            cases.Add(name, false, false);
            cases.Add(name, true, true);
            cases.Add(name, false, true);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(ForeignLinkCases))]
    public void FrozenPrepareAndCompareJudgeIdsOutsideValidForeignLinks(string name, bool prepare, bool older)
    {
        string root = CliHarness.TempDirectory("docs-frozen-foreign-link");
        ISourceAdapter? previous = Commands.SourceAdapter;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            (string set, string declaration) = GenerateSet(root);
            string version = ReferenceSet.ReleaseVersion;
            if (older)
            {
                version = "0.7.9";
                string earlierSet = Path.Combine(Path.GetDirectoryName(set)!, version);
                Directory.Move(set, earlierSet);
                set = earlierSet;
                string[] documents = ["README.md", "guides/guide.md"];
                File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new
                {
                    format = "vericairn.docs/1", version, commit = new string('c', 40), documents,
                }));
            }

            string commit = new('d', 40);
            Commands.SourceAdapter = new ReleaseGateSource(commit, publications: (_, ids) => new CommitPublications(
                "https://github.com/Vericairn/vericairn.git", ids.ToDictionary(id => id,
                    id => id == commit ? CommitPublication.Unpublished : CommitPublication.Published, StringComparer.Ordinal)));
            var (_, text, line) = DocumentationLinkCases.ReviewCases(MixedCase(commit)).Single(example => example.Name == name);
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Vericairn {version}\n\n{text}\n\n" +
                $"[Other\nrepository](https://github.com/other/repo/commit/{commit})\n");
            WriteGuide(set, $"# Control\n\nThis guide names `{commit}`.\n");
            WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(root);

            (int code, string output) = PrepareOrCompare(set, declaration, prepare);

            string severity = older ? "WARNING" : "ERROR";
            string[] commitFindings = output.Split('\n').Where(row => row.Contains(" docs.commit ", StringComparison.Ordinal)).ToArray();
            Assert.Contains(commitFindings, finding => finding.StartsWith($"{severity} docs.commit guides/guide.md: Line 3 names commit {commit}", StringComparison.Ordinal));
            Assert.Contains(commitFindings, finding => finding.StartsWith($"{severity} docs.commit README.md: Line {line + 2} names commit {commit}", StringComparison.Ordinal));
            Assert.Equal(2, commitFindings.Length);
            Assert.Equal(prepare && older ? 0 : 1, code);
            if (!prepare && older) Assert.Contains("ERROR docs.version manifest.json:", output, StringComparison.Ordinal);
            AssertSame(before, Snapshot(root));
        }
        finally
        {
            Commands.SourceAdapter = previous;
            CliHarness.Delete(root);
        }
    }

    [Theory]
    [InlineData(true, "UTF-16LE")]
    [InlineData(false, "UTF-16LE")]
    [InlineData(true, "UTF-16BE")]
    [InlineData(false, "UTF-16BE")]
    [InlineData(true, "UTF-32LE")]
    [InlineData(false, "UTF-32LE")]
    [InlineData(true, "UTF-32BE")]
    [InlineData(false, "UTF-32BE")]
    public void AFrozenSetJudgesTheIdInABomEncodedGuide(bool prepare, string encodingName)
    {
        string root = CliHarness.TempDirectory("docs-encoded-frozen-guide");
        Func<string, CommitPublication?>? previous = ReferenceSet.PublicationForTests;
        try
        {
            (string set, string declaration) = GenerateSet(root);
            string commit = new('d', 40);
            ReferenceSet.PublicationForTests = id => id == commit ? CommitPublication.Unpublished : CommitPublication.Published;
            Encoding encoding = encodingName switch
            {
                "UTF-16LE" => Encoding.Unicode,
                "UTF-16BE" => Encoding.BigEndianUnicode,
                "UTF-32LE" => Encoding.UTF32,
                "UTF-32BE" => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
                _ => throw new ArgumentOutOfRangeException(nameof(encodingName)),
            };
            File.WriteAllText(Path.Combine(set, "guides", "guide.md"), $"# Guide\n\nThis copy still names {MixedCase(commit)}.\n", encoding);
            WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(root);

            (int code, string output) = PrepareOrCompare(set, declaration, prepare);

            Assert.Contains($"ERROR docs.commit guides/guide.md: Line 3 names commit {commit}", output, StringComparison.Ordinal);
            Assert.Equal(1, code);
            AssertSame(before, Snapshot(root));
        }
        finally
        {
            ReferenceSet.PublicationForTests = previous;
            CliHarness.Delete(root);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public void AFrozenSetReportsAnUndecodableGuideAtItsAgeBasedSeverity(bool prepare, bool older, bool unmarked = false)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "frozen-undecodable-" + Guid.NewGuid().ToString("N"));
        try
        {
            (string set, string declaration) = GenerateSet(root);
            if (older)
            {
                const string Version = "0.7.9";
                string earlierSet = Path.Combine(Path.GetDirectoryName(set)!, Version);
                Directory.Move(set, earlierSet);
                set = earlierSet;
                File.WriteAllText(Path.Combine(set, "README.md"), $"# Vericairn {Version}\n");
                string[] documents = ["README.md", "guides/guide.md"];
                File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new
                {
                    format = "vericairn.docs/1", version = Version, commit = new string('c', 40), documents,
                }));
            }
            // A UTF-16LE BOM and a truncated code unit; or UTF-16LE without a BOM, which reads as UTF-8 with a NUL between letters.
            File.WriteAllBytes(Path.Combine(set, "guides", "guide.md"), unmarked
                ? Encoding.Unicode.GetBytes($"# Guide\n\nThis copy still names {MixedCase(new string('d', 40))}.\n")
                : [0xFF, 0xFE, 0x23]);
            WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(root);

            (int code, string output) = PrepareOrCompare(set, declaration, prepare);

            string severity = older ? "WARNING" : "ERROR";
            string finding = Assert.Single(output.Split('\n'), line => line.StartsWith($"{severity} docs.commit guides/guide.md:", StringComparison.Ordinal));
            Assert.Contains("decod", finding, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(prepare && older ? 0 : 1, code);
            if (!prepare && older) Assert.Contains("ERROR docs.version manifest.json:", output, StringComparison.Ordinal);
            AssertSame(before, Snapshot(root));
        }
        finally { CliHarness.Delete(root); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void AFrozenSetKeepsItsExactBuildWithADecodedMixedCaseManifestPin(bool prepare, bool utf16)
    {
        string root = CliHarness.TempDirectory("docs-frozen-manifest-pin");
        try
        {
            (string set, string declaration) = GenerateSet(root);
            string path = Path.Combine(set, "manifest.json");
            string original = File.ReadAllText(path);
            using JsonDocument manifest = JsonDocument.Parse(original);
            string pin = manifest.RootElement.GetProperty("commit").GetString()!;
            string cased = MixedCase(pin);
            string property = $"\n  \"commit\": \"{pin}\"";
            Assert.Contains(property, original, StringComparison.Ordinal);
            string revised = original.Replace(property, $"\n  \"commit\": \"\\u{(int)cased[0]:x4}{cased[1..]}\"", StringComparison.Ordinal);
            File.WriteAllText(path, revised, utf16 ? Encoding.BigEndianUnicode : new UTF8Encoding(false));
            WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(root);

            (int code, string output) = PrepareOrCompare(set, declaration, prepare);

            Assert.True(code == 0, output);
            AssertSame(before, Snapshot(root));
        }
        finally { CliHarness.Delete(root); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VerifiedWorkflowEvidenceRecognizesExternalPinsInEitherLetterCase(bool mixed)
    {
        const string Capture = "inputs/workflows/workflow-inputs.json";
        const string Report = "workflow-actions.md";
        string pin = new('a', 40);
        string action = "actions/fixture@" + (mixed ? MixedCase(pin) : pin.ToUpperInvariant());
        byte[] capture = JsonSerializer.SerializeToUtf8Bytes(new { allowed = new[] { action }, uses = Array.Empty<object>() });
        string text = $"| {DocumentMarkdown.Text(action)} |\nAn unattributed repetition of {pin}.\n";
        byte[] rendition = Encoding.UTF8.GetBytes(text);
        var evidence = ReferenceSet.VerifiedWorkflowActions(new Dictionary<string, byte[]>(StringComparer.Ordinal) { [Capture] = capture }, rendition);

        var capturePin = Assert.Single(DocumentationCommits.Scan([(Capture, capture)]).References);
        Assert.True(evidence(Capture, capture, capturePin));

        Assert.Collection(DocumentationCommits.Find(Report, text),
            attributed =>
            {
                Assert.True(evidence(Report, rendition, attributed));
                Assert.False(evidence(Report, rendition, attributed with { Offset = attributed.Offset + 1 }));
                Assert.False(evidence(Report, [.. rendition, (byte)' '], attributed));
            },
            unattributed => Assert.False(evidence(Report, rendition, unattributed)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ALiteralBackslashNameDoesNotGetTheVerifiedWorkflowException(bool prepare, bool frozen)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Backslashes are literal filename characters on POSIX filesystems.");
        string root = CliHarness.TempDirectory("docs-workflow-filename");
        Func<string, CommitPublication?>? previous = ReferenceSet.PublicationForTests;
        try
        {
            (string documentation, string declaration) = GenerateSet(root);
            string version = ReferenceSet.ReleaseVersion;
            string set = Path.Combine(root, "companion-sets", version);
            string artifacts = Path.Combine(root, "payload");
            Directory.CreateDirectory(artifacts);
            File.WriteAllText(Path.Combine(artifacts, $"vericairn-{version}-sbom.cdx.json"),
                """{"bomFormat":"CycloneDX","specVersion":"1.6","components":[],"dependencies":[]}""");
            using (ZipArchive package = ZipFile.Open(Path.Combine(artifacts, $"vericairn-{version}-docs.zip"), ZipArchiveMode.Create))
                package.CreateEntryFromFile(Path.Combine(documentation, "manifest.json"), $"{version}/manifest.json");
            (int code, string output) = Tool(() => ReferenceSet.Generate(set, declaration, json: false, artifacts: artifacts));
            Assert.True(code == 0, output);

            const string Alias = @"inputs\workflows\workflow-inputs.json";
            string capture = Path.Combine(set, "inputs", "workflows", "workflow-inputs.json");
            using JsonDocument workflow = JsonDocument.Parse(File.ReadAllBytes(capture));
            string action = workflow.RootElement.GetProperty("allowed")[0].GetString()!;
            string pin = action[(action.LastIndexOf('@') + 1)..].ToLowerInvariant();
            ReferenceSet.PublicationForTests = id => id == pin ? CommitPublication.Absent : CommitPublication.Published;
            if (frozen) WriteFrozenIndex(set);
            (code, output) = PrepareOrCompare(set, declaration, prepare);
            Assert.True(code == 0, output);

            // Even the exact verified bytes lose that attribution when held under a different filename.
            File.Copy(capture, Path.Combine(set, Alias));
            if (frozen) WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(root);
            (code, output) = PrepareOrCompare(set, declaration, prepare);

            Assert.Contains($"ERROR docs.commit {Alias}: Line", output, StringComparison.Ordinal);
            Assert.DoesNotContain(pin, output, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, code);
            AssertSame(before, Snapshot(root));
        }
        finally
        {
            ReferenceSet.PublicationForTests = previous;
            CliHarness.Delete(root);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFrozenCopyOfThisVersionIsJudgedOutsideACheckout(bool prepare)
    {
        string root = CliHarness.TempDirectory("docs-current-frozen-export");
        Func<string, CommitPublication?>? previous = ReferenceSet.PublicationForTests;
        try
        {
            (string set, string declaration) = GenerateSet(root);
            string commit = new('d', 40);
            ReferenceSet.PublicationForTests = id => id == commit ? CommitPublication.Unpublished : CommitPublication.Published;
            WriteGuide(set, $"# Guide\n\nThis copy still names {MixedCase(commit)}.\n");
            WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(root);

            (int code, string output) = PrepareOrCompare(set, declaration, prepare);

            Assert.Contains($"ERROR docs.commit guides/guide.md: Line 3 names commit {commit}", output, StringComparison.Ordinal);
            Assert.Equal(1, code);
            AssertSame(before, Snapshot(root));
        }
        finally
        {
            ReferenceSet.PublicationForTests = previous;
            CliHarness.Delete(root);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void AnEarlierFrozenSetsBuildPinWarnsEvenWhenASecondaryRepositoryPublishesIt(bool prepare, bool escapedPin)
    {
        string root = CliHarness.TempDirectory("docs-earlier-frozen-pin");
        try
        {
            const string Version = "0.7.9";
            string primary = Path.Combine(root, "primary"), secondary = Path.Combine(root, "secondary");
            InitializeRepository(primary, "primary");
            InitializeRepository(secondary, "secondary");
            string pin = Git(secondary, "rev-parse", "HEAD");

            string releases = Path.Combine(primary, "docs", "releases"), set = Path.Combine(releases, Version);
            Directory.CreateDirectory(set);
            string[] declared = ["README.md", "guides/guide.md"];
            string declaration = CliHarness.WriteJson(releases, "documents.json", JsonSerializer.Serialize(declared));
            string manifest = JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = Version, commit = pin, documents = declared });
            if (escapedPin)
                manifest = manifest.Replace(pin, $"\\u{(int)pin[0]:x4}{pin[1..]}", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(set, "manifest.json"), manifest);
            File.WriteAllText(Path.Combine(set, "README.md"), $"# Vericairn {Version}\n");
            WriteGuide(set, $"# Guide\n\nThe other repository published {pin}.\n");
            WriteFrozenIndex(set);
            Dictionary<string, byte[]> before = Snapshot(set);

            (int code, string output) = PrepareOrCompare(set, declaration, prepare);
            Assert.Contains("WARNING docs.commit guides/guide.md:", output, StringComparison.Ordinal);
            Assert.Equal(prepare ? 0 : 1, code);

            (code, output) = PrepareOrCompare(set, declaration, prepare, [secondary]);
            Assert.Equal(prepare ? 0 : 1, code);
            string warning = Assert.Single(output.Split('\n'), line => line.StartsWith("WARNING docs.commit ", StringComparison.Ordinal));
            Assert.StartsWith("WARNING docs.commit manifest.json:", warning, StringComparison.Ordinal);
            Assert.DoesNotContain(pin, warning, StringComparison.Ordinal);
            AssertSame(before, Snapshot(set));
        }
        finally { CliHarness.Delete(root); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparationChecksReadmeBuildIdsRegardlessOfLetterCase(bool mixed)
    {
        string root = CliHarness.TempDirectory("docs-build-letter-case");
        try
        {
            const string Version = "0.7.9";
            string docs = Path.Combine(root, "docs"), releases = Path.Combine(docs, "releases"), set = Path.Combine(releases, Version);
            Directory.CreateDirectory(set);
            string kept = new string('c', 20) + new string('d', 20);
            string other = new string('a', 20) + new string('b', 20);
            string[] declared = ["README.md", "install.md"];
            File.WriteAllText(Path.Combine(docs, "install.md"), $"# Install {Version}\n");
            string declaration = CliHarness.WriteJson(releases, "documents.json", JsonSerializer.Serialize(declared));
            File.WriteAllText(Path.Combine(releases, "frozen-sha256.json"), Index);
            File.WriteAllText(Path.Combine(set, "manifest.json"), JsonSerializer.Serialize(new { format = "vericairn.docs/1", version = Version, commit = kept, documents = declared }));
            string readme = Path.Combine(set, "README.md");
            File.WriteAllText(readme, Overview(other));
            Dictionary<string, byte[]> before = Snapshot(releases);

            (int code, string output) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true));
            Assert.Equal(2, code);
            Assert.Contains($"at line 3, a build other than {kept}", output, StringComparison.Ordinal);
            AssertSame(before, Snapshot(releases));

            string matching = Overview(kept);
            File.WriteAllText(readme, matching);
            (code, output) = Tool(() => ReferenceSet.Assemble(set, declaration, json: false, keepReferences: true));
            Assert.True(code == 0, output);
            Assert.Equal(matching, File.ReadAllText(readme));
        }
        finally { CliHarness.Delete(root); }

        string Overview(string commit)
        {
            string cased = mixed ? commit[..20].ToUpperInvariant() + commit[20..] : commit.ToUpperInvariant();
            return $"# Vericairn 0.7.9\n\nThe Release build of `{cased}` generated the references.\n";
        }
    }

    private static (string Set, string Declaration) GenerateSet(string root)
    {
        string version = ReferenceSet.ReleaseVersion;
        string releases = Path.Combine(root, "docs", "releases"), set = Path.Combine(releases, version);
        Directory.CreateDirectory(releases);
        string declaration = CliHarness.WriteJson(releases, "documents.json", """["README.md","guides/guide.md"]""");
        (int code, string output) = Tool(() => ReferenceSet.Generate(set, declaration, json: false));
        Assert.True(code == 0, output);
        File.WriteAllText(Path.Combine(set, "README.md"), $"# Vericairn {version}\n");
        WriteGuide(set, "# Guide\n");
        return (set, declaration);
    }

    private static void WriteGuide(string set, string text)
    {
        string guides = Path.Combine(set, "guides");
        Directory.CreateDirectory(guides);
        File.WriteAllText(Path.Combine(guides, "guide.md"), text);
    }

    private static string WriteFrozenIndex(string set)
    {
        string index = Path.Combine(Path.GetDirectoryName(set)!, "frozen-sha256.json");
        var hashes = Snapshot(set).ToDictionary(file => file.Key, file => ContentHash.Sha256(file.Value), StringComparer.Ordinal);
        File.WriteAllText(index, JsonSerializer.Serialize(new
        {
            format = "vericairn.frozen-docs/1",
            sets = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal) { [Path.GetFileName(set)] = hashes },
        }));
        return index;
    }

    private static (int Code, string Text) PrepareOrCompare(string set, string declaration, bool prepare, IReadOnlyList<string>? also = null) =>
        prepare
            ? Tool(() => ReferenceSet.Prepare(set, declaration, json: false, also: also))
            : Tool(() => ReferenceSet.CompareWithBuild(set, json: false, also: also));

    private static string MixedCase(string id) => id[..20].ToUpperInvariant() + id[20..];

    private static void InitializeRepository(string root, string label)
    {
        Directory.CreateDirectory(root);
        Git(root, "init", "--quiet", "--initial-branch=main");
        Git(root, "config", "remote.origin.url", $"https://github.com/example/{label}.git");
        Git(root, "commit", "--quiet", "--allow-empty", "-m", $"Initial {label} commit");
        Git(root, "update-ref", "refs/remotes/origin/main", "HEAD");
    }

    private static string Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.Environment.Clear();
        foreach (string name in new[] { "PATH", "SystemRoot", "WINDIR" })
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        foreach (string name in new[] { "HOME", "USERPROFILE", "TMPDIR", "TEMP", "TMP" })
            start.Environment[name] = root;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["VERICAIRN_TEST_FIXTURE"] = "docs-pins";
        string[] settings = ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false"];
        foreach (string argument in settings.Concat(arguments)) start.ArgumentList.Add(argument);

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)TestTiming.HangTimeout.TotalMilliseconds))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Git did not finish preparing the documentation history fixture.");
        }
        Assert.True(process.ExitCode == 0, error.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult().Trim();
    }

    private static string Repository()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        return root;
    }

    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private static Dictionary<string, byte[]> Snapshot(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(directory, p).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllBytes, StringComparer.Ordinal);

    private static void AssertSame(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        foreach ((string path, byte[] bytes) in expected) Assert.True(bytes.AsSpan().SequenceEqual(actual[path]), path + " differs");
    }

    // Standard output and standard error together, as a person sees them; the tool reports refusals on standard error. The build
    // tooling refuses a build commit no remote-tracking branch or tag reaches (FIX-208): the commit a branch's build carries is reached
    // where CI builds it, from the checkout's ref, and need not be pushed for a local run, so a test answers that every commit is
    // reached unless it answers for itself first.
    private static (int Code, string Text) Tool(Func<int> action)
    {
        var output = new StringWriter { NewLine = "\n" };
        TextWriter previousOut = Console.Out, previousError = Console.Error;
        Func<string, CommitPublication?>? answered = ReferenceSet.PublicationForTests;
        ReferenceSet.PublicationForTests = answered ?? (_ => CommitPublication.Published);
        Console.SetOut(output);
        Console.SetError(output);
        try
        {
            return (action(), output.ToString().Trim());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
            ReferenceSet.PublicationForTests = answered;
        }
    }
}
