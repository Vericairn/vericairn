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
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // A per-runtime observation clock lets byte-parity checks compare the same read instant.
    internal TimeProvider CommunicationClock { get; set; } = TimeProvider.System;

    /// <inheritdoc />
    public CommunicationProfile Communication(string? recipient = null, string? assignment = null, CommunicationValues? view = null)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            string? unavailable = recipient is not null && (model.CurrentPrincipal(recipient) is not { } person || EstateModel.BodyString(person, "kind") != "human")
                ? "The named communication recipient is not a known person."
                : assignment is not null && (recipient is null || !model.ById.TryGetValue(assignment, out RecordEnvelope? assigned) || assigned.Type != "assignment")
                ? "An assignment override needs a known recipient and an exact assignment record."
                : null;
            if (unavailable is not null)
            {
                return new CommunicationProfile(recipient, assignment, new Dictionary<string, CommunicationValue>(), [], [], Unavailable: unavailable);
            }

            List<RecordEnvelope> scoped = model.OfType("communication-setting")
                .Where(r => EstateModel.BodyString(r, "scope") == "estate" ||
                    (recipient is not null && EstateModel.BodyString(r, "recipient") == recipient &&
                     (EstateModel.BodyString(r, "scope") == "person" || (assignment is not null && EstateModel.BodyString(r, "assignment") == assignment))))
                .OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
            List<CommunicationLayer> layers = [];
            HashSet<string> reconciliations = model.OfType("reconciliation").Where(r => ReferencesCommunication(model, r))
                .Select(r => r.ExpectedPath).ToHashSet(StringComparer.Ordinal);
            List<Finding> invalid = model.Findings.Where(f => f.Severity == Severity.Error && f.Code is not ("communication.conflict" or "reconcile.successors") &&
                (f.Location.StartsWith("records/communication-", StringComparison.Ordinal) || reconciliations.Any(path => f.Location == path || f.Location.StartsWith(path + "#", StringComparison.Ordinal)))).ToList();
            if (invalid.Count > 0)
            {
                return new CommunicationProfile(recipient, assignment, new Dictionary<string, CommunicationValue>(), [], [],
                    Unavailable: "Communication sources are invalid; no preference can safely be applied.\n" + string.Join('\n', invalid));
            }

            try
            {
                layers = scoped.Select(r => ReadCommunicationLayer(model, r)).ToList();
                DateTimeOffset observed = CommunicationClock.GetUtcNow();
                // From 0.9.4 (GOAL-11): availability and quiet hours come from the person's one current own-scope revision.
                List<CommunicationLayer> own = layers.Where(l => l.Current && l.Scope == "person").ToList();
                CommunicationValues? declared = own.Count == 1 ? own[0].Values : null;
                return CommunicationResolution.Resolve(recipient, assignment, layers, view) with
                {
                    ObservedAt = RecordParser.FormatTimestamp(observed),
                    RevisionHash = ContentHash.Sha256(Encoding.UTF8.GetBytes(string.Join('\n', layers.Select(r => r.Hash)))),
                    Template = PresentationUse(model, Vericairn.Records.Templates.PresentationTemplates.Communication),
                    Availability = declared?.Availability,
                    QuietHours = declared?.QuietHours,
                    AvailabilityNow = declared?.Availability is null && declared?.QuietHours is null ? null : AvailabilityRules.StateAt(declared.Availability, declared.QuietHours, observed),
                };
            }
            catch (Exception exception) when (exception is ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                return new CommunicationProfile(recipient, assignment, new Dictionary<string, CommunicationValue>(), layers, [], Unavailable: exception.Message);
            }
        }
    }

    // Delivery reads the person's own setting. The ordinary communication read still reports invalid sources for inspection.
    internal CommunicationProfile RemoteCommunication(string recipient)
    {
        lock (gate)
        {
            try
            {
                EstateModel model = session.Load();
                if (model.CurrentPrincipal(recipient) is not { } person || EstateModel.BodyString(person, "kind") != "human")
                    return Unavailable();

                RecordEnvelope[] settings = model.OfType("communication-setting").ToArray();
                HashSet<string> invalidPaths = model.Findings.Where(f => f.Severity == Severity.Error &&
                        f.Code is not ("communication.conflict" or "reconcile.successors"))
                    .Select(f => f.Location.Split('#', 2)[0]).ToHashSet(StringComparer.Ordinal);
                RecordEnvelope[] invalidReconciliations = model.OfType("reconciliation")
                    .Where(r => invalidPaths.Contains(r.ExpectedPath)).ToArray();
                CommunicationLayer? estate = CurrentLayer(settings.Where(r => EstateModel.BodyString(r, "scope") == "estate"));
                CommunicationLayer? own = CurrentLayer(settings.Where(r => EstateModel.BodyString(r, "scope") == "person" &&
                    EstateModel.BodyString(r, "recipient") == recipient));
                CommunicationLayer[] layers = new[] { estate, own }.OfType<CommunicationLayer>().ToArray();
                return CommunicationResolution.Resolve(recipient, null, layers) with { QuietHours = own?.Values.QuietHours };

                CommunicationLayer? CurrentLayer(IEnumerable<RecordEnvelope> scoped)
                {
                    RecordEnvelope[] revisions = scoped.ToArray();
                    RecordEnvelope[] current = revisions.Where(model.IsCurrent).ToArray();
                    if (current.Length != 1 || invalidPaths.Contains(current[0].ExpectedPath))
                        return null;
                    if (invalidReconciliations.Length > 0)
                    {
                        HashSet<string> ids = revisions.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
                        if (invalidReconciliations.Any(r => ReferencesCommunication(model, r, ids)))
                            return null;
                    }

                    try
                    {
                        CommunicationLayer layer = ReadCommunicationLayer(model, current[0]);
                        CommunicationResolution.Validate(layer.Values);
                        return layer;
                    }
                    catch (Exception exception) when (exception is ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException)
                    {
                        return null;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Unavailable();
            }
        }

        CommunicationProfile Unavailable() => new(recipient, null, new Dictionary<string, CommunicationValue>(), [], [],
            Unavailable: "The runtime cannot read notification delivery settings.");
    }

    private static CommunicationLayer ReadCommunicationLayer(EstateModel model, RecordEnvelope r) =>
        new(EstateModel.BodyString(r, "scope")!, JsonSerializer.Deserialize<CommunicationValues>(r.Body.GetProperty("values"), ProtocolJson.Options)!,
            r.Id, r.ComputedHash, r.By, EstateModel.BodyString(r, "basis"), model.IsCurrent(r), r.Supersedes,
            EstateModel.BodyString(r, "authority"), EstateModel.BodyString(r, "authorityHash"), EstateModel.BodyString(r, "basisHash"));

    private static bool ReferencesCommunication(EstateModel model, RecordEnvelope record, HashSet<string>? scope = null)
    {
        bool Communication(string? id) => id is not null && (scope is null || scope.Contains(id)) && model.ById.TryGetValue(id, out RecordEnvelope? source) &&
            source.Type is "communication-setting" or "communication-delegation";
        return Communication(record.Subject?.Id) || Communication(EstateModel.BodyString(record, "kept")) ||
            (record.Body.TryGetProperty("withdrawn", out JsonElement withdrawn) && withdrawn.ValueKind == JsonValueKind.Array &&
             withdrawn.EnumerateArray().Any(id => id.ValueKind == JsonValueKind.String && Communication(id.GetString())));
    }

    /// <inheritdoc />
    public WriteOutcome CommunicationSet(CommunicationSetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            if (session.Manifest.RecordFormat < 2)
            {
                return Refuse("Communication settings require record format 2 and a COMMS-01-capable reader.");
            }

            if (!Ulid.IsValid(request.By) || request.Values is null)
            {
                return Refuse("A communication change needs its actual author and values.");
            }

            try
            {
                CommunicationResolution.Validate(request.Values);
            }
            catch (ArgumentException exception)
            {
                return Refuse(exception.Message);
            }

            List<RecordEnvelope> previous = model.Current("communication-setting").Where(r =>
                EstateModel.BodyString(r, "scope") == request.Scope && EstateModel.BodyString(r, "recipient") == request.Recipient &&
                EstateModel.BodyString(r, "assignment") == request.Assignment).ToList();
            if (CommunicationConflict(previous, request.Expected) is { } conflict)
            {
                return conflict;
            }

            var values = new JsonObject();
            foreach ((string field, string? value) in request.Values.Fields)
            {
                if (value is not null)
                {
                    values[field] = value;
                }
            }

            // From 0.9.4 (GOAL-11): a person's availability and quiet hours, on their own scope, from record format 3.
            if (request.Values.Availability is not null || request.Values.QuietHours is not null)
            {
                if (request.Scope != "person")
                {
                    return Refuse("Availability and quiet hours are a person's own, on their person scope; estate defaults and assignment overrides carry neither.");
                }

                if (session.Manifest.RecordFormat < 3)
                {
                    return Refuse("Availability and quiet hours belong to record format 3; this estate writes an earlier format until it is upgraded.");
                }
            }

            if (request.Values.Availability is CommunicationAvailability availability)
            {
                var declared = new JsonObject { ["state"] = availability.State };
                if (availability.Until is not null) declared["until"] = availability.Until;
                if (availability.From is not null) declared["from"] = availability.From;
                values["availability"] = declared;
            }

            if (request.Values.QuietHours is QuietHoursSetting quiet)
            {
                var windows = new JsonArray(quiet.Windows.Select(w => (JsonNode)new JsonObject
                {
                    ["days"] = new JsonArray(w.Days.Select(d => (JsonNode)d).ToArray()),
                    ["start"] = w.Start,
                    ["end"] = w.End,
                }).ToArray());
                var hours = new JsonObject { ["zone"] = quiet.Zone, ["windows"] = windows };
                if (quiet.Breakthrough is not null) hours["breakthrough"] = new JsonArray(quiet.Breakthrough.Select(c => (JsonNode)c).ToArray());
                values["quietHours"] = hours;
            }

            var body = new JsonObject { ["scope"] = request.Scope, ["values"] = values };
            if (request.Recipient is not null) { body["recipient"] = request.Recipient; }
            if (request.Assignment is not null) { body["assignment"] = request.Assignment; }
            if (request.Authority is not null)
            {
                if (!model.ById.TryGetValue(request.Authority, out RecordEnvelope? grant) || grant.Type != "communication-delegation" || !model.IsCurrent(grant) || EstateModel.BodyString(grant, "status") != "active")
                {
                    return Refuse("The explicit communication delegation is unavailable, superseded or revoked; ask the recipient for a current grant.");
                }

                body["authority"] = grant.Id;
                body["authorityHash"] = grant.ComputedHash;
            }

            if (request.Basis is not null)
            {
                if (!model.ById.TryGetValue(request.Basis, out RecordEnvelope? basis) || basis.Type != "decision")
                {
                    return Refuse("The adoption basis must name an existing decision.");
                }

                body["basis"] = basis.Id;
                body["basisHash"] = basis.ComputedHash;
            }

            return WriteLocked(new RecordDraft("communication-setting", request.By, Element(body), Supersedes: previous.SingleOrDefault()?.Id), model);
        }
    }

    /// <inheritdoc />
    public WriteOutcome CommunicationDelegate(CommunicationDelegateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            if (session.Manifest.RecordFormat < 2 || !Ulid.IsValid(request.By))
            {
                return Refuse("Communication delegation requires record format 2 and its recipient as the author.");
            }

            List<RecordEnvelope> previous = model.Current("communication-delegation").Where(r =>
                EstateModel.BodyString(r, "scope") == request.Scope && EstateModel.BodyString(r, "recipient") == request.Recipient &&
                EstateModel.BodyString(r, "assignment") == request.Assignment && EstateModel.BodyString(r, "grantee") == request.Grantee).ToList();
            if (CommunicationConflict(previous, request.Expected) is { } conflict)
            {
                return conflict;
            }

            var body = new JsonObject { ["scope"] = request.Scope, ["recipient"] = request.Recipient, ["grantee"] = request.Grantee, ["status"] = request.Status };
            if (request.Assignment is not null) { body["assignment"] = request.Assignment; }
            if (request.Expires is not null) { body["expires"] = request.Expires; }
            return WriteLocked(new RecordDraft("communication-delegation", request.By, Element(body), Supersedes: previous.SingleOrDefault()?.Id), model);
        }
    }

    private static WriteOutcome? CommunicationConflict(List<RecordEnvelope> previous, string? expected) =>
        previous.Count > 1 || (previous.Count == 0 ? expected is not null : previous[0].ComputedHash != expected)
            ? WriteOutcome.Fail(new Problem("conflict", "The communication scope changed or has divergent revisions. Read its current revisions, resolve any conflict, and submit with the expected prior hash.", []))
            : null;

    private static string? CommunicationWriteRefusal(RecordDraft draft, EstateModel model)
    {
        if (draft.Type != "communication-setting" || draft.Body.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Field(string name) => draft.Body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        string? authority = Field("authority");
        if (authority is null && (Field("scope") == "estate" || Field("recipient") == draft.By))
        {
            return null;
        }

        // Historical validation preserves earlier authorized records. A new write, even through records/new with a claimed
        // earlier timestamp, needs consent that is in force now; backdating cannot revive revoked or expired authority.
        return authority is not null && model.ById.TryGetValue(authority, out RecordEnvelope? grant) && grant.Type == "communication-delegation" &&
            model.IsCurrent(grant) && EstateModel.BodyString(grant, "status") == "active" && !EstateModel.Expired(grant, DateTimeOffset.UtcNow)
            ? null : "A new communication write requires an explicit delegation that is current, active and unexpired now; a historical timestamp cannot revive consent.";
    }
}
