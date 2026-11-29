// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public TemplateRenderResponse TemplateRender(TemplateRenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            (EstateModel model, IReadOnlyList<RecordFile> files) = session.LoadWithFiles();
            if (RequestDeviceRefusal(model) is { } denied) return new(null, null, null, null, [], denied);
            try
            {
                if (request.Template is null || request.Subject is null || model.Findings.HasErrors)
                    throw new InvalidOperationException("An exact template, exact subject and valid source records are required.");
                TemplateDefinition definition = PresentationTemplates.Definitions.SingleOrDefault(d => d.Id == request.Template.Id
                    && d.Version == request.Template.Version && d.Hash == request.Template.Hash)
                    ?? throw new InvalidOperationException("The exact presentation template is unavailable.");
                RecordEnvelope? adoption = request.Candidate is not null && request.Adoption is { } retained
                    ? ExactPresentationRecord(model, retained) : PresentationTemplates.Adoption(model, definition.Id);
                if (adoption is null || !PresentationTemplates.Matches(adoption, definition))
                    throw new InvalidOperationException("Explicit estate adoption of this exact template is required.");
                if (request.Adoption is { } expected && (expected.Type != adoption.Type || expected.Id != adoption.Id || expected.Hash != adoption.ComputedHash))
                    throw new InvalidOperationException("The requested adoption does not match the current recorded choice.");
                RecordEnvelope subject = ExactPresentationRecord(model, request.Subject);
                if (!RunMcpCanRead(model, subject))
                    return new(null, null, null, null, [], new("mcp.record-reach", "The requested original is outside the run's brief.", []));

                Dictionary<string, string> sections;
                bool adoptionVisible;
                if (definition.Id == PresentationTemplates.Context)
                {
                    if (subject.Type != "work-order" || request.Authored is not null)
                        throw new InvalidOperationException("A context brief selects an exact work order and has no authored replacements for its generated content.");
                    ContextResponse context = ContextLocked(model, files, subject);
                    if (context.Package is null) return new(null, null, null, null, [], context.Problem);
                    sections = ContextTemplateSections(context.Package, context.Text);
                    adoptionVisible = McpCanServe(model, adoption);
                }
                else
                {
                    var contextPins = new HashSet<string>(request.ContextPins ?? [], StringComparer.Ordinal);
                    var byPath = files.ToDictionary(file => file.Path, StringComparer.Ordinal);
                    if (PresentationReadProblem(model, subject, byPath, contextPins) is { } exposure)
                        return new(null, null, null, null, [], exposure);

                    var records = new Dictionary<string, RecordEnvelope>(StringComparer.Ordinal);
                    var withheld = new HashSet<RecordReference>();
                    void AddRecord(RecordEnvelope record)
                    {
                        if (records.ContainsKey(record.Id) || withheld.Contains(record.Reference)) return;
                        if (record != subject && (!RunMcpCanRead(model, record) || PresentationReadProblem(model, record, byPath, contextPins) is not null))
                        {
                            withheld.Add(record.Reference);
                            return;
                        }
                        records.Add(record.Id, record);
                        if (record.Subject is { Hash: { } hash } parent)
                            AddRecord(ExactPresentationRecord(model, new(parent.Type, parent.Id, hash)));
                        AddPresentationReferences(model, record.Body, AddRecord);
                    }

                    AddRecord(subject);
                    AddRecord(adoption);
                    adoptionVisible = records.ContainsKey(adoption.Id);
                    sections = new(StringComparer.Ordinal);
                    JsonElement authored = request.Authored ?? JsonSerializer.SerializeToElement(new { });
                    if (authored.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Authored input is an object.");
                    if (definition.Id == PresentationTemplates.Communication)
                    {
                        OnlyFields(authored);
                        sections["facts"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(new
                        {
                            type = subject.Type, id = subject.Id, hash = subject.ComputedHash, at = subject.At, by = subject.By,
                            subject = subject.Subject, body = subject.Body,
                        }, ProtocolJson.Options));
                    }
                    else if (definition.Id == PresentationTemplates.Commit)
                    {
                        if (subject.Type != "result") throw new InvalidOperationException("A commit's checks and work references come from an exact result.");
                        OnlyFields(authored, "outcome", "reason", "attribution");
                        sections["outcome"] = RequiredText(authored, "outcome");
                        if (sections["outcome"].Contains('\n') || sections["outcome"].Contains('\r')) throw new InvalidOperationException("A commit outcome is one complete subject line; length cannot force truncation.");
                        sections["reason"] = RequiredText(authored, "reason");
                        JsonElement trailers = RequiredArray(authored, "attribution");
                        if (trailers.EnumerateArray().Any(t => t.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(t.GetString()) || t.GetString()!.Contains('\n') || t.GetString()!.Contains('\r')))
                            throw new InvalidOperationException("Declare every required attribution trailer as a nonempty single line; an empty array explicitly declares none.");
                        sections["attribution"] = trailers.GetArrayLength() == 0 ? "No attribution trailers declared; policy review remains required." : string.Join('\n', trailers.EnumerateArray().Select(t => t.GetString()));
                        sections["checks"] = CanonicalJson.SerializePretty(subject.Body.GetProperty("checks"));
                        sections["limits"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(new
                        {
                            limitations = subject.Body.GetProperty("limitations"), unresolvedEffects = subject.Body.GetProperty("unresolvedEffects"),
                            nextStep = subject.Body.GetProperty("nextStep"), acceptance = "Preparation is not acceptance. Attribution and authored meaning require policy review.",
                        }));
                        sections["references"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(records.Values.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => r.Reference), ProtocolJson.Options));
                    }
                    else ReviewTemplateSections(model, subject, authored, AddRecord, records, withheld, sections);
                    AddOriginals(byPath, records.Values, withheld, sections);
                }
                if (request.Explanation is { } explanation) sections["explanation"] = explanation;
                PresentationTemplateUse use = PresentationUse(definition, adoption, adoptionVisible);
                TemplatePresentationResult result = PresentationTemplates.Render(new(definition.Id, definition.Version, definition.Hash), request.Depth ?? use.Depth,
                    adoption.Reference, sections, request.MaxBytes, request.Candidate);
                bool passed = result.Checks.All(c => c.Outcome == "passed");
                return new(use, result.Text, result.Hash, result.Bytes, result.Checks.Select(CheckDto).ToArray(),
                    passed ? null : new("failed-check", "Required presentation content or its exact source reference has changed or is missing.", []));
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or JsonException or KeyNotFoundException or IOException)
            {
                return new(null, null, null, null, [], new("refused", error is InvalidOperationException or ArgumentException ? error.Message : "The complete exact presentation basis is unavailable.", []));
            }
        }
    }

    private static PresentationTemplateUse PresentationUse(TemplateDefinition definition, RecordEnvelope adoption, bool adoptionVisible = true) =>
        new(new(definition.Id, definition.Version, definition.Hash), new(adoption.Type, adoption.Id, adoption.ComputedHash),
            adoptionVisible && adoption.Body.GetProperty("options").TryGetProperty("depth", out JsonElement depth) ? depth.GetString()! : "standard");

    private static PresentationTemplateUse? PresentationUse(EstateModel model, string id) => PresentationTemplates.Adoption(model, id) is { } adoption
        ? PresentationUse(PresentationTemplates.Definitions.Single(d => d.Id == id), adoption) : null;

    private static RecordEnvelope ExactPresentationRecord(EstateModel model, TemplateRecordReference reference) =>
        model.ById.TryGetValue(reference.Id, out RecordEnvelope? record) && record.Type == reference.Type && record.ComputedHash == reference.Hash
            ? record : throw new InvalidOperationException("An exact original reference is unavailable; another revision cannot replace it.");

    private Problem? PresentationReadProblem(EstateModel model, RecordEnvelope record, Dictionary<string, RecordFile> files,
        HashSet<string> contextPins)
    {
        if (McpWithholds(model, record))
        {
            if (contextPins.Count == 0 || !files.TryGetValue(record.ExpectedPath, out RecordFile? file)) return McpOutsideRecord(record);
            // The template's exact record reference selects the source; a context pin must also match its retained bytes.
            string pin = ContextRetrieval.Pin(ContextAssembly.Record(record, file, true, "").Identity, model.Manifest!.Estate);
            if (!contextPins.Contains(pin) || !RunMcpCanReadPin(model, pin)) return McpOutsideRecord(record);
            if (McpReadOutside(model, record) is { } exposure) return exposure;
        }
        return McpAccountPrivateRead(model, record);
    }

    private static void AddPresentationReferences(EstateModel model, JsonElement value, Action<RecordEnvelope> add)
    {
        if (value.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in value.EnumerateArray()) AddPresentationReferences(model, item, add);
        if (value.ValueKind != JsonValueKind.Object) return;
        if (value.TryGetProperty("type", out JsonElement type) && value.TryGetProperty("id", out JsonElement id) && value.TryGetProperty("hash", out JsonElement hash)
            && type.ValueKind == JsonValueKind.String && id.ValueKind == JsonValueKind.String && hash.ValueKind == JsonValueKind.String)
            add(ExactPresentationRecord(model, new(type.GetString()!, id.GetString()!, hash.GetString()!)));
        else foreach (JsonProperty property in value.EnumerateObject()) AddPresentationReferences(model, property.Value, add);
    }

    private static void AddOriginals(Dictionary<string, RecordFile> files, IEnumerable<RecordEnvelope> records,
        HashSet<RecordReference> withheld, Dictionary<string, string> sections)
    {
        var identities = new List<object>();
        var originals = new List<object>();
        foreach (RecordEnvelope record in records.OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            byte[] raw = files.GetValueOrDefault(record.ExpectedPath)?.Bytes
                ?? throw new InvalidOperationException("A required original is not retained.");
            using JsonDocument parsed = CanonicalJson.Parse(raw);
            if (ContentHash.Sha256(CanonicalJson.SerializeUtf8(parsed.RootElement, RecordParser.HashExcludedKeys)) != record.ComputedHash)
                throw new InvalidOperationException("A retained original no longer matches its exact record identity.");
            var identity = new { type = record.Type, id = record.Id, hash = record.ComputedHash, byteHash = ContentHash.Sha256(raw), bytes = raw.LongLength,
                retrieval = "vericairn records show " + record.Id, required = true };
            identities.Add(identity);
            originals.Add(new { identity, encoding = "base64", content = Convert.ToBase64String(raw) });
        }
        sections["source-identities"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(identities));
        sections["originals"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(originals));
        string selection = "Selection: the exact subject, its pinned record references, ancestry, adoption and declared review evidence.";
        sections["withheld"] = withheld.Count == 0
            ? "[]\n" + selection + " Every selected original is included; unselected estate material is outside this scope."
            : CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(withheld.OrderBy(r => r.Id, StringComparer.Ordinal), ProtocolJson.Options))
                + "\n" + selection + " The entries above identify originals withheld from this presentation.";
    }

    private static void ReviewTemplateSections(EstateModel model, RecordEnvelope subject, JsonElement authored,
        Action<RecordEnvelope> add, Dictionary<string, RecordEnvelope> records, HashSet<RecordReference> withheld,
        Dictionary<string, string> sections)
    {
        if (subject.Type != "result") throw new InvalidOperationException("A review presentation selects an exact result and its complete assignment criteria.");
        OnlyFields(authored, "reviewer", "scope", "criteria", "findings", "limits", "next");
        string reviewerId = RequiredText(authored, "reviewer");
        RecordEnvelope reviewer = model.CurrentPrincipal(reviewerId) ?? throw new InvalidOperationException("The reviewer must be a recorded principal.");
        add(reviewer);
        RecordEnvelope? ReviewSource(RecordEnvelope record, string type)
        {
            if (record.Subject is { } reference && reference.Type == type)
            {
                if (records.TryGetValue(reference.Id, out RecordEnvelope? original)) return original;
                if (withheld.Contains(reference)) return null;
            }
            throw new InvalidOperationException("The exact result assignment and criteria are unavailable.");
        }

        RecordEnvelope? attempt = ReviewSource(subject, "attempt");
        RecordEnvelope? assignment = attempt is null ? null : ReviewSource(attempt, "assignment");
        string[]? required = assignment?.Body.GetProperty("brief").GetProperty("reviewCriteria").EnumerateArray().Select(c => c.GetString()!).ToArray();
        JsonElement criteria = RequiredArray(authored, "criteria");
        if (required is not null && criteria.GetArrayLength() != required.Length) throw new InvalidOperationException("Every assignment criterion needs its own verdict, method and evidence.");
        int index = 0;
        foreach (JsonElement criterion in criteria.EnumerateArray())
        {
            OnlyFields(criterion, "criterion", "outcome", "method", "evidence");
            string text = RequiredText(criterion, "criterion");
            if (required is not null && text != required[index++]) throw new InvalidOperationException("Review criteria must preserve the assignment's complete text and order.");
            string outcome = RequiredText(criterion, "outcome");
            if (outcome is not ("passed" or "failed" or "unknown" or "not-performed")) throw new InvalidOperationException("A criterion outcome is passed, failed, unknown or not-performed.");
            _ = RequiredText(criterion, "method");
            JsonElement evidence = RequiredArray(criterion, "evidence");
            if (outcome == "passed" && evidence.GetArrayLength() == 0) throw new InvalidOperationException("A passed criterion requires exact evidence references.");
            foreach (JsonElement reference in evidence.EnumerateArray()) AddReviewEvidence(model, reference, add);
        }
        JsonElement findings = RequiredArray(authored, "findings");
        foreach (JsonElement finding in findings.EnumerateArray())
        {
            OnlyFields(finding, "condition", "effect", "evidence", "disposition");
            foreach (string key in new[] { "condition", "effect", "disposition" }) _ = RequiredText(finding, key);
            JsonElement evidence = RequiredArray(finding, "evidence");
            if (evidence.GetArrayLength() == 0) throw new InvalidOperationException("A finding retains its exact evidence.");
            foreach (JsonElement reference in evidence.EnumerateArray()) AddReviewEvidence(model, reference, add);
        }
        JsonElement limits = RequiredArray(authored, "limits");
        if (limits.EnumerateArray().Any(l => l.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(l.GetString()))) throw new InvalidOperationException("Review limits are complete nonempty statements.");
        sections["subject"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(new { type = subject.Type, id = subject.Id, hash = subject.ComputedHash, acceptance = "not conferred" }));
        string independence = !records.ContainsKey(reviewer.Id) ? "withheld"
            : reviewer.Id == model.CurrentPrincipal(subject.By)?.Id ? "self" : model.HasRole(reviewerId, "operator") ? "operator" : "independent";
        string verdict = criteria.EnumerateArray().Any(c => c.GetProperty("outcome").GetString() == "failed") ? "fail"
            : withheld.Count == 0 && findings.GetArrayLength() == 0 && criteria.EnumerateArray().All(c => c.GetProperty("outcome").GetString() == "passed")
                ? "pass in the examined scope" : "findings or unverified criteria";
        sections["verdict"] = verdict + " — " + subject.Reference + " — " + independence + "; review proposal, not acceptance";
        sections["scope"] = RequiredText(authored, "scope");
        sections["criteria"] = required is null ? "Assignment criteria withheld." : CanonicalJson.SerializePretty(criteria);
        sections["findings"] = CanonicalJson.SerializePretty(findings);
        sections["independence"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(new
        {
            reviewer = reviewer.Reference, subjectAuthor = subject.By,
            independence,
            status = "Authored review proposal; the template does not record a review or acceptance.",
        }));
        sections["checks"] = CanonicalJson.SerializePretty(subject.Body.GetProperty("checks"));
        sections["limits"] = CanonicalJson.SerializePretty(JsonSerializer.SerializeToElement(new
        {
            review = limits, result = subject.Body.GetProperty("limitations"), unresolvedEffects = subject.Body.GetProperty("unresolvedEffects"),
        }));
        sections["next"] = RequiredText(authored, "next");
    }

    private static void AddReviewEvidence(EstateModel model, JsonElement evidence, Action<RecordEnvelope> add)
    {
        OnlyFields(evidence, "type", "id", "hash");
        add(ExactPresentationRecord(model, new(RequiredText(evidence, "type"), RequiredText(evidence, "id"), RequiredText(evidence, "hash"))));
    }

    private static string RequiredText(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out JsonElement field)
        && field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString()) ? field.GetString()!
        : throw new InvalidOperationException("A complete authored statement is required for " + key + ".");
    private static JsonElement RequiredArray(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out JsonElement field)
        && field.ValueKind == JsonValueKind.Array ? field : throw new InvalidOperationException("An explicit complete array is required for " + key + ".");
    private static void OnlyFields(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Any(p => !fields.Contains(p.Name, StringComparer.Ordinal))
            || value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != value.EnumerateObject().Count())
            throw new InvalidOperationException("Authored input contains unknown or repeated fields; generated facts cannot be overridden.");
    }

    private static Dictionary<string, string> ContextTemplateSections(ContextPackage package, string original) => new(StringComparer.Ordinal)
    {
        ["basis"] = CanonicalJson.SerializePretty(package.Payload.GetProperty("manifest").GetProperty("content").GetProperty("basis")),
        ["required-sources"] = original,
        ["originals"] = CanonicalJson.SerializePretty(package.Payload.GetProperty("originals")),
        ["source-identities"] = CanonicalJson.SerializePretty(package.Payload.GetProperty("manifest")),
        ["withheld"] = CanonicalJson.SerializePretty(package.Payload.GetProperty("withheld")),
    };

    private static TemplatePresentationResult RenderContextTemplate(PresentationTemplateUse use, ContextPackage package, string original, string depth) =>
        PresentationTemplates.Render(new(use.Template.Id, use.Template.Version, use.Template.Hash), depth,
            new(use.Adoption.Type, use.Adoption.Id, use.Adoption.Hash), ContextTemplateSections(package, original));
}
