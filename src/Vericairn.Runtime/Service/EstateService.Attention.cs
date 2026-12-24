// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private const string AttentionMetaPrefix = "attention:";

    /// <inheritdoc />
    public AttentionResponse AttentionGet(string? principal = null)
    {
        lock (gate)
        {
            using ViewRead view = BeginView();
            EstateModel model = session.Load();
            principal ??= RequestPrincipal(model) ?? (model.CurrentEstate is { } charter ? EstateModel.BodyString(charter, "operator") : null);
            if (AttentionPrincipalRefusal(model, principal) is { } problem) throw new UnauthorizedAccessException(problem.Message);
            if (journal is null) return view.Complete(AttentionLocked(model, principal!, forView: true));
            var pass = new EventPass { AttentionChecks = () => SharedViewRepositoryChecks(model, trusted: true) };
            pass.Attention.Add(principal!);
            string? cursor = EventsCursorLocked(model, principal, pass);
            string identity = model.Chain(model.ById[principal!])[0];
            AttentionResponse attention = pass.AttentionResults.GetValueOrDefault(identity) ??
                AttentionLocked(model, principal!, forView: false, freshRepositoryChecks: pass.AttentionChecks);
            if (cursor is not null && requestDevice.Value is { Closed: false } device && PairedReminderProfile(device.Profile))
                ObserveReminderAttentionRead(attention);
            return view.Complete(attention with
            {
                EventsCursor = cursor,
                RetainedMissedReminderKeys = cursor is null ? null : RetainedMissedReminderKeys(identity),
            });
        }
    }

    /// <inheritdoc />
    public AttentionAcknowledgeResponse AttentionAcknowledge(AttentionAcknowledgeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            if (session.IsReadOnly) return new(null, new Problem("denied", "This session is read-only; acknowledgment was not stored.", []));
            EstateModel model = session.Load();
            if (AttentionPrincipalRefusal(model, request.By) is { } problem) return new(null, problem);
            if (request.SubjectType == "reminder" && journal is not null && EventsCursorLocked(model, request.By, new EventPass()) is null)
                return new(null, new Problem("unavailable", "The current reminder could not be inspected. Refresh attention before acknowledging it.", []));
            Dictionary<string, AttentionAcknowledgment> observed = ReadAcknowledgments(request.By);
            var expired = new List<string>();
            AttentionNotice? item = AttentionLocked(model, request.By, forView: false, observed: observed, deferredExpiry: expired).Items.FirstOrDefault(i =>
                i.Kind == request.Kind && i.SubjectType == request.SubjectType && i.SubjectId == request.SubjectId);
            if (item is null || item.Revision != request.Expected)
                return new(null, new Problem("conflict", "This notice changed or is no longer present. Refresh attention before acknowledging it.", []));

            // No authoring path or signing key is involved. A repeated tap returns the first acknowledgment.
            string? at = session.Live.UpdateMetaIfChanged<string?>(AttentionMetaPrefix + request.By, json =>
            {
                Dictionary<string, AttentionAcknowledgment> latest = ReadAcknowledgmentMap(json);
                if (latest.GetValueOrDefault(item.Key) is { } saved)
                {
                    if (saved.Revision == item.Revision && saved.At is not null)
                    {
                        string? updated = RemoveExpiredAcknowledgments(latest, observed, expired) ? JsonSerializer.Serialize(latest, ProtocolJson.Options) : null;
                        return (updated, saved.At);
                    }
                    // Another runtime accepted a different revision while this one was checking the notice.
                    if (saved.Revision != item.Revision && saved != observed.GetValueOrDefault(item.Key)) return (null, null);
                }
                RemoveExpiredAcknowledgments(latest, observed, expired);
                string savedAt = RecordParser.FormatTimestamp(WorkerOptions.Clock.GetUtcNow());
                latest[item.Key] = new(item.Revision, savedAt, Guid.NewGuid().ToString("N"));
                return (JsonSerializer.Serialize(latest, ProtocolJson.Options), savedAt);
            });
            if (at is null)
                return new(null, new Problem("conflict", "This notice changed or is no longer present. Refresh attention before acknowledging it.", []));
            MarkEventsDirty();
            return new(item with { AcknowledgedAt = at });
        }
    }

    private bool PresentsStatusAttention => ScopeOf(CurrentCommand.Value) is { PresentsStatusAttention: true };

    private string? RequestPrincipal(EstateModel model) => requestDevice.Value is { Closed: false } request ? Standing(model, request.Device)?.Principal : null;

    private Problem? AttentionPrincipalRefusal(EstateModel model, string? principal)
    {
        if (RequestDeviceRefusal(model) is { } denied) return denied;
        if (principal is null || model.CurrentPrincipal(principal) is null)
            return new("denied", "Attention requires a known principal.", []);
        return RequestPrincipal(model) is string requester && requester != principal
            ? new("denied", "A device can acknowledge and read attention only for its own principal.", []) : null;
    }

    internal Func<(string Subject, string SubjectId, string State, string Why, string Next)?>? McpPublicAttention { get; set; }
    internal string? McpGatewayAttention { get; set; }

    // The stage a client operation stopped at its request limit names while attention is derived (FIX-152).
    private const string AttentionStage = "deriving the required attention";

    private AttentionResponse AttentionLocked(EstateModel model, string principal, bool forView, Func<FindingList>? freshRepositoryChecks = null,
        Dictionary<string, AttentionAcknowledgment>? observed = null, List<string>? deferredExpiry = null)
    {
        using IDisposable stage = ClientOperationActivity.Stage(AttentionStage);
        string at = RecordParser.FormatTimestamp(WorkerOptions.Clock.GetUtcNow());
        Dictionary<string, AttentionAcknowledgment> kept = observed ?? ReadAcknowledgments(principal);
        // Embedded status shares the advisory walk for display. A persisted cache replay that could clear an acknowledgment
        // needs confirmation from the bytes that walk read. Standalone attention can ask for trusted findings up front.
        bool statusPresentation = PresentsStatusAttention && requestDevice.Value is not { Closed: false };
        bool advisory = forView && (session.IsReadOnly || kept.Count == 0 || statusPresentation);
        FindingList checks = forView
            ? SharedViewRepositoryChecks(model, trusted: !advisory)
            : freshRepositoryChecks?.Invoke() ?? RepositoryChecks(model);
        StatusAttentionBasis? statusBasis = advisory && statusPresentation ? DerivationOf(model)?.StatusAttention : null;
        ProgressResponse progress = forView ? SharedProgress(model, checks) : ProgressCore(model, checks);
        var notices = new List<AttentionNotice>();
        using JsonDocument status = JsonDocument.Parse(EstateStatus.RenderJson(model, checks));
        JsonElement document = status.RootElement;

        AttentionNotice Notice(string kind, string subject, string why, string state, string next, string type, string id, string? hash, string? sourceAt, AttentionReference? target, string? basis, AskAttentionPreview? ask)
        {
            if (model.ById.TryGetValue(id, out RecordEnvelope? record)) { hash ??= record.ComputedHash; sourceAt ??= record.At; }
            string revision = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, subject, why = basis ?? why, state, next, type, id, hash }, ProtocolJson.Options)));
            return new(kind, subject, why, state, sourceAt ?? at, next, type, id, revision) { Target = target, Ask = ask };
        }

        void Add(string kind, string subject, string why, string state, string next, string type, string id, string? hash = null, string? sourceAt = null, AttentionReference? target = null, string? basis = null, AskAttentionPreview? ask = null) =>
            notices.Add(Notice(kind, subject, why, state, next, type, id, hash, sourceAt, target, basis, ask));

        IEnumerable<AttentionNotice> FindingNotices(FindingList repository) => model.Findings.Concat(repository)
            .Where(finding => finding.Severity is Severity.Error or Severity.Warning)
            .OrderBy(finding => finding.Location, StringComparer.Ordinal).ThenBy(finding => finding.Code, StringComparer.Ordinal)
            .ThenBy(finding => finding.Message, StringComparer.Ordinal)
            .Select(finding => Notice(finding.Severity == Severity.Error ? "failed check" : "information",
                finding.Location, finding.Message, finding.Code, "Inspect the estate check in Workbench or run vericairn check.",
                "finding", finding.Location + ":" + finding.Code, null, null, null, null, null));

        // Acceptance notices are directed to the operator. Shared checks remain visible to every estate reader.
        if (model.HasRole(principal, Roles.Operator))
        {
            foreach (JsonElement order in AttentionRows(document, "workOrders").Where(o => AttentionString(o, "status") is "submitted" or "accepted (earlier revision)"))
                Add("decision needed", AttentionString(order, "key") + " " + AttentionString(order, "title"),
                    "The current work revision awaits acceptance under recorded authority.", AttentionString(order, "status"),
                    "Review the exact work revision from Workbench or the command line.", "work-order", AttentionString(order, "id"));
            foreach (JsonElement assignment in AttentionRows(document, "assignments").Where(a => AttentionString(a, "state") == "awaiting review"
                && !AttentionRows(document, "workOrders").Any(o => AttentionString(o, "key") == AttentionString(a, "key") && AttentionString(o, "status") == "accepted")))
                Add("decision needed", AttentionString(assignment, "key") + ": result " + AttentionString(assignment, "latestResult"),
                    "The contributor submitted a result (" + AttentionString(assignment, "outcome") + "); it is a claim to inspect.", "awaiting review",
                    "Review the exact result from Workbench or the command line.", "result", AttentionString(assignment, "latestResult"));
            foreach (JsonElement release in AttentionRows(document, "releases").Where(r => AttentionString(r, "status") == "candidate"))
                Add("decision needed", "release " + AttentionString(release, "version"), "A release candidate awaits acceptance of its exact hash.", "candidate",
                    "Inspect the release in Workbench or the command line.", "release", AttentionString(release, "id"));
        }
        // A work order proposed for a goal whose plan says sponsor-approves waits for who decides for the goal: its sponsor when a
        // person, an operator when an agent or a service sponsors it (FIX-117).
        foreach (JsonElement proposal in AttentionRows(document, "proposals").Where(p => p.TryGetProperty("sponsor", out JsonElement s) && s.ValueKind == JsonValueKind.String
            ? s.GetString() == principal : model.HasRole(principal, Roles.Operator)))
            Add("decision needed", AttentionString(proposal, "key") + " " + AttentionString(proposal, "title"),
                $"Proposed for goal {AttentionString(proposal, "goal")} ({AttentionString(proposal, "goalTitle")}) by {AttentionString(proposal, "by")}; its plan says the sponsor approves, so it joins the goal only once you approve it.",
                "waiting for the sponsor",
                $"Read it with vericairn work brief {AttentionString(proposal, "key")}; approve it by recording its status planned: echo '{{\"status\":\"planned\",\"note\":\"Approved for the goal.\"}}' | vericairn records new work-status --by {principal} --subject work-order:{AttentionString(proposal, "id")}:{AttentionString(proposal, "hash")} --body -",
                "work-order", AttentionString(proposal, "id"));
        notices.AddRange(FindingNotices(checks));
        foreach (JsonElement finding in AttentionRows(document, "reconcile"))
            Add("incident", AttentionString(finding, "location"), AttentionString(finding, "message"), AttentionString(finding, "code"),
                "Inspect reconciliation in Workbench or the command line.", "reconciliation", AttentionString(finding, "location") + ":" + AttentionString(finding, "code"));
        foreach (JsonElement goal in AttentionRows(document, "flowPathRefusals"))
            Add("failed check", AttentionString(goal, "title"), string.Join(" ", AttentionRows(goal, "refusals").Select(refusal => AttentionString(refusal, "message"))),
                FlowPermissions.Code, "Review the run's permitted paths in Workbench or with vericairn goal show.", "goal", AttentionString(goal, "goal"));
        RunsResponse? observedRuns = null;
        RunsResponse ReadRuns() => observedRuns ??= Runs(model);
        foreach (CommunicationAttention item in RequiredAttention(model, () => progress, recipient: principal, runs: ReadRuns))
        {
            // Elapsed quiet time advances on every read; only a changed claim, request or worker observation renews this notice.
            RequestedProgress? reporting = item.Kind == "progress-overdue" ? AttentionRows(progress.Json, "requestedProgress")
                .Select(p => p.Deserialize<RequestedProgress>(ProtocolJson.Options)).FirstOrDefault(p => p is not null && (p.Attempt ?? p.Run ?? p.Assignment) == item.Record) : null;
            string? basis = reporting is null ? null : JsonSerializer.Serialize(new
            {
                reporting.Claim, reporting.Request, reporting.Source, reporting.Freshness, reporting.Closed, reporting.WorkerObserved, reporting.Liveness,
            }, ProtocolJson.Options);
            if (item is { Kind: "incident" or "information", RecordType: "operation", Record: { } operation } && AgentRuns.Find(model, operation) is { } run &&
                ReadRuns().Runs.FirstOrDefault(r => r.Run == run.Id) is { } observation)
                basis = JsonSerializer.Serialize(new { item.Text, observation.Signals, observation.Scope, observation.Stop }, ProtocolJson.Options);
            AskAttentionPreview? ask = null;
            if (item is { Kind: "required-decision", RecordType: "ask", Record: { } askId } &&
                model.ById.TryGetValue(askId, out RecordEnvelope? delivered) &&
                EstateModel.BodyString(delivered, "question") is string question &&
                EstateModel.BodyString(delivered, "recommendation") is string recommendation)
                ask = new(question, recommendation)
                {
                    Queued = item.QueuedAsks,
                    Subject = delivered.Subject is { } subject ? SubjectKey(model, subject) : null,
                    SubjectEvidence = global::Vericairn.Records.Estate.Asks.PinnedSubjectEvidence(model, delivered),
                };
            bool effectHold = item.State is "held" or "interrupted" or "request-pending";
            string next = item.Command ?? item.Guidance ?? (effectHold ? "" : "vericairn status");
            notices.Add(Notice(item.Kind, item.Record ?? "Required attention", item.Text, item.State ?? "unknown", next,
                item.RecordType ?? "attention", item.Record ?? item.Command ?? item.Kind, item.Hash, item.AsOf, item.Target, basis, ask) with
            {
                NextActionKind = !effectHold || next.Length == 0 ? null : item.Command is not null ? "command" : "guidance",
                Availability = item.Availability,
            });
        }

        // Machine-local observations only: reading GitHub never happens under the gate, so attention never waits on the network.
        foreach (var security in SecurityNotices(model, principal))
            Add(security.Kind, security.Subject, security.Why, security.State, security.Next, security.Type, security.Id, security.Hash, security.At, security.Target, security.Basis);
        // From 0.9.4 (ID-16): a refusal that ended a presence session here, kept in this runtime's memory (presence.outside-list).
        foreach (var refusal in PresenceAttention(principal))
            Add(refusal.Kind, refusal.Subject, refusal.Why, refusal.State, refusal.Next, refusal.Type, refusal.Id, refusal.Hash, refusal.At, refusal.Target, refusal.Basis);
        // From 0.9.4 (ID-11): a lapsed agent session holding work, a local observation kept in this runtime's live store.
        foreach (var lapse in LeaseAttention(model, principal))
            Add(lapse.Kind, lapse.Subject, lapse.Why, lapse.State, lapse.Next, lapse.Type, lapse.Id, lapse.Hash, lapse.At, lapse.Target, lapse.Basis);
        // From 0.9.4 (OPS-20): an automated observer declared on this machine that is silent, failed or not observing.
        foreach (var observer in ObserverNotices(model, principal))
            Add(observer.Kind, observer.Subject, observer.Why, observer.State, observer.Next, observer.Type, observer.Id, observer.Hash, observer.At, observer.Target, observer.Basis);
        foreach (McpTokenAttention client in McpTokenNotices().Where(n => n.By == principal || model.HasRole(principal, Roles.Operator)))
            Add(client.Reused ? "incident" : "information", "MCP token device " + client.Device,
                client.Reused ? "A refresh token was reused. The token family was ended." : "An administrator approved a new MCP token device.",
                client.Reused ? "refresh reuse" : "approved",
                "Inspect token devices with vericairn mcp clients.", "device", client.Device, sourceAt: client.At);
        if (model.HasRole(principal, Roles.Operator) && McpPublicAttention?.Invoke() is { } publicMcp)
            Add("incident", publicMcp.Subject, publicMcp.Why, publicMcp.State, publicMcp.Next, "runtime", publicMcp.SubjectId);
        if (model.HasRole(principal, Roles.Operator) && McpGatewayAttention is { } gateway)
            Add("incident", "Public MCP gateway", gateway, "unavailable",
                "Configure the assigned gateway endpoint without a public bind address, then restart the runtime.", "runtime", "public-mcp-gateway");
        notices.AddRange(PolicyNotices(progress, principal));
        notices.AddRange(ReminderAttention(model, principal));
        var current = notices.GroupBy(n => n.Key, StringComparer.Ordinal).Select(MergeAttentionNotices).ToDictionary(n => n.Key, StringComparer.Ordinal);
        Dictionary<string, AttentionAcknowledgment> expiryBasis = statusBasis is null ? kept
            : ReadAcknowledgmentMap(statusBasis.Acknowledgments.GetValueOrDefault(AttentionMetaPrefix + principal));
        if ((!advisory || statusBasis is not null) && !session.IsReadOnly && expiryBasis.Count != 0)
        {
            List<string> expired = deferredExpiry ?? [];
            FindExpiredAcknowledgments(current, expiryBasis, expired);
            if (expired.Count != 0 && statusBasis?.Replays is { Count: > 0 } replays)
            {
                var selected = replays.Where(record => expired.Any(key => FindingKeyUsesRecord(key, record.Key))).ToArray();
                if (selected.Length != 0)
                {
                    FindingList confirmed = session.ConfirmReplayedRecordContents(checks, selected, activeView!.Stage);
                    var candidates = expired.ToHashSet(StringComparer.Ordinal);
                    var verified = FindingNotices(confirmed).Where(item => candidates.Contains(item.Key))
                        .GroupBy(item => item.Key, StringComparer.Ordinal).Select(MergeAttentionNotices).ToDictionary(item => item.Key, StringComparer.Ordinal);
                    expired.RemoveAll(key => verified.TryGetValue(key, out AttentionNotice? item) && item.Revision == expiryBasis[key]?.Revision);
                }
            }
            if (deferredExpiry is null && expired.Count != 0) ExpireAcknowledgments(principal, expiryBasis, expired);
        }
        kept = ReadAcknowledgments(principal);
        return new(principal, at, current.Values.Select(i => kept.GetValueOrDefault(i.Key) is { } ack && ack.Revision == i.Revision
                ? i with { AcknowledgedAt = ack.At } : i)
            .OrderBy(i => AttentionPriority(i.Kind)).ThenBy(i => i.AsOf, StringComparer.Ordinal).ThenBy(i => i.Key, StringComparer.Ordinal).ToList());
    }

    // Several findings can concern the same kind and subject. Keep every reason in that notice.
    private static AttentionNotice MergeAttentionNotices(IGrouping<string, AttentionNotice> group)
    {
        AttentionNotice first = group.First();
        string[] revisions = group.Select(n => n.Revision).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return revisions.Length == 1 ? first : first with
        {
            Why = string.Join("\n", group.Select(n => n.Why).Distinct(StringComparer.Ordinal)),
            Revision = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(revisions, ProtocolJson.Options))),
        };
    }

    private static bool FindingKeyUsesRecord(string key, string path)
    {
        const string error = "failed check:finding:";
        const string warning = "information:finding:";
        ReadOnlySpan<char> subject = key.StartsWith(error, StringComparison.Ordinal) ? key.AsSpan(error.Length)
            : key.StartsWith(warning, StringComparison.Ordinal) ? key.AsSpan(warning.Length) : [];
        int separator = subject.LastIndexOf(':');
        if (separator < path.Length || !subject.StartsWith(path, StringComparison.Ordinal)
            || !RecordParseCache.IsContentFindingCode(subject[(separator + 1)..])) return false;
        ReadOnlySpan<char> suffix = subject[path.Length..separator];
        return suffix.IsEmpty || suffix[0] == '#' || EstateChecks.IsLineSuffix(suffix);
    }

    private static void FindExpiredAcknowledgments(Dictionary<string, AttentionNotice> current,
        Dictionary<string, AttentionAcknowledgment> observed, List<string> expired)
    {
        foreach ((string key, AttentionAcknowledgment acknowledgment) in observed)
        {
            bool found = current.TryGetValue(key, out AttentionNotice? item);
            // A reminder's key pins its exact occurrence and kind. Keep its acknowledgment even while a source or daemon is unavailable.
            if (!found && (key.StartsWith("information:reminder:", StringComparison.Ordinal) || key.StartsWith("blocker:reminder:", StringComparison.Ordinal))) continue;
            if (!found || item!.Revision != acknowledgment?.Revision) expired.Add(key);
        }
    }

    private void ExpireAcknowledgments(string principal, Dictionary<string, AttentionAcknowledgment> observed, List<string> expired) =>
        session.Live.UpdateMetaIfChanged(AttentionMetaPrefix + principal, json =>
        {
            Dictionary<string, AttentionAcknowledgment> latest = ReadAcknowledgmentMap(json);
            bool removed = RemoveExpiredAcknowledgments(latest, observed, expired);
            return (removed ? JsonSerializer.Serialize(latest, ProtocolJson.Options) : null, removed);
        });

    private static bool RemoveExpiredAcknowledgments(Dictionary<string, AttentionAcknowledgment> latest,
        Dictionary<string, AttentionAcknowledgment> observed, List<string> expired)
    {
        // Expire only the acknowledgments this pass found obsolete, preserving updates made during derivation.
        bool removed = false;
        foreach (string key in expired)
            if (latest.TryGetValue(key, out AttentionAcknowledgment? acknowledgment) && acknowledgment == observed[key])
                removed |= latest.Remove(key);
        return removed;
    }

    private Dictionary<string, AttentionAcknowledgment> ReadAcknowledgments(string principal) =>
        ReadAcknowledgmentMap(session.Live.Meta(AttentionMetaPrefix + principal));

    private static Dictionary<string, AttentionAcknowledgment> ReadAcknowledgmentMap(string? json)
    {
        try { return json is not null ? JsonSerializer.Deserialize<Dictionary<string, AttentionAcknowledgment>>(json, ProtocolJson.Options) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private static int AttentionPriority(string kind) => kind switch
    {
        "uncertain-effect" or "uncertain effect" or "incident" => 0,
        "failed-check" or "failed check" or "unknown-check" or "exhausted-budget" => 1,
        "blocker" or "blocked" or "progress-overdue" => 2,
        "decision needed" or "required-decision" or "operator-request" => 3,
        _ => 4,
    };

    private static JsonElement.ArrayEnumerator AttentionRows(JsonElement json, string name) => json.TryGetProperty(name, out JsonElement items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : default;
    private static string AttentionString(JsonElement json, string name) => json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "unknown";
    // The instance distinguishes an acknowledgment saved again in the same second after expiry.
    private sealed record AttentionAcknowledgment(string Revision, string At, string? Instance = null);
}
