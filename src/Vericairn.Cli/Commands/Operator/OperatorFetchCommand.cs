// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Cli;

/// <summary>
/// From 0.9.4 (OPS-22): writes a request's pinned files, under their names, and its guide into a folder, from the estate's objects, so the
/// operator can fetch and inspect it from any copy of the estate. It includes the current hold when the runtime reports one.
/// A held operation can also be fetched by its exact ID for its current reason and next step.
/// It refuses before writing anything when an object is missing or does not
/// match its hash, a name is not a plain file name, or a file it would write exists already. It signs and records nothing.
/// </summary>
internal sealed class OperatorFetchCommand : Command
{
    /// <summary>The name of the guide written beside the request's files.</summary>
    internal const string GuideName = "guide.md";

    public OperatorFetchCommand(CommandContext context)
        : base("fetch", "Write a request's pinned files and guide (guide.md), or a held operation's guide, into a folder. Refuses, writing nothing, when an object is missing, a name is not a plain file name or a file exists already. Records nothing.")
    {
        var id = new Argument<string>("request") { Description = "The current operator request or exact held operation ID." };
        var to = new Option<string>("--to") { Required = true, Description = "The folder to write into; created when missing. Existing files are never replaced." };
        Arguments.Add(id);
        Options.Add(to);
        SetAction(parse => context.WithApi(parse.GetValue(context.EstateOption)!, api =>
        {
            bool json = parse.GetValue(context.JsonOption);
            string requestedId = parse.GetValue(id)!;
            RecordResponse? response = api.Record(requestedId);
            if (response is null || response.Type == "operation")
            {
                JsonElement hold = ExposureItem(api.Status().Json, requestedId, response?.Hash);
                if (hold.ValueKind == JsonValueKind.Object && hold.TryGetProperty("operation", out JsonElement operationPin)
                    && Text(operationPin, "hash") is { } hash)
                    return WriteHeldGuide(requestedId, hash, hold);
                if (response is not null)
                    return Refuse("The exact operation has no current held guide. Nothing was written.");
            }
            if (response is null || response.Type != "operator-request")
                return Refuse("No operator request or held operation has that ID. Nothing was written.");
            var findings = new FindingList();
            // The envelope as the record's file holds it, in canonical form; its signatures and hash are the runtime's to have checked.
            if (RecordParser.Parse(Records.Canonical.CanonicalJson.SerializePrettyUtf8(response.Envelope), response.Path, findings) is not RecordEnvelope request
                || findings.HasErrors || request.ComputedHash != response.Hash)
                return Refuse("The request record could not be read; nothing was written.");

            JsonElement queue = api.OperatorRequests().Json;
            if (request.Subject is { Type: "operation", Hash: { } operationHash } operation)
            {
                JsonElement hold = QueueItem(queue, "pendingEffects", operation.Id, operationHash);
                if (Text(hold, "availability") == "request-audience-unavailable")
                    return Refuse(string.Join('\n', new[] { Text(hold, "reason"), Text(hold, "nextStep") }.OfType<string>()));
                if (hold.ValueKind == JsonValueKind.Object)
                    return WriteHeldGuide(operation.Id, operationHash, hold);
            }
            if (!response.Current)
                return Refuse($"Request revision {response.Id} is superseded. Fetch its current revision, which vericairn operator list shows. Nothing was written.");

            var files = new List<(string Name, string Hash, byte[] Bytes)>();
            var problems = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { GuideName };
            foreach (JsonElement item in request.Body.GetProperty("content").EnumerateArray().Where(i => Text(i, "kind") == "file"))
            {
                string name = Text(item, "name") ?? string.Empty, hash = Text(item, "hash") ?? string.Empty;
                if (!PlainName(name)) { problems.Add($"{name} is not a plain file name"); continue; }
                if (!names.Add(name)) { problems.Add($"{name} is named twice, or as the guide"); continue; }
                byte[]? bytes;
                try { bytes = api.ObjectGet(hash); }
                catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException) { bytes = null; problems.Add($"{name} ({hash}) could not be read: {exception.Message}"); continue; }
                if (bytes is null) problems.Add($"the estate's objects do not hold {name} ({hash})");
                else if (ContentHash.Sha256(bytes) != hash) problems.Add($"the object for {name} does not match {hash}");
                else files.Add((name, hash, bytes));
            }

            string folder = Path.GetFullPath(parse.GetValue(to)!);
            foreach (string name in names.Where(n => File.Exists(Path.Combine(folder, n)) || Directory.Exists(Path.Combine(folder, n))))
                problems.Add($"{name} exists already in the folder, and is never replaced");
            if (problems.Count > 0)
                return Refuse("Nothing was written: " + string.Join("; ", problems) + ".");

            // Use the exact request's current queue projection, including holds beyond the first delivery.
            JsonElement todo = QueueItem(queue, "optional", request.Id, request.ComputedHash);
            bool optional = todo.ValueKind == JsonValueKind.Object;
            JsonElement current = optional ? todo : QueueItem(queue, "delivered", request.Id, request.ComputedHash);
            if (current.ValueKind == JsonValueKind.Undefined) current = QueueItem(queue, "queued", request.Id, request.ComputedHash);
            if (current.ValueKind == JsonValueKind.Undefined) current = QueueItem(queue, "withdrawn", request.Id, request.ComputedHash);
            OperatorRequests.Disposition? disposition = current.ValueKind == JsonValueKind.Undefined
                ? new("This request has no current action in the operator queue. Check the estate status for its outcome.", null)
                : Text(current, "state") is "held" or "interrupted" or "superseded" or "effect-settled"
                    ? new(Text(current, "reason") ?? "The runtime holds this request.", Text(current, "nextStep"))
                    {
                        State = Text(current, "state")!,
                        NextStepKind = Text(current, "nextStepKind"),
                        Availability = Text(current, "availability"),
                        RecoveryCommand = Text(current, "recoveryCommand"),
                        CompleteReviewCommand = Text(current, "completeReviewCommand"),
                    }
                    : null;
            string guide = OperatorRequests.Guide(request, optional, disposition);
            Directory.CreateDirectory(folder);
            foreach ((string name, _, byte[] bytes) in files) Write(Path.Combine(folder, name), bytes);
            Write(Path.Combine(folder, GuideName), System.Text.Encoding.UTF8.GetBytes(guide));
            if (json)
            {
                context.Output.WriteLine(JsonSerializer.Serialize(new
                {
                    request = request.Id, hash = request.ComputedHash, guide = GuideName,
                    files = files.Select(f => new { name = f.Name, hash = f.Hash, bytes = f.Bytes.LongLength }).ToArray(),
                }, ProtocolJson.Options));
            }
            else
            {
                foreach ((string name, string hash, _) in files) context.Output.WriteLine($"Wrote {name} at {hash}");
                context.Output.WriteLine(disposition is null
                    ? $"Wrote {GuideName}: request {request.Id}'s guide and the commands that finish it."
                    : $"Wrote {GuideName} for request {request.Id}.");
            }

            return CommandContext.Clean;

            int WriteHeldGuide(string operationId, string hash, JsonElement hold)
            {
                if (Text(hold, "reason") is not { Length: > 0 } reason)
                    return Refuse("The exact operation has no current held guide. Nothing was written.");
                string destination = Path.GetFullPath(parse.GetValue(to)!);
                string guidePath = Path.Combine(destination, GuideName);
                if (File.Exists(guidePath) || Directory.Exists(guidePath))
                    return Refuse($"Nothing was written. {GuideName} already exists in the folder.");
                string guidance = (Text(hold, "nextStep") is { Length: > 0 } next ? $"\n{next}\n" : "")
                    + (Text(hold, "recoveryCommand") is { Length: > 0 } recover ? $"\nRecover: {recover}\n" : "")
                    + (Text(hold, "completeReviewCommand") is { Length: > 0 } review
                        ? $"\nRead the complete rendering on the runtime's desktop: {review}\n" : "");
                Directory.CreateDirectory(destination);
                Write(guidePath, System.Text.Encoding.UTF8.GetBytes($"# Held operation\n\nOperation {operationId} at {hash}.\n\n{reason}\n{guidance}"));
                if (json)
                    context.Output.WriteLine(JsonSerializer.Serialize(new { operation = operationId, hash, guide = GuideName, files = Array.Empty<string>() },
                        ProtocolJson.Options));
                else
                    context.Output.WriteLine($"Wrote {GuideName} for held operation {operationId}.");
                return CommandContext.Clean;
            }

            int Refuse(string message)
            {
                if (json) context.Output.WriteLine(JsonSerializer.Serialize(new { problem = new Problem("refused", message, []) }, ProtocolJson.Options));
                else context.Error.WriteLine(message);
                return CommandContext.HasErrors;
            }
        }, readOnly: true));
    }

    // A plain file name: no directory, no parent, no drive, nothing a file system would read as a path.
    private static bool PlainName(string name) => name.Length is > 0 and <= 255 && name is not ("." or "..") && name.Trim() == name && !name.EndsWith('.')
        && name.IndexOfAny([.. Path.GetInvalidFileNameChars(), '/', '\\', ':']) < 0 && Path.GetFileName(name) == name;

    private static void Write(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    private static JsonElement QueueItem(JsonElement queue, string bucket, string id, string hash) =>
        queue.ValueKind == JsonValueKind.Object && queue.TryGetProperty(bucket, out JsonElement items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().FirstOrDefault(item => item.ValueKind == JsonValueKind.Object
                && Text(item, "revision") == id && Text(item, "hash") == hash)
            : default;

    private static JsonElement ExposureItem(JsonElement status, string id, string? hash)
    {
        if (status.ValueKind != JsonValueKind.Object || !status.TryGetProperty("exposureStops", out JsonElement stops)
            || stops.ValueKind != JsonValueKind.Array)
            return default;

        IEnumerable<JsonElement> held = stops.EnumerateArray().Where(stop => stop.ValueKind == JsonValueKind.Object
            && stop.TryGetProperty("operation", out JsonElement operation) && Text(operation, "id") == id);
        if (hash is not null)
            return held.FirstOrDefault(stop => Text(stop.GetProperty("operation"), "hash") == hash);

        // A conflicted identifier can name more than one authentic operation. An ID alone cannot choose its guide.
        JsonElement[] possible = [.. held.Take(2)];
        return possible is [{ } exact] ? exact : default;
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
