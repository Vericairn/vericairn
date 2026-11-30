// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

/// <summary>The working instructions and effects of one step, their pinned inputs, and only the optional documents they name.</summary>
internal static partial class ContextSelection
{
    internal static List<ContextAssembly.Source> Work(EstateModel model, IReadOnlyList<RecordFile> files, RecordEnvelope order, ISourceAdapter? history = null, Func<RecordEnvelope, bool>? canServe = null)
    {
        var working = new HashSet<string>(model.Chain(order), StringComparer.Ordinal);
        var required = new HashSet<string>(StringComparer.Ordinal);
        var requiredDocuments = new HashSet<string>(StringComparer.Ordinal);
        if (model.CurrentEstate is { } charter)
        {
            working.UnionWith(model.Chain(charter));
        }

        working.UnionWith(model.Current("authority").Select(r => r.Id));
        working.UnionWith(model.Current("roster").Select(r => r.Id));
        // A prerequisite's original record is an input, not another active assignment. Do not walk
        // back through everything sharing a decision, or require every historical file behind it.
        bool changed;
        do
        {
            changed = false;
            foreach (RecordEnvelope record in model.Records)
            {
                if (working.Contains(record.Id))
                {
                    bool includeBody = canServe?.Invoke(record) != false;
                    if (!includeBody && canServe is not null)
                        required.UnionWith(WithheldRunDevices(model, record, canServe));
                    foreach (string id in References(record, includeBody).Where(model.ById.ContainsKey))
                    {
                        RecordEnvelope input = model.ById[id];
                        AddChain(model, required, input);
                        if (input.Type == "document-revision")
                        {
                            requiredDocuments.Add(id);
                        }

                        if (input.Type is "decision" or "operation" or "goal")
                        {
                            changed |= AddChain(model, working, input);
                        }
                    }
                }
                else if (((record.Subject is { } subject && working.Contains(subject.Id)) ||
                    (record.Type == "decision" && record.Body.TryGetProperty("affects", out JsonElement affects) && Strings(affects).Any(working.Contains)) ||
                    (record.Type is "operation" or "goal" or "ask" && References(record).Any(id => working.Contains(id) &&
                        model.ById[id].Type is "work-order" or "assignment" or "attempt" or "result" or "operation" or "goal"))))
                {
                    changed |= AddChain(model, working, record);
                }
            }
        }
        while (changed);

        required.UnionWith(working);
        foreach (RecordEnvelope record in model.Records.Where(r => required.Contains(r.Id)).ToList())
        {
            if (model.CurrentPrincipal(record.By) is { } principal)
            {
                required.UnionWith(model.Chain(principal));
            }

            foreach (var signature in record.Signatures)
            {
                if (model.ById.TryGetValue(signature.Device, out RecordEnvelope? device))
                {
                    AddChain(model, required, device);
                    foreach (RecordEnvelope admission in model.OfType("admission").Where(r => References(r).Contains(device.Id)))
                    {
                        AddChain(model, required, admission);
                    }
                }
            }
        }

        // Optional material is named by the work, its inputs or governing decisions, never
        // inferred merely from catalogue membership. An exact revision reference stays exact.
        List<RecordEnvelope> naming = model.Records.Where(r => required.Contains(r.Id) &&
            r.Type is not ("estate" or "principal" or "device" or "admission" or "authority" or "roster" or "document-revision") &&
            canServe?.Invoke(r) != false).ToList();
        var documents = new HashSet<string>(requiredDocuments, StringComparer.Ordinal);
        documents.UnionWith(naming.SelectMany(record => References(record)).Where(id => model.ById.TryGetValue(id, out RecordEnvelope? r) && r.Type == "document-revision"));
        // Prompt comments cannot select additional documents, records or disclosure scope.
        List<string> names = naming.SelectMany(r => ContextFields(r).SelectMany(p => Strings(p.Value))).ToList();
        foreach (RecordEnvelope revision in model.Current("document-revision"))
        {
            if (names.Any(value => NamesPath(value, EstateModel.BodyString(revision, "path")!)))
            {
                documents.Add(revision.Id);
            }
        }

        Dictionary<string, RecordFile> byPath = files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var sources = new List<ContextAssembly.Source>();
        var withheld = new HashSet<string>(StringComparer.Ordinal);
        foreach (RecordEnvelope record in model.Records.Where(r => required.Contains(r.Id) || documents.Contains(r.Id)))
        {
            bool mandatory = required.Contains(record.Id);
            ContextAssembly.Source source = ContextAssembly.Record(record, byPath[record.ExpectedPath], mandatory,
                mandatory ? "Read before continuing " + EstateModel.BodyString(order, "key") : "optional for this step; named by the work, its inputs or governing decisions");
            if (canServe?.Invoke(record) == false)
            {
                withheld.Add(record.Id);
                source = source with { Original = null, Inline = false, AccessWithheld = true };
            }
            sources.Add(source);
        }

        foreach (RecordEnvelope revision in model.OfType("document-revision").Where(r => documents.Contains(r.Id)))
        {
            // The withheld revision's record pin already names this source. The document's own
            // path and pin would disclose author-chosen text, so skip materializing them.
            if (withheld.Contains(revision.Id)) continue;

            string path = EstateModel.BodyString(revision, "path")!;
            string hash = EstateModel.BodyString(revision, "hash")!;
            bool mandatory = requiredDocuments.Contains(revision.Id);
            string? hashMode = EstateModel.BodyString(revision, "hashMode");
            byte[]? bytes = LocalOriginal(model.Root, path, hash, mandatory ? history : null, hashMode);
            var identity = new JsonObject
            {
                ["kind"] = "document", ["path"] = path, ["revision"] = revision.Id,
                ["revisionHash"] = revision.ComputedHash, ["byteHash"] = hash,
                // A declaration alone does not verify a retained size.
                ["bytes"] = bytes?.LongLength,
            };
            if (hashMode is not null) identity["hashMode"] = hashMode;
            // The self-contained pin preserves retrieval behavior: optional originals stay working-tree-only.
            if (mandatory)
            {
                identity["history"] = "local";
            }
            sources.Add(new ContextAssembly.Source(identity, bytes, mandatory, mandatory ? "Read before continuing " + EstateModel.BodyString(order, "key") : "optional for this step; named by the work, its inputs or governing decisions"));
        }

        return sources;
    }

    internal static JsonObject Basis(EstateModel model, string scope, RecordEnvelope? order = null) => new()
    {
        ["estate"] = model.Manifest!.Estate,
        ["recordFormat"] = model.Manifest.RecordFormat,
        ["workOrder"] = order is null ? null : new JsonObject { ["id"] = order.Id, ["hash"] = order.ComputedHash },
        ["generator"] = ContextAssembly.Format,
        ["asOf"] = model.Records.OrderBy(r => r.At, StringComparer.Ordinal).LastOrDefault()?.At,
        ["asOfMethod"] = "latest recorded timestamp in the observed file set; not live external health",
        ["scope"] = scope,
        ["selection"] = order is null ? "deterministic complete record selection; every retained record original is mandatory" : "deterministic working instructions and effects, governing decisions, exact input records and signature devices; prerequisite work remains an input, not another active assignment; historical file bodies outside this step are not selected; mandatory originals before explicitly named optional sources; unmentioned catalogue entries are outside this selection",
        ["outsideSelection"] = order is null ? null : new JsonObject
        {
            ["scope"] = "The rest of the document catalogue is outside this selection, not withheld material. Listing it does not read its original bodies.",
            ["list"] = "vericairn context catalogue",
            ["api"] = "/v1/records?type=document-revision",
            ["mcp"] = "records_list with type=document-revision",
        },
        ["audience"] = "authorized estate reader",
        ["access"] = "estate-wide read permission; rechecked on retrieval",
        ["nextTask"] = order is null ? "Review current state before continuing on another surface or copy." : "Continue the recorded work; inspect current constraints and return contract.",
        ["communication"] = "presentation supplied by the caller; no depth selection by the context contract",
        ["execution"] = null,
    };

    private static bool NamesPath(string value, string path)
    {
        int start = 0;
        while ((start = value.IndexOf(path, start, StringComparison.Ordinal)) >= 0)
        {
            int end = start + path.Length;
            if ((start == 0 || !PathCharacter(value[start - 1])) && (end == value.Length || !PathCharacter(value[end]) ||
                (value[end] == '.' && (end + 1 == value.Length || char.IsWhiteSpace(value[end + 1])))))
            {
                return true;
            }

            start = end;
        }

        return false;
    }

    private static bool PathCharacter(char value) => char.IsLetterOrDigit(value) || value is '/' or '.' or '_' or '-';

    private static bool AddChain(EstateModel model, HashSet<string> selected, RecordEnvelope record)
    {
        int before = selected.Count;
        selected.UnionWith(model.Chain(model.Latest(record)));
        return selected.Count != before;
    }

    private static IEnumerable<string> WithheldRunDevices(EstateModel model, RecordEnvelope record, Func<RecordEnvelope, bool> canExpand)
    {
        if (record.Type != "operation" || EstateModel.BodyString(record, "action") != OperationType.AgentRun)
            yield break;

        // Run device and custody evidence are structured device links. An inaccessible
        // intent may report its withheld devices without selecting other originals.
        JsonElement exposure = RunExposure.Child(RunExposure.Child(record.Body, "execution"), "exposure");
        foreach (string id in Strings(RunExposure.Child(exposure, "runDevice"))
            .Concat(Strings(RunExposure.Child(exposure, "machineDevices")))
            .Concat(Strings(RunExposure.Child(exposure, "listedDevices"))))
        {
            if (model.ById.TryGetValue(id, out RecordEnvelope? device) && device.Type == "device" && !canExpand(device))
                yield return id;
        }
    }

    private static IEnumerable<string> References(RecordEnvelope record, bool includeBody = true)
    {
        if (record.Subject is { } subject)
        {
            yield return subject.Id;
        }

        if (record.Supersedes is string predecessor)
        {
            yield return predecessor;
        }

        foreach (var signature in record.Signatures)
        {
            yield return signature.Device;
        }

        if (!includeBody) yield break;

        // A decision's affected peers are targets of that decision, not extra inputs to this step.
        foreach (string value in ContextFields(record).Where(p => record.Type != "decision" || p.Name != "affects").SelectMany(p => Strings(p.Value)))
        {
            yield return value;
            foreach (Match match in RecordIds().Matches(value))
            {
                yield return match.Value;
            }
        }
    }

    private static IEnumerable<JsonProperty> ContextFields(RecordEnvelope record) => record.Body.EnumerateObject()
        .Where(p => p.Name != "promptUse" && !(record.Type == "decision" && record.Body.TryGetProperty("promptUse", out _) && p.Name != "answers"));

    [GeneratedRegex(@"\b[0-7][0-9A-HJKMNP-TV-Z]{25}\b", RegexOptions.CultureInvariant)]
    private static partial Regex RecordIds();

    private static IEnumerable<string> Strings(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            yield return element.GetString()!;
        }
        else if (element.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            IEnumerable<JsonElement> children = element.ValueKind == JsonValueKind.Object ? element.EnumerateObject().Select(p => p.Value) : element.EnumerateArray();
            foreach (string value in children.SelectMany(Strings))
            {
                yield return value;
            }
        }
    }

    internal static byte[]? LocalOriginal(string root, string relative, string hash, ISourceAdapter? history = null, string? hashMode = null)
    {
        // Only normalized repository files are eligible; never follow a link into machine-local custody.
        if (hashMode is not (null or RevisionLines.HashMode)
            || !(relative.StartsWith("design/", StringComparison.Ordinal) || relative.StartsWith("docs/", StringComparison.Ordinal))
            || relative.Contains('\\', StringComparison.Ordinal) || !EstateFiles.IsSafeRelativePath(relative))
        {
            return null;
        }

        byte[]? bytes;
        try
        {
            bytes = EstateFiles.TryReadAllBytes(root, relative);
        }
        catch (EstatePathRefusedException)
        {
            return null;
        }
        catch (IOException error) when (error.InnerException is Win32Exception native &&
            (OperatingSystem.IsWindows() ? native.NativeErrorCode == 5 : native.NativeErrorCode is 1 or 13))
        {
            // Keep the context's metadata-free denial when the native reader reports access failure.
            throw new UnauthorizedAccessException("The selected original could not be accessed.", error);
        }

        if (bytes is not null && hashMode == RevisionLines.HashMode)
        {
            try { bytes = RevisionLines.AuthoredContent(bytes); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { bytes = null; }
        }
        if (bytes is not null && ContentHash.Sha256(bytes) == hash)
        {
            return bytes;
        }

        try
        {
            bytes = history?.ReadFileAtHash(root, relative, hash, hashMode);
        }
        catch (ProviderRefusedException)
        {
            return null;
        }
        // The adapter is not a substitute for verifying the pinned identity at the context boundary.
        return bytes is not null && ContentHash.Sha256(bytes) == hash ? bytes : null;
    }
}
