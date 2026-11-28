// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.IO.Compression;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using static Vericairn.Records.Tests.TemplateFixture;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class EstateRootPinningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadKeepsItsRootBetweenRecordVerificationAndOutputRead(bool readOnly)
    {
        using var fixture = new PolicyFixture();
        TestEstate estate = fixture.Estate;
        const string location = "docs/output.md";
        estate.WriteFile(location, "Original output.\n");
        RecordEnvelope attempt = Attempt(estate);
        var output = new JsonObject
        {
            ["name"] = "output",
            ["hash"] = ContentHash.Sha256File(Path.Combine(estate.Root, location)),
            ["location"] = location,
        };
        RecordEnvelope result = fixture.Add("result", Result(output), builder: true, subject: attempt.Reference);

        using var selection = new ReplaceableAncestor(estate, location);
        var judgments = new JudgmentContext(new SignatureTables());
        using EstateSession session = EstateSession.Open(selection.Root, readOnly, VericairnHome.Path(), judgments);
        judgments.RefuseVerification = _ =>
        {
            selection.Switch();
            return false;
        };

        EstateModel model = session.Load();
        Assert.True(selection.Switched);
        Assert.Contains(result.Id, model.ById.Keys);
        Assert.DoesNotContain(model.Findings, finding => finding.Code == "result.output-changed");
    }

    [Theory]
    [InlineData("check")]
    [InlineData("status")]
    [InlineData("export")]
    public void CommandKeepsItsRootAfterLoadingTheRecords(string command)
    {
        using var estate = new TestEstate();
        const string location = "docs/output.md";
        estate.WriteFile(location, "Original output.\n");
        estate.WriteFile("original-only.txt", "Only in the original clone.\n");
        using var selection = new ReplaceableAncestor(estate, location);
        using EstateService service = EstateService.Open(selection.Root);
        service.Session.Loaded = _ => selection.Switch();

        if (command == "export")
        {
            (ExportResponse? exported, Problem? problem) = service.Export(new ExportRequest(selection.Archive, null));
            Assert.Null(problem);
            Assert.NotNull(exported);
            using ZipArchive archive = ZipFile.OpenRead(selection.Archive);
            using var content = new StreamReader(Assert.IsType<ZipArchiveEntry>(archive.GetEntry(location)).Open());
            Assert.Equal("Original output.\n", content.ReadToEnd());
        }
        else if (command == "check")
        {
            Assert.Contains(service.Check().Findings, finding => finding.Code == "layout.unexpected" && finding.Location == "original-only.txt");
        }
        else
        {
            Assert.Contains("original-only.txt", service.Status().Text, StringComparison.Ordinal);
        }

        Assert.True(selection.Switched);
    }

    private sealed class ReplaceableAncestor : IDisposable
    {
        private readonly string scratch;
        private readonly string alias;
        private readonly string replacement;

        internal ReplaceableAncestor(TestEstate estate, string location)
        {
            scratch = Directory.CreateTempSubdirectory("vericairn-root-pin-").FullName;
            alias = Path.Combine(scratch, "selected-parent");
            replacement = Path.Combine(scratch, "other-parent");
            string cloneName = Path.GetFileName(estate.Root);
            Root = Path.Combine(alias, cloneName);
            Archive = Path.Combine(scratch, "export.zip");
            string other = Path.Combine(replacement, cloneName, location);
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            File.WriteAllText(other, "Alternate output.\n");
            try { Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(estate.Root)!); }
            catch (Exception error) when (OperatingSystem.IsWindows() &&
                (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
            {
                Dispose();
                Assert.Skip("Creating a directory symlink needs Windows Developer Mode or the symbolic-link privilege.");
            }
        }

        internal string Root { get; }
        internal string Archive { get; }
        internal bool Switched { get; private set; }

        internal void Switch()
        {
            if (Switched) return;
            Directory.Delete(alias);
            Directory.CreateSymbolicLink(alias, replacement);
            Switched = true;
        }

        public void Dispose()
        {
            if (Directory.Exists(alias)) Directory.Delete(alias);
            Directory.Delete(scratch, recursive: true);
        }
    }
}
