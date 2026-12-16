// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

/// <summary>The derived inputs to the admission gate and their portable representation at intent.</summary>
internal sealed class RunExposure
{
    private sealed record Fact(string Kind, string FactName, string Source, string State, bool Unprobed);

    private readonly HashSet<Fact> facts = [];
    private readonly HashSet<RecordReference> handoffs = [];
    private static readonly string[] Required = ["holds", "reads", "sends"];
    private const string Remedies = "Use a launcher with qualified confinement, remove sending tools and write credentials, or use a workspace whose history is covered by a repository range review or baseline. Remove outside-text inputs where the run does not need them.";

    private string? instructionInventoryProblem;
    private bool instructionsUnreviewed;

    public IReadOnlyDictionary<string, string> InstructionFiles { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public string? InstructionReviewUnavailable { get; set; }

    internal const string InstructionReviewReconciliationRemedy = "Preview with vericairn run reconcile --settled --check and wait until the recorded processes are gone. "
        + "On the runtime's Mac with the Secure Enclave helper, use vericairn run reconcile --settled with an admitted device that verifies presence, "
        + "created there without pairing using devices create after the runs started and unlisted by every open unconfined run. "
        + "For the SDK, authenticate as a paired request device for the same person and use DeviceSignedRecords.ReconcileRunsWithPresenceAsync "
        + "to sign with that same locally enrolled presence device. "
        + "The SDK also accepts a verified Android presence signature for either form of reconciliation when no open unconfined run lists the device. "
        + "Reconciliation in the Remote app is planned under REMOTE-13. "
        + "On Linux and Windows, devices create cannot create a presence device. "
        + "After reconciliation, record a new review of the named bytes.";

    internal string? InstructionReviewOriginProblem { get; set; }

    public bool HasInstructionRefusal => instructionInventoryProblem is not null || instructionsUnreviewed;

    public bool ProbeCanResolveRestriction { get; set; }

    public Problem? Restriction { get; set; }

    public bool Sends => facts.Any(fact => fact.Kind == "sends" && fact.State != "absent");

    public bool Reads => facts.Any(fact => fact.Kind == "reads" && fact.State != "absent");

    public Problem? Refusal => Refuse(includeFacts: true);

    internal Problem? PreviewRefusal => Refuse(includeFacts: false);

    private Problem? Refuse(bool includeFacts)
    {
        if (!HasInstructionRefusal && Restriction is { } restriction)
            return includeFacts ? restriction with
            {
                Message = restriction.Message + " " + DescribeFacts() + " " + Remedies,
                Findings = [.. restriction.Findings, .. Findings(restriction.Code)],
            } : restriction;
        bool combined = Required.All(kind => facts.Any(fact => fact.Kind == kind && fact.State != "absent"));
        if (!combined && !HasInstructionRefusal) return null;
        bool unknown = !instructionsUnreviewed && (instructionInventoryProblem is not null || Required.Any(kind => !facts.Any(fact => fact.Kind == kind && fact.State == "present")));
        string code = unknown ? "operation.exposure-unknown" : "operation.exposure";
        string reason = combined ? "Run admission refuses a run that holds private material, reads outside text and can send outward. " : "";
        if (instructionInventoryProblem is not null)
            reason += "Run admission needs a complete repository instruction inventory. " + instructionInventoryProblem + " ";
        if (instructionsUnreviewed)
        {
            reason += InstructionReviewUnavailable ?? "Run admission requires a person's passing review of every repository instruction file at its exact hash. Inspect the repository and review the named bytes before starting the run.";
            reason += " " + (InstructionReviewOriginProblem ?? "Record the review with the person's admitted presence-required device from a session with no outside-derived exposure.") + " ";
        }
        string message = reason + (includeFacts ? DescribeFacts() : "") + (combined ? " " + Remedies : "");
        return new Problem(code, includeFacts ? message : message.Trim(), includeFacts ? Findings(code) : []);
    }

    private string DescribeFacts() => string.Join(" ", Ordered.Select(fact => $"{fact.Kind} {fact.FactName} is {fact.State} from {fact.Source}."));

    internal (JsonObject Document, Problem? Stop) OutwardEffect(bool rangeReview = false)
    {
        bool stop = rangeReview || Required.All(kind => facts.Any(fact => fact.Kind == kind && fact.State != "absent"));
        var document = new JsonObject
        {
            ["facts"] = JsonSerializer.SerializeToNode(Ordered.Select(FactValue), ProtocolJson.Options),
            ["verdict"] = stop ? "stop" : "pass",
        };
        if (!stop) return (document, null);
        string code = rangeReview ? "operation.range-review" : Required.All(kind => facts.Any(fact => fact.Kind == kind && fact.State == "present"))
            ? "operation.exposure" : "operation.exposure-unknown";
        document["code"] = code;
        string message = rangeReview ? "The incoming commits need a range review before merging. "
            : "The outward effect holds private material and reads outside text. ";
        return (document, new Problem(code, message
            + "It waits for a person to review the exact operation. " + DescribeFacts(), Findings(code)));
    }

    public IReadOnlyList<FindingDto> Findings(string code) => Ordered.Select(fact => new FindingDto("info", code, fact.Source,
        $"{fact.Kind} {fact.FactName}: {fact.State}{(fact.Unprobed ? " (unprobed)" : "")}.")).ToArray();

    private Fact[] Ordered => facts.OrderBy(fact => fact.Kind, StringComparer.Ordinal).ThenBy(fact => fact.FactName, StringComparer.Ordinal)
        .ThenBy(fact => fact.Source, StringComparer.Ordinal).ThenBy(fact => fact.State, StringComparer.Ordinal).ToArray();

    internal IReadOnlyList<EffectReviewObservation> EffectObservations() =>
        [.. Ordered.Where(fact => fact.Kind is "holds" or "reads").Select(fact => new EffectReviewObservation(
            fact.Kind == "holds" ? EffectReviewExposureKind.Holds : EffectReviewExposureKind.Reads,
            fact.FactName, fact.Source, fact.State switch
            {
                "absent" => EffectReviewExposureState.Absent,
                "present" => EffectReviewExposureState.Present,
                _ => EffectReviewExposureState.Unknown,
            }))];

    internal MachineDeviceInventory? Custody { get; set; }

    public string? WorkspaceBase { get; set; }

    internal string? CheckoutProblem { get; set; }

    internal Problem? WorkspaceContractProblem { get; set; }

    public IReadOnlyList<string> ListedDevices { get; set; } = [];

    public IReadOnlyList<string> MachineDevices { get; set; } = [];

    internal void CaptureCustody(MachineDeviceInventory inventory, bool hasConfinement, bool confinedCustody)
    {
        Custody = inventory;
        MachineDevices = Reads || hasConfinement ? inventory.Held : [];
        ListedDevices = Reads && !confinedCustody ? MachineDevices : [];
    }

    internal string[] PriorReconciliations { get; set; } = [];

    public string? RunDevice { get; set; }

    public IReadOnlyList<string> Labels { get; set; } = [];

    public JsonObject Document
    {
        get
        {
            var document = new JsonObject
            {
                ["facts"] = JsonSerializer.SerializeToNode(Ordered.Select(FactValue), ProtocolJson.Options),
                ["handoffs"] = JsonSerializer.SerializeToNode(handoffs.OrderBy(review => review.Id, StringComparer.Ordinal), ProtocolJson.Options),
                ["listedDevices"] = JsonSerializer.SerializeToNode(ListedDevices, ProtocolJson.Options),
                ["machineDevices"] = JsonSerializer.SerializeToNode(MachineDevices, ProtocolJson.Options),
                ["workspaceBase"] = WorkspaceBase,
                ["runDevice"] = RunDevice,
                ["labels"] = JsonSerializer.SerializeToNode(Labels, ProtocolJson.Options),
                ["verdict"] = PreviewRefusal?.Code ?? "pass",
            };
            if (PriorReconciliations.Length > 0)
                document["priorReconciliations"] = JsonSerializer.SerializeToNode(PriorReconciliations, ProtocolJson.Options);
            return document;
        }
    }

    internal JsonObject Card(string verdict, int? offset)
    {
        JsonObject card = RunExposureCard.Facts(Ordered, fact => fact.Kind,
            fact => JsonSerializer.SerializeToNode(FactValue(fact), ProtocolJson.Options), offset);
        card["verdict"] = verdict;
        card["handoffs"] = JsonSerializer.SerializeToNode(handoffs.OrderBy(review => review.Id, StringComparer.Ordinal).Take(12), ProtocolJson.Options);
        card["handoffCount"] = handoffs.Count;
        card["labels"] = JsonSerializer.SerializeToNode(Labels, ProtocolJson.Options);
        return card;
    }

    private static object FactValue(Fact fact) => new { fact.Kind, Name = fact.FactName, fact.Source, fact.State, fact.Unprobed };

    public void Hold(string name, string source, bool unknown = false, bool unprobed = false) =>
        Add("holds", name, source, unknown, unprobed);

    public void Read(string name, string source, bool unknown = false, bool unprobed = false) =>
        Add("reads", name, source, unknown, unprobed);

    public void Send(string name, string source, bool unknown = false, bool unprobed = false) =>
        Add("sends", name, source, unknown, unprobed);

    public void Absent(string kind, string name, string source) =>
        facts.Add(new(kind, name, source, "absent", false));

    public void UnknownInstructions(string source, string problem)
    {
        instructionInventoryProblem = problem;
        Read("repository instruction file inventory", source, unknown: true, unprobed: true);
    }

    public void UnreviewedInstruction(string evidence)
    {
        instructionsUnreviewed = true;
        Read("unreviewed instruction file", evidence);
    }

    public void Handoff(RecordEnvelope review) => handoffs.Add(review.Reference);

    private void Add(string kind, string name, string source, bool unknown, bool unprobed) =>
        facts.Add(new(kind, name, source, unknown ? "unknown" : "present", unprobed));

    // A union of the seeds of all reachable nodes is the least fixed point for a single admission. Visit each node once.
    public void FromRecords(EstateModel model, ExposureOrigins origins, bool privateEstate, bool unknownEstate,
        RecordEnvelope assignment, RecordEnvelope order, RecordEnvelope? goal, JsonElement context)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<RecordEnvelope>();
        var flowEdges = new ExposureFlowEdges(model);
        string[] credentialPins = RetrievalAdmission.NamedCredentials(model, context, assignment.Body, order.Body, goal?.Body ?? default).ToArray();
        var ownCredentials = credentialPins.Select(id => model.ById.TryGetValue(id, out RecordEnvelope? record) ? model.Chain(record)[0] : id)
            .ToHashSet(StringComparer.Ordinal);
        pending.Push(assignment);
        pending.Push(order);
        if (goal is not null) pending.Push(goal);
        foreach (RecordReference reference in References(context)) Follow(reference);
        foreach (string credential in credentialPins)
            Follow(new("credential-reference", credential, null));

        while (pending.TryPop(out RecordEnvelope? record))
        {
            if (!seen.Add(record.Id)) continue;
            string source = record.Reference.ToString();
            if (privateEstate || Private(record))
                Hold("private records", source, unknownEstate && !Private(record));

            if (record.Type == "credential-reference")
            {
                Hold("credential", source);
                string? access = EstateModel.BodyString(record, "access");
                if (access != "read" && ownCredentials.Contains(model.Chain(record)[0])) Send("credential with write access", source, access is null);
                RecordEnvelope current = model.Latest(record);
                if (current.Id != record.Id) pending.Push(current);
            }

            bool original = OutsideOriginal(record);
            var recordOrigins = origins.Of(record).ToArray();
            if (original || recordOrigins.Length > 0)
            {
                RecordEnvelope? cut = origins.Cut(record);
                if (cut is not null)
                {
                    Handoff(cut);
                    continue;
                }

                if (original) Read("outside text", source);
                foreach (var origin in recordOrigins)
                {
                    if (origin.Reads) Read("outside-derived record", source + " via " + origin.Source, origin.Unknown);
                    if (origin.Holds) Hold("writer held private material", source + " via " + origin.Source, origin.Unknown);
                    if (origin.Run is { } run && run.Assignment is { } id && model.ById.TryGetValue(id, out RecordEnvelope? producer))
                        pending.Push(producer);
                }
            }

            foreach (RecordReference reference in References(record.Body))
            {
                if (origins.CuttingAdoption(reference, record) is { } adoption) Handoff(adoption);
                else Follow(reference);
            }
            foreach (RecordReference reference in flowEdges.Inputs(record, record.Id == assignment.Id ? goal : null)) Follow(reference);
            if (record.Type == "result")
            {
                foreach (RecordEnvelope review in model.About(record.Id, "review").Where(model.IsCurrent))
                    if (review.Subject?.Hash == record.ComputedHash && EstateModel.BodyString(review, "outcome") == "findings")
                        pending.Push(review);
            }
            if (record.Subject is { } subject && record.Type is "assignment" or "result" or "attempt" or "review" or "acceptance" or "work-progress")
                Follow(subject);
        }

        void Follow(RecordReference reference)
        {
            RecordEnvelope? target = reference.Id == goal?.Id ? goal : model.ById.GetValueOrDefault(reference.Id);
            if (target is not null && target.Type == reference.Type && (reference.Hash is null || reference.Hash == target.ComputedHash))
            {
                pending.Push(target);
                return;
            }

            Hold("unresolved source", reference.ToString(), true);
            Read("unresolved source", reference.ToString(), true);
            if (reference.Type == "credential-reference" && credentialPins.Contains(reference.Id, StringComparer.Ordinal))
                Send("unresolved credential access", reference.ToString(), true);
        }
    }

    internal static bool OutsideOriginal(RecordEnvelope record) => record.Type is "exchange-answer" or "web-source" or "conversation"
        || (record.Type == "operation" && Child(record.Body, "sourcesObserved").ValueKind == JsonValueKind.Object)
        || (record.Type == "observation" && EstateModel.BodyString(record, "kind") is "conversation" or "web-source" or "exchange-answer");

    internal static bool Private(RecordEnvelope record) => record.Type is "security-report" or "held-finding" or "custody"
        || EstateModel.BodyString(record, "visibility") is "private" or "held"
        || EstateModel.BodyString(record, "status") == "held" || EstateModel.BodyString(record, "disclosure") == DisclosureHolds.Held
        || (record.Type == "observation" && EstateModel.BodyString(record, "kind") == "security-triage");

    internal static IEnumerable<RecordReference> References(JsonElement body)
    {
        switch (body.ValueKind)
        {
            case JsonValueKind.Object:
                if (Text(body, "type") is { } type && Text(body, "id") is { } id && Ulid.IsValid(id))
                {
                    string? hash = Text(body, "hash");
                    yield return new(type, id, hash);
                }
                else
                {
                    foreach (JsonProperty property in body.EnumerateObject())
                        foreach (RecordReference reference in References(property.Value))
                            yield return reference;
                }
                break;
            case JsonValueKind.Array:
                foreach (JsonElement value in body.EnumerateArray())
                    foreach (RecordReference reference in References(value))
                        yield return reference;
                break;
        }
    }

    internal static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;

    internal static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement field) ? field : default;

    internal static IEnumerable<JsonElement> Items(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : [];
}
