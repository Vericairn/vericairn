// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class AnchoredDocumentReadTests
{
    [Fact]
    public void RecordRevisionRefusesLinkedContentByItsPath()
    {
        using var estate = new TestEstate(3);
        const string path = "docs/guide.md";
        estate.WriteFile("docs/original.md", "# Guide\n");
        Link(() => File.CreateSymbolicLink(Path.Combine(estate.Root, path), "original.md"));
        using EstateService service = EstateService.Open(estate.Root);
        var body = JsonSerializer.SerializeToElement(new
        {
            path, title = "Guide", hash = ContentHash.Sha256("# Guide\n"u8), bytes = 8,
            mediaType = "text/markdown", revision = 1, summary = "Pin the guide.",
        });
        WriteOutcome refused = service.NewRecord(new("document-revision", estate.OperatorId, body));

        Assert.False(refused.Ok);
        var finding = Assert.Single(refused.Problem!.Findings);
        Assert.Equal(("document.pin-content", path), (finding.Code, finding.Location));
        Assert.Contains($"Refusing estate path \"{path}\"", finding.Message, StringComparison.Ordinal);
        Assert.Empty(service.Records("document-revision"));
    }

    [Fact]
    public void AdoptionPreviewReadsThePinnedSelection()
    {
        using var estate = new TestEstate(3);
        const string path = "design/guide.md";
        const string original = "# Guide\n\nPreserve this guide.\n";
        estate.WriteFile(path, original);
        using var selection = new Selection(estate, path);
        using EstateService service = EstateService.Open(selection.Root);
        using IDisposable pin = selection.PinAndSelectOther();
        var definition = FirstPartyTemplates.Definitions.Single(d => d.Id == "vericairn.estate/design-document");

        var preview = service.DocumentAdopt(new(estate.OperatorId, new(definition.Id, definition.Version, definition.Hash), path,
            ContentHash.Sha256(System.Text.Encoding.UTF8.GetBytes(original)), Preview: true));

        Assert.Null(preview.Problem);
        Assert.NotNull(preview.TemplateContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompoundPinPreparesFromThePinnedSelection(bool renderTemplate)
    {
        using var estate = new TestEstate(3);
        const string path = "design/guide.md";
        using var selection = new Selection(estate, path);
        using EstateService service = EstateService.Open(selection.Root);
        if (renderTemplate)
        {
            var definition = FirstPartyTemplates.Definitions.Single(d => d.Id == "vericairn.estate/design-document");
            var created = service.DocumentNew(new(estate.OperatorId, new(definition.Id, definition.Version, definition.Hash), path, "Guide"));
            Assert.True(created.Ok, created.Problem?.Message);
        }
        else
        {
            estate.WriteFile(path, "# Guide\n\nKeep this authored content.\n");
        }
        byte[] before = File.ReadAllBytes(Path.Combine(estate.Root, path));
        using IDisposable pin = selection.PinAndSelectOther();

        DocumentPinResponse response = service.DocumentPin(new(path, estate.OperatorId, "Prepare this guide.")
        {
            ConvertRevisions = !renderTemplate, RenderTemplate = renderTemplate,
        });

        // Both preparation and revalidation use the original. Publication separately checks the file
        // at its destination, where the other selection must never be overwritten.
        Assert.False(response.Ok);
        Assert.Contains("the journal of the batch could not be written", response.Problem!.Message, StringComparison.Ordinal);
        Assert.Empty(service.Records("document-revision"));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(estate.Root, path)));
        Assert.Equal("# Other guide\n", File.ReadAllText(Path.Combine(selection.Root, path)));
    }

    [Fact]
    public void DecisionReadsTheDesignBytesFromThePinnedSelection()
    {
        using var fixture = new DecisionFixture();
        const string path = DecisionFixture.Document;
        string hash = ContentHash.Sha256File(Path.Combine(fixture.Estate.Root, path));
        using var selection = new Selection(fixture.Estate, path);
        using EstateService service = EstateService.Open(selection.Root);
        using IDisposable pin = selection.PinAndSelectOther();
        service.Providers = new ProviderRegistry();
        service.Providers.Register(new DecisionSource(new(fixture.BaseCommit, fixture.BaseCommit, [new(path, hash)]), selection.SelectOriginal));

        DecisionNewResponse decision = service.DecisionFromAsk(fixture.Request);

        Assert.True(decision.Ok, decision.Problem?.Message);
        var written = Assert.Single(decision.Pins);
        Assert.Equal(hash, EstateModel.BodyString(service.Session.Load().ById[written.Id], "hash"));
    }

    [Fact]
    public void FrontPatchReadsThePinnedSelection()
    {
        // The patch reads an estate file. Its publication and declaration need no Git repository.
        using var fixture = new ReleaseLineFixture();
        RecordEnvelope release = fixture.Publish(ReleaseLineFixture.Body("0.2.0"));
        const string path = "README.md";
        fixture.Estate.WriteFile(path, "# Guide\n\nThe current published release is 0.1.0, from\nOctober 13, 2026.\n");
        fixture.Estate.Add("living-document", fixture.Estate.OperatorId, """
            {"path":"README.md","title":"Guide","kind":"authored","source":"estate-file",
             "triggers":[],"summary":"The current release."}
            """);
        using var selection = new Selection(fixture.Estate, path);
        using IDisposable pin = selection.PinAndSelectOther();
        EstateModel model = EstateLoader.Load(selection.Root);
        LivingDocuments.State document = Assert.Single(LivingDocuments.Derive(model), d => d.Path == path && d.Repository is null);

        (DocumentPassUpdate? update, string? note) = DocumentFrontUpdates.Prepare(model, document, release);

        Assert.Null(note);
        Assert.NotNull(update);
        Assert.Contains("0.2.0", update.Patch, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseRegionCheckReportsMissingContentInThePinnedSelection()
    {
        using var estate = new TestEstate(3);
        const string path = "docs/guide.md";
        estate.Add("living-document", estate.OperatorId, """
            {"path":"docs/guide.md","title":"Guide","kind":"authored","source":"estate-file",
             "triggers":[],"regions":[{"id":"revision","generator":"vericairn.estate/revision-line-v1"}],
             "summary":"The guide's revision line is generated."}
            """);
        using var selection = new Selection(estate, path);
        using IDisposable pin = selection.PinAndSelectOther();
        EstateModel model = EstateLoader.Load(selection.Root);
        var provider = new FakeReleaseProvider();

        var checks = ReleaseCoordinationService.ReleaseDocumentChecks(model, estate.Estate.Id, "1.0.0", estate.OperatorId,
            estate.Clock, null, provider.Descriptor, "Example/guide");

        Assert.Contains(path + ": required generated regions are missing", checks.Changed);
    }

    [Fact]
    public void RoleDocumentHashUsesThePinnedSelection()
    {
        using var estate = new TestEstate(3);
        const string path = "docs/roles/writer.md";
        estate.WriteFile(path, "# Writer\n");
        using var selection = new Selection(estate, path);
        using IDisposable pin = selection.PinAndSelectOther();

        // A flow-level test separately checks how the hash is carried into the brief. Exercise the reader
        // directly here so the selection has no effect on the flow's record writes.
        var read = typeof(EstateService).GetMethod("RoleDocumentHash", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<string, string, (string? Hash, bool Refused)>>();
        Assert.Equal((ContentHash.Sha256("# Writer\n"u8), false), read(selection.Root, path));
    }

    [Fact]
    public void GitDesignChangesUseTheAnchoredReaderForThePrivateWorkingCopy()
    {
        // DecisionNewTests exercises real Git observations. Their private working tree already withholds
        // non-regular files, so guard the hashing boundary without interfering with Git's scratch directory.
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Vericairn.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string source = File.ReadAllText(Path.Combine(root.FullName, "src", "Vericairn.Adapters.Git", "GitCommandAdapter.Decisions.cs"));
        Assert.Contains("GeneratedDocumentVerification.TryOpenFile(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GeneratedDocumentVerification.SafeFile(", source, StringComparison.Ordinal);
    }

    private sealed class DecisionSource(DesignChangeSet change, Action beforeSecondObservation) : ISourceAdapter
    {
        private bool observed;

        public ProviderDescriptor Descriptor { get; } = new("fixture-design-source", ISourceAdapter.Contract, "implemented", ["inspect"], []);
        public bool IsRepository(string path) => true;
        public RepositoryObservation Inspect(string path) => throw new InvalidOperationException("Only design changes are expected.");

        public DesignChangeSet InspectDesignChanges(string root, string baseCommit)
        {
            if (observed) beforeSecondObservation();
            observed = true;
            return change;
        }
    }

    private static void Link(Action create)
    {
        try { create(); }
        catch (Exception error) when (OperatingSystem.IsWindows() &&
            (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
        {
            Assert.Skip("Creating a symbolic link needs Windows Developer Mode or the symbolic-link privilege.");
        }
    }

    private sealed class Selection : IDisposable
    {
        private readonly string original;
        private readonly string scratch = Directory.CreateTempSubdirectory("vericairn-document-selection-").FullName;
        private readonly string other;

        internal Selection(TestEstate original, string path)
        {
            this.original = original.Root;
            Root = Path.Combine(scratch, "selected");
            other = Path.Combine(scratch, "other");
            try
            {
                string otherFile = Path.Combine(other, path);
                Directory.CreateDirectory(Path.GetDirectoryName(otherFile)!);
                File.WriteAllText(otherFile, "# Other guide\n");
                Link(() => Directory.CreateSymbolicLink(Root, original.Root));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal string Root { get; }

        internal IDisposable PinAndSelectOther()
        {
            IDisposable pin = EstateFiles.Pin(Root);
            try
            {
                Select(other);
                return pin;
            }
            catch
            {
                pin.Dispose();
                throw;
            }
        }

        internal void SelectOriginal() => Select(original);

        private void Select(string target)
        {
            Directory.Delete(Root);
            Link(() => Directory.CreateSymbolicLink(Root, target));
        }

        public void Dispose() => TestDirectoryCleanup.Delete(scratch);
    }
}
