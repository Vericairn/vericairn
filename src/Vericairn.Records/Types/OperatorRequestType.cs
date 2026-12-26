// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;

namespace Vericairn.Records.Types;

/// <summary>A durable request for an operator's action, including its exact draft and destination.</summary>
public sealed class OperatorRequestType : IRecordType
{
    internal const string DuplicateStop = "operator-request.duplicate-stop";
    internal const string EffectRequestDestination = "effectRequestDestination";
    private static readonly string[] IdentityFields = ["to", "askedBy", "sourceAsk", "sourceAskHash"];
    /// <inheritdoc />
    public string Name => "operator-request";
    /// <inheritdoc />
    public string Summary => "An action requested of an operator: why, recommendation, exact content by hash, destination and the work or release it serves. A changed draft supersedes the request; a signed close or observation preserves its outcome. A request for a stopped outward effect pins its exact operation intent.";
    /// <inheritdoc />
    public string? SubjectType => null;
    /// <inheritdoc />
    public bool SubjectHashRequired => true;
    /// <inheritdoc />
    public long SinceFormat => 3;
    /// <inheritdoc />
    public IReadOnlyList<FieldDescription> Fields { get; } =
    [
        new("to", "ulid", true, "The operator asked.", 3),
        new("askedBy", "ulid", true, "Who asked: the author, the original ask's author when carried over, or, for a held effect, its original requester: the author of the first hold in its verified replacement lineage, whoever records, recovers or signs the request.", 3),
        new("action", "string", true, "The action requested.", 3),
        new("why", "string", true, "Why the action is needed.", 3),
        new("recommendation", "string", true, "The recommendation, presented first.", 3),
        new("consequence", "string", true, "What waits while the request stays open.", 3),
        new("kind", "action|publication", true, "A publication request is its recorded intent before the external effect; it dispatches nothing.", 3),
        new("destination", "string", true, "The intended destination, without machine paths.", 3),
        new("content", "object[]", true, "At least one exact item: kind (text|command|file), hash, text for text/command or name for a file. Text hashes cover UTF-8 bytes.", 3),
        new("sourceAsk", "ulid", false, "The exact original ask carried over; the ask remains readable and is not answered by this request.", 3),
        new("sourceAskHash", "hash", false, "The exact carried ask's hash; required with sourceAsk.", 3),
        new("readdresses", "ulid", false, "The former exact request for this held effect, retained with its own outcomes when a successor operator records a new request.", 3),
        new("readdressesHash", "hash", false, "The former exact request's hash; required with readdresses.", 3),
        new("flowStep", "object", false, "The reserved step of a run the request waits on: goal (the run's first revision), key and, for a step that runs over a list, instance. Its subject is the run's work order and its content one command item; it is delivered only while the step waits on the operator with that exact command, and it grants nothing.", 3),
        new("optional", "boolean", false, "From 0.9.4, true marks the request optional: a possible todo the operator may never do, shown in its own section with its guide, recommendation and commands. It never holds a release's closing or a goal's evaluation, and closes, done or dismissed, whenever the operator chooses, on their word. Its requester may create it optional; a required request becomes optional only by a revision of the operator it is put to, a person, changing nothing else. A run's reserved step is never optional here: its step says whether it is required.", 3),
        new("raisedBy", "object", false, "From 0.9.4, a standing agent's words outside the estate: goal (its goal's first revision), occurrence, assignment and, for an agent, run, as a possibility's. A publication request pinning the agent's work order, put to an operator other than its author, its exact text labeled the agent's draft, which the operator approves; it dispatches nothing. Every revision keeps raisedBy as the first revision names it and stays a publication request, and only an operator who is a person closes it, directly: anyone else's close closes nothing.", 3),
    ];

    /// <inheritdoc />
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        BodyReader body = context.Body;
        string? to = body.Ulid("to", true);
        string? askedBy = body.Ulid("askedBy", true);
        body.Text("action", true);
        body.Text("why", true);
        body.Text("recommendation", true);
        body.Text("consequence", true, 2000);
        body.Enum("kind", true, "action", "publication");
        body.Text("destination", true, 1000);
        foreach (BodyReader item in body.NestedArray("content", true, allowEmpty: false) ?? [])
        {
            string? kind = item.Enum("kind", true, "text", "command", "file");
            string? hash = item.Hash("hash", true);
            string? text = item.Text("text", kind is "text" or "command", 40000);
            item.Text("name", kind == "file", 500);
            item.NoOtherKeys();
            if (text is not null && hash != ContentHash.Sha256(Encoding.UTF8.GetBytes(text)))
                context.BodyError("operator-request.content", "The content hash must match the exact UTF-8 text or command.");
            if (kind == "file" && text is not null)
                context.BodyError("operator-request.content", "A file item names its file and byte hash; inline content uses text or command.");
        }
        string? source = body.Ulid("sourceAsk", false);
        string? sourceHash = body.Hash("sourceAskHash", source is not null);
        string? formerId = body.Ulid("readdresses", false);
        string? formerHash = body.Hash("readdressesHash", formerId is not null);
        if ((formerId is not null || formerHash is not null)
            && (formerId is null || source is not null || context.Record is not { Subject.Type: "operation", Supersedes: null }))
            context.BodyError("operator-request.readdress", "Only a new exact held-effect request can name its former request and hash.");
        BodyReader? flowStep = body.Nested("flowStep", false);
        if (flowStep is not null)
        {
            ValidateFlowStep(context, flowStep, source);
        }

        StandingOutputs.RaisedBy? raised = StandingOutputs.ValidateRaisedBy(context, body.Nested("raisedBy", false));
        // From 0.9.4 (OPS-22): an optional request is a possible todo; a run's reserved step is required or not by its step alone.
        if (body.Flag("optional", false) is true && flowStep is not null)
            context.BodyError("operator-request.optional", "A step's request is not marked optional: its step says whether it is required.");
        body.NoOtherKeys();
        StandingOutputs.ValidateOperatorRequest(context, raised);
        context.RequireReference("to", to, "principal");
        context.RequireReference("askedBy", askedBy, "principal");
        if (!context.HasRole(to, Roles.Operator) || context.Principal(to) is not { } person || EstateModel.BodyString(person, "kind") != "human")
            context.Error("operator-request.to", "A request is put to a human operator.");
        if (context.Principal(context.Record.By) is null)
            context.Error("operator-request.author", "The requester must be a known principal.");
        if (CheckedChangeUpgrade.IsRequest(context.Record))
            CheckedChangeUpgrade.ValidateRequest(context, to);
        else if (RepositoryPublication.IsRequest(context.Record))
            RepositoryPublication.ValidateRequest(context);
        else if (context.Record.Subject?.Type == "migration")
            InstructionReviewUpgrade.Validate(context, to);
        else if (context.Record.Subject?.Type == "operation")
        {
            if (context.Find(context.Record.Subject.Id) is not { } operation || !OutwardExposure.IsStop(operation))
                context.Error("operator-request.subject", "A request pins an operation only when its exact intent records an exposure stop.");
            else if (context.Record.Supersedes is null && context.Record.Subject == operation.Reference)
            {
                if (!AttributesStopRequest(context.Model, operation, context.Record))
                    context.Error("operator-request.stop-requester",
                        "The exact stop's action request preserves the original requester. Its author or an eligible human operator records it.");
                if (formerId is not null && ReaddressedStopRequest(context.Model, operation, context.Record) is null)
                    context.Error("operator-request.readdress", "A successor operator must sign the exact held-effect request and pin its former request.");
                if (formerId is null && StopRequestRoots(context.Model, operation).Any(earlier => GoalRules.Before(earlier, context.Record)))
                    context.Error(DuplicateStop, "This exposure stop already has an operator request. A second request cannot release it.");
            }
        }
        else if (context.Record.Subject?.Type is not ("work-order" or "release"))
            context.Error("operator-request.subject", "A request pins the work order, release, repository publication, qualifying instruction-review upgrade or exposure stop it serves.");

        RecordEnvelope? previous = context.Find(context.Record.Supersedes);
        if (previous is { Type: "operator-request" })
        {
            // From 0.9.4 (OPS-22): besides its author, the operator a request is put to, a person, may revise it to change its optional mark
            // alone, on their word; the author's own revision never turns a required request optional.
            string author = context.Model.ById.TryGetValue(context.Model.Chain(previous)[0], out RecordEnvelope? original) ? original.By : previous.By;
            bool marking = context.Record.By != author && context.Record.By == to && OptionalMarkOnly(previous, context.Record);
            if (context.Record.By != author && !marking || previous.Subject != context.Record.Subject ||
                IdentityFields.Any(f => EstateModel.BodyString(previous, f) != EstateModel.BodyString(context.Record, f)) ||
                RepositoryPublication.IsRequest(previous) && EstateModel.BodyString(previous, "destination") != EstateModel.BodyString(context.Record, "destination") ||
                Raw(previous, "flowStep") != Raw(context.Record, "flowStep"))
                context.Error("operator-request.revision", "A revision keeps its author, original requester, operator, source ask, subject and step; the operator it is put to may revise only its optional mark.");
            if (marking && (context.Principal(to) is not { } addressed || EstateModel.BodyString(addressed, "kind") != "human" || !context.HasRole(to, Roles.Operator)))
                context.Error("operator-request.optional", "Only the operator a request is put to, a person, revises its optional mark.");
            if (context.Record.By == author && !Optional(previous) && Optional(context.Record))
                context.Error("operator-request.optional", "A required request is marked optional only by the operator it is put to, on their word; its requester may create a request optional, never turn its own required request optional.");
            // A later reading may recover cut evidence that was unavailable when a stored revision was admitted.
            if (context.Model.IsProposed(context.Record))
            {
                if (OperatorRequests.Closures(context.Model, previous).Any())
                    context.Error("operator-request.closed", "A closed request cannot be revised; a new action needs a new request.");
            }
            else if (OperatorRequests.Closures(context.Model, previous, outcome => GoalRules.Before(outcome, context.Record))
                .SingleOrDefault() is { } earlier)
            {
                context.Warning("operator-request.closed",
                    $"This stored revision follows outcome {earlier.Id}, which counts for the preceding request revision {previous.Id}. The stored revision has its own closure state.");
            }
        }
        if (source is null)
        {
            RecordEnvelope opened = previous is { Type: "operator-request" }
                ? context.Model.ById[context.Model.Chain(previous)[0]] : context.Record;
            string requester = opened.Subject is { Type: "operation" } pin && context.Find(pin.Id) is { } operation
                && OutwardExposure.IsStop(operation) && opened.Subject == operation.Reference
                    ? OutwardExposure.Requester(context.Model, operation) : opened.By;
            if (sourceHash is not null || askedBy != requester)
                context.BodyError("operator-request.requester", "Without a source ask, askedBy is the original requester and sourceAskHash is absent.");
            return;
        }
        RecordEnvelope? ask = context.RequireReference("sourceAsk", source, "ask");
        if (ask is null) return;
        if (ask.ComputedHash != sourceHash || askedBy != ask.By || to != EstateModel.BodyString(ask, "to") ||
            context.Record.By != ask.By && context.Record.By != to)
            context.Error("operator-request.source", "Carry-over pins the original ask and requester, and is recorded by its asker or the operator asked.");
        RecordEnvelope first = previous is null ? context.Record : context.Model.ById[context.Model.Chain(previous)[0]];
        if (EstateModel.BodyString(ask, "state") == "withdrawn" || string.CompareOrdinal(ask.At, first.At) > 0 ||
            context.Model.Records.Any(r => r.Type == "ask" && r.Supersedes == ask.Id && string.CompareOrdinal(r.At, first.At) <= 0) ||
            context.Model.Records.Any(r => r.Type == "decision" && string.CompareOrdinal(r.At, first.At) <= 0 &&
                r.Body.TryGetProperty("answers", out var answers) && answers.ValueKind == System.Text.Json.JsonValueKind.Array &&
                answers.EnumerateArray().Any(a => a.ValueKind == System.Text.Json.JsonValueKind.String && context.Model.Chain(ask).Contains(a.GetString()!))))
            context.Error("operator-request.source", "Only an open or notified ask can be carried over.");
        string root = context.Model.Chain(ask)[0];
        if (context.Model.Current(Name).Any(r => r.Id != context.Record.Id && context.Model.Chain(r)[0] != first.Id &&
            context.Find(EstateModel.BodyString(r, "sourceAsk")) is { Type: "ask" } other && context.Model.Chain(other)[0] == root))
            context.Error("operator-request.duplicate", "This ask already has a carried request.");
    }

    internal static bool AttributesStopRequest(EstateModel model, RecordEnvelope operation, RecordEnvelope request) =>
        OutwardExposure.IsStop(operation) && request.Subject == operation.Reference
        && EstateModel.BodyString(request, "askedBy") == OutwardExposure.Requester(model, operation)
        && EstateModel.BodyString(request, "kind") == "action" && EstateModel.BodyString(request, "sourceAsk") is null
        && (request.By == operation.By || RecoveryRequest(model, operation, request));

    private static bool RecoveryRequest(EstateModel model, RecordEnvelope operation, RecordEnvelope request) =>
        operation.Body.TryGetProperty("target", out JsonElement target) && target.ValueKind == JsonValueKind.Object
        && target.TryGetProperty(EffectRequestDestination, out JsonElement destination) && destination.ValueKind == JsonValueKind.String
        && destination.GetString() == EstateModel.BodyString(request, "destination")
        && GoalRules.Before(operation, request)
        && model.HasRoleAt(request.By, Roles.Operator, request) && GoalRules.IsPerson(model, request.By)
        && RecoverableProvenance(model, operation) && SignatureChecks.IsAuthentic(model, request);

    // A recovering operator's signed request pins the exact held record. A signed hold must verify. A counted unsigned hold in a
    // signatures-optional estate keeps its unsigned provenance; the runtime that writes the recovery separately requires its own
    // evidence that this exact record was never dispatched.
    private static bool RecoverableProvenance(EstateModel model, RecordEnvelope operation) =>
        SignatureChecks.IsAuthentic(model, operation) || operation.Signatures.Count == 0 && model.Counts(operation);

    // The exact subject identifies the stop independently of the request's author or addressed operator.
    internal static IEnumerable<RecordEnvelope> StopRequestRoots(EstateModel model, RecordEnvelope operation) =>
        model.About(operation.Id, "operator-request").Where(request => request.Supersedes is null && request.Subject == operation.Reference);

    internal static RecordEnvelope? ReaddressedStopRequest(EstateModel model, RecordEnvelope operation, RecordEnvelope request)
    {
        string? formerId = EstateModel.BodyString(request, "readdresses");
        if (formerId is null || !model.ById.TryGetValue(formerId, out RecordEnvelope? former)
            || former.Type != "operator-request" || former.Subject != operation.Reference || !model.Counts(former)
            || EstateModel.BodyString(request, "readdressesHash") != former.ComputedHash || !GoalRules.Before(former, request)
            || !RecoveryRequest(model, operation, request) || request.By != EstateModel.BodyString(request, "to")
            || EstateOperatorAt(model, request) != request.By || !FormerEffectAudience(model, former, request.By, request))
            return null;

        RecordEnvelope? preceding = StopRequestRoots(model, operation).Where(root => GoalRules.Before(root, request))
            .OrderBy(root => root.At, StringComparer.Ordinal).ThenBy(root => root.Id, StringComparer.Ordinal).LastOrDefault();
        return preceding is not null && model.Chain(model.Latest(preceding)).Select(id => model.ById[id])
                .LastOrDefault(revision => GoalRules.Before(revision, request))?.Reference == former.Reference
            ? former : null;
    }

    internal static bool FormerEffectAudience(EstateModel model, RecordEnvelope former, string successor, RecordEnvelope? at = null)
    {
        string? addressed = EstateModel.BodyString(former, "to");
        return addressed is not null && addressed != successor
            && (!(at is null ? model.HasRole(addressed, Roles.Operator) : model.HasRoleAt(addressed, Roles.Operator, at))
                || EstateOperatorAt(model, former) == addressed);
    }

    private static string? EstateOperatorAt(EstateModel model, RecordEnvelope at) =>
        model.CurrentEstate is { } estate
            ? model.Chain(estate).Select(id => model.ById[id]).LastOrDefault(revision => GoalRules.Before(revision, at)) is { } charter
                ? EstateModel.BodyString(charter, "operator") : null
            : null;

    /// <summary>
    /// A request for a reserved step of a run (the estate's design/flow.md §§ 8 and 12; design/release-procedure.md § 9): it names the
    /// run by its goal's first revision and a reserved step of its flow, pins the run's work order as its subject, carries one command
    /// and no carried ask. Whether it is due, its command the records' now, is derived when it is read, never here.
    /// </summary>
    private static void ValidateFlowStep(ValidationContext context, BodyReader step, string? source)
    {
        string? goal = step.Ulid("goal", true);
        string? key = step.Text("key", true, 100, Patterns.Slug, "a step key");
        string? instance = step.Text("instance", false, 100, Patterns.Slug, "an instance name");
        step.NoOtherKeys();
        if (source is not null)
            context.BodyError("operator-request.flow-step", "A step's request is its own; it carries no ask over.");
        List<JsonElement> content = TJson.Array(context.Record.Body, "content").ToList();
        if (content.Count != 1 || TJson.Text(content[0], "kind") != "command")
            context.BodyError("operator-request.flow-step", "A step's request carries one content item, of kind command: the step's exact command.");
        RecordEnvelope? run = context.RequireReference("flowStep.goal", goal, "goal");
        if (run is null || key is null)
            return;
        if (context.Model.Chain(run)[0] != run.Id)
            context.Error("operator-request.flow-step", "A step's request names the run by its goal's first revision.");
        // The run as it stood when the request was written: a later revision of the goal changes no earlier request's validity.
        RecordEnvelope current = context.Model.Chain(context.Model.Latest(run)).Select(id => context.Model.ById[id])
            .LastOrDefault(r => GoalRules.Before(r, context.Record)) ?? run;
        if (!FlowRuns.IsRun(current))
        {
            context.Error("operator-request.flow-step", $"Goal {run.Id} is not a run of a flow.");
            return;
        }

        RecordEnvelope? order = FlowRuns.Work(context.Model, current);
        RecordEnvelope? subject = context.Find(context.Record.Subject?.Id);
        if (order is null || subject is not { Type: "work-order" } || context.Model.Chain(subject)[0] != context.Model.Chain(order)[0])
            context.Error("operator-request.flow-step", "A step's request pins the run's work order as its subject.");
        (FlowDefinition? flow, string? unavailable) = FlowRuns.Resolve(context.Model, current, context);
        if (flow is null)
        {
            context.Warning("flow.unavailable", $"The run's {unavailable}; the step this request names cannot be checked here.");
            return;
        }

        FlowStep? declared = flow.Step(key);
        if (declared?.Reserved is null)
            context.Error("operator-request.flow-step", declared is null ? $"Flow {flow.Pin.Id} has no step '{key}'." : $"Step {key} is not a reserved act; only a reserved step waits on the operator as a request.");
        else if (declared.Each is not null && (instance is null || !FlowRuns.Items(context.Model, current, declared.Each).Contains(instance, StringComparer.Ordinal)))
            context.Error("operator-request.flow-step", $"Step {key} runs once for each of the run's {declared.Each}; the request names one of them as its instance.");
        else if (declared.Each is null && instance is not null)
            context.Error("operator-request.flow-step", $"Step {key} runs once; its request names no instance.");
    }

    /// <summary>Whether a record states optional true.</summary>
    internal static bool Optional(RecordEnvelope record) => record.Body.ValueKind == JsonValueKind.Object && record.Body.TryGetProperty("optional", out JsonElement value) && value.ValueKind == JsonValueKind.True;

    // Whether a revision differs from the revision it supersedes in its optional mark alone.
    private static bool OptionalMarkOnly(RecordEnvelope previous, RecordEnvelope revision)
    {
        if (Optional(previous) == Optional(revision) || previous.Body.ValueKind != JsonValueKind.Object || revision.Body.ValueKind != JsonValueKind.Object) return false;
        static string Rest(JsonElement body) => string.Join("\n", body.EnumerateObject().Where(p => p.Name != "optional").OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name + "=" + p.Value.GetRawText()));
        return Rest(previous.Body) == Rest(revision.Body);
    }

    private static string? Raw(RecordEnvelope record, string name) =>
        record.Body.ValueKind == JsonValueKind.Object && record.Body.TryGetProperty(name, out JsonElement value) ? value.GetRawText() : null;
}
