// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public DocumentPinResponse DocumentPin(DocumentPinRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            Problem? problem = PrepareDocumentPin(request, model, out RecordDraft? draft, out long revision);
            if (problem is not null) return new(null, null, problem);
            if (draft!.Body.TryGetProperty("hashMode", out _)) return PinRevisionLines(request, model, draft);
            if (request.RenderTemplate) return PinTemplate(request, model, draft!, revision);
            WriteOutcome outcome = WriteLocked(draft!, model);
            return new(outcome.Written, outcome.Written is null ? null : revision, outcome.Problem);
        }
    }

    // Shared by docs pin and guided decisions, so a batch never bypasses pin validation or succession.
    private Problem? PrepareDocumentPin(DocumentPinRequest request, EstateModel model, out RecordDraft? draft, out long revision)
    {
        draft = null;
        revision = 0;
        if (!Ulid.IsValid(request.By)) return Refused("The authoring principal must be a ULID.");
        if (string.IsNullOrWhiteSpace(request.Path) || !(request.RenderTemplate ? Patterns.TemplateDocumentPath : Patterns.DocumentPath).IsMatch(request.Path)
            || !DocumentPatterns.IsSafePath(request.Path))
            return Refused("A document pin needs a normalized repository-relative file path under design/ or docs/.");
        if (string.IsNullOrWhiteSpace(request.Summary)) return Refused("A document pin needs a summary.");
        if (request.Title is not null && string.IsNullOrWhiteSpace(request.Title)) return Refused("A document title cannot be empty.");
        if (request.Expected is not null && !Ulid.IsValid(request.Expected)) return Refused("The expected pin must be a record id (ULID).");
        if (request.Decision is not null && (!Ulid.IsValid(request.Decision) || !model.ById.TryGetValue(request.Decision, out RecordEnvelope? decision) || decision.Type != "decision"))
            return Refused("The carried decision must name an existing decision record.");
        if ((request.ConvertRevisions || request.Decision is not null) && model.Manifest!.RecordFormat < 3)
            return Refused("Generated revision histories and carried decisions require record format 3.");

        RecordEnvelope[] pins = model.Current("document-revision")
            .Where(r => EstateModel.BodyString(r, "path") == request.Path).ToArray();
        if (pins.Length > 1) return Refused(DocumentRevisionType.MultipleMessage(request.Path, pins));
        RecordEnvelope? previous = pins.SingleOrDefault();
        if (request.Expected is not null && request.Expected != previous?.Id)
            return Refused($"Expected pin {request.Expected} is not current for {request.Path}; current pin: {previous?.Id ?? "none"}. Read the current pin before retrying.");

        RecordEnvelope? generated = model.Current("living-document").FirstOrDefault(d =>
            EstateModel.BodyString(d, "repository") is null && EstateModel.BodyString(d, "kind") == "generated"
            && !GeneratedDocumentContract.IsRetired(model, d) && GeneratedDocumentContract.Owns(d, request.Path));
        if (generated is not null)
            return Refused($"{request.Path} belongs to generated document {generated.Id}; generated documents take no authored output pin.");

        byte[] bytes;
        try
        {
            bytes = GeneratedDocumentVerification.ReadFile(session.Root, request.Path);
        }
        catch (EstatePathRefusedException exception)
        {
            return Refused(exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Refused("The document could not be read from the estate repository; check that it exists with its exact path and without symbolic links or case aliases.");
        }

        bool authored = request.ConvertRevisions || previous is not null && RevisionLines.IsAuthored(previous);
        JsonArray? history = null;
        if (authored)
        {
            if (DocumentMediaType(request.Path) != "text/markdown") return Refused("A generated revision history requires a Markdown document.");
            try
            {
                if (request.ConvertRevisions)
                {
                    if (previous is not null && (RevisionLines.IsAuthored(previous) || EstateModel.BodyString(previous, "hash") != ContentHash.Sha256(bytes)))
                        return Refused("Conversion requires the exact current whole-file pin; pin authored changes before converting, or refresh an already converted document.");
                    (bytes, history) = RevisionLines.Convert(model, request.Path, bytes);
                }
                bytes = RevisionLines.AuthoredContent(bytes);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                return Refused(error is InvalidOperationException ? error.Message : "The document must contain valid UTF-8 revision text.");
            }
        }
        string hash = ContentHash.Sha256(bytes);
        if (!request.RenderTemplate && previous is not null && EstateModel.BodyString(previous, "hash") == hash)
            return Refused($"{request.Path} has unchanged bytes; nothing to pin (current pin {previous.Id}). " + SummaryCorrection);
        revision = authored ? RevisionLines.History(model, request.Path).Count + 1 : previous is null ? 1 : previous.Body.GetProperty("revision").GetInt64() + 1;
        string title = request.Title ?? (previous is null ? null : EstateModel.BodyString(previous, "title"))
            ?? Path.GetFileNameWithoutExtension(request.Path);
        JsonObject body = JsonSerializer.SerializeToNode(new
        {
            path = request.Path, title, hash, bytes = bytes.LongLength,
            mediaType = DocumentMediaType(request.Path), revision, summary = request.Summary,
        })!.AsObject();
        if (authored) body["hashMode"] = RevisionLines.HashMode;
        if (request.Decision is not null) body["decision"] = request.Decision;
        if (history is { Count: > 0 }) body["revisionHistory"] = history;
        draft = new RecordDraft("document-revision", request.By, JsonSerializer.SerializeToElement(body), Supersedes: previous?.Id);
        return null;

        static Problem Refused(string message) => new("refused", message, []);
    }

    private static string DocumentMediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".md" or ".markdown" => "text/markdown",
        ".txt" or ".rst" or ".adoc" => "text/plain",
        ".json" => "application/json",
        ".yaml" or ".yml" => "application/yaml",
        ".html" or ".htm" => "text/html",
        ".xml" => "application/xml",
        ".csv" => "text/csv",
        ".pdf" => "application/pdf",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        _ => "application/octet-stream",
    };
}
