// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public TemplatesResponse Templates()
    {
        using IDisposable stage = ClientOperationActivity.Stage("reading the available templates");
        lock (gate)
        {
            // The catalog uses shipped definitions and docs/templates. Only a device-scoped request needs record judgment here.
            if (requestDevice.Value is { Closed: false } && RequestDeviceRefusal(session.Load()) is { } denied)
                return new([], denied);
            try
            {
                return new(TemplateCatalog.All(session.Root, includeRetired: false, new FindingList())
                    .Select(d => new TemplateDto(new(d.Id, d.Version, d.Hash), d.Content)).ToArray());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            { return new([], new Problem("unavailable", "The template catalogue contains unavailable or invalid content or primitives.", [])); }
        }
    }

    /// <inheritdoc />
    public DocumentSectionsResponse DocumentSections(string declaration, string? commit = null)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is { } denied) return new(null, null, [], denied);
            RecordEnvelope? document = TemplateDocument(model, declaration);
            if (document is null) return new(null, null, [], new Problem("not-found", "No template instance matches this declaration or path.", []));
            if (McpDocumentProblem(model, document) is { } exposure) return new(null, null, [], exposure);
            IReadOnlyList<TemplateSectionState> sections = TemplateDocuments.Sections(model, document, commit);
            if (McpTemplateSourcesProblem(model, sections.SelectMany(section => section.Sources)) is { } sources)
                return new(null, null, [], sources);
            return new(document.Id, EstateModel.BodyString(document, "path"), sections.Select(SectionDto).ToArray());
        }
    }

    /// <inheritdoc />
    public SectionBriefResponse SectionBrief(string declaration, string section, long? maxBytes = null, string? commit = null)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is { } denied) return new(null, denied);
            RecordEnvelope? document = TemplateDocument(model, declaration);
            if (document is null) return new(null, new Problem("not-found", "No template instance matches this declaration or path.", []));
            if (McpDocumentProblem(model, document) is { } exposure) return new(null, exposure);
            try
            {
                TemplateSectionBrief brief = TemplateDocuments.Brief(model, document, section, maxBytes, commit, session.Files());
                if (McpTemplateSourcesProblem(model, brief.Sources) is { } sources) return new(null, sources);
                var response = new SectionBriefResponse(new(brief.Declaration, brief.DeclarationHash, new(brief.Template.Id, brief.Template.Version, brief.Template.Hash), brief.Section,
                    brief.Purpose, brief.Role, brief.RoleBrief, brief.Fidelity, brief.Quality, brief.Options, brief.Sources.Select(SourceDto).ToArray(),
                    brief.Cohesion.Select(CheckDto).ToArray(), brief.Bytes, brief.Complete, brief.Problem),
                    brief.Complete ? null : new Problem("incomplete", brief.Problem!, []));
                if (!brief.Complete || PresentationUse(McpReadView(model), PresentationTemplates.Context) is not { } use) return response;
                var sections = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["basis"] = System.Text.Json.JsonSerializer.Serialize(new { brief.Declaration, brief.DeclarationHash, brief.Template, brief.Section, brief.Role, brief.RoleBrief, brief.Fidelity, brief.Quality, brief.Options }, ProtocolJson.Options),
                    ["required-sources"] = TemplatePresentation.Brief(response),
                    ["originals"] = JsonSerializer.Serialize(brief.Sources, ProtocolJson.Options),
                    ["source-identities"] = JsonSerializer.Serialize(brief.Sources.Select(s => new { s.Id, s.Kind, s.Identity, s.Hash, s.Bytes, s.Status, s.Records }), ProtocolJson.Options),
                    ["withheld"] = "[]\nScope: this section brief and every declared source; no claim about unselected estate material.",
                };
                try
                {
                    TemplatePresentationResult rendered = PresentationTemplates.Render(new(use.Template.Id, use.Template.Version, use.Template.Hash), use.Depth,
                        new(use.Adoption.Type, use.Adoption.Id, use.Adoption.Hash), sections, maxBytes);
                    return response with { Presentation = new(use, rendered.Text, rendered.Hash, rendered.Bytes, rendered.Checks.Select(CheckDto).ToArray()) };
                }
                catch (InvalidOperationException error) { return response with { Problem = new("incomplete", error.Message, []) }; }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            { return new(null, new Problem("unavailable", "The requested section and its complete evidence could not be read.", [])); }
        }
    }

    private Problem? McpDocumentProblem(EstateModel model, RecordEnvelope declaration)
    {
        if (!McpActive) return null;
        if (McpRecordProblem(model, declaration) is { } problem) return problem;
        string? path = EstateModel.BodyString(declaration, "path");
        return McpViewProblem(model, model.Current("document-revision").Where(revision =>
            EstateModel.BodyString(revision, "path") == path));
    }

    private Problem? McpTemplateSourcesProblem(EstateModel model, IEnumerable<TemplateSource> sources)
    {
        if (!McpActive) return null;
        foreach (TemplateSource source in sources)
        {
            foreach (RecordReference reference in source.Records)
                if (model.ById.TryGetValue(reference.Id, out RecordEnvelope? record) && McpRecordProblem(model, record) is { } problem)
                    return problem;
            if (source.Kind is "document" or "file" or "external")
            {
                Problem? fileProblem = McpViewProblem(model, model.Current("document-revision").Where(revision =>
                    EstateModel.BodyString(revision, "path") is { } path && (source.Identity == path ||
                        source.Kind == "external" && source.Identity.EndsWith(" at " + path, StringComparison.Ordinal))));
                if (fileProblem is not null) return fileProblem;
            }
        }
        return null;
    }

    /// <inheritdoc />
    public DocumentNewResponse DocumentNew(DocumentNewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By) || request.Template is null || !DocumentPatterns.IsSafePath(request.Path)
            || !Patterns.DocumentPath.IsMatch(request.Path) || string.IsNullOrWhiteSpace(request.Title) || !LivingDocumentType.Levels.Contains(request.Level))
            return NewRefused("Name an author, exact template, title, document path under design/ or docs/, and a recognized due level.");
        lock (gate)
        {
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is { } denied) return new(null, null, null, denied);
            // The destination's absence, the judgment and the stores all happen under the working tree's write lock (FIX-99).
            if (EnterWriteLock(out WorkingTreeLock.Hold? tree) is { } busy) return new(null, null, null, busy);
            using WorkingTreeLock.Hold? held = tree;
            BatchJournal? journal = null;
            AuthoredRecord? record = null;
            bool stored = false;
            string? hash = null;
            try
            {
                string file = GeneratedDocumentVerification.SafeFile(session.Root, request.Path);
                if (File.Exists(file) || Directory.Exists(file)) return NewRefused("The destination already exists; instantiation never overwrites existing work.");
                TemplateDefinition definition = TemplateCatalog.Resolve(model, new(request.Template.Id, request.Template.Version, request.Template.Hash));
                if (definition.IsFlow) return NewRefused("A flow is a role process a goal runs by naming it in its plan, not a document's sections; propose a goal with --flow instead.");
                if (PresentationTemplates.Definitions.Any(d => d.Id == definition.Id)) return NewRefused("Use templates render with an exact subject and explicit adoption for these content forms; they are not living-document declarations.");
                if (!TemplateCatalog.All(model).Any(t => t.Id == definition.Id && t.Version == definition.Version)) return NewRefused("The template version is retired for new instances.");
                IReadOnlyDictionary<string, string> options = TemplateInstances.Options(model, definition, request.Scope ?? default, request.Options ?? default);
                var template = new JsonObject
                {
                    ["id"] = definition.Id, ["version"] = definition.Version, ["hash"] = definition.Hash, ["owner"] = request.By,
                    ["options"] = JsonSerializer.SerializeToNode(options),
                    ["overrides"] = request.Overrides is { } overrides ? JsonNode.Parse(overrides.GetRawText()) : new JsonArray(),
                };
                if (request.Scope is { } scope) template["scope"] = JsonNode.Parse(scope.GetRawText());
                var body = new JsonObject
                {
                    ["path"] = request.Path, ["title"] = request.Title, ["kind"] = "authored", ["source"] = "estate-file",
                    ["triggers"] = new JsonArray(new JsonObject { ["on"] = "decision", ["level"] = request.Level }),
                    ["clearedBy"] = "any", ["summary"] = "An instance of " + definition.Id + " at " + definition.Version + ".",
                    ["template"] = template,
                };
                var regions = new JsonArray();
                foreach (JsonElement section in TemplateInstances.Effective(definition, JsonSerializer.SerializeToElement(template)).Elements)
                {
                    JsonElement synthesis = section.GetProperty("synthesis");
                    if (synthesis.GetProperty("mode").GetString() != "generated") continue;
                    var region = new JsonObject { ["id"] = section.GetProperty("id").GetString(), ["generator"] = synthesis.GetProperty("generator").GetString() };
                    if (synthesis.GetProperty("inputs").GetArrayLength() > 0) region["inputs"] = JsonNode.Parse(synthesis.GetProperty("inputs").GetRawText());
                    regions.Add(region);
                }
                if (regions.Count > 0) body["regions"] = regions;
                var draft = new RecordDraft("living-document", request.By, JsonSerializer.SerializeToElement(body));
                (record, Problem? refusal) = AuthorLocked(draft, model, scanContent: true);
                if (record is null) return new(null, null, null, refusal);
                if (JudgeProposedLocked([record]) is { } rejected) return new(null, null, null, rejected);
                string content = TemplateDocuments.NewContent(model, record.Envelope);
                if (BlockedTerms.Introduced(BlockedTerms.In(model, DateTimeOffset.UtcNow), "", content) is string blocked)
                    return NewRefused(BlockedTerms.Refusal("The new template instance " + request.Path, blocked));
                byte[] bytes = new UTF8Encoding(false, true).GetBytes(content);
                if (EstateChecks.Content(request.Path, bytes).HasErrors) return NewRefused("The prepared document fails ordinary repository content checks.");
                hash = ContentHash.Sha256(bytes);
                DocumentChangePlan companions = PrepareDocuments(model, [record]);
                if (companions.Status != DocumentGenerationStatus.Success) return NewRefused("The declaration's generated companions could not be prepared.");
                DocumentOutputChange[] outputs = [.. companions.Changes, new(request.Path, null, [.. bytes])];
                GeneratedOutputStore.Validate(session.Root, outputs);
                journal = BatchJournal.Begin(session, "Create a template instance and its declaration.", null, [record], outputs);
                StoreWithExposure(record, model);
                stored = true;
                GeneratedOutputStore.Apply(session.Root, outputs, [], BeforePublishingDocuments);
                journal.Close();
                return new(new(record.RelativePath, record.Envelope.Id, record.Envelope.ComputedHash), request.Path, hash);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException)
            {
                if (stored && record is not null) return new(new(record.RelativePath, record.Envelope.Id, record.Envelope.ComputedHash), request.Path, hash,
                    new Problem("reconcile-required", "The instance declaration was stored; its original batch retains the document output. Reopen the estate to reconcile before retrying.", []));
                journal?.Close();
                if (error is ExposureWriteReceipts.WriteFailure receipt) return NewRefused(receipt.Message);
                return NewRefused("The instance could not be prepared from its contract, overrides and complete sources; no declaration was stored.");
            }
        }
    }

    private static DocumentNewResponse NewRefused(string message) => new(null, null, null, new Problem("refused", message, []));

    private static TemplateSourceDto SourceDto(TemplateSource source) => new(source.Id, source.Kind, source.Identity, source.Hash, source.Bytes,
        source.Content, source.Status, source.Records.Select(r => new TemplateRecordReference(r.Type, r.Id, r.Hash!)).ToArray());
    private static TemplateCheckDto CheckDto(TemplateCheckResult check) => new(check.Id, check.Outcome, check.Summary);
    private static TemplateSectionDto SectionDto(TemplateSectionState section) => new(section.Id, section.State, section.Required, section.RequiredFidelity,
        section.ContentHash, section.SourceDigest, section.Writer, section.Review, section.Definition, section.Sources.Select(SourceDto).ToArray(),
        section.Checks.Select(CheckDto).ToArray(), section.Cohesion.Select(CheckDto).ToArray(), section.Reasons);

    private static TemplateSectionReview SectionRequest(DocumentSectionReview request) => new(request.Id, request.Outcome, request.Fidelity,
        request.Judgments?.Select(j => new TemplateJudgment(j.Rule, j.Verdict, j.Summary, j.Evidence)).ToArray());

    private static RecordEnvelope? TemplateDocument(EstateModel model, string selection)
    {
        RecordEnvelope? document = model.ById.TryGetValue(selection, out RecordEnvelope? selected) && selected.Type == "living-document" ? model.Latest(selected) : null;
        document ??= model.Current("living-document").SingleOrDefault(d => EstateModel.BodyString(d, "path") == selection && EstateModel.BodyString(d, "repository") is null);
        return document is not null && TemplateCatalog.Pin(document) is not null ? document : null;
    }
}
