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

[Collection("home")]
public sealed class EstateLoadBoundaryTests
{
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
