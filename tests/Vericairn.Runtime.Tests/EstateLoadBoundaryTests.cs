// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Store;
using static Vericairn.Records.Tests.TemplateFixture;

namespace Vericairn.Runtime.Tests;

public sealed class EstateLoadBoundaryTests
{
    [Fact]
    public void ParallelRecordWalkReadsIndependentDirectoriesTogether()
    {
        string root = Directory.CreateTempSubdirectory("vericairn-record-walk-").FullName;
        try
        {
            string first = Directory.CreateDirectory(Path.Combine(root, "records", "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "records", "second")).FullName;
            File.WriteAllText(Path.Combine(first, "record.json"), "A");
            File.WriteAllText(Path.Combine(second, "record.json"), "B");

            using var both = new Barrier(2);
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            Assert.True(EstateFiles.VisitFiles(root, EstateLayout.RecordsDirectory, (_, stream) =>
            {
                Assert.True(both.SignalAndWait(TestTiming.HangTimeout, cancellation), "The other directory was not read concurrently.");
                int value = stream.ReadByte();
                Assert.True(value == 'A' || value == 'B');
            }, parallel: true));
        }
        finally
        {
            TestDirectoryCleanup.Delete(root);
        }
    }

    [Fact]
    public void ReadOnlyRecordEnumerationPreservesOrderAndContents()
    {
        using var estate = new TestEstate(3);
        estate.WriteFile("records/work-order/2026-12/placeholder.json", "first");
        estate.WriteFile("records/ask/2026-12/placeholder.json", "second");
        IReadOnlyList<RecordFile> canonical = EstateLoader.EnumerateRecordFiles(estate.Root);

        using EstateSession session = EstateSession.Open(estate.Root, readOnly: true);
        IReadOnlyList<RecordFile> parallel = session.ReadFiles();

        Assert.Equal(canonical.Select(file => file.Path), parallel.Select(file => file.Path));
        Assert.All(canonical.Zip(parallel), pair => Assert.Equal(pair.First.Bytes, pair.Second.Bytes));
    }

    [Fact]
    public void ReadOnlyRecordEnumerationRefusesTheFirstLinkedEntryInPathOrder()
    {
        using var estate = new TestEstate(3);
        const string first = "records/ask/2026-12/linked.json";
        const string last = "records/work-order/2026-12/linked.json";
        string target = Path.Combine(estate.Root, EstateLayout.ManifestPath);
        foreach (string path in new[] { last, first })
        {
            string link = Path.Combine(estate.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            CreateFileLink(link, target);
        }

        using EstateSession session = EstateSession.Open(estate.Root, readOnly: true);
        EstatePathRefusedException refusal = Assert.Throws<EstatePathRefusedException>(() => session.ReadFiles());

        Assert.Equal(first, refusal.Path);
    }

    [Theory]
    [InlineData("estate/output.txt", false)]
    [InlineData("objects/output.txt", false)]
    [InlineData("estate/output.txt", true)]
    [InlineData("objects/output.txt", true)]
    public void LoadRefusesLinkedResultOutputs(string location, bool readOnly)
    {
        using var fixture = new PolicyFixture();
        TestEstate estate = fixture.Estate;
        RecordEnvelope attempt = Attempt(estate);
        estate.WriteFile(location, "original output");
        string path = Path.Combine(estate.Root, location.Replace('/', Path.DirectorySeparatorChar));
        var output = new JsonObject { ["name"] = "output", ["hash"] = ContentHash.Sha256File(path), ["location"] = "./" + location };
        RecordEnvelope result = fixture.Add("result", Result(output), builder: true, subject: attempt.Reference);

        AssertLoadRefusesReplacement(estate, location, readOnly, model =>
        {
            Assert.Contains(result.Id, model.ById.Keys);
            Assert.DoesNotContain(model.Findings, f => f.Code == "result.output-changed");
        });
    }

    [Fact]
    public void LoadRefusesLinkedRetainedTemplateDefinitions()
    {
        using var estate = new TestEstate(3);
        TemplateDefinition definition = Install(estate, Contract(Section("answer")));
        Declare(estate, definition);

        AssertLoadRefusesReplacement(estate, "docs/templates/example-design-1.0.0.json");
    }

    [Fact]
    public void LoadRefusesLinkedTemplateSectionOutput()
    {
        using var estate = new TestEstate(3);
        TemplateDefinition definition = Install(estate, Contract(Section("answer")));
        RecordEnvelope declaration = Declare(estate, definition);
        const string content = "The complete section.\n";
        const string location = "docs/example.md";
        estate.WriteFile(location, Fill(TemplateSections.Skeleton(definition), definition, "answer", content));
        RecordEnvelope attempt = Attempt(estate);
        estate.Add("result", estate.BuilderId, Result(Output(declaration, "answer", content)).ToJsonString(), attempt.Reference);

        AssertLoadRefusesReplacement(estate, location);
    }

    [Theory]
    [InlineData("docs/out.md", false)]
    [InlineData("AGENTS.md", true)]
    public void LoadReportsAnInCloneResultLink(string location, bool absolute)
    {
        using var fixture = new PolicyFixture();
        TestEstate estate = fixture.Estate;
        const string target = "docs/real.md";
        estate.WriteFile(target, "Original output.");
        RecordEnvelope attempt = Attempt(estate);
        string targetPath = Path.Combine(estate.Root, target);
        var output = new JsonObject { ["name"] = "output", ["hash"] = ContentHash.Sha256File(targetPath), ["location"] = location };
        RecordEnvelope result = fixture.Add("result", Result(output), builder: true, subject: attempt.Reference);
        // A relative chain exercises parent components without making the hashing reader follow either link.
        if (!absolute)
        {
            Directory.CreateDirectory(Path.Combine(estate.Root, "docs", "child"));
            CreateFileLink(Path.Combine(estate.Root, "docs", "terminal.md"), "child/../real.md");
        }
        CreateFileLink(Path.Combine(estate.Root, location), absolute ? targetPath : "terminal.md");

        using EstateSession session = EstateSession.Open(estate.Root, readOnly: true);
        EstateModel loaded = session.Load();
        Assert.Contains(result.Id, loaded.ById.Keys);
        AssertLinkFinding(loaded, location);
        Assert.DoesNotContain(loaded.Findings, finding => finding.Code == "result.output-changed");
        Finding[] links = EstateChecks.Run(loaded).Where(f => f.Code == "layout.symlink").ToArray();
        Assert.Equal(absolute ? [location] : [location, "docs/terminal.md"], links.Select(f => f.Location).ToArray());
        Assert.All(links, finding => Assert.Equal(Severity.Error, finding.Severity));
    }

    [Fact]
    public void LoadReportsAnInCloneResultParentLink()
    {
        using var fixture = new PolicyFixture();
        TestEstate estate = fixture.Estate;
        estate.WriteFile("docs/real/out.md", "Original output.");
        RecordEnvelope attempt = Attempt(estate);
        var output = new JsonObject
        {
            ["name"] = "output", ["hash"] = ContentHash.Sha256File(Path.Combine(estate.Root, "docs", "real", "out.md")),
            ["location"] = "docs/linked/out.md",
        };
        RecordEnvelope result = fixture.Add("result", Result(output), builder: true, subject: attempt.Reference);
        string target = OperatingSystem.IsWindows() ? Path.Combine(estate.Root, "docs", "real") : "real";
        EstateExportTests.DirectoryLink(Path.Combine(estate.Root, "docs", "linked"), target);

        EstateModel loaded = estate.Load();
        Assert.Contains(result.Id, loaded.ById.Keys);
        AssertLinkFinding(loaded, "docs/linked");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadReportsAnInCloneTemplateLink(bool definitionLink)
    {
        using var estate = new TestEstate(3);
        TemplateDefinition definition = Install(estate, Contract(Section("answer")));
        RecordEnvelope declaration = Declare(estate, definition);
        const string content = "The complete section.\n";
        estate.WriteFile("docs/example.md", Fill(TemplateSections.Skeleton(definition), definition, "answer", content));
        RecordEnvelope attempt = Attempt(estate);
        estate.Add("result", estate.BuilderId, Result(Output(declaration, "answer", content)).ToJsonString(), attempt.Reference);
        string location = definitionLink ? "docs/templates/example-design-1.0.0.json" : "docs/example.md";
        string link = Path.Combine(estate.Root, location);
        string target = Path.Combine(estate.Root, "docs", "original.txt");
        File.Move(link, target);
        CreateFileLink(link, target);

        using EstateSession session = EstateSession.Open(estate.Root, readOnly: true);
        EstateModel loaded = session.Load();
        Assert.Contains(declaration.Id, loaded.ById.Keys);
        AssertLinkFinding(loaded, location);
    }

    [Theory]
    [InlineData("docs/templates/zz.json", "docs/note.txt", true)]
    [InlineData("docs/templates/example-design-1.0.0.json", "docs/definition.txt", false)]
    [InlineData("docs/example.md", "docs/original.md", true)]
    public void LinkedTemplateContentLeavesIndependentResultErrors(string location, string target, bool checksWriter)
    {
        using var estate = new TestEstate(3);
        TemplateDefinition definition = Install(estate, Contract(Section("answer")));
        RecordEnvelope declaration = Declare(estate, definition);
        const string content = "The complete section.\n";
        estate.WriteFile("docs/example.md", Fill(TemplateSections.Skeleton(definition), definition, "answer", content));
        RecordEnvelope attempt = Attempt(estate);
        RecordEnvelope result = estate.Add("result", estate.OperatorId, Result(Output(declaration, "answer", content)).ToJsonString(), attempt.Reference);
        Assert.Equal(["result.contributor", "template.writer"], ResultErrors(estate.Load()));

        string link = Path.Combine(estate.Root, location);
        string targetPath = Path.Combine(estate.Root, target);
        if (File.Exists(link)) File.Move(link, targetPath);
        else estate.WriteFile(target, "This is a note, with no template content.");
        CreateFileLink(link, Path.GetRelativePath(Path.GetDirectoryName(link)!, targetPath));

        EstateModel loaded = estate.Load();
        AssertLinkFinding(loaded, location);
        Assert.Equal(checksWriter ? ["result.contributor", "template.writer"] : ["result.contributor"], ResultErrors(loaded));

        string[] ResultErrors(EstateModel model) => model.Findings
            .Where(f => f.Severity == Severity.Error && f.Location == result.ExpectedPath)
            .Select(f => f.Code).Order(StringComparer.Ordinal).ToArray();
    }

    private static void AssertLinkFinding(EstateModel model, string path)
    {
        Finding finding = Assert.Single(model.Findings, finding => finding.Code == "estate.link" && finding.Location == path);
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.DoesNotContain("real.md", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("original.txt", finding.Message, StringComparison.Ordinal);
    }

    internal static void AssertLoadRefusesReplacement(TestEstate estate, string location, bool readOnly = false, Action<EstateModel>? verify = null)
    {
        using EstateSession session = EstateSession.Open(estate.Root, readOnly);
        EstateModel regular = session.Load();
        Assert.False(regular.Findings.HasErrors, string.Join('\n', regular.Findings));
        verify?.Invoke(regular);

        DirectoryInfo outside = Directory.CreateTempSubdirectory("vericairn-output-");
        string path = Path.Combine(estate.Root, location.Replace('/', Path.DirectorySeparatorChar));
        string target = Path.Combine(outside.FullName, "external.txt");
        try
        {
            File.Move(path, target);
            CreateFileLink(path, target);

            EstatePathRefusedException refused = Assert.Throws<EstatePathRefusedException>(() => session.Load());
            Assert.Equal($"Refusing estate path \"{location}\": symbolic links and reparse points are not permitted.", refused.Message);
        }
        finally
        {
            File.Delete(path);
            outside.Delete(recursive: true);
        }
    }

    internal static void CreateFileLink(string path, string target)
    {
        try { File.CreateSymbolicLink(path, target); }
        catch (Exception exception) when (OperatingSystem.IsWindows()
            && (exception is UnauthorizedAccessException || (exception.HResult & 0xffff) == 1314))
        {
            Assert.Skip("Creating a file symlink needs Windows Developer Mode or the symbolic-link privilege.");
        }
    }
}
