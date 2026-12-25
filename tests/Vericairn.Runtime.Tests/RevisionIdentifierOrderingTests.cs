// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class RevisionIdentifierOrderingTests
{
    [Theory]
    [InlineData(-1, false, false)]
    [InlineData(0, true, false)]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    public void AWorkOrderRevisionRespectsTheOrderOfItsResultAcceptance(int seconds, bool earlierId, bool allowed)
    {
        using var f = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords work = f.Add("WORK-1");
        // Leave room for a backdated revision after the authoring device's admission.
        f.Estate.SetClock(f.Estate.Load().Records.Max(record => record.AtTime).AddSeconds(3));
        string? revisionId = earlierId ? Ulid.NewUlid(f.Estate.Clock).Value : null;
        RecordEnvelope accepted = f.Estate.Add("acceptance", f.Estate.OperatorId,
            """{"statement":"Accept the inspected result.","basis":[],"self":false}""", work.Result.Reference,
            signer: new StoreSigner(new FileKeyStore(f.Api.Session.Home), f.Device!));
        JsonObject body = PolicyFixture.Body(work.Order);
        body["scope"] = new JsonArray("fixture work", "additional work");
        EstateModel before = f.Estate.Load();
        Assert.Equal("accepted", EstateStatus.StatusOf(before, work.Order));

        WriteOutcome revised = f.Api.NewRecord(new("work-order", f.Estate.OperatorId, PolicyFixture.Element(body),
            Supersedes: work.Order.Id, At: RecordParser.FormatTimestamp(accepted.AtTime.AddSeconds(seconds)), Id: revisionId));

        Assert.True(revised.Ok == allowed, JsonSerializer.Serialize(revised.Problem));
        EstateModel after = f.Estate.Load();
        Assert.False(after.Findings.HasErrors, string.Join("\n", after.Findings));
        if (allowed)
        {
            RecordEnvelope written = after.ById[revised.Written!.Id];
            Assert.Equal(accepted.AtTime.AddSeconds(seconds), written.AtTime);
            Assert.True(GoalRules.Before(accepted, written));
            Assert.Equal("accepted (earlier revision)", EstateStatus.StatusOf(after, written));
        }
        else
        {
            Problem refusal = Assert.IsType<Problem>(revised.Problem);
            Assert.Equal("refused", refusal.Code);
            Assert.Contains("content revision", refusal.Message, StringComparison.Ordinal);
            Assert.Contains(accepted.Id, refusal.Message, StringComparison.Ordinal);
            Assert.Equal(before.Records.Select(record => record.Id), after.Records.Select(record => record.Id));
        }
    }

    [Fact]
    public void AStatedTimeBeforeThePredecessorStillCannotBackdateContentPastAcceptance()
    {
        using var f = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords work = f.Add("WORK-1");
        f.Estate.SetClock(f.Estate.Load().Records.Max(record => record.AtTime).AddSeconds(3));
        var signer = new StoreSigner(new FileKeyStore(f.Api.Session.Home), f.Device!);
        RecordEnvelope acceptance = f.Estate.Add("acceptance", f.Estate.OperatorId,
            """{"statement":"Accept the inspected result.","basis":[],"self":false}""", work.Result.Reference, signer: signer);
        RecordEnvelope predecessor = f.Estate.Add("work-order", f.Estate.OperatorId, work.Order.Body.GetRawText(),
            supersedes: work.Order.Id, signer: signer);
        string statedAt = RecordParser.FormatTimestamp(acceptance.AtTime.AddSeconds(-1));
        JsonObject body = PolicyFixture.Body(predecessor);
        body["scope"] = new JsonArray("fixture work", "additional work");
        string[] before = [.. f.Api.Session.Load().Records.Select(record => record.Id)];

        WriteOutcome revised = f.Api.NewRecord(new("work-order", f.Estate.OperatorId, PolicyFixture.Element(body),
            Supersedes: predecessor.Id, At: statedAt));

        Assert.False(revised.Ok);
        FindingDto refusal = Assert.Single(Assert.IsType<Problem>(revised.Problem).Findings);
        Assert.Equal("work-order.revision-before-acceptance", refusal.Code);
        Assert.Contains(statedAt, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(acceptance.Id, refusal.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Api.Session.Load().Records.Select(record => record.Id));
    }

    [Theory]
    [InlineData("milestone", "milestone", false, true)]
    [InlineData("milestone", "milestone", true, false)]
    [InlineData("ordinary", "milestone", false, false)]
    [InlineData("milestone", "ordinary", false, false)]
    public void OnlyAnAcceptanceOfTheMilestoneItselfSetsItsRevisionCutoff(
        string previousKind, string revisedKind, bool acceptsOrder, bool allowed)
    {
        using var f = new OperatorCloseFixture();
        OperatorCloseFixture.StepRecords work = f.Add("MILESTONE", kind: previousKind);
        f.Estate.SetClock(f.Estate.Load().Records.Max(record => record.AtTime).AddSeconds(3));
        RecordEnvelope subject = acceptsOrder ? work.Order : work.Result;
        RecordEnvelope accepted = f.Estate.Add("acceptance", f.Estate.OperatorId,
            JsonSerializer.Serialize(new { statement = "Accept the inspected evidence.", basis = Array.Empty<string>(), self = subject.By == f.Estate.OperatorId }),
            subject.Reference,
            signer: new StoreSigner(new FileKeyStore(f.Api.Session.Home), f.Device!));
        JsonObject body = PolicyFixture.Body(work.Order);
        body["kind"] = revisedKind;
        body["scope"] = new JsonArray("fixture work", "additional work");
        EstateModel before = f.Estate.Load();
        Assert.False(before.Findings.HasErrors, string.Join("\n", before.Findings));
        Assert.Equal(acceptsOrder || previousKind == "ordinary" ? "accepted" : "planned", EstateStatus.StatusOf(before, work.Order));

        DateTimeOffset statedAt = accepted.AtTime.AddSeconds(-1);
        WriteOutcome revised = f.Api.NewRecord(new("work-order", f.Estate.OperatorId, PolicyFixture.Element(body),
            Supersedes: work.Order.Id, At: RecordParser.FormatTimestamp(statedAt)));

        EstateModel after = f.Estate.Load();
        Assert.False(after.Findings.HasErrors, string.Join("\n", after.Findings));
        if (!allowed)
        {
            Assert.False(revised.Ok);
            Problem refusal = Assert.IsType<Problem>(revised.Problem);
            Assert.Equal("work-order.revision-before-acceptance", Assert.Single(refusal.Findings).Code);
            Assert.Equal(before.Records.Select(record => record.Id), after.Records.Select(record => record.Id));
        }
        else
        {
            Assert.True(revised.Ok, JsonSerializer.Serialize(revised.Problem));
            RecordEnvelope written = after.ById[revised.Written!.Id];
            Assert.Equal(statedAt, written.AtTime);
            Assert.Equal("planned", EstateStatus.StatusOf(after, written));
        }
    }

    [Fact]
    public void APublicationInTheSameSecondAsAnOrderedPinClosesTheGate()
    {
        using var estate = new TestEstate(3);
        const string path = RevisionPinFixture.Document;
        RecordEnvelope product = estate.Add("product", estate.OperatorId, """
            {"name":"Example","slug":"example","summary":"A product.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}
            """);
        estate.Add("living-document", estate.OperatorId, $$"""
            {"path":"{{path}}","title":"Example","kind":"authored","source":"estate-file","triggers":[{"on":"release","level":"refuse","product":"{{product.Id}}"}],"summary":"Review each release."}
            """);
        long futureMilliseconds = Ulid.NewUlid().TimestampMilliseconds + 60_000;
        RecordEnvelope previous = PrepareAppend(estate, Identifier((UInt128)futureMilliseconds << 80));
        using EstateService service = EstateService.Open(estate.Root);
        DocumentPinResponse result = service.DocumentPin(new(path, estate.OperatorId, "Update the body.") { Expected = previous.Id });

        Assert.True(result.Ok, JsonSerializer.Serialize(result.Problem));
        RecordEnvelope pin = service.Session.Load().ById[result.Written!.Id];
        Assert.Empty(LivingDocuments.Gate(service.Session.Load(), product.Id));

        estate.SetClock(pin.AtTime.AddSeconds(-1));
        RecordEnvelope publication = estate.Add("release", estate.BuilderId, """
            {"version":"0.2.0","repository":"Example/example","commit":"0123456789abcdef0123456789abcdef01234567","status":"published","publishedAt":"2026-10-13T20:00:00Z","url":"https://example.invalid/releases/0.2.0","artifacts":[],"recordFormat":{"reads":[1,2,3],"writes":3},"evidence":[],"qualified":[],"signing":"unsigned developer build","limitations":[]}
            """, product.Reference);

        Assert.Equal(pin.AtTime, publication.AtTime);
        LivingDocuments.State due = Assert.Single(LivingDocuments.Gate(service.Session.Load(), product.Id));
        Assert.Equal(publication.Id, Assert.Single(due.Reasons).Record);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AppendRefusesAnIdentifierAtOrBeyondTheCalendarLimitWithoutWriting(int millisecondsPastLimit)
    {
        long milliseconds = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() + millisecondsPastLimit;
        byte[] identifier = new byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(identifier, (UInt128)milliseconds << 80);
        // Exhaust the suffix at this millisecond so the successor must carry into the timestamp bits.
        identifier.AsSpan(6).Fill(byte.MaxValue);

        using var estate = new TestEstate(3);
        RecordEnvelope previous = PrepareAppend(estate, Ulid.FromBytes(identifier));
        using EstateService service = EstateService.Open(estate.Root);
        byte[] documentBefore = RevisionPinFixture.Bytes(estate);
        string[] recordsBefore = service.Session.Load().Records.Select(record => record.ComputedHash).ToArray();
        DocumentPinResponse result = service.DocumentPin(new(RevisionPinFixture.Document, estate.OperatorId, "Update the body.") { Expected = previous.Id });

        Assert.False(result.Ok);
        Assert.Null(result.Written);
        Assert.Null(result.Revision);
        AssertOrderingRefusal(result.Problem, previous);
        Assert.Equal(documentBefore, RevisionPinFixture.Bytes(estate));
        Assert.Equal(recordsBefore, service.Session.Load().Records.Select(record => record.ComputedHash));
    }

    [Fact]
    public void IndependentCopiesRefuseToAssignTheSameLastIdentifier()
    {
        using var estate = new TestEstate(3);
        RecordEnvelope previous = PrepareAppend(estate, Identifier(UInt128.MaxValue - 1));
        DirectoryInfo copy = Directory.CreateTempSubdirectory("revision-copy-");
        try
        {
            foreach (string source in Directory.EnumerateFiles(estate.Root, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(copy.FullName, Path.GetRelativePath(estate.Root, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target);
            }

            CheckRefusal(estate.Root, "Revise the first copy.");
            CheckRefusal(copy.FullName, "Revise the second copy.");
        }
        finally
        {
            copy.Delete(recursive: true);
        }

        void CheckRefusal(string root, string summary)
        {
            string path = Path.Combine(root, RevisionPinFixture.Document);
            File.AppendAllText(path, "\n" + summary + "\n");
            byte[] documentBefore = File.ReadAllBytes(path);
            using EstateService service = EstateService.Open(root);
            string[] recordsBefore = service.Session.Load().Records.Select(record => record.ComputedHash).ToArray();

            DocumentPinResponse result = service.DocumentPin(new(RevisionPinFixture.Document, estate.OperatorId, summary) { Expected = previous.Id });

            AssertOrderingRefusal(result.Problem, previous);
            Assert.Null(result.Written);
            Assert.Equal(documentBefore, File.ReadAllBytes(path));
            Assert.Equal(recordsBefore, service.Session.Load().Records.Select(record => record.ComputedHash));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppendRefusesAtTheUlidLimitWhetherTheLastIdentifierIsOccupied(bool heldByAnotherDocument)
    {
        using var estate = new TestEstate(3);
        // The calendar guard also refuses when the last raw ULID is still free.
        RecordEnvelope previous = PrepareAppend(estate, Identifier(UInt128.MaxValue - 1));
        if (heldByAnotherDocument)
            AddAuthoredPin(estate, "design/other.md", "# Other\n", Identifier(UInt128.MaxValue));
        using EstateService service = EstateService.Open(estate.Root);
        byte[] documentBefore = RevisionPinFixture.Bytes(estate);
        string[] recordsBefore = service.Session.Load().Records.Select(record => record.ComputedHash).ToArray();

        DocumentPinResponse result = service.DocumentPin(new(RevisionPinFixture.Document, estate.OperatorId, "Update the body.") { Expected = previous.Id });

        Assert.False(result.Ok);
        Assert.Null(result.Written);
        Assert.Null(result.Revision);
        AssertOrderingRefusal(result.Problem, previous);
        Assert.Equal(documentBefore, RevisionPinFixture.Bytes(estate));
        Assert.Equal(recordsBefore, service.Session.Load().Records.Select(record => record.ComputedHash));
    }

    [Fact]
    public void AWholeFilePinAtTheCalendarLimitCanBeUpdatedButCannotBeConverted()
    {
        using var estate = new TestEstate(3);
        const string path = RevisionPinFixture.Document;
        const string content = "# Example\n\nRevision 1, October 13, 2026. Original pin.\n\nOriginal body.\n";
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        RecordEnvelope previous = estate.Add("document-revision", estate.OperatorId, JsonSerializer.Serialize(new
        {
            path,
            title = "Example",
            hash = ContentHash.Sha256(bytes),
            bytes = bytes.LongLength,
            mediaType = "text/markdown",
            revision = 1,
            summary = "Original pin.",
        }), id: Identifier(UInt128.MaxValue).Value);
        estate.WriteFile(path, content);
        using EstateService service = EstateService.Open(estate.Root);
        string[] recordsBefore = service.Session.Load().Records.Select(record => record.ComputedHash).ToArray();

        DocumentPinResponse conversion = service.DocumentPin(new(path, estate.OperatorId, "Convert the history.")
        {
            Expected = previous.Id,
            ConvertRevisions = true,
        });

        AssertOrderingRefusal(conversion.Problem, previous);
        Assert.Null(conversion.Written);
        Assert.Equal(bytes, RevisionPinFixture.Bytes(estate));
        Assert.Equal(recordsBefore, service.Session.Load().Records.Select(record => record.ComputedHash));

        estate.WriteFile(path, content.Replace("Original body.", "Changed body.", StringComparison.Ordinal));
        DocumentPinResponse wholeFile = service.DocumentPin(new(path, estate.OperatorId, "Update the whole file.") { Expected = previous.Id });

        Assert.True(wholeFile.Ok, JsonSerializer.Serialize(wholeFile.Problem));
        RecordEnvelope pin = service.Session.Load().ById[wholeFile.Written!.Id];
        Assert.Equal(previous.Id, pin.Supersedes);
        Assert.False(RevisionLines.IsAuthored(pin));
        Assert.Equal(ContentHash.Sha256(RevisionPinFixture.Bytes(estate)), EstateModel.BodyString(pin, "hash"));
    }

    [Fact]
    public void GuidedDecisionRefusesExhaustedRevisionBeforeWritingItsBatch()
    {
        using var fixture = new DecisionFixture();
        const string path = DecisionFixture.Document;
        const string authored = "# Guide\n\n" + EmptyHistory + "\nRevised.\n";
        const string revised = "# Guide\n\n" + EmptyHistory + "\nA further revision.\n";
        fixture.Estate.SetClock(fixture.Service.Session.Load().ById[fixture.InitialPin.Id].AtTime);
        RecordEnvelope exhausted = AddAuthoredPin(fixture.Estate, path, authored,
            Identifier(UInt128.MaxValue), fixture.InitialPin.Id);
        fixture.Estate.WriteFile(path, revised);
        var recordsBefore = fixture.Records();

        DecisionNewResponse result = fixture.Service.DecisionFromAsk(fixture.Request);

        AssertOrderingRefusal(result.Problem, exhausted);
        Assert.Null(result.Written);
        Assert.Empty(result.Pins);
        Assert.Equal(recordsBefore, fixture.Records());
        Assert.Equal(revised, File.ReadAllText(Path.Combine(fixture.Estate.Root, path)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void GuidedDecisionRequiresAGeneratableSuccessorForEveryPin(bool firstOutsideCalendar, bool secondOutsideCalendar)
    {
        using var fixture = new DecisionFixture();
        const string firstPath = DecisionFixture.Document;
        const string secondPath = "design/second.md";
        const string authored = "# Guide\n\n" + EmptyHistory + "\nOriginal.\n";
        const string revised = "# Guide\n\n" + EmptyHistory + "\nA further revision.\n";
        fixture.Estate.SetClock(fixture.Service.Session.Load().ById[fixture.InitialPin.Id].AtTime);
        long future = Ulid.NewUlid().TimestampMilliseconds + 1_000;
        Ulid firstId = Identifier(firstOutsideCalendar ? UInt128.MaxValue - 3 : (UInt128)(future + 1) << 80);
        Ulid secondId = Identifier(secondOutsideCalendar ? UInt128.MaxValue - 1 : (UInt128)future << 80);
        RecordEnvelope first = AddAuthoredPin(fixture.Estate, firstPath, authored, firstId, fixture.InitialPin.Id);
        RecordEnvelope second = AddAuthoredPin(fixture.Estate, secondPath, authored, secondId);
        fixture.Estate.WriteFile(firstPath, revised);
        fixture.Estate.WriteFile(secondPath, revised);
        var recordsBefore = fixture.Records();

        DecisionNewResponse result = fixture.Service.DecisionFromAsk(fixture.Request with { Documents = [firstPath, secondPath] });

        if (secondOutsideCalendar)
        {
            // The reviewed MAX−3 and MAX−1 combination would force the last identifier.
            AssertOrderingRefusal(result.Problem, firstOutsideCalendar ? first : second);
            Assert.Null(result.Written);
            Assert.Empty(result.Pins);
            Assert.Equal(recordsBefore, fixture.Records());
            Assert.Equal(revised, File.ReadAllText(Path.Combine(fixture.Estate.Root, firstPath)));
            Assert.Equal(revised, File.ReadAllText(Path.Combine(fixture.Estate.Root, secondPath)));
            return;
        }

        Assert.True(result.Ok, JsonSerializer.Serialize(result.Problem));
        Assert.Equal(2, result.Pins.Count);
        EstateModel model = fixture.Service.Session.Load();
        foreach (RecordEnvelope previous in new[] { first, second })
        {
            RecordEnvelope pin = Assert.Single(result.Pins.Select(written => model.ById[written.Id]), candidate => candidate.Supersedes == previous.Id);
            Assert.True(Ulid.Parse(pin.Id) > Ulid.Parse(previous.Id));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplateAdoptionReportsIdentifierRefusalEvenWhenMigrationNeedsReview(bool alreadyDeclared)
    {
        using var estate = new TestEstate(3);
        const string path = "design/roadmap.md";
        string authored = "# Roadmap\n\n" + EmptyHistory + "\n## Direction\n\nKeep the authored direction.\n\n## Releases\n\n"
            + GeneratedRegions.Start("releases") + "\nOld rows.\n" + GeneratedRegions.End("releases") + "\n";
        RecordEnvelope previous = AddAuthoredPin(estate, path, authored, Identifier(UInt128.MaxValue));
        estate.WriteFile(path, authored);
        RecordEnvelope? declaration = alreadyDeclared ? estate.Add("living-document", estate.OperatorId, $$"""
            {"path":"{{path}}","title":"Roadmap","kind":"authored","source":"estate-file","triggers":[{"on":"decision","level":"refuse"}],"summary":"Keep the roadmap current."}
            """) : null;
        using EstateService service = EstateService.Open(estate.Root);
        string[] recordsBefore = service.Session.Load().Records.Select(record => record.ComputedHash).ToArray();
        TemplateDefinition definition = FirstPartyTemplates.Definitions.Single(d => d.Id == "vericairn.estate/roadmap");
        string file = Path.Combine(estate.Root, path);

        DocumentAdoptResponse result = service.DocumentAdopt(new(estate.OperatorId, new(definition.Id, definition.Version, definition.Hash),
            path, ContentHash.Sha256File(file), ExpectedDeclaration: declaration?.ComputedHash, IncludeRegions: true));

        if (alreadyDeclared) Assert.True(result.MigrationRequired);
        AssertOrderingRefusal(result.Problem, previous);
        Assert.Null(result.Pin);
        Assert.Null(result.Declaration);
        Assert.Equal(recordsBefore, service.Session.Load().Records.Select(record => record.ComputedHash));
        Assert.Equal(authored, File.ReadAllText(file));
    }

    private const string EmptyHistory = "<!-- vericairn:generated revisions -->\n<!-- vericairn:end revisions -->\n";

    private static RecordEnvelope PrepareAppend(TestEstate estate, Ulid identifier)
    {
        const string path = RevisionPinFixture.Document;
        const string authored = "# Example\n\n" + EmptyHistory + "\nOriginal body.\n";
        RecordEnvelope previous = AddAuthoredPin(estate, path, authored, identifier);
        string rendered = Encoding.UTF8.GetString(RevisionLines.Refresh(estate.Load(), path, Encoding.UTF8.GetBytes(authored)));
        estate.WriteFile(path, rendered.Replace("Original body.", "Changed body.", StringComparison.Ordinal));
        return previous;
    }

    private static RecordEnvelope AddAuthoredPin(TestEstate estate, string path, string authored, Ulid identifier, string? supersedes = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(authored);
        return estate.Add("document-revision", estate.OperatorId, JsonSerializer.Serialize(new
        {
            path,
            title = Path.GetFileNameWithoutExtension(path),
            hash = ContentHash.Sha256(bytes),
            bytes = bytes.LongLength,
            mediaType = "text/markdown",
            revision = supersedes is null ? 1 : 2,
            summary = "Start the history.",
            hashMode = RevisionLines.HashMode,
        }), supersedes: supersedes, id: identifier.Value);
    }

    private static Ulid Identifier(UInt128 value)
    {
        byte[] identifier = new byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(identifier, value);
        return Ulid.FromBytes(identifier);
    }

    private static void AssertOrderingRefusal(Problem? refusal, RecordEnvelope previous)
    {
        Problem problem = Assert.IsType<Problem>(refusal);
        Assert.True(problem.Code == "rejected", JsonSerializer.Serialize(problem));
        FindingDto finding = Assert.Single(problem.Findings);
        Assert.Equal("record.id-order", finding.Code);
        Assert.Equal(previous.ExpectedPath, finding.Location);
    }
}
