// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Tests;

[Trait("Journey", "D19-C")]
[Trait("Journey", "D19-I")]
public class CompanionImplementationTests
{
    public static IEnumerable<object[]> Generators => RevisionCompanionGenerator.Registers.Select(r => new object[] { r.Id })
        .Concat(new[] { new object[] { "vericairn.estate/manifest" }, new object[] { "vericairn.records/items" } });

    [Fact]
    public void ImplementationHashesDependOnlyOnIndependentExplicitVersionsAndNoSourceResources()
    {
        Assert.Empty(typeof(DocumentGenerators).Assembly.GetManifestResourceNames());
        DocumentGeneratorDescriptor[] descriptors = Generators.Select(g => DocumentGenerators.Find((string)g[0])!.Descriptor!).ToArray();
        Assert.Equal(descriptors.Length, descriptors.Select(d => d.Implementation).Distinct(StringComparer.Ordinal).Count());
        foreach (DocumentGeneratorDescriptor descriptor in descriptors)
        {
            string prefix = descriptor.Id == "vericairn.records/items" ? "vericairn.records/readers/" : descriptor.Id + "/";
            Assert.StartsWith(prefix, descriptor.Implementation, StringComparison.Ordinal);
            Assert.Matches("^[1-9][0-9]*$", descriptor.Implementation[prefix.Length..]);
            Assert.Equal(ContentHash.Sha256(Encoding.UTF8.GetBytes(descriptor.Implementation)), descriptor.ImplementationHash);
        }
    }

    [Theory]
    [MemberData(nameof(Generators))]
    public void EmittedBytesMatchTheFixturesForThatImplementationVersion(string id) =>
        CompanionGoldenFixtures.Check(DocumentGenerators.Find(id)!.Descriptor!, Cases(id));

    [Fact]
    public void RegenerationCannotReplaceAnExistingImplementationVersionsGoldenBytes()
    {
        DocumentGeneratorDescriptor descriptor = DocumentGenerators.Find("vericairn.records/decisions")!.Descriptor!;
        Assert.Throws<InvalidOperationException>(() => CompanionGoldenFixtures.WriteNewVersion(descriptor, Cases(descriptor.Id)));
    }

    /// <summary>Stable synthetic inputs shared by the comparison and explicit fixture maintenance.</summary>
    public static IReadOnlyDictionary<string, DocumentRendition> Cases(string id)
    {
        string root = Path.Combine(RecordCompanionTests.FindRepository(), "tests", "fixtures", "format-3-policy-estate");
        EstateModel model = EstateLoader.Load(root);
        Assert.False(model.Findings.HasErrors, string.Join('\n', model.Findings));
        IDocumentGenerator generator = DocumentGenerators.Find(id)!;
        var cases = new Dictionary<string, DocumentRendition>(StringComparer.Ordinal);
        if (id == "vericairn.estate/manifest")
        {
            byte[] manifest = File.ReadAllBytes(Path.Combine(root, EstateLayout.ManifestPath));
            cases.Add("manifest.md", DocumentOnDemand.Manifest(model, manifest, DocumentOnDemand.ManifestSnapshot(model, manifest)));
            cases.Add("migrated-release-manifest.md", MigratedManifest());
            JsonObject selected = JsonNode.Parse(manifest)!.AsObject();
            selected["vericairn"]!["line"] = "1.x";
            selected["vericairn"]!["channel"] = "lts";
            byte[] selectedBytes = CanonicalJson.SerializePrettyUtf8(PolicyFixture.Element(selected));
            var findings = new FindingList();
            var selectedModel = new EstateModel(model.Root, model.Records, model.ById, model.SupersededBy, findings)
            { Manifest = EstateManifest.Parse(selectedBytes, findings) };
            Assert.False(findings.HasErrors, string.Join('\n', findings));
            cases.Add("selected-line-manifest.md", DocumentOnDemand.Manifest(selectedModel, selectedBytes, DocumentOnDemand.ManifestSnapshot(selectedModel, selectedBytes)));
        }
        else if (id == "vericairn.records/items")
        {
            foreach (RecordEnvelope record in model.Records.Where(r => r.Type is "result" or "review"))
                cases.Add(record.Type + "-" + record.Id + ".md", RecordCompanionTests.Render([DocumentSourceSnapshot.Record(record)]));
            RecordEnvelope repository = model.OfType("resource").Single(r => EstateModel.BodyString(r, "kind") == "repository");
            JsonObject instructionReview = new()
            {
                ["independence"] = "independent-person",
                ["outcome"] = "pass",
                ["summary"] = "Reviewed the repository instructions.",
                ["findings"] = new JsonArray(),
                ["files"] = new JsonArray(new JsonObject
                {
                    ["path"] = "AGENTS.md",
                    ["hash"] = ContentHash.Sha256("Example agent instructions."u8),
                    ["commit"] = new string('a', 40),
                }),
            };
            RecordEnvelope review = RecordAuthor.Create(new RecordDraft("review", "01ARZ3NDEKTSV4RRFFQ69G5FAV",
                PolicyFixture.Element(instructionReview), repository.Reference, At: new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero),
                Id: "01ARZ3NDEKTSV4RRFFQ69G5FAW", Format: 3)).Envelope;
            cases.Add("review-instruction-files.md", RecordCompanionTests.Render([DocumentSourceSnapshot.Record(review)]));
            DocumentSourceSnapshot source = DocumentSourceSnapshot.Record(model.OfType("result").First(r => r.Body.TryGetProperty("duties", out _)));
            cases.Add("duties-list.md", RecordCompanionTests.Render([source], "list", "duties"));
            cases.Add("duties-item.md", RecordCompanionTests.Render([source], "item", "duties", "1"));
            cases.Add("list.md", RecordCompanionTests.Render([source], "list"));
            foreach (var template in TemplateCompanionTests.GoldenCases()) cases.Add(template.Key, template.Value);
            cases.Add("release-backport.md", RecordCompanionTests.Render([BackportSource(model)]));
            JsonObject reported = JsonNode.Parse(model.OfType("result").First().Body.GetRawText())!.AsObject();
            reported["progressClaim"] = JsonNode.Parse("""{"phase":"review","note":"Reading the widget.","at":"2026-10-13T12:00:00Z","progress":{"type":"accurate","done":7,"total":20,"unit":"files","estimatePercent":60},"statusText":"Read seven files."}""");
            cases.Add("result-progress-claim.md", RecordCompanionTests.Render([RecordCompanionTests.Source("result", reported)]));
            JsonObject produced = JsonNode.Parse(model.OfType("result").First().Body.GetRawText())!.AsObject();
            produced["provenance"] = JsonNode.Parse("""{"inputs":[{"name":"lyrics","type":"result","id":"01M57TPYRE2FCVBP9F6DS0EAGX","hash":"sha256:23d78316cf2eea2ddc96fb0a0c110d021ee1bcd816c0f8359e5b797347464959"}],"provider":"Example Audio","tool":"example-mixer","settings":{"loudness":"-14 LUFS"}}""");
            cases.Add("result-provenance.md", RecordCompanionTests.Render([RecordCompanionTests.Source("result", produced)]));
            JsonObject reviewing = JsonNode.Parse(model.OfType("assignment").First().Body.GetRawText())!.AsObject();
            reviewing["step"] = JsonNode.Parse("""{"key":"draft","review":{"items":["lyrics"],"subject":{"type":"result","id":"01M57TPYRE2FCVBP9F6DS0EAGX","hash":"sha256:23d78316cf2eea2ddc96fb0a0c110d021ee1bcd816c0f8359e5b797347464959"}}}""");
            cases.Add("assignment-review-before-hand-off.md", RecordCompanionTests.Render([RecordCompanionTests.Source("assignment", reviewing)]));
            // From 0.9.4 (CODE-73): a brief's repository, exclusions and after, and a result's change.
            JsonObject sequenced = JsonNode.Parse(model.OfType("assignment").First().Body.GetRawText())!.AsObject();
            sequenced["brief"]!["repository"] = model.FirstEstate!.Id;
            sequenced["brief"]!["excludedChanges"] = new JsonArray("path:docs/operator-guide.md");
            sequenced["brief"]!["after"] = new JsonArray(model.OfType("assignment").First().Id);
            cases.Add("assignment-overlap-fields.md", RecordCompanionTests.Render([RecordCompanionTests.Source("assignment", sequenced)]));
            JsonObject integrated = JsonNode.Parse(model.OfType("result").First().Body.GetRawText())!.AsObject();
            integrated["change"] = new JsonObject { ["repository"] = model.FirstEstate!.Id, ["base"] = new string('a', 40), ["head"] = new string('b', 40), ["target"] = "main" };
            cases.Add("result-change.md", RecordCompanionTests.Render([RecordCompanionTests.Source("result", integrated)]));
            JsonObject product = ReleaseLineFixture.ProductBody();
            product["lines"] = new JsonArray(new JsonObject { ["name"] = "current", ["channel"] = "stable" },
                new JsonObject { ["name"] = "1.x", ["channel"] = "lts", ["endOfSupport"] = "2028-01-01T00:00:00Z" });
            RecordEnvelope policy = model.OfType("estate-policy").First(p => p.Body.GetProperty("rules").EnumerateArray()
                .Any(r => r.GetProperty("kind").GetString() == "vericairn.estate/recurring-duty"));
            product["cadence"] = new JsonObject { ["policy"] = PolicyFixture.Ref(policy), ["rule"] = "monthly" };
            DocumentSourceSnapshot declaredProduct = RecordCompanionTests.Source("product", product);
            cases.Add("product-lines-and-cadence.md", RecordCompanionTests.Render([declaredProduct]));
            cases.Add("product-lines-list.md", RecordCompanionTests.Render([declaredProduct], "list", "lines"));
            foreach (var progress in ProgressCases(model)) cases.Add(progress.Key, progress.Value);
        }
        else
        {
            DocumentSourceSelection selected = DocumentSourceSelection.Records(model, generator.Descriptor!);
            DocumentMemberSelection members = DocumentGeneration.Members(RevisionCompanionTests.Carrier(id), selected);
            Assert.Equal(DocumentGenerationStatus.Success, members.Status);
            Assert.NotEmpty(members.Members);
            foreach (DocumentMember member in members.Members)
                cases.Add("revisions/" + Path.GetFileName(member.Path), DocumentRendering.Render(generator, member.Context));
            foreach (string selection in new[] { "current", "all-revisions" })
                cases.Add(selection + ".md", DocumentOnDemand.Records(model, id, DocumentOnDemand.RecordSnapshot(model), selection));

            DocumentSourceSnapshot original = selected.Sources[0];
            JsonObject body = JsonNode.Parse(original.Body!.Value.GetRawText())!.AsObject();
            string field = original.RecordType switch { "decision" => "statement", "work-order" => "intent", "release" => "signing", _ => "reason" };
            body[field] = new string('|', 200000);
            RecordEnvelope large = RecordAuthor.Create(new RecordDraft(original.RecordType!, original.Author!, PolicyFixture.Element(body), original.Subject,
                At: model.ById[original.Identity].AtTime, Id: original.Identity, Format: original.RecordFormat)).Envelope;
            DocumentMember overview = Assert.Single(DocumentGeneration.Members(RevisionCompanionTests.Carrier(id),
                new(DocumentGenerationStatus.Success, [DocumentSourceSnapshot.Record(large)], null, null)).Members);
            cases.Add("partial-overview.md", DocumentRendering.Render(generator, overview.Context));
            Assert.Contains("## Partial overview", RecordCompanionTests.Text(cases["partial-overview.md"]), StringComparison.Ordinal);
            if (id == "vericairn.records/releases")
            {
                DocumentMember backport = Assert.Single(DocumentGeneration.Members(RevisionCompanionTests.Carrier(id),
                    new(DocumentGenerationStatus.Success, [BackportSource(model)], null, null)).Members);
                cases.Add("backport.md", DocumentRendering.Render(generator, backport.Context));
            }
        }
        return cases;
    }

    private static DocumentSourceSnapshot BackportSource(EstateModel model)
    {
        RecordEnvelope source = model.OfType("release").First(r => EstateModel.BodyString(r, "status") == "published");
        return RecordCompanionTests.Source("release", ReleaseLineFixture.Body("1.9.1", "1.x", "lts", source));
    }

    private static Dictionary<string, DocumentRendition> ProgressCases(EstateModel model)
    {
        RecordEnvelope attempt = model.OfType("attempt").OrderBy(r => r.Id, StringComparer.Ordinal).First();
        var cases = new Dictionary<string, DocumentRendition>(StringComparer.Ordinal);
        foreach ((string name, string value) in new[]
        {
            ("accurate", """{"type":"accurate","done":7,"total":20,"unit":"files"}"""),
            ("best-effort", """{"type":"best-effort","percent":60}"""),
            ("not-measurable", """{"type":"not-measurable"}"""),
            ("count-and-estimate", """{"type":"accurate","done":7,"total":20,"unit":"files","estimatePercent":60}"""),
        })
        {
            JsonObject body = new()
            {
                ["phase"] = "review", ["note"] = "Read the widget.", ["completedAt"] = "2026-10-13T12:01:00Z",
                ["progress"] = JsonNode.Parse(value), ["statusText"] = "Read seven of twenty files.",
            };
            RecordEnvelope claim = RecordAuthor.Create(new RecordDraft("work-progress", attempt.By, PolicyFixture.Element(body), attempt.Reference,
                At: new DateTimeOffset(2026, 10, 13, 12, 1, 0, TimeSpan.Zero), Id: "01ARZ3NDEKTSV4RRFFQ69G5FAV", Format: 3)).Envelope;
            cases.Add("progress-" + name + ".md", RecordCompanionTests.Render([DocumentSourceSnapshot.Record(claim)]));
        }
        return cases;
    }

    private static DocumentRendition MigratedManifest()
    {
        EstateModel original = EstateLoader.Load(Path.Combine(RecordCompanionTests.FindRepository(), "tests", "fixtures", "format-1-estate"));
        Assert.False(original.Findings.HasErrors, string.Join('\n', original.Findings));
        RecordEnvelope charter = original.CurrentEstate!;
        JsonObject body = PolicyFixture.Body(charter);
        body["purpose"] = "A revised purpose, retained at this exact revision.";
        var at = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        RecordEnvelope current = RecordAuthor.Create(new RecordDraft("estate", charter.By, PolicyFixture.Element(body), Supersedes: charter.Id,
            At: at, Id: "01ARZ3NDEKTSV4RRFFQ69G5FAX", Format: 3)).Envelope;
        RecordEnvelope migration = RecordAuthor.Create(new RecordDraft("migration", charter.By, PolicyFixture.Element(new JsonObject
        {
            ["fromPin"] = "release 1.2.2", ["toPin"] = "release 1.2.3", ["fromFormat"] = 1, ["toFormat"] = 3,
            ["migrations"] = new JsonArray("record-format-2", "record-format-3"), ["changes"] = new JsonArray("Preserved original record envelopes."),
        }), At: at, Id: "01ARZ3NDEKTSV4RRFFQ69G5FAY", Format: 3)).Envelope;
        RecordEnvelope[] records = [.. original.Records, current, migration];
        var successors = new Dictionary<string, string>(original.SupersededBy, StringComparer.Ordinal) { [charter.Id] = current.Id };
        byte[] manifest = CanonicalJson.SerializePrettyUtf8(PolicyFixture.Element(new JsonObject
        {
            ["estate"] = charter.Id, ["format"] = EstateManifest.Format1, ["recordFormat"] = 3, ["profile"] = "local-only",
            ["vericairn"] = new JsonObject
            {
                ["mode"] = "release", ["version"] = "1.2.3", ["repository"] = "Example/runtime",
                ["artifacts"] = new JsonObject { ["win-x64"] = "sha256:" + new string('2', 64), ["linux-x64"] = "sha256:" + new string('1', 64) },
            },
        }));
        var findings = new FindingList();
        var migrated = new EstateModel(original.Root, records, records.ToDictionary(r => r.Id, StringComparer.Ordinal), successors, findings)
        { Manifest = EstateManifest.Parse(manifest, findings) };
        Assert.False(findings.HasErrors, string.Join('\n', findings));
        return DocumentOnDemand.Manifest(migrated, manifest, DocumentOnDemand.ManifestSnapshot(migrated, manifest));
    }
}
