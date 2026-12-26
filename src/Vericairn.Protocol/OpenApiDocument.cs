// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Vericairn.Protocol;

/// <summary>The OpenAPI description of API version 1: the single definition of routes that the daemon serves, the SDK calls and the contract tests check.</summary>
public static class OpenApiDocument
{
    private static readonly string[] PromptParameterNames = ["person", "category", "role", "favorites", "includeUnavailable"];
    private static readonly string[] CommunicationParameterNames = ["recipient", "assignment", "progress", "status", "decision", "result", "handoff"];
    private static readonly string[] PolicyParameterNames = ["asOf", "release"];

    /// <summary>Every route of version 1 with its method; the contract tests assert the daemon maps exactly these.</summary>
    public static IReadOnlyList<(string Method, string Path)> Routes { get; } =
    [
        ("GET", "/v1/companions"),
        ("GET", "/v1/companions/render"),
        ("GET", "/v1/companions/sources"),
        ("GET", "/v1/companions/compare"),
        ("GET", "/v1/estate-policies"),
        ("GET", "/v1/estate-policies/kinds"),
        ("POST", "/v1/estate-policies/hash"),
        ("GET", "/v1/estate-policies/evaluate"),
        ("GET", "/v1/estate-policies/{key}/view"),
        ("GET", "/v1/writing-exceptions"),
        ("GET", "/v1/writing-exceptions/{id}"),
        ("GET", "/v1/estate-policies/access"),
        ("POST", "/v1/estate-policies"),
        ("POST", "/v1/estate-policies/{key}/revisions"),
        ("POST", "/v1/estate-policies/{key}/retire"),
        ("POST", "/v1/estate-policies/{key}/exceptions"),
        ("POST", "/v1/estate-policies/{key}/exceptions/{id}/revoke"),
        ("POST", "/v1/writing-exceptions"),
        ("POST", "/v1/writing-exceptions/{id}/remove"),
        ("POST", "/v1/work/{key}/placement"),
        ("GET", "/v1/health"),
        ("GET", "/v1/communication"),
        ("GET", "/v1/prompts"),
        ("GET", "/v1/resources"),
        ("POST", "/v1/resources/read"),
        ("POST", "/v1/prompts"),
        ("POST", "/v1/prompts/preferences"),
        ("POST", "/v1/prompts/copy"),
        ("POST", "/v1/prompts/use"),
        ("POST", "/v1/communication"),
        ("POST", "/v1/communication/delegations"),
        ("GET", "/v1/status"),
        ("POST", "/v1/status/observations"),
        ("GET", "/v1/progress"),
        ("GET", "/v1/attention"),
        ("POST", "/v1/attention/acknowledge"),
        ("GET", "/v1/handoff"),
        ("GET", "/v1/handoff/desktop"),
        ("POST", "/v1/handoff/desktop"),
        ("POST", "/v1/handoff/desktop/open"),
        ("POST", "/v1/handoff/desktop/remove"),
        ("POST", "/v1/resume"),
        ("GET", "/v1/context/work/{key}"),
        ("GET", "/v1/context/work/{key}/brief"),
        ("GET", "/v1/context/original/{pin}"),
        ("GET", "/v1/context/{manifest}/sources/{source}"),
        ("POST", "/v1/context/prepare"),
        ("POST", "/v1/context/brief"),
        ("POST", "/v1/search"),
        ("POST", "/v1/search/index"),
        ("POST", "/v1/search/replay"),
        ("GET", "/v1/validate"),
        ("GET", "/v1/check"),
        ("GET", "/v1/records/{id}"),
        ("GET", "/v1/records"),
        ("POST", "/v1/records"),
        ("POST", "/v1/records/prepare"),
        ("POST", "/v1/records/signed"),
        ("POST", "/v1/decisions/new"),
        ("GET", "/v1/decisions"),
        ("GET", "/v1/decisions/basis"),
        ("GET", "/v1/decisions/{id}"),
        ("GET", "/v1/work/{key}/brief"),
        ("GET", "/v1/work/{key}"),
        ("POST", "/v1/work/new"),
        ("POST", "/v1/work/assign"),
        ("POST", "/v1/work/attempt"),
        ("POST", "/v1/work/progress"),
        ("GET", "/v1/progress/{id}"),
        ("POST", "/v1/work/result"),
        ("POST", "/v1/work/review"),
        ("GET", "/v1/release-bases/{hash}"),
        ("POST", "/v1/work/amend"),
        ("POST", "/v1/standing/outputs"),
        ("POST", "/v1/work/takeover"),
        ("GET", "/v1/devices"),
        ("GET", "/v1/devices/{id}/revocation-reach"),
        ("POST", "/v1/devices"),
        ("POST", "/v1/devices/admit"),
        ("POST", "/v1/devices/rename"),
        ("POST", "/v1/devices/rotate"),
        ("POST", "/v1/devices/revoke"),
        ("POST", "/v1/devices/recovery"),
        ("GET", "/v1/releases"),
        ("GET", "/v1/documents"),
        ("GET", "/v1/templates"),
        ("POST", "/v1/templates/render"),
        ("POST", "/v1/documents/new"),
        ("POST", "/v1/documents/adopt"),
        ("GET", "/v1/documents/{id}/sections"),
        ("GET", "/v1/documents/{id}/sections/{section}/brief"),
        ("GET", "/v1/documents/pass/{version}"),
        ("POST", "/v1/documents/pass/{version}/assignments"),
        ("POST", "/v1/documents/pin"),
        ("POST", "/v1/documents/{id}/reviews"),
        ("GET", "/v1/asks"),
        ("GET", "/v1/events"),
        ("GET", "/v1/events/{key}"),
        ("POST", "/v1/events/select"),
        ("POST", "/v1/presence/prompts"),
        ("POST", "/v1/presence"),
        ("POST", "/v1/presence/{lease}/heartbeat"),
        ("DELETE", "/v1/presence/{lease}"),
        ("GET", "/v1/presence"),
        ("GET", "/v1/operator/actions"),
        ("GET", "/v1/operator/requests"),
        ("POST", "/v1/operator/requests"),
        ("POST", "/v1/operator/asks/{id}/carry"),
        ("POST", "/v1/operator/requests/{id}/done"),
        ("POST", "/v1/operator/requests/{id}/dismiss"),
        ("POST", "/v1/operator/record"),
        ("GET", "/v1/operator/unfinished"),
        ("POST", "/v1/operator/unfinished"),
        ("POST", "/v1/operator/unfinished/abandon"),
        ("GET", "/v1/operator/close"),
        ("POST", "/v1/operator/close"),
        ("GET", "/v1/operator/answers"),
        ("POST", "/v1/operator/answers"),
        ("GET", "/v1/operator/act"),
        ("POST", "/v1/operator/act"),
        ("GET", "/v1/goals"),
        ("POST", "/v1/goals"),
        ("POST", "/v1/goals/check"),
        ("GET", "/v1/goals/{id}"),
        ("GET", "/v1/goals/{id}/next"),
        ("GET", "/v1/goals/{id}/due"),
        ("GET", "/v1/overlaps"),
        ("POST", "/v1/overlaps/preview"),
        ("POST", "/v1/goals/{id}/step"),
        ("POST", "/v1/goals/{id}/step/check"),
        ("POST", "/v1/goals/{id}/activate"),
        ("POST", "/v1/goals/{id}/pause"),
        ("POST", "/v1/goals/{id}/resume"),
        ("POST", "/v1/goals/{id}/stop"),
        ("POST", "/v1/goals/{id}/evaluate"),
        ("POST", "/v1/goals/{id}/accept"),
        ("POST", "/v1/goals/{id}/close"),
        ("POST", "/v1/goals/{id}/decide"),
        ("GET", "/v1/providers"),
        ("GET", "/v1/launchers"),
        ("POST", "/v1/harness-qualifications"),
        ("GET", "/v1/runs"),
        ("POST", "/v1/runs"),
        ("POST", "/v1/runs/prepare"),
        ("POST", "/v1/runs/drill"),
        ("POST", "/v1/runs/{id}/stop"),
        ("POST", "/v1/runs/{id}/settle"),
        ("POST", "/v1/runs/reconcile"),
        ("POST", "/v1/work/{key}/move-plan"),
        ("POST", "/v1/releases/withdraw"),
        ("GET", "/v1/releases/{version}/review-brief"),
        ("POST", "/v1/releases/{version}/review-brief"),
        ("POST", "/v1/releases/check"),
        ("POST", "/v1/releases/submit"),
        ("POST", "/v1/releases/observe"),
        ("POST", "/v1/releases/recover"),
        ("POST", "/v1/changes/push"),
        ("POST", "/v1/changes/open"),
        ("POST", "/v1/changes/merge"),
        ("POST", "/v1/changes/scan"),
        ("POST", "/v1/changes/observe"),
        ("POST", "/v1/changes/audit"),
        ("POST", "/v1/packages/observe"),
        ("POST", "/v1/packages/unlist"),
        ("POST", "/v1/packages/deprecate"),
        ("POST", "/v1/security-reports/poll"),
        ("POST", "/v1/security-reports/triage"),
        ("GET", "/v1/observers"),
        ("POST", "/v1/observers/declare"),
        ("POST", "/v1/observers/report"),
        ("POST", "/v1/observers/withdraw"),

        ("POST", "/v1/estate/upgrade"),
        ("POST", "/v1/history/checkpoints"),
        ("POST", "/v1/estate/first-authority"),
        ("POST", "/v1/estate/export"),
        ("GET", "/v1/reconcile"),
        ("GET", "/v1/recover/inspect"),
        ("GET", "/v1/objects"),
        ("POST", "/v1/objects"),
        ("GET", "/v1/objects/verify"),
        ("GET", "/v1/objects/{hash}"),
        ("POST", "/v1/shutdown"),
        ("POST", "/v1/pairings"),
        ("POST", "/v1/runtime/mcp/authorize"),
        ("POST", "/v1/pairing/hello"),
        ("POST", "/v1/pairing/confirm"),
        ("GET", "/v1/runtime/identity"),
        ("POST", "/v1/runtime/certificate"),
    ];

    /// <summary>The path of the document itself.</summary>
    public const string Path = "/openapi/v1.json";

    private static readonly string[] ReviewBriefParameterNames = ["version", "product", "decision"];

    /// <summary>The document as JSON.</summary>
    public static string Json { get; } = Build();

    private static string Build()
    {
        var paths = new JsonObject();
        foreach ((string method, string path) in Routes)
        {
            if (paths[path] is not JsonObject item)
            {
                item = [];
                paths[path] = item;
            }

            var operation = new JsonObject
            {
                ["operationId"] = OperationId(method, path),
                ["summary"] = Summary(method, path),
                ["responses"] = Responses(method, path),
            };
            if (path.StartsWith("/v1/companions/", StringComparison.Ordinal))
            {
                string[] names = path.EndsWith("/compare", StringComparison.Ordinal) ? ["selection", "commit", "audience"]
                    : ["generator", "selection", "revision", "snapshot", "page", "field", "index", "audience", "contract", "declaration", "commit"];
                operation["parameters"] = new JsonArray(names.Select(name => (JsonNode)new JsonObject
                {
                    ["name"] = name, ["in"] = "query", ["required"] = name is "generator" or "selection",
                    ["schema"] = name is "page" or "contract" ? new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["default"] = 1 }
                        : new JsonObject { ["type"] = "string" },
                    ["description"] = name switch
                    {
                        "snapshot" => "Exact record or manifest snapshot returned by coverage. Refresh and select again if unavailable.",
                        "revision" => "Exact immutable record revision; never follows a successor.",
                        "audience" => "Internal by default. A requested audience grants no access; unsupported audiences are unavailable.",
                        "commit" => "Exact retained source commit for a declared repository item; no clone-head substitution.",
                        "selection" => "item or nested list at a revision; current or all-revisions at a snapshot. Comparison selects a declaration or destination.",
                        _ => "Explicit reader input; inspect the installed contract through coverage.",
                    },
                }).ToArray());
            }
            if (method == "GET" && path is "/v1/communication" or "/v1/work/{key}/brief" or "/v1/context/work/{key}/brief" or "/v1/operator/actions")
            {
                operation["parameters"] = new JsonArray(CommunicationParameterNames
                    .Select(name => (JsonNode)new JsonObject { ["name"] = name, ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" } }).ToArray());
            }

            if (method == "GET" && path == "/v1/estate-policies/evaluate")
            {
                operation["parameters"] = new JsonArray(PolicyParameterNames.Select(name => (JsonNode)new JsonObject
                {
                    ["name"] = name, ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" },
                    ["description"] = name == "asOf" ? "Explicit canonical UTC preview time. Never authorizes submission." : "Exact release record id selecting its product, version and commit.",
                }).ToArray());
            }

            if (method == "GET" && path == "/v1/goals/{id}/due")
            {
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "asOf", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "The explicit UTC time the standing agent's triggers are evaluated at; the runtime's clock when omitted." });
            }

            if (method == "GET" && path == "/v1/overlaps")
            {
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "repository", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "A repository resource's id or estate; every repository when omitted." });
            }

            if (method == "GET" && path == "/v1/records")
            {
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "type", ["in"] = "query", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "A record type, for example work-order." });
            }

            if (method == "GET" && path == "/v1/releases/{version}/review-brief")
                operation["parameters"] = new JsonArray(ReviewBriefParameterNames.Select(name => (JsonNode)new JsonObject
                {
                    ["name"] = name, ["in"] = name == "version" ? "path" : "query", ["required"] = name == "version",
                    ["schema"] = new JsonObject { ["type"] = "string" },
                }).ToArray());

            if (method == "GET" && path == "/v1/estate-policies/access")
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "principal", ["in"] = "query", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "Acting principal whose current policy action admission is inspected; exact bounds are rechecked for every write." });

            if (method == "GET" && path == RuntimeIdentityScheme.Path)
            {
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "nonce", ["in"] = "query", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "32 random bytes, base64url, fresh for each connection." });
            }

            if (method == "GET" && path is "/v1/handoff" or "/v1/context/work/{key}" or "/v1/context/work/{key}/brief")
            {
                JsonArray parameters = operation["parameters"] is JsonArray existing ? (JsonArray)existing.DeepClone() : new JsonArray();
                parameters.Add(new JsonObject { ["name"] = "maxBytes", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 }, ["description"] = "Optional context allocation in canonical payload bytes, separate from a run spending cap. Mandatory originals, manifest and accounting must fit or the package is refused." });
                operation["parameters"] = parameters;
            }

            if (method == "GET" && path == "/v1/prompts")
            {
                operation["parameters"] = new JsonArray(PromptParameterNames.Select(name => (JsonNode)new JsonObject
                {
                    ["name"] = name, ["in"] = "query", ["required"] = false,
                    ["schema"] = new JsonObject { ["type"] = name is "favorites" or "includeUnavailable" ? "boolean" : "string" },
                }).ToArray());
            }
            if (method == "GET" && path == "/v1/status")
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "runHistory", ["in"] = "query", ["required"] = false,
                    ["schema"] = new JsonObject { ["type"] = "boolean" }, ["description"] = "Include summaries of closed run exposure intervals." });

            if (method == "GET" && path == "/v1/goals/{id}/next")
                operation["parameters"] = new JsonArray(
                    new JsonObject { ["name"] = "exposureStep", ["in"] = "query", ["required"] = false,
                        ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "One step key or run id whose complete exposure facts are paged." },
                    new JsonObject { ["name"] = "exposureOffset", ["in"] = "query", ["required"] = false,
                        ["schema"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0 }, ["description"] = "Zero-based fact offset in that step or run." });

            if (method == "GET" && path == "/v1/events")
                operation["parameters"] = EventParameters();

            if (method == "GET" && path == "/v1/events/{key}")
                operation["parameters"] = new JsonArray(
                    new JsonObject { ["name"] = "key", ["in"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "An event's key, sha256:<64 hex digits>." },
                    new JsonObject { ["name"] = "principal", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = EventPrincipalDescription },
                    new JsonObject { ["name"] = "occurrence", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "An opaque Remote notification occurrence to recheck from the paired device." });

            if (path is "/v1/presence/{lease}/heartbeat" or "/v1/presence/{lease}")
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "lease", ["in"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "The lease identity registration returned, which only its holder knows." });

            if (method == "GET" && path == "/v1/presence")
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "principal", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "One principal's sessions; every principal's when omitted." });

            if (method == "GET" && path == "/v1/operator/act")
                operation["parameters"] = new JsonArray(
                    new JsonObject { ["name"] = "by", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "The operator whose ready items are listed, by id; the root operator when omitted." },
                    new JsonObject { ["name"] = "heldCommands", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "boolean" }, ["description"] = "Opt into available held-change commands for the runtime API, command line, or Workbench. The default lists the reasons and directs the operator to the command line." },
                    new JsonObject { ["name"] = "reviewRequest", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "The exact current held effect request to render. Requires the addressed operator's admitted device over the runtime's local socket." },
                    new JsonObject { ["name"] = "completeReview", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "boolean" }, ["description"] = "With reviewRequest, return the entire verified rendering, including material too large for Workbench. The response pins the request, operation and canonical rendering hash." });

            if (method == "GET" && path is "/v1/asks" or "/v1/operator/requests" or "/v1/operator/answers")
            {
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "to", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "The principal asked, by id; every principal when omitted." });
            }

            if (method == "GET" && path == "/v1/documents/pass/{version}")
                operation["parameters"] = new JsonArray(
                    new JsonObject { ["name"] = "version", ["in"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } },
                    new JsonObject { ["name"] = "product", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "Product id or slug; required when the version is ambiguous." });

            if (path.Contains('{', StringComparison.Ordinal))
            {
                var parameters = operation["parameters"] is JsonArray existingParameters ? (JsonArray)existingParameters.DeepClone() : new JsonArray();
                foreach (string name in path.Split('/').Where(s => s.StartsWith('{')).Select(s => s.Trim('{', '}')))
                {
                    parameters.Add(new JsonObject { ["name"] = name, ["in"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } });
                }

                if (operation["parameters"] is null)
                {
                    operation["parameters"] = parameters;
                }
            }

            if (method == "GET" && path is "/v1/documents/{id}/sections" or "/v1/documents/{id}/sections/{section}/brief")
            {
                var parameters = operation["parameters"]!.AsArray();
                parameters.Add(new JsonObject { ["name"] = "commit", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "Exact source commit for a document in another repository." });
                if (path.EndsWith("/brief", StringComparison.Ordinal)) parameters.Add(new JsonObject
                {
                    ["name"] = "maxBytes", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["description"] = "Allocation for the complete canonical JSON brief. Overflow returns an incomplete problem and retains every original without truncation.",
                });
            }

            if (method == "GET" && path == "/v1/decisions/basis")
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "base", ["in"] = "query", ["required"] = false,
                    ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "A full local commit of the estate repository to compare with; the head observed now when omitted." });

            if (method == "GET" && path == "/v1/handoff/desktop")
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "principal", ["in"] = "query", ["required"] = true,
                    ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "The acting person; a paired device can read only its own handoffs." });

            if (method == "GET" && path == "/v1/attention")
                operation["parameters"] = new JsonArray(new JsonObject { ["name"] = "principal", ["in"] = "query", ["required"] = false,
                    ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "The requesting principal; defaults to the device principal or local operator." });

            if (method == "POST" && path is not ("/v1/shutdown" or "/v1/presence/{lease}/heartbeat"))
            {
                operation["requestBody"] = new JsonObject
                {
                    ["required"] = true,
                    ["content"] = new JsonObject
                    {
                        [path == "/v1/objects" ? "application/octet-stream" : "application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + RequestSchema(path) } },
                    },
                };
            }

            item[method.ToLowerInvariant()] = operation;
        }

        var document = new JsonObject
        {
            ["openapi"] = "3.0.3",
            ["info"] = new JsonObject
            {
                ["title"] = "Vericairn API",
                ["version"] = ApiVersion.Current,
                ["description"] = "One versioned API that every client uses. Authority is evaluated by the runtime behind it; a client presents, requests and observes. "
                    + "Every response is what the runtime observed, never what a client assumed. Problems carry a stable code (refused, rejected, not-found, invalid, denied, provider, conflict, reconcile-required), "
                    + "a message with the permitted next action and, for rejected records, the findings. "
                    + "Transports: a local socket (Unix domain socket, or a named pipe on Windows) authenticated by operating-system identity, and loopback TLS pinned to the "
                    + "runtime certificate where every request is signed by an admitted device (headers Vericairn-Device, Vericairn-Signed-At, Vericairn-Signature; scheme vericairn-request/1). "
                    + "From 0.6.0, when the operator configures an address, the local network: mutual TLS, where a paired device presents a certificate its device key issued, has the runtime identity "
                    + "it pinned at pairing sign the runtime certificate's fingerprint for each connection (GET /v1/runtime/identity, scheme vericairn-runtime-identity/1), and signs every request; "
                    + "the device must be admitted now and permitted the local-network profile, and acts for its own principal. A device pairs with a code an administrator issues "
                    + "(POST /v1/pairings), over POST /v1/pairing/hello and POST /v1/pairing/confirm (scheme vericairn-pairing/1).",
            },
            ["paths"] = paths,
            ["components"] = new JsonObject
            {
                ["schemas"] = Schemas(),
                ["securitySchemes"] = new JsonObject
                {
                    ["deviceSignature"] = new JsonObject
                    {
                        ["type"] = "apiKey",
                        ["in"] = "header",
                        ["name"] = RequestSigning.SignatureHeader,
                        ["description"] = "Required on loopback and the local network: an ECDSA P-256 signature by an admitted device over the request (scheme vericairn-request/1), with Vericairn-Device and Vericairn-Signed-At.",
                    },
                },
            },
        };
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonObject Responses(string method, string path)
    {
        var responses = new JsonObject { ["200"] = new JsonObject { ["description"] = "What the runtime observed." } };
        if (path.Contains('{', StringComparison.Ordinal))
        {
            responses["404"] = new JsonObject { ["description"] = "Nothing has that id, key or hash." };
        }

        if (path == "/v1/release-bases/{hash}")
        {
            responses["200"] = new JsonObject { ["description"] = "ReleaseBasisResponse: complete retained evidence, or null evidence with a release-basis-unavailable problem naming every failed reference. Historical evidence grants no submission authority." };
            responses["404"] = new JsonObject { ["description"] = "No supported retained release basis has this hash." };
        }
        else if (path == "/v1/devices/{id}/revocation-reach")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "The serving runtime's observations of exact revocation revisions for this device. An empty list means this copy holds no revocation records for it.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("DeviceRevocationReachReport") } },
            };
            responses["404"] = new JsonObject { ["description"] = "This copy has no device with that identity or revision id." };
            responses["401"] = new JsonObject { ["description"] = "A device-signed request must be signed by an admitted device acting for an operator or a principal with the administer scope (Problem with code denied)." };
        }
        else if (path == "/v1/companions" || path.StartsWith("/v1/companions/", StringComparison.Ordinal))
        {
            string schema = path == "/v1/companions" ? "CompanionsResponse" : path.EndsWith("/compare", StringComparison.Ordinal) ? "CompanionComparison" : "CompanionResponse";
            responses["200"] = new JsonObject
            {
                ["description"] = "A versioned read result with explicit unavailable, historical, current or different basis. Generation grants no authority or authored clearance.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + schema } } },
            };
        }
        else if (path == "/v1/events")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "With Accept: text/event-stream, server-sent events: each message's id is the cursor after it, its event the kind and its data the vericairn.event/1 envelope; "
                    + "the opening message's id is where the stream starts, an id-only keep-alive comes every 15 seconds on a fixed schedule, and an event named reset (data {reset, cursor}) means re-read state "
                    + "and continue from its id. A device-signed stream ends after 60 minutes; reconnect with Last-Event-ID and a fresh signature. Otherwise a long poll: EventsResponse after up to wait seconds. "
                    + "Envelopes carry identities, hashes, kinds, states and categories, never content; an event is a hint and never authority. Events the reader may not read are dropped, and no count, cursor, "
                    + "error or timing distinguishes them from none.",
                ["content"] = new JsonObject
                {
                    ["application/json"] = new JsonObject { ["schema"] = SchemaReference("EventsResponse") },
                    [EventVocabulary.StreamMediaType] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string" } },
                },
            };
            responses["400"] = new JsonObject { ["description"] = "An unknown kind or category, a malformed filter value, more than 32 values in one filter, a repeated single parameter or a wait outside 0 to 25 (Problem)." };
            responses["401"] = new JsonObject { ["description"] = "As every request on its profile; and a device naming another principal, or a principal not known here (Problem with code denied). A device that loses admission, its key or its profile mid-stream has the stream closed before the next event." };
            responses["429"] = new JsonObject { ["description"] = "The device already holds four streams and long polls, or the runtime its limit (Problem)." };
            responses["503"] = new JsonObject { ["description"] = "The runtime keeps no event journal (Problem with code unavailable)." };
        }
        else if (path == "/v1/events/select")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "EventSelectResponse: the events after the cursor the reader may read, each with the indices of the selections it passes, and the cursor to continue from; "
                    + "with reset, re-read state first. A selection only narrows: an event the audience check withholds passes none, and no count, cursor, error or timing tells it from none. "
                    + "On the local socket a read waiting for its turn, or yielding its turn to another, answers with no event from where it stood.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("EventSelectResponse") } },
            };
            responses["400"] = new JsonObject { ["description"] = "A malformed filter or selection, more than 32 selections or a wait outside 0 to 25 (Problem)." };
            responses["401"] = new JsonObject { ["description"] = "As every request on its profile; and a device naming another principal, or a principal not known here (Problem with code denied)." };
            responses["429"] = new JsonObject { ["description"] = "A device already holds four streams and long polls, or the runtime its limit (Problem). The local socket's reads wait their turn instead." };
            responses["501"] = new JsonObject { ["description"] = "The runtime keeps no event journal (Problem with code no-journal): a follower follows nothing here." };
            responses["503"] = new JsonObject { ["description"] = "The journal cannot be read now, or the runtime is stopping (Problem with code unavailable): read again later." };
        }
        else if (path is "/v1/presence" or "/v1/presence/{lease}/heartbeat" or "/v1/presence/{lease}")
        {
            bool listing = method == "GET";
            responses["200"] = new JsonObject
            {
                ["description"] = listing
                    ? "PresenceResponse: the sessions this runtime registered, live and lapsed, each with the assignments it holds and the asks its lapse raised; never a lease identity. A local observation, never a record."
                    : "PresenceLeaseResponse: the lease after the operation, with its expiry and heartbeat interval (a third of the lease), or a problem: not-found for a lease the requester does not hold (lapsed and dropped, released or never made), which the transport answers by registering again; refused for a person, whom no connection tracks, or bounds outside their limits; unavailable when the runtime keeps no presence or holds its limit of sessions.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference(listing ? "PresenceResponse" : "PresenceLeaseResponse") } },
            };
            responses.Remove("404");
            responses["401"] = new JsonObject { ["description"] = "As every request on its profile; and a device naming a principal other than its own (Problem with code denied)." };
        }
        else if (path == "/v1/presence/prompts")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "PresencePromptsResponse: the presence notices after the position given, oldest first, and the position to continue from. Each operator action that signs with a key "
                    + "needing its owner's presence on this machine announces every record it will sign before the first prompt, names which signature of how many each prompt is and what it signs, "
                    + "announces any it adds before their prompts, and says how many it signed when it ends. A position newer than the runtime's delivers every notice it keeps.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("PresencePromptsResponse") } },
            };
            responses["400"] = new JsonObject { ["description"] = "A wait outside 0 to 25 (Problem)." };
            responses["401"] = new JsonObject { ["description"] = "A device-signed request: presence notices are read over the runtime's local socket only (Problem with code denied)." };
        }
        else if (path == "/v1/events/{key}")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "EventEnvelope: the newest readable event with that key, or the exact Remote notification occurrence when it is still current and readable.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("EventEnvelope") } },
            };
            responses["400"] = new JsonObject { ["description"] = "An occurrence check without a paired network device." };
            responses["404"] = new JsonObject { ["description"] = "No matching readable event is kept. A superseded occurrence also returns 404." };
        }
        else if (path == "/v1/goals/{id}/next")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "NextResponse with the human text and the vericairn.next/1 document. From 0.9.7, json.steps[].waitingWork gives placed work that holds an unmet done predicate.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("NextResponse") } },
            };
        }
        else if (path is "/v1/status" or "/v1/progress" or "/v1/asks" or "/v1/goals/{id}")
        {
            var observed = new JsonObject { ["description"] = "What the runtime observed. From 0.9.2 the response adds eventsCursor, the event journal's position as of this read sealed for the reader, when the runtime keeps a journal: GET /v1/events from it leaves no gap." };
            if (path == "/v1/status")
                observed["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = StatusResponseSchema() } };
            responses["200"] = observed;
        }
        else if (path is "/v1/attention" or "/v1/attention/acknowledge")
        {
            string schema = method == "GET" ? "AttentionResponse" : "AttentionAcknowledgeResponse";
            responses["200"] = new JsonObject { ["description"] = "Principal-scoped presentation state only. Acknowledgment signs no record, never resolves or hides an item, and requires the current notice revision. A paired write is kept in the local-network ledger without requiring a presence-free signer.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference(schema) } } };
        }
        else if (path is "/v1/handoff/desktop" or "/v1/handoff/desktop/open" or "/v1/handoff/desktop/remove")
        {
            string schema = path == "/v1/handoff/desktop/remove" ? "DesktopHandoffRemoveResponse"
                : method == "GET" ? "DesktopHandoffsResponse" : "DesktopHandoffResponse";
            responses["200"] = new JsonObject { ["description"] = Summary(method, path),
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference(schema) } } };
        }
        else if (path == "/v1/decisions/basis")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "DecisionBasisResponse: the base, the head and every design document changed since the base with its content hash, or an unavailable problem. Reading writes nothing; a device-signed answer must state the basis the runtime observes when it is prepared and written.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("DecisionBasisResponse") } },
            };
        }
        else if (path == "/v1/records/prepare")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "RecordPrepareResponse: the plan, exact unsigned record, and for a cut the complete canonical rendering and its intended presence device. Preparing writes nothing.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/RecordPrepareResponse" } } },
            };
        }
        else if (path == "/v1/prompts/use" || method == "GET" && path == "/v1/prompts")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = path.EndsWith("/use", StringComparison.Ordinal) ? "PromptUseResponse: exact recorded use or a refusal; text is returned only with a successful recorded target." : "PromptsResponse: offers grouped by category with source, version and preference state; reads write nothing.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + (path.EndsWith("/use", StringComparison.Ordinal) ? "PromptUseResponse" : "PromptsResponse") } } },
            };
        }
        else if (path is "/v1/resources" or "/v1/resources/read")
        {
            string schema = path.EndsWith("/read", StringComparison.Ordinal) ? "ResourceResponse" : "ResourcesResponse";
            responses["200"] = new JsonObject
            {
                ["description"] = schema + ": estate read access is rechecked; no record, signing or write ledger. Refusals return no content.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + schema } } },
            };
        }
        else if (path is "/v1/search" or "/v1/search/index" or "/v1/search/replay" or "/v1/context/prepare" or "/v1/context/brief")
        {
            string schema = path switch
            {
                "/v1/search" => "SearchResponse", "/v1/search/index" => "SearchIndexResponse", "/v1/search/replay" => "SearchReplayResponse",
                "/v1/context/prepare" => "ContextResponse", _ => "BriefResponse",
            };
            responses["200"] = new JsonObject
            {
                ["description"] = schema + ": the complete typed result, including any refusal in its problem. This POST is a read; it authors no record, and search results are untrusted content that grants no authority.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference(schema) } },
            };
            if (path == "/v1/context/brief") responses["404"] = new JsonObject { ["description"] = "No work order has that key or id." };
        }
        else if (path is "/v1/resume")
        {
            responses["200"] = new JsonObject { ["description"] = "ResumeResponse: every difference, or an invalid-handoff problem. This POST is a read; it authors no record." };
        }
        else if (path == "/v1/estate-policies/hash")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "PolicyHashResponse: the definitionHash checked by policy approval, with only top-level basis omitted. This POST reads only its input and writes nothing.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/PolicyHashResponse" } } },
            };
            responses["422"] = new JsonObject
            {
                ["description"] = "PolicyHashResponse with an invalid problem and no definitionHash: supply a prepared policy or duty body, without a record envelope.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/PolicyHashResponse" } } },
            };
            responses["400"] = new JsonObject { ["description"] = "The request is not valid JSON or cannot bind to PolicyHashRequest." };
        }
        else if (path == "/v1/decisions/new")
        {
            foreach (string code in new[] { "200", "422" })
                responses[code] = new JsonObject
                {
                    ["description"] = "DecisionNewResponse: decision and pin receipts, or a refusal. A problem with receipts requires reconciliation before retrying.",
                    ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/DecisionNewResponse" } } },
                };
            responses["400"] = new JsonObject { ["description"] = "The request cannot bind to DecisionNewRequest." };
        }
        else if (path is "/v1/templates" or "/v1/templates/render" or "/v1/documents/new" or "/v1/documents/adopt" or "/v1/documents/{id}/sections" or "/v1/documents/{id}/sections/{section}/brief")
        {
            string schema = path switch
            {
                "/v1/templates" => "TemplatesResponse", "/v1/templates/render" => "TemplateRenderResponse", "/v1/documents/new" => "DocumentNewResponse",
                "/v1/documents/adopt" => "DocumentAdoptResponse",
                "/v1/documents/{id}/sections" => "DocumentSectionsResponse", _ => "SectionBriefResponse",
            };
            responses["200"] = new JsonObject
            {
                ["description"] = "The complete typed result, including any refusal, incomplete context or stored receipt requiring reconciliation. Inspect Problem before using it.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + schema } } },
            };
            responses.Remove("404");
        }
        else if (path.StartsWith("/v1/documents/pass/", StringComparison.Ordinal))
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "Typed response, including refusals. Inspect ok and problem; assignment receipts alongside a problem require reconciliation before retrying.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject
                { ["$ref"] = "#/components/schemas/" + (method == "GET" ? "DocumentPassResponse" : "DocumentPassAssignResponse") } } },
            };
        }
        else if (path == "/v1/documents/pin")
        {
            foreach (string code in new[] { "200", "422" })
                responses[code] = new JsonObject
                {
                    ["description"] = code == "200" ? "DocumentPinResponse: the stored record receipt and revision. A problem with a receipt requires reconciliation before retrying."
                        : "DocumentPinResponse: no record or revision, with the refusal and findings.",
                    ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/DocumentPinResponse" } } },
                };
            responses["400"] = new JsonObject { ["description"] = "The request cannot bind to DocumentPinRequest." };
        }
        else if (path == "/v1/operator/requests" && method == "GET")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "Every open request identity, with up to three delivered bodies and the rest queued in order. Reading writes nothing.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("OperatorRequestsResponse") } },
            };
        }
        else if (path == "/v1/operator/actions")
        {
            responses["200"] = new JsonObject { ["description"] = "OperatorActionsResponse: text in the selected communication settings, complete canonical JSON (vericairn.operator-actions/1), and hasErrors. Items retain their sources, reasons, waitsOn, inspection command and record-authoring commands with argument arrays and required JSON bodies; null body fields require operator input. No signing or provider access occurs." };
        }
        else if (path == "/v1/operator/record")
        {
            responses["200"] = new JsonObject { ["description"] = "OperatorRecordResponse: the signed record, retained branch and head, last recorded change and exact recovery step. Only ok with completed means the pinned merge and target checks passed.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/OperatorRecordResponse" } } } };
        }
        else if (path == "/v1/operator/unfinished")
        {
            string schema = method == "GET" ? "OperatorUnfinishedResponse" : "OperatorRecordResponse";
            responses["200"] = new JsonObject
            {
                ["description"] = method == "GET"
                    ? "OperatorUnfinishedResponse: this clone's unfinished operator action with its record, branch, head, pull request, stage, recorded merge, latest target-run observation, whether its records alone can finish it and what finishing needs; null when none. Reading writes nothing."
                    : "OperatorRecordResponse: completed when the recorded merge's target checks passed; otherwise the action is retained as it was, with what finishing it needs. Nothing is signed, branched, committed, pushed, opened or merged.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference(schema) } },
            };
        }
        else if (path == "/v1/operator/unfinished/abandon")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "OperatorRecordResponse: canceled before an outward effect could have started, or abandoned when one may have started. Existing records and effects are retained. A refusal leaves the unfinished action in place.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("OperatorRecordResponse") } },
            };
        }
        else if (path == "/v1/operator/act")
        {
            string schema = method == "GET" ? "OperatorActListResponse" : "OperatorActResponse";
            responses["200"] = new JsonObject
            {
                ["description"] = schema + ": inspect ok and problem. A chosen item that changed or is no longer ready, a list that changed with all, a dismissal of an item that is not a request, an agent or anyone but the acting operator refuses the whole act with no record. Storage interruptions retain written receipts and require reconciliation." + (method == "GET" ? " From 0.9.7 (FIX-202), held lists each item not offered with the review or state that holds it and what clears it." : string.Empty),
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference(schema) } },
            };
        }
        else if (path == "/v1/operator/answers")
        {
            string schema = method == "GET" ? "OperatorAnswerCandidatesResponse" : "OperatorAnswerResponse";
            responses["200"] = new JsonObject
            {
                ["description"] = schema + ": inspect ok and problem. A changed ask or recommendation, a changed membership with all, an agent or anyone but the operator the asks are put to refuses the whole act with no decision. Storage interruptions retain written receipts and require reconciliation.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference(schema) } },
            };
        }
        else if (path == "/v1/operator/close")
        {
            string schema = method == "GET" ? "OperatorCloseCandidatesResponse" : "OperatorCloseResponse";
            responses["200"] = new JsonObject
            {
                ["description"] = schema + ": inspect ok and problem. A changed selection, missing passing review or non-operator refuses the whole batch without acceptances. Storage interruptions retain written receipts and require reconciliation." + (method == "GET" ? " From 0.9.7 (FIX-202), held lists each step not offered with the review or state that holds it and what clears it." : string.Empty),
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + schema } } },
            };
        }
        else if (path is "/v1/pairings" or "/v1/runtime/mcp/authorize" or "/v1/pairing/hello" or "/v1/pairing/confirm" or "/v1/runtime/identity" or "/v1/runtime/certificate")
        {
            DaemonResponses(path, responses);
        }
        else if (method == "POST" && path.StartsWith("/v1/packages/", StringComparison.Ordinal))
        {
            responses["200"] = new JsonObject { ["description"] = "PackagesResponse: exact registry observations, or the original account-holder intent with its latest outcome and manual step.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/PackagesResponse" } } } };
        }
        else if (path == "/v1/runs/drill")
        {
            responses["200"] = new JsonObject { ["description"] = "StopDrillResponse: from 0.9.4, what the stop drill measured of its scratch run (the stop, the observed containment, the last write and the milliseconds from the stop to each) and the stop-drill verification it recorded; passed is false when containment did not come within the limit. A refusal is ok false with its problem and starts nothing.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/StopDrillResponse" } } } };
        }
        else if (path == "/v1/observers" || path.StartsWith("/v1/observers/", StringComparison.Ordinal))
        {
            responses["200"] = new JsonObject { ["description"] = "ObserversResponse: from 0.9.4, the automated observers declared on the runtime's machine, each with its interval, grace, latest report and state (awaiting, observing, failed, not-observing or silent) as of the runtime's clock; a refusal is ok false with its problem. Never records.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/ObserversResponse" } } } };
        }
        else if (method == "POST" && path.StartsWith("/v1/security-reports/", StringComparison.Ordinal))
        {
            responses["200"] = new JsonObject { ["description"] = "SecurityReportsResponse: the operator's view of each declared repository's latest read and each observed advisory revision by identifier, state, severity and content hash, never its text; held says whether releases wait. Any other principal receives the same refusal whatever exists.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/SecurityReportsResponse" } } } };
        }
        else if (method == "POST" && path.StartsWith("/v1/changes/", StringComparison.Ordinal))
        {
            string description = path == "/v1/changes/scan"
                ? "ChangeResponse with the whole-history scan verdict, coverage gaps, safe finding locations, and any signed aggregate observation."
                : "ChangeResponse: recorded intent, observed effect and exact-head evidence; uncertainty never authorizes retry.";
            responses["200"] = new JsonObject { ["description"] = description,
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/ChangeResponse" } } } };
        }
        else if (path == "/v1/releases/{version}/review-brief")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "ReleaseReviewBriefResponse: complete record-derived text and hash, assignment brief and Reviewer, or a typed refusal. POST rechecks the hash before recording an assignment; neither route launches a worker.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/ReleaseReviewBriefResponse" } } },
            };
        }
        else if (method == "POST" && path is "/v1/releases/withdraw" or "/v1/work/{key}/move-plan")
        {
            string schema = path == "/v1/releases/withdraw" ? "ReleaseResponse" : "WorkMovePlanResponse";
            responses["200"] = new JsonObject
            {
                ["description"] = "The complete result, including refusal findings or receipts from an interrupted batch. No records are stored on a stale preparation or validation refusal.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + schema } } },
            };
        }
        else if (method == "POST" && path.StartsWith("/v1/releases/", StringComparison.Ordinal))
        {
            responses["200"] = new JsonObject { ["description"] = path == "/v1/releases/check"
                ? "ReleaseResponse with check details and every objection; no signature, record, retained basis or dispatch."
                : "ReleaseResponse: what was recorded and what the provider showed; a problem inside when nothing could proceed.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/ReleaseResponse" } } } };
        }
        else if (method == "GET" && path == "/v1/progress/{id}")
        {
            responses["200"] = new JsonObject { ["description"] = "RequestedProgress: the agent's claim and freshness beside independent worker liveness. Overdue never stops a run.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/RequestedProgress" } } } };
        }
        else if (method == "POST" && path == "/v1/work/progress")
        {
            responses["200"] = new JsonObject { ["description"] = "WorkProgressResponse: the latest agent claim, a written record only for a completed phase, or a problem when refused.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/WorkProgressResponse" } } } };
        }
        else if (method == "POST" && path.StartsWith("/v1/runs", StringComparison.Ordinal))
        {
            responses["200"] = new JsonObject { ["description"] = path switch
            {
                "/v1/runs/prepare" => "RunResponse: status prepared and the workspace's location on the runtime's machine, with no operation and no cap; a problem inside when it was refused.",
                "/v1/runs" => "RunResponse: what was recorded and launched; a problem inside when nothing was launched.",
                "/v1/runs/reconcile" => "RunReconcileResponse: the number of open unconfined runs and each eligible run's exit observation and process liveness, or the prepared or written record for the exact batch.",
                "/v1/runs/{id}/settle" => "RunSettleResponse: the recorded settlement, or a problem explaining why recovery was refused or remains unresolved.",
                _ => "RunStopResponse: the stop's facts as observed, with any problem publishing the stop or recording its settlement.",
            } };
            if (path == "/v1/runs/{id}/settle")
                responses["200"]!["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/RunSettleResponse" } } };
            if (path == "/v1/runs/reconcile")
                responses["200"]!["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("RunReconcileResponse") } };
            responses.Remove("404");
        }
        else if (method == "POST" && path == "/v1/goals/check")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "The draft proposal's exposure, its step previews and a standing proposal's needs, or a problem. Signs, records and dispatches nothing.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = SchemaReference("GoalProposeCheckResponse") } },
            };
        }
        else if (method == "POST" && path == "/v1/goals/{id}/step/check")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "The current route and permitted changes for the flow run's next step, or a problem.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/GoalStepResponse" } } },
            };
        }
        else if (method == "POST" && path is "/v1/goals/{id}/step" or "/v1/work/takeover")
        {
            responses["200"] = new JsonObject { ["description"] = path == "/v1/work/takeover" ? "TakeoverResponse: the hand-over recorded and the stops asked; a problem inside when nothing was recorded." : "GoalStepResponse: what was recorded and started; a problem inside when nothing was dispatched." };
            responses.Remove("404");
        }
        else if (method == "POST" && path == "/v1/history/checkpoints")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "HistoryCheckpointResponse: what the checkpoint witnesses and, for adoption, anchors, with the checkpoint written unless check was asked, which signs and writes nothing.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/HistoryCheckpointResponse" } } },
            };
        }
        else if (method == "POST" && path == "/v1/estate/first-authority")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "FirstAuthorityResponse: how the estate reads its first authority and every self-admission that could be it with its evidence; with a device or an admission, the manifest change and its plan hash, written unless check was asked.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/FirstAuthorityResponse" } } },
            };
        }
        else if (method == "POST" && path != "/v1/shutdown" && path != "/v1/objects" && path != "/v1/estate/upgrade" && path != "/v1/estate/export")
        {
            responses["200"] = new JsonObject
            {
                ["description"] = "WriteOutcome with written (path, id, hash): the record was stored. An interrupted companion publication also carries a reconcile-required problem with its recovery action; retain both and never resubmit the stored record.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/WriteOutcome" } } },
            };
            responses["404"] = new JsonObject { ["description"] = "The subject named does not exist (WriteOutcome with a not-found problem)." };
            responses["422"] = new JsonObject { ["description"] = "Refused or rejected (WriteOutcome with written null and a problem; a rejection carries findings). A reconcile-required problem without written holds further writes until recovery." };
        }

        if (path is "/v1/estate/upgrade" or "/v1/estate/export" or "/v1/history/checkpoints" or "/v1/estate/first-authority")
        {
            responses["409"] = new JsonObject { ["description"] = "Not carried out (Problem)." };
        }

        if (method == "POST" && path == "/v1/objects")
        {
            responses["413"] = new JsonObject { ["description"] = "Above the object size limit (Problem)." };
        }

        if (path == "/v1/shutdown")
        {
            responses["202"] = new JsonObject { ["description"] = "The daemon will stop." };
        }

        responses["401"] ??= new JsonObject { ["description"] = "On loopback: the request is not signed by a device admitted now. On the local network: also when the device is not permitted that profile, the connection's client certificate is not one its key issued, the request names another principal, or it acts on the runtime's own machine (Problem with code denied)." };
        return responses;
    }

    /// <summary>The answers of the routes only a running daemon serves, from 0.6.0.</summary>
    private static void DaemonResponses(string path, JsonObject responses)
    {
        switch (path)
        {
            case "/v1/runtime/mcp/authorize":
                responses["200"] = new JsonObject
                {
                    ["description"] = "The one-time approval, returned only at issuance.",
                    ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/McpApprovalIssued" } } },
                };
                responses["401"] = new JsonObject { ["description"] = "Only the runtime's local socket or named pipe may issue approvals." };
                responses["409"] = new JsonObject { ["description"] = "No public MCP listener is running." };
                responses["422"] = new JsonObject { ["description"] = "The administrator, token device, principal, scope or duration was refused." };
                break;
            case "/v1/pairings":
                responses["200"] = new JsonObject { ["description"] = "PairingIssued: the code, shown once, with the principal, the profiles, the expiry, the attempts, the address and the runtime identity's fingerprint." };
                responses["409"] = new JsonObject { ["description"] = "No local-network profile is served, or too many codes wait (Problem)." };
                responses["422"] = new JsonObject { ["description"] = "Refused: an unknown principal or profile, no administrator's authority, or no admitted device of the administrator here to sign the admission (Problem)." };
                break;
            case "/v1/pairing/hello":
                responses["200"] = new JsonObject { ["description"] = "PairingChallenge: the runtime's identity, the certificate on this connection and the device record to sign, with the runtime's MAC; uses one of the code's attempts." };
                responses["401"] = new JsonObject { ["description"] = "The code is unknown, expired, used or out of attempts, or the request did not come over the local network (Problem with code denied)." };
                responses["422"] = new JsonObject { ["description"] = "A hello without a handle or a nonce (Problem)." };
                break;
            case "/v1/pairing/confirm":
                responses["200"] = new JsonObject { ["description"] = "PairingCompleted: the device record and the admission, with the runtime's MAC over the exchange." };
                responses["401"] = new JsonObject { ["description"] = "No such exchange is open, the code expired or was used, or the confirmation does not match the code (Problem with code denied); nothing is recorded." };
                responses["422"] = new JsonObject { ["description"] = "The device's signature does not verify, or the estate refused its records (Problem, with findings when rejected); nothing is recorded." };
                break;
            case "/v1/runtime/identity":
                responses["200"] = new JsonObject { ["description"] = "RuntimeIdentityProof: the identity key's signature over the estate, the certificate on this connection and the nonce." };
                responses["404"] = new JsonObject { ["description"] = "The runtime has no identity: it serves no local-network profile (Problem)." };
                responses["422"] = new JsonObject { ["description"] = "No nonce of 16 to 64 bytes (Problem)." };
                break;
            default:
                responses["200"] = new JsonObject { ["description"] = "CertificateRotated: the new certificate's fingerprint and expiry, the replaced one's, whether open connections were closed, and the new identity's fingerprint when it was replaced." };
                responses["409"] = new JsonObject { ["description"] = "The daemon serves no TLS profile, or no identity to replace (Problem)." };
                break;
        }
    }

    private static JsonObject Schemas()
    {
        JsonObject decisionNew = Object(("by", "string"), ("ask", "string"), ("statement", "string"), ("answeredAt", "string"),
            ("baseCommit", "string"), ("title", "string"), ("summary", "string"), ("synthesis", "string"),
            ("effects", "array"), ("documents", "array"), ("stake", "string"), ("affects", "array"), ("notAuthorized", "array"),
            ("decidedAt", "string"), ("expectedAsk", "string"));
        decisionNew["required"] = new JsonArray("by", "ask", "statement", "answeredAt", "baseCommit", "title", "summary", "synthesis", "effects", "documents");
        foreach (string field in new[] { "effects", "documents", "affects", "notAuthorized" })
            decisionNew["properties"]![field]!["items"] = new JsonObject { ["type"] = "string" };
        JsonObject goalProposeCheck = Required(Object(("message", "string"), ("ok", "boolean"), ("exposure", "object"),
            ("steps", "array"), ("problem", "object"), ("needs", "array")), "message", "ok");
        goalProposeCheck["properties"]!["needs"]!["items"] = SchemaReference("StandingProposalNeed");
        JsonObject revocationReport = Required(Object(("device", "string"), ("revocations", "array"), ("journalProblem", "string")),
            "device", "revocations");
        revocationReport["properties"]!["revocations"]!["items"] = SchemaReference("DeviceRevocationReach");
        JsonObject revocation = Required(Object(("id", "string"), ("hash", "string"), ("at", "string"), ("revokedAt", "string"),
            ("counts", "boolean"), ("current", "boolean"), ("observations", "array")), "id", "hash", "at", "revokedAt", "counts", "current", "observations");
        revocation["properties"]!["revokedAt"]!["nullable"] = true;
        revocation["properties"]!["observations"]!["items"] = SchemaReference("RevocationObserver");
        JsonObject writeOutcome = WithCheckpoint(Object(("written", "object"), ("problem", "object"), ("checkpoint", "object"), ("notices", "array"), ("revocationReach", "array"), ("runStops", "array")));
        writeOutcome["properties"]!["revocationReach"]!["items"] = SchemaReference("RevocationObserver");
        writeOutcome["properties"]!["runStops"]!["items"] = SchemaReference("RunStopResponse");
        writeOutcome["properties"]!["retirementProblem"] = SchemaReference("Problem");
        JsonObject policyHashRequest = Object(("body", "object"));
        policyHashRequest["required"] = new JsonArray("body");
        JsonObject policyHashResponse = Object(("definitionHash", "string"), ("problem", "object"));
        policyHashResponse["required"] = new JsonArray("definitionHash", "problem");
        policyHashResponse["properties"]!["definitionHash"]!["nullable"] = true;
        policyHashResponse["properties"]!["problem"]!["nullable"] = true;

        JsonObject operatorRecordRequest = Object(("type", "string"), ("by", "string"), ("body", "object"), ("subject", "string"),
            ("supersedes", "string"), ("product", "string"), ("waitSeconds", "integer"), ("reconciliation", "string"));
        operatorRecordRequest["required"] = new JsonArray("type", "by", "body");
        operatorRecordRequest["properties"]!["waitSeconds"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 240, ["default"] = 120 };

        JsonObject operatorFinishRequest = Object(("by", "string"), ("waitSeconds", "integer"));
        operatorFinishRequest["required"] = new JsonArray("by");
        operatorFinishRequest["properties"]!["waitSeconds"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 240, ["default"] = 120 };
        JsonObject unfinishedAction = Object(("identity", "string"), ("recordId", "string"), ("type", "string"), ("subject", "string"), ("by", "string"),
            ("record", "object"), ("branch", "string"), ("head", "string"), ("stage", "string"), ("pullRequest", "string"), ("merge", "object"),
            ("mergeCommit", "string"), ("checkStatus", "string"), ("targetObservation", "object"), ("ask", "object"), ("finishable", "boolean"),
            ("summary", "string"), ("nextStep", "string"));
        unfinishedAction["required"] = new JsonArray("identity", "recordId", "branch", "stage", "finishable", "summary", "nextStep");
        unfinishedAction["properties"]!["stage"]!["enum"] = new JsonArray("prepared", "recorded", "committed", "pushed", "opened", "merge-failed", "merge-uncertain", "merge-queued", "merged");
        JsonObject unfinishedResponse = Object(("action", "object"), ("problem", "object"));
        unfinishedResponse["properties"]!["action"] = SchemaReference("OperatorUnfinishedAction");

        JsonObject closeSelection = Object(("key", "string"), ("workOrder", "object"), ("result", "object"), ("reviews", "array"));
        closeSelection["required"] = new JsonArray("key", "workOrder", "result", "reviews");
        foreach (string member in new[] { "workOrder", "result" }) closeSelection["properties"]![member] = SchemaReference("OperatorClosePin");
        closeSelection["properties"]!["reviews"]!["items"] = SchemaReference("OperatorClosePin");
        JsonObject closeItem = (JsonObject)closeSelection.DeepClone();
        closeItem["required"] = new JsonArray("key", "workOrder", "exitQuestion", "result", "outcome", "summary", "reviews");
        foreach (string member in new[] { "exitQuestion", "outcome", "summary" }) closeItem["properties"]![member] = new JsonObject { ["type"] = "string" };
        closeItem["properties"]!["reviews"]!["items"] = SchemaReference("OperatorCloseReview");
        JsonObject closeRequest = Object(("by", "string"), ("selection", "array"), ("all", "boolean"));
        closeRequest["required"] = new JsonArray("by", "selection");
        closeRequest["properties"]!["selection"]!["items"] = SchemaReference("OperatorCloseSelection");
        closeRequest["properties"]!["all"]!["default"] = false;
        JsonObject closeCandidates = Object(("items", "array"), ("ok", "boolean"), ("problem", "object"), ("held", "array"));
        closeCandidates["properties"]!["items"]!["items"] = SchemaReference("OperatorCloseItem");
        closeCandidates["properties"]!["held"]!["items"] = SchemaReference("OperatorHeldItem");
        // From 0.9.7 (FIX-202): an item not offered, with the review or state that holds it and what clears it.
        JsonObject heldItem = Object(("id", "string"), ("kind", "string"), ("key", "string"), ("title", "string"), ("subjectType", "string"), ("subject", "object"),
            ("hold", "string"), ("reason", "string"), ("clears", "string"), ("reviews", "array"), ("localPreviewAvailable", "boolean"),
            ("nextStepKind", "string"), ("availability", "string"), ("completeReviewCommand", "string"), ("recoveryCommand", "string"));
        heldItem["properties"]!["completeReviewCommand"]!["description"] = "The signed command for a verified rendering on an eligible local daemon connection.";
        heldItem["properties"]!["recoveryCommand"]!["description"] = "The applicable command to recover an interrupted hold with current operator authority.";
        heldItem["required"] = new JsonArray("id", "kind", "title", "subjectType", "subject", "hold", "reason", "clears", "reviews");
        heldItem["properties"]!["hold"]!["enum"] = new JsonArray("outcome", "unreviewed", "review", OperatorHeldItem.EffectReview, OperatorHeldItem.EffectResume, OperatorHeldItem.EffectUnavailable, OperatorHeldItem.EffectReconcile, OperatorHeldItem.SeparateCommand);
        heldItem["properties"]!["hold"]!["description"] = "The reason this action is held. For separate-command, follow the command in clears to complete the item separately.";
        heldItem["properties"]!["nextStepKind"]!["enum"] = new JsonArray("command", "guidance");
        heldItem["properties"]!["subject"] = SchemaReference("OperatorClosePin");
        heldItem["properties"]!["reviews"]!["items"] = SchemaReference("OperatorActReview");
        JsonObject closeResponse = Object(("written", "array"), ("ok", "boolean"), ("problem", "object"));
        closeResponse["properties"]!["written"]!["items"] = Object(("path", "string"), ("id", "string"), ("hash", "string"));

        JsonObject answerSelection = Object(("ask", "object"), ("recommendation", "string"));
        answerSelection["required"] = new JsonArray("ask", "recommendation");
        answerSelection["properties"]!["ask"] = SchemaReference("OperatorClosePin");
        JsonObject answerItem = Object(("ask", "object"), ("to", "string"), ("recommendation", "string"), ("recommendationHash", "string"), ("question", "string"),
            ("consequence", "string"), ("options", "array"), ("state", "string"), ("subjectEvidence", "array"));
        answerItem["required"] = new JsonArray("ask", "to", "recommendation", "recommendationHash", "question", "consequence", "options", "state");
        answerItem["properties"]!["ask"] = SchemaReference("OperatorClosePin");
        answerItem["properties"]!["options"]!["items"] = new JsonObject { ["type"] = "string" };
        answerItem["properties"]!["subjectEvidence"]!["items"] = new JsonObject { ["type"] = "string" };
        JsonObject answerRequest = Object(("by", "string"), ("selection", "array"), ("all", "boolean"), ("stake", "string"));
        answerRequest["required"] = new JsonArray("by", "selection");
        answerRequest["properties"]!["selection"]!["items"] = SchemaReference("OperatorAnswerSelection");
        answerRequest["properties"]!["all"]!["default"] = false;
        answerRequest["properties"]!["stake"]!["enum"] = new JsonArray("low", "medium", "high", "critical");
        answerRequest["properties"]!["stake"]!["default"] = "low";
        JsonObject answerCandidates = Object(("items", "array"), ("ok", "boolean"), ("problem", "object"));
        answerCandidates["properties"]!["items"]!["items"] = SchemaReference("OperatorAnswerItem");
        JsonObject answerResponse = Object(("act", "string"), ("written", "array"), ("ok", "boolean"), ("problem", "object"));
        answerResponse["properties"]!["written"]!["items"] = Object(("path", "string"), ("id", "string"), ("hash", "string"));

        JsonObject actItem = Object(("id", "string"), ("kind", "string"), ("by", "string"), ("title", "string"), ("records", "string"), ("recordType", "string"),
            ("subjectType", "string"), ("subject", "object"), ("basis", "array"), ("self", "boolean"), ("dismissable", "boolean"), ("question", "string"),
            ("recommendation", "string"), ("recommendationHash", "string"), ("reviews", "array"), ("key", "string"),
            ("subjectEvidence", "array"), ("publicationDestination", "string"));
        actItem["properties"]!["subjectEvidence"]!["description"] = "For an answer, evidence shown from the ask's exact pinned subject.";
        actItem["properties"]!["subjectEvidence"]!["items"] = new JsonObject { ["type"] = "string" };
        actItem["properties"]!["publicationDestination"]!["description"] = "The publication's intended destination. The signing choice supplies the observed link.";
        actItem["properties"]!["reviews"]!["items"] = SchemaReference("OperatorActReview");
        actItem["required"] = new JsonArray("id", "kind", "by", "title", "records", "recordType", "subjectType", "subject", "basis", "self", "dismissable");
        actItem["properties"]!["kind"]!["enum"] = new JsonArray("close", "answer", "goal-acceptance", "release-acceptance", "milestone-acceptance", "milestone-result-acceptance", "request");
        actItem["properties"]!["subject"] = SchemaReference("OperatorClosePin");
        actItem["properties"]!["basis"]!["items"] = SchemaReference("OperatorClosePin");
        JsonObject actList = Object(("by", "string"), ("items", "array"), ("ok", "boolean"), ("problem", "object"), ("held", "array"), ("exactReview", "object"));
        actList["properties"]!["items"]!["items"] = SchemaReference("OperatorActItem");
        actList["properties"]!["held"]!["items"] = SchemaReference("OperatorHeldItem");
        actList["properties"]!["exactReview"] = SchemaReference("OperatorHeldReview");
        JsonObject exactReview = Object(("request", "object"), ("effect", "object"), ("hash", "string"), ("rendering", "object"));
        exactReview["properties"]!["request"] = SchemaReference("OperatorClosePin");
        exactReview["properties"]!["effect"] = SchemaReference("OperatorClosePin");
        exactReview["required"] = new JsonArray("request", "effect", "hash", "rendering");
        JsonObject actChoice = Object(("item", "string"), ("choice", "string"), ("subject", "object"), ("basis", "array"), ("recommendationHash", "string"), ("reason", "string"), ("link", "string"));
        actChoice["properties"]!["link"]!["description"] = "The observed link, required only when signing a publication request as done.";
        actChoice["properties"]!["link"]!["minLength"] = 1;
        actChoice["properties"]!["link"]!["maxLength"] = 2000;
        actChoice["required"] = new JsonArray("item", "choice", "subject", "basis");
        actChoice["properties"]!["choice"]!["enum"] = new JsonArray("sign", "wait", "dismiss");
        actChoice["properties"]!["subject"] = SchemaReference("OperatorClosePin");
        actChoice["properties"]!["basis"]!["items"] = SchemaReference("OperatorClosePin");
        JsonObject actRequest = Object(("by", "string"), ("choices", "array"), ("all", "boolean"), ("stake", "string"));
        actRequest["required"] = new JsonArray("by", "choices");
        actRequest["properties"]!["choices"]!["items"] = SchemaReference("OperatorActChoice");
        actRequest["properties"]!["all"]!["default"] = false;
        actRequest["properties"]!["stake"]!["enum"] = new JsonArray("low", "medium", "high", "critical");
        actRequest["properties"]!["stake"]!["default"] = "low";
        JsonObject actReceipt = Object(("item", "string"), ("choice", "string"), ("record", "object"));
        actReceipt["properties"]!["record"] = Object(("path", "string"), ("id", "string"), ("hash", "string"));
        JsonObject actResponse = Object(("act", "string"), ("written", "array"), ("ok", "boolean"), ("problem", "object"));
        actResponse["properties"]!["written"]!["items"] = SchemaReference("OperatorActReceipt");
        JsonObject reconcileRequest = Object(("by", "string"), ("settlements", "array"), ("presenceDevice", "string"));
        reconcileRequest["properties"]!["settlements"]!["items"] = new JsonObject { ["type"] = "string" };
        JsonObject reconcileResponse = Object(("by", "string"), ("runs", "array"), ("openRuns", "integer"), ("written", "object"), ("problem", "object"), ("ok", "boolean"));
        reconcileResponse["properties"]!["runs"]!["items"] = SchemaReference("RunReconcileItem");
        reconcileResponse["properties"]!["prepared"] = SchemaReference("RecordPrepared");


        JsonObject requestWrite = Object(("by", "string"), ("body", "object"), ("subject", "string"), ("supersedes", "string"), ("expected", "string"));
        requestWrite["required"] = new JsonArray("by", "body", "subject");
        JsonObject requestCarry = Object(("by", "string"), ("expected", "string"), ("body", "object"), ("subject", "string"));
        requestCarry["required"] = new JsonArray("by", "expected", "body", "subject");
        JsonObject requestWords = Object(("by", "string"), ("statement", "string"), ("source", "string"), ("at", "string"));
        requestWords["required"] = new JsonArray("by", "statement", "source", "at");
        JsonObject requestClose = Object(("by", "string"), ("expected", "string"), ("reason", "string"), ("link", "string"), ("evidence", "array"), ("operatorWords", "object"));
        requestClose["required"] = new JsonArray("by");
        requestClose["properties"]!["operatorWords"] = SchemaReference("OperatorRequestWords");
        requestClose["properties"]!["evidence"]!["items"] = Object(("summary", "string"), ("hash", "string"), ("location", "string"));
        requestClose["properties"]!["evidence"]!["items"]!["required"] = new JsonArray("summary");

        JsonObject workNewRequest = Object(("by", "string"), ("key", "string"), ("title", "string"), ("intent", "string"),
            ("scope", "array"), ("exitQuestion", "string"), ("deliverables", "array"), ("kind", "string"), ("after", "array"), ("inputs", "array"), ("fromPossibility", "string"));
        // From 0.9.4 (GOAL-08), a possibility's draft supplies what the request leaves out, so only the author is required of every request.
        workNewRequest["required"] = new JsonArray("by");
        workNewRequest["properties"]!["fromPossibility"]!["description"] = "From 0.9.4: an open possibility to adopt; its draft work order supplies the fields left out, and its adopting revision is stored with the work order. Without it, key, title, intent, scope, exitQuestion and deliverables are required.";
        workNewRequest["properties"]!["kind"]!["default"] = "ordinary";
        foreach (string field in new[] { "scope", "deliverables", "after", "inputs" })
            workNewRequest["properties"]![field]!["items"] = new JsonObject { ["type"] = "string" };
        workNewRequest["properties"]!["inputs"]!["description"] = "Input references as type:id; omitted means an empty list.";
        workNewRequest["properties"]!["after"]!["description"] = "Work-order record ids this work starts after; omitted means no dependencies.";

        JsonObject releaseResponse = Object(("identity", "string"), ("status", "string"), ("message", "string"), ("ok", "boolean"), ("operation", "object"), ("candidate", "object"), ("release", "object"), ("releaseId", "string"), ("run", "string"), ("pending", "string"), ("publish", "string"), ("publishedAt", "string"), ("url", "string"), ("problem", "object"), ("policies", "object"), ("basisEvidence", "array"), ("check", "object"), ("checkpoint", "object"));
        releaseResponse["properties"]!["checkpoint"] = new JsonObject { ["$ref"] = "#/components/schemas/TriggeredCheckpoint" };
        releaseResponse["properties"]!["recovery"] = new JsonObject { ["$ref"] = "#/components/schemas/ReleaseRecovery" };
        releaseResponse["properties"]!["check"] = new JsonObject { ["$ref"] = "#/components/schemas/ReleaseCheckDetails" };
        JsonObject triggeredCheckpoint = Required(Object(("trigger", "string"), ("written", "object"), ("skipped", "string")), "trigger");
        triggeredCheckpoint["properties"]!["problem"] = SchemaReference("Problem");
        JsonObject releaseCheck = Object(("commit", "string"), ("expected", "string"), ("clientBuild", "string"), ("runtimeBuild", "string"), ("basisBytes", "integer"), ("objections", "array"));
        releaseCheck["properties"]!["objections"]!["items"] = new JsonObject { ["$ref"] = "#/components/schemas/ReleaseObjection" };
        JsonObject releaseSubmit = Object(("product", "string"), ("version", "string"), ("repository", "string"), ("by", "string"), ("ref", "string"), ("workflow", "string"), ("reconciliation", "string"), ("provider", "string"), ("settings", "object"), ("commit", "string"), ("expected", "string"), ("clientBuild", "string"), ("line", "string"), ("channel", "string"), ("endOfSupport", "string"), ("backportOf", "object"), ("securityReportsUnread", "boolean"));
        releaseSubmit["properties"]!["line"]!["pattern"] = "^[a-z0-9][a-z0-9.-]{0,39}$";
        releaseSubmit["properties"]!["channel"]!["enum"] = new JsonArray("stable", "lts", "prerelease", "nightly");
        releaseSubmit["properties"]!["endOfSupport"]!["format"] = "date-time";
        JsonObject backport = Object(("id", "string"), ("hash", "string"));
        backport["required"] = new JsonArray("id", "hash");
        backport["additionalProperties"] = false;
        releaseSubmit["properties"]!["backportOf"] = backport;

        JsonObject upgradeRequest = Object(("version", "string"), ("by", "string"), ("check", "boolean"), ("from", "string"),
            ("clientBuild", "string"), ("line", "string"), ("channel", "string"), ("confirmCheckedChangeInventory", "string"));
        upgradeRequest["properties"]!["confirmCheckedChangeInventory"]!["description"] = "The digest shown by the checked-change inventory preview, with the same product head choices and declaration removals.";
        upgradeRequest["properties"]!["excludeCheckedChangeHeads"] = Strings("Revision IDs of proposed product heads that arrived after the pin moved.");
        upgradeRequest["properties"]!["includeCheckedChangeHeads"] = Strings("Revision IDs of product heads with a later claimed time that were held when the pin moved.");
        upgradeRequest["properties"]!["removeCheckedChangeDeclarations"] = Strings("Revision IDs of legacy product heads relinquishing a shared repository declaration during recovery.");

        JsonObject progressRequest = Object(("attempt", "string"), ("by", "string"), ("phase", "string"), ("note", "string"), ("completed", "boolean"));
        progressRequest["properties"]!["progress"] = ProgressSchemas.Value();
        progressRequest["properties"]!["statusText"] = ProgressSchemas.StatusText();
        JsonObject progressClaim = Object(("attempt", "string"), ("by", "string"), ("phase", "string"), ("note", "string"), ("at", "string"), ("completed", "boolean"), ("record", "string"));
        progressClaim["properties"]!["progress"] = ProgressSchemas.Value();
        progressClaim["properties"]!["statusText"] = ProgressSchemas.StatusText();
        DescribeWireNulls<WorkProgressClaim>(progressClaim);
        // Both claim references point to fields that can contain null. OpenAPI 3.0 reads nullability on the referenced type.
        progressClaim["nullable"] = true;
        JsonObject progressResponse = Object(("claim", "object"), ("written", "object"), ("problem", "object"), ("ok", "boolean"));
        progressResponse["properties"]!["claim"] = new JsonObject { ["$ref"] = "#/components/schemas/WorkProgressClaim" };
        JsonObject companionPage = Object(("number", "integer"), ("total", "integer"), ("items", "array"));
        companionPage["properties"]!["items"]!["items"] = SchemaReference("CompanionPageItem");
        JsonObject companionResponse = Object(("version", "integer"), ("status", "string"), ("currentness", "string"), ("completeness", "string"), ("audience", "string"), ("snapshot", "string"), ("commit", "string"), ("generator", "object"), ("sources", "array"), ("inputDigest", "string"), ("contentHash", "string"), ("text", "string"), ("reason", "string"));
        companionResponse["properties"]!["page"] = new JsonObject { ["type"] = "object", ["nullable"] = true, ["allOf"] = new JsonArray(SchemaReference("CompanionPage")) };
        JsonObject attentionRequest = Object(("by", "string"), ("kind", "string"), ("subjectType", "string"), ("subjectId", "string"), ("expected", "string"));
        attentionRequest["required"] = new JsonArray("by", "kind", "subjectType", "subjectId", "expected");
        JsonObject attentionResponse = Object(("principal", "string"), ("asOf", "string"), ("items", "array"));
        attentionResponse["properties"]!["items"]!["items"] = SchemaReference("AttentionNotice");
        attentionResponse["properties"]!["eventsCursor"] = new JsonObject { ["type"] = "string", ["nullable"] = true, ["description"] = "The event journal's position as of this read, sealed for the reader (0.9.2); absent when the runtime keeps no journal." };
        attentionResponse["properties"]!["retainedMissedReminderKeys"] = new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["type"] = "string" },
            ["description"] = "Event keys for missed-window alerts the runtime still retains for this principal, including alerts temporarily absent from items, such as during a goal pause. "
                + "An empty list means no missed-alert keys are retained for the principal. The field is omitted if there is no event cursor or any retained missed alert has a subject or source the principal cannot read. "
                + "Clients can use the list to prune local missed-alert claims and keep those claims when the field is omitted.",
        };
        JsonObject acknowledgment = Object(("item", "object"), ("problem", "object"), ("ok", "boolean"));
        acknowledgment["properties"]!["item"] = new JsonObject { ["type"] = "object", ["nullable"] = true, ["allOf"] = new JsonArray(SchemaReference("AttentionNotice")) };
        acknowledgment["properties"]!["problem"] = new JsonObject { ["type"] = "object", ["nullable"] = true, ["allOf"] = new JsonArray(SchemaReference("Problem")) };
        JsonObject attentionNotice = Object(("kind", "string"), ("subject", "string"), ("why", "string"), ("state", "string"), ("asOf", "string"), ("nextAction", "string"), ("subjectType", "string"), ("subjectId", "string"), ("revision", "string"), ("acknowledgedAt", "string"), ("key", "string"), ("attentionState", "string"), ("target", "object"),
            ("nextActionKind", "string"), ("availability", "string"));
        attentionNotice["properties"]!["nextActionKind"]!["enum"] = new JsonArray("command", "guidance");
        attentionNotice["properties"]!["acknowledgedAt"]!["nullable"] = true;
        JsonObject attentionTarget = Object(("type", "string"), ("id", "string"), ("hash", "string"));
        attentionTarget["nullable"] = true;
        attentionTarget["properties"]!["hash"]!["nullable"] = true;
        attentionNotice["properties"]!["target"] = attentionTarget;
        JsonObject policyAttention = Object(("finding", "object"), ("origin", "string"), ("operator", "array"));
        policyAttention["nullable"] = true;
        policyAttention["description"] = "Optional exact PolicyFindingDto, including its basis digest and time, with the time origin and OperatorDutyDto preparation and linked asks for this principal. The policy read carries the full basis inventory. Missing on older runtimes; no approval or completion is inferred from a notice.";
        attentionNotice["properties"]!["policy"] = policyAttention;
        JsonObject reminder = Object(("occurrence", "string"), ("kind", "string"), ("opening", "string"), ("closing", "string"),
            ("zone", "string"), ("due", "string"), ("eventKey", "string"), ("deliverable", "boolean"), ("attempts", "array"));
        reminder["nullable"] = true;
        reminder["properties"]!["attempts"]!["items"] = new JsonObject { ["type"] = "string" };
        attentionNotice["properties"]!["reminder"] = reminder;
        JsonObject askAttention = Object(("question", "string"), ("recommendation", "string"), ("queued", "integer"), ("subject", "string"));
        askAttention["nullable"] = true;
        askAttention["required"] = new JsonArray("question", "recommendation");
        askAttention["description"] = "The exact delivered ask's question and recommendation. Absent on other notices and older runtimes.";
        askAttention["properties"]!["queued"]!["description"] = "The number of additional asks waiting for the recipient. Omitted when none are queued.";
        askAttention["properties"]!["subject"]!["description"] = "The subject as it is named for the recipient, when the ask has a subject.";
        attentionNotice["properties"]!["ask"] = askAttention;
        JsonObject changeResponse = Object(("identity", "string"), ("status", "string"), ("message", "string"), ("ok", "boolean"),
            ("operation", "object"), ("observation", "object"), ("ask", "object"), ("pullRequest", "string"), ("head", "string"),
            ("mergeCommit", "string"), ("checkStatus", "string"), ("audit", "object"), ("auditAsk", "object"), ("problem", "object"),
            ("historyFindings", "array"));
        changeResponse["properties"]!["historyFindings"]!["description"] = "Each finding's source object, kind of place, and rule. Present when the history scan finds material to review. In a repository recorded as public they do not hold a push, unless its branch has one that the target does not have.";
        changeResponse["properties"]!["historyFindings"]!["items"] = SchemaReference("HistoryScanFinding");
        return new JsonObject
        {
            ["AttentionAcknowledgeRequest"] = attentionRequest,
            ["AttentionResponse"] = attentionResponse,
            ["EventReference"] = EventReferenceSchema(),
            ["EventEnvelope"] = EventEnvelopeSchema(),
            ["EventsResponse"] = EventsResponseSchema(),
            ["EventSelectRequest"] = EventSelectRequestSchema(),
            ["EventSelectResponse"] = EventSelectResponseSchema(),
            ["PresencePromptsRequest"] = PresencePromptsRequestSchema(),
            ["PresenceRegisterRequest"] = Object(("principal", "string"), ("label", "string"), ("roles", "array"), ("capacity", "integer"), ("leaseSeconds", "integer")),
            ["PresenceLease"] = Object(("lease", "string"), ("session", "string"), ("principal", "string"), ("label", "string"), ("roles", "array"), ("capacity", "integer"), ("leaseSeconds", "integer"), ("heartbeatSeconds", "integer"), ("registeredAt", "string"), ("expiresAt", "string")),
            ["PresenceLeaseResponse"] = Object(("lease", "object"), ("message", "string"), ("problem", "object"), ("ok", "boolean")),
            ["PresenceEntry"] = Object(("session", "string"), ("principal", "string"), ("label", "string"), ("roles", "array"), ("capacity", "integer"), ("state", "string"), ("registeredAt", "string"), ("renewedAt", "string"), ("expiresAt", "string"), ("holds", "array"), ("asks", "array")),
            ["PresenceResponse"] = Object(("sessions", "array"), ("asOf", "string"), ("problem", "object")),
            ["PresencePromptsResponse"] = PresencePromptsResponseSchema(),
            ["PresenceNotice"] = PresenceNoticeSchema(),
            ["PresenceSignature"] = Required(Object(("type", "string"), ("key", "string"), ("purpose", "string")), "type", "key", "purpose"),
            ["PresenceSessionNotice"] = PresenceSessionNoticeSchema(),
            ["PresenceEntryDescription"] = PresenceEntryDescriptionSchema(),
            ["AttentionAcknowledgeResponse"] = acknowledgment,
            ["AttentionNotice"] = attentionNotice,
            ["CompanionRequest"] = Object(("generator", "string"), ("selection", "string"), ("revision", "string"), ("snapshot", "string"), ("page", "integer"), ("field", "string"), ("index", "string"), ("audience", "string"), ("contract", "integer"), ("declaration", "string"), ("commit", "string")),
            ["CompanionCompareRequest"] = Object(("selection", "string"), ("commit", "string"), ("audience", "string")),
            ["CompanionsResponse"] = Object(("version", "integer"), ("status", "string"), ("snapshot", "string"), ("manifestSnapshot", "string"), ("coverage", "array"), ("generators", "array"), ("destinations", "array"), ("reason", "string")),
            ["CompanionResponse"] = companionResponse,
            ["CompanionPage"] = companionPage,
            ["CompanionPageItem"] = Object(("revision", "string"), ("hash", "string"), ("recordType", "string"), ("title", "string")),
            ["CompanionComparison"] = Object(("version", "integer"), ("status", "string"), ("currentness", "string"), ("snapshot", "string"), ("commit", "string"), ("differences", "array"), ("problems", "array")),
            ["CompanionSource"] = Object(("kind", "string"), ("identity", "string"), ("hash", "string"), ("path", "string"), ("repository", "string"), ("recordType", "string"), ("at", "string"), ("current", "boolean"), ("bytes", "integer")),
            ["PolicyChangeRequest"] = Object(("by", "string"), ("body", "object"), ("expected", "string")),
            ["PolicyHashRequest"] = policyHashRequest,
            ["PolicyHashResponse"] = policyHashResponse,
            ["WritingExceptionRemoveRequest"] = Object(("by", "string"), ("expected", "string"), ("reason", "string"), ("basis", "object")),
            ["WorkPlaceRequest"] = Object(("by", "string"), ("expected", "string"), ("expectedSelection", "string"), ("releasePlan", "string"), ("backlog", "string")),
            ["CommunicationSetRequest"] = Object(("by", "string"), ("scope", "string"), ("values", "object"), ("recipient", "string"), ("assignment", "string"), ("expected", "string"), ("authority", "string"), ("basis", "string")),
            ["PromptSaveRequest"] = Object(("by", "string"), ("definition", "object"), ("expected", "string")),
            ["PromptPreferenceRequest"] = Object(("by", "string"), ("prompt", "string"), ("favorite", "boolean"), ("hidden", "boolean"), ("disabled", "boolean"), ("expected", "string")),
            ["PromptCopyRequest"] = Object(("by", "string"), ("prompt", "string"), ("expected", "string"), ("key", "string")),
            ["PromptSelection"] = Object(("prompt", "string"), ("expected", "string"), ("values", "object")),
            ["PromptUseRequest"] = Object(("by", "string"), ("selection", "object"), ("assignment", "object"), ("run", "object"), ("ask", "string"), ("favor", "boolean")),
            ["PromptsResponse"] = Object(("prompts", "array"), ("problem", "object")),
            ["ResourceRequest"] = Object(("kind", "string"), ("key", "string"), ("maxBytes", "integer"), ("recipient", "string"), ("assignment", "string"), ("form", "string"), ("estate", "string"), ("forSubscription", "boolean")),
            ["ResourceEntry"] = Object(("name", "string"), ("description", "string"), ("mimeType", "string"), ("request", "object")),
            ["ResourcesResponse"] = Object(("estate", "string"), ("resources", "array"), ("problem", "object")),
            ["ResourceResponse"] = Object(("content", "string"), ("mimeType", "string"), ("hash", "string"), ("sourceHash", "string"), ("problem", "object")),
            ["PromptUseResponse"] = Object(("ok", "boolean"), ("text", "string"), ("written", "object"), ("run", "object"), ("problem", "object")),
            ["CommunicationDelegateRequest"] = Object(("by", "string"), ("recipient", "string"), ("grantee", "string"), ("scope", "string"), ("assignment", "string"), ("status", "string"), ("expected", "string"), ("expires", "string")),
            ["CommunicationProfile"] = Object(("recipient", "string"), ("assignment", "string"), ("fields", "object"), ("revisions", "array"), ("conflicts", "array"), ("observedAt", "string"), ("revisionHash", "string"), ("unavailable", "string"), ("template", "object"), ("availability", "object"), ("quietHours", "object"), ("availabilityNow", "object")),
            ["EstateObserveRequest"] = Object(("by", "string")),
            ["DesktopHandoffRequest"] = Object(("by", "string"), ("requestId", "string"), ("subject", "object"), ("task", "string"), ("reason", "string"), ("draft", "string"), ("evidence", "array")),
            ["DesktopHandoffOpenRequest"] = Object(("by", "string"), ("id", "string")),
            ["DesktopHandoffRemoveRequest"] = Object(("by", "string"), ("id", "string")),
            ["DesktopHandoffRemoveResponse"] = Object(("removed", "boolean"), ("problem", "object")),
            ["DesktopHandoff"] = Object(("id", "string"), ("estate", "string"), ("node", "string"), ("by", "string"), ("subject", "object"), ("task", "string"), ("reason", "string"), ("draft", "string"), ("evidence", "array"), ("preparedAt", "string"), ("openedAt", "string"), ("subjectState", "string"), ("subjectStatus", "string"), ("expiresAt", "string"), ("preparedByDevice", "string"), ("openedByDevice", "string")),
            ["DesktopHandoffsResponse"] = Object(("handoffs", "array"), ("problem", "object")),
            ["DesktopHandoffResponse"] = Object(("handoff", "object"), ("problem", "object")),
            ["HandoffPackage"] = Object(("hash", "string"), ("bytes", "integer"), ("payload", "object")),
            ["RecordPrepareResponse"] = Object(("ok", "boolean"), ("prepared", "object"), ("problem", "object")),
            ["RecordPrepared"] = Object(("plan", "string"), ("id", "string"), ("at", "string"), ("hash", "string"), ("expiresAt", "string"), ("record", "object"), ("cutRendering", "object"), ("signingDevice", "string")),
            ["SignedRecordRequest"] = Object(("plan", "string"), ("signature", "string"), ("device", "string"), ("renderedHash", "string")),
            ["NewRecordRequest"] = Object(("type", "string"), ("by", "string"), ("body", "object"), ("subject", "string"), ("supersedes", "string"), ("at", "string"), ("id", "string"), ("expected", "string"), ("signingDevice", "string"), ("fromRun", "boolean")),
            ["WorkNewRequest"] = workNewRequest,
            ["AssignRequest"] = Object(("workOrder", "string"), ("contributor", "string"), ("by", "string"), ("brief", "object"), ("note", "string"), ("prompt", "object"), ("repository", "string")),
            ["OverlapPreviewRequest"] = Object(("brief", "object"), ("repository", "string")),
            ["OverlapResponse"] = Object(("text", "string"), ("json", "object")),
            ["GoalDueResponse"] = Object(("text", "string"), ("json", "object")),
            ["AttemptRequest"] = Object(("assignment", "string"), ("by", "string"), ("workspace", "string"), ("note", "string"), ("at", "string")),
            ["WorkProgressRequest"] = progressRequest,
            ["WorkProgressClaim"] = progressClaim,
            ["RequestedProgress"] = RequestedProgressSchema(),
            ["WorkProgressResponse"] = progressResponse,
            ["ResultRequest"] = Object(("attempt", "string"), ("by", "string"), ("body", "object"), ("expected", "string")),
            ["ResultReviewRequest"] = Object(("result", "string"), ("by", "string"), ("body", "object"), ("expected", "string")),
            ["AmendRequest"] = Object(("assignment", "string"), ("by", "string"), ("body", "object")),
            ["StandingOutputRequest"] = Object(("by", "string"), ("assignment", "string"), ("kind", "string"), ("body", "object")),
            ["DeviceCreateRequest"] = Object(("principal", "string"), ("name", "string"), ("custody", "string"), ("profiles", "array"), ("presence", "boolean"), ("purpose", "string")),
            ["AdmitRequest"] = Object(("device", "string"), ("by", "string"), ("note", "string"), ("recovery", "string"), ("passphrase", "string")),
            ["DeviceRenameRequest"] = Object(("device", "string"), ("name", "string")),
            ["DeviceRotateRequest"] = Object(("device", "string"), ("custody", "string"), ("presence", "boolean")),
            ["RevokeRequest"] = Object(("device", "string"), ("by", "string"), ("reason", "string"), ("recovery", "string"), ("passphrase", "string")),
            ["DocumentReviewRequest"] = Object(("by", "string"), ("outcome", "string"), ("summary", "string"), ("findings", "array"), ("commit", "string"), ("independence", "string"), ("sections", "array")),
            ["DecisionNewRequest"] = decisionNew,
            ["DecisionNewResponse"] = Object(("written", "object"), ("pins", "array"), ("problem", "object"), ("ok", "boolean")),
            ["DecisionBasisResponse"] = Object(("ok", "boolean"), ("baseCommit", "string"), ("head", "string"), ("documents", "array"), ("problem", "object")),
            ["DecisionBasisDocument"] = Object(("path", "string"), ("hash", "string")),
            ["DocumentNewRequest"] = Object(("by", "string"), ("template", "object"), ("path", "string"), ("title", "string"), ("options", "object"), ("scope", "object"), ("overrides", "array"), ("level", "string")),
            ["DocumentNewResponse"] = Object(("declaration", "object"), ("path", "string"), ("contentHash", "string"), ("problem", "object"), ("ok", "boolean")),
            ["DocumentAdoptRequest"] = Object(("by", "string"), ("template", "object"), ("path", "string"), ("expectedContentHash", "string"), ("expectedDeclaration", "string"), ("title", "string"), ("options", "object"), ("scope", "object"), ("overrides", "array"), ("level", "string"), ("preview", "boolean"), ("includeRegions", "boolean")),
            ["DocumentAdoptResponse"] = Object(("declaration", "object"), ("contentHash", "string"), ("proposedDeclaration", "object"), ("migrationRequired", "boolean"), ("migrationBasis", "string"), ("migrationPreview", "string"), ("retainedPins", "array"), ("problem", "object"), ("templateContent", "string"), ("preparedContent", "string"), ("pin", "object"), ("ok", "boolean")),
            ["TemplatesResponse"] = Object(("templates", "array"), ("problem", "object")),
            ["PresentationTemplateUse"] = Object(("template", "object"), ("adoption", "object"), ("depth", "string")),
            ["TemplateRenderRequest"] = Object(("template", "object"), ("subject", "object"), ("depth", "string"), ("authored", "object"), ("explanation", "string"), ("maxBytes", "integer"), ("candidate", "string"), ("adoption", "object"), ("contextPins", "array")),
            ["TemplateRenderResponse"] = Object(("use", "object"), ("text", "string"), ("hash", "string"), ("bytes", "integer"), ("checks", "array"), ("problem", "object")),
            ["TemplateDto"] = Object(("pin", "object"), ("definition", "object")),
            ["TemplatePinDto"] = Object(("id", "string"), ("version", "string"), ("hash", "string")),
            ["TemplateRecordReference"] = Object(("type", "string"), ("id", "string"), ("hash", "string")),
            ["TemplateSourceDto"] = Object(("id", "string"), ("kind", "string"), ("identity", "string"), ("hash", "string"), ("bytes", "integer"), ("content", "string"), ("status", "string"), ("records", "array")),
            ["TemplateCheckDto"] = Object(("id", "string"), ("outcome", "string"), ("summary", "string")),
            ["TemplateSectionDto"] = Object(("id", "string"), ("state", "string"), ("required", "boolean"), ("requiredFidelity", "string"), ("contentHash", "string"), ("sourceDigest", "string"), ("writer", "string"), ("review", "string"), ("definition", "object"), ("sources", "array"), ("checks", "array"), ("cohesion", "array"), ("reasons", "array")),
            ["TemplateBriefDto"] = Object(("declaration", "string"), ("declarationHash", "string"), ("template", "object"), ("section", "string"), ("purpose", "string"), ("role", "string"), ("roleBrief", "string"), ("fidelity", "string"), ("quality", "object"), ("options", "object"), ("sources", "array"), ("cohesion", "array"), ("bytes", "integer"), ("complete", "boolean"), ("problem", "string")),
            ["DocumentSectionReview"] = Object(("id", "string"), ("outcome", "string"), ("fidelity", "string"), ("judgments", "array")),
            ["DocumentSectionJudgment"] = Object(("rule", "string"), ("verdict", "string"), ("summary", "string"), ("evidence", "array")),
            ["DocumentSectionsResponse"] = Object(("declaration", "string"), ("path", "string"), ("sections", "array"), ("problem", "object")),
            ["SectionBriefResponse"] = Object(("brief", "object"), ("problem", "object"), ("presentation", "object")),
            ["DocumentPassPin"] = Object(("id", "string"), ("hash", "string")),
            ["DocumentPassAssignRequest"] = new JsonObject
            {
                ["type"] = "object", ["required"] = new JsonArray("by", "reviewer", "key", "release", "documents"),
                ["properties"] = new JsonObject
                {
                    ["by"] = new JsonObject { ["type"] = "string" }, ["reviewer"] = new JsonObject { ["type"] = "string" }, ["key"] = new JsonObject { ["type"] = "string" },
                    ["release"] = new JsonObject { ["$ref"] = "#/components/schemas/DocumentPassPin" },
                    ["documents"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["items"] = new JsonObject { ["$ref"] = "#/components/schemas/DocumentPassPin" } },
                },
            },
            ["DocumentPassResponse"] = Object(("version", "string"), ("release", "object"), ("previous", "object"), ("product", "string"), ("commit", "string"), ("documents", "array"), ("records", "array"), ("updates", "array"), ("notes", "array"), ("problem", "object"), ("ok", "boolean")),
            ["DocumentPassAssignResponse"] = Object(("written", "array"), ("problem", "object"), ("ok", "boolean")),
            ["DocumentPinRequest"] = new JsonObject
            {
                ["type"] = "object", ["required"] = new JsonArray("path", "by", "summary"),
                ["properties"] = new JsonObject
                {
                    ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Normalized file path under design/ or docs/ in the runtime's estate repository." },
                    ["by"] = new JsonObject { ["type"] = "string", ["description"] = "Authoring principal id." },
                    ["summary"] = new JsonObject { ["type"] = "string" },
                    ["title"] = new JsonObject { ["type"] = "string", ["nullable"] = true, ["description"] = "Defaults to the current title or the first pin's file name without extension." },
                    ["expected"] = new JsonObject { ["type"] = "string", ["nullable"] = true, ["description"] = "Expected current pin record id; a mismatch writes nothing." },
                    ["renderTemplate"] = new JsonObject { ["type"] = "boolean", ["default"] = false, ["description"] = "Refresh existing template regions or a converted revision history, including with unchanged authored bytes. Authored bytes outside markers are preserved." },
                    ["convertRevisions"] = new JsonObject { ["type"] = "boolean", ["default"] = false, ["description"] = "Convert the opening revision history to a generated region, preserving every existing line with its exact record." },
                    ["decision"] = new JsonObject { ["type"] = "string", ["nullable"] = true, ["description"] = "Exact decision record carried by this revision." },
                },
            },
            ["DocumentPinResponse"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["written"] = new JsonObject { ["type"] = "object", ["nullable"] = true, ["properties"] = new JsonObject
                    {
                        ["path"] = new JsonObject { ["type"] = "string" }, ["id"] = new JsonObject { ["type"] = "string" }, ["hash"] = new JsonObject { ["type"] = "string" },
                    } },
                    ["revision"] = new JsonObject { ["type"] = "integer", ["format"] = "int64", ["nullable"] = true },
                    ["problem"] = new JsonObject { ["type"] = "object", ["nullable"] = true, ["allOf"] = new JsonArray(new JsonObject { ["$ref"] = "#/components/schemas/Problem" }) },
                    ["ok"] = new JsonObject { ["type"] = "boolean" },
                },
            },
            ["GoalProposeRequest"] = Object(("by", "string"), ("body", "object"), ("supersedes", "string"), ("fromRun", "boolean")),
            ["GoalProposeCheckRequest"] = Required(Object(("by", "string"), ("body", "object"), ("supersedes", "string"), ("fromRun", "boolean"), ("repository", "string"), ("branch", "string"), ("base", "string"), ("configuration", "string")), "by", "body"),
            ["GoalProposeCheckResponse"] = goalProposeCheck,
            ["NextResponse"] = GoalNextResponseSchema(),
            ["WaitingWorkOrder"] = WaitingWorkOrderSchema(),
            ["StandingProposalNeed"] = Required(Object(("effect", "string"), ("grant", "string"),
                ("availability", "string"), ("operatorRequest", "string")), "effect"),
            ["GoalActionRequest"] = Object(("by", "string"), ("note", "string"), ("stopRuns", "boolean"), ("expectedActiveStatusHash", "string")),
            ["GoalEvaluateRequest"] = Object(("by", "string"), ("summary", "string"), ("verdicts", "array")),
            ["GoalVerdict"] = Object(("condition", "integer"), ("verdict", "string"), ("reason", "string"), ("read", "array")),
            ["GoalAcceptRequest"] = Object(("by", "string"), ("statement", "string"), ("reason", "string"), ("stepReasons", "array")),
            ["GoalCloseRequest"] = Object(("by", "string"), ("reason", "string"), ("stepReasons", "array")),
            ["GoalDecideRequest"] = Object(("by", "string"), ("step", "string"), ("paths", "array"), ("reasons", "string"), ("evidence", "array")),
            ["GoalStepReason"] = Object(("step", "string"), ("reason", "string")),
            ["GoalStepRequest"] = WithSearch(Object(("by", "string"), ("repository", "string"), ("settings", "object"), ("wallMinutes", "integer"), ("branch", "string"), ("base", "string"), ("configuration", "string"), ("execution", "object"), ("allocation", "object"), ("contextPackage", "string"), ("occurrence", "string"), ("now", "string"), ("check", "boolean"), ("basis", "object"))),
            ["GoalStepResponse"] = Object(("goal", "string"), ("outcome", "string"), ("message", "string"), ("ok", "boolean"), ("step", "string"), ("route", "string"), ("principal", "string"), ("assignment", "object"), ("ask", "object"), ("run", "object"), ("problem", "object"), ("request", "object"), ("decision", "object"), ("notices", "array"), ("permittedChanges", "array"), ("routing", "object"), ("brief", "object"), ("exposure", "object"), ("basis", "object"), ("changedDependencies", "array")),
            ["TakeoverRequest"] = Object(("assignment", "string"), ("by", "string"), ("contributor", "string"), ("note", "string"), ("basis", "string")),
            ["TakeoverResponse"] = Object(("message", "string"), ("ok", "boolean"), ("assignment", "object"), ("stops", "array"), ("problem", "object")),
            ["DeviceRevocationReachReport"] = revocationReport,
            ["DeviceRevocationReach"] = revocation,
            ["RevocationObserver"] = Required(Object(("kind", "string"), ("identity", "string"), ("evidence", "string"), ("at", "string")),
                "kind", "identity", "evidence", "at"),
            ["DeviceRecoveryRequest"] = Object(("principal", "string"), ("name", "string"), ("output", "string"), ("passphrase", "string")),
            ["ChangesPushRequest"] = Object(("product", "string"), ("branch", "string"), ("head", "string"), ("by", "string"), ("reconciliation", "string"), ("repository", "string"), ("worktree", "string"), ("recover", "string")),
            ["OperatorRecordRequest"] = operatorRecordRequest,
            ["OperatorFinishRequest"] = operatorFinishRequest,
            ["OperatorAbandonRequest"] = Required(Object(("by", "string"), ("expected", "string"), ("reason", "string")), "by", "expected", "reason"),
            ["OperatorUnfinishedAction"] = unfinishedAction,
            ["OperatorUnfinishedResponse"] = unfinishedResponse,
            ["OperatorRequestsResponse"] = Object(("text", "string"), ("json", "object"), ("hasErrors", "boolean")),
            ["OperatorRequestWriteRequest"] = requestWrite,
            ["OperatorRequestCarryRequest"] = requestCarry,
            ["OperatorRequestCloseRequest"] = requestClose,
            ["OperatorRequestWords"] = requestWords,
            ["OperatorClosePin"] = Object(("id", "string"), ("hash", "string")),
            ["OperatorCloseReview"] = Object(("id", "string"), ("hash", "string"), ("independence", "string"), ("summary", "string")),
            ["OperatorCloseSelection"] = closeSelection,
            ["OperatorCloseItem"] = closeItem,
            ["OperatorCloseRequest"] = closeRequest,
            ["OperatorCloseCandidatesResponse"] = closeCandidates,
            ["OperatorHeldItem"] = heldItem,
            ["OperatorCloseResponse"] = closeResponse,
            ["OperatorAnswerSelection"] = answerSelection,
            ["OperatorAnswerItem"] = answerItem,
            ["OperatorAnswerRequest"] = answerRequest,
            ["OperatorAnswerCandidatesResponse"] = answerCandidates,
            ["OperatorAnswerResponse"] = answerResponse,
            ["OperatorActItem"] = actItem,
            ["OperatorActReview"] = Object(("id", "string"), ("hash", "string"), ("by", "string"), ("outcome", "string"), ("independence", "string"), ("subjectHash", "string")),
            ["OperatorActListResponse"] = actList,
            ["OperatorHeldReview"] = exactReview,
            ["OperatorActChoice"] = actChoice,
            ["OperatorActRequest"] = actRequest,
            ["OperatorActReceipt"] = actReceipt,
            ["OperatorActResponse"] = actResponse,
            ["OperatorRecordResponse"] = Object(("identity", "string"), ("status", "string"), ("message", "string"), ("ok", "boolean"), ("nextStep", "string"), ("record", "object"), ("branch", "string"), ("head", "string"), ("change", "object"), ("problem", "object")),
            ["ChangesOpenRequest"] = Object(("product", "string"), ("branch", "string"), ("head", "string"), ("title", "string"), ("body", "string"), ("by", "string"), ("reconciliation", "string"), ("repository", "string")),
            ["ChangesMergeRequest"] = Object(("product", "string"), ("pullRequest", "string"), ("head", "string"), ("by", "string"), ("reconciliation", "string"), ("repository", "string")),
            ["ChangesScanRequest"] = Required(Object(("product", "string"), ("by", "string"), ("repository", "string")), "by"),
            ["ChangesObserveRequest"] = Object(("operation", "string"), ("by", "string"), ("cancel", "string"), ("resume", "boolean")),
            ["ChangesAuditRequest"] = Required(Object(("product", "string"), ("by", "string"), ("repository", "string"), ("from", "string")), "product", "by"),
            ["PackagesObserveRequest"] = Object(("by", "string"), ("product", "string"), ("version", "string"), ("operation", "string"), ("reserved", "boolean")),
            ["PackagesUnlistRequest"] = Object(("product", "string"), ("version", "string"), ("package", "string"), ("by", "string"), ("reserved", "boolean")),
            ["PackagesDeprecateRequest"] = Object(("product", "string"), ("version", "string"), ("package", "string"), ("by", "string"), ("reasons", "array"), ("message", "string"), ("alternatePackage", "string"), ("alternateRange", "string"), ("reserved", "boolean")),
            ["SecurityReportsPollRequest"] = Object(("by", "string")),
            ["SecurityReportTriageRequest"] = Object(("by", "string"), ("advisory", "string"), ("repository", "string"), ("expected", "string"), ("disposition", "string"), ("reason", "string")),
            ["StopDrillRequest"] = Object(("by", "string"), ("graceSeconds", "integer"), ("limitSeconds", "integer")),
            ["StopDrillResponse"] = Object(("ok", "boolean"), ("message", "string"), ("passed", "boolean"), ("requestedAt", "string"), ("containedAt", "string"), ("stopToContainedMilliseconds", "integer"), ("lastWriteAt", "string"), ("stopToLastWriteMilliseconds", "integer"), ("graceSeconds", "integer"), ("limitSeconds", "integer"), ("verification", "object"), ("problem", "object")),
            ["ObserverDeclareRequest"] = Object(("by", "string"), ("name", "string"), ("kind", "string"), ("intervalSeconds", "integer"), ("graceSeconds", "integer"), ("summary", "string")),
            ["ObserverReportRequest"] = Object(("by", "string"), ("name", "string"), ("outcome", "string"), ("reason", "string"), ("at", "string"), ("detail", "string")),
            ["ObserverWithdrawRequest"] = Object(("by", "string"), ("name", "string"), ("reason", "string")),
            ["ObserversResponse"] = Object(("ok", "boolean"), ("message", "string"), ("asOf", "string"), ("observers", "array"), ("problem", "object")),
            ["SecurityReportsResponse"] = Object(("ok", "boolean"), ("message", "string"), ("reads", "array"), ("reports", "array"), ("held", "boolean"), ("triage", "object"), ("problem", "object")),
            ["PackagesResponse"] = Object(("ok", "boolean"), ("status", "string"), ("message", "string"), ("packages", "array"), ("intent", "object"), ("operation", "object"), ("instruction", "string"), ("problem", "object")),
            ["ChangeResponse"] = changeResponse,
            ["HistoryScanFinding"] = Required(Object(("objectId", "string"), ("kind", "string"), ("rule", "string")),
                "objectId", "kind", "rule"),
            ["ReleaseWithdrawRequest"] = Object(("release", "string"), ("by", "string"), ("expected", "string"), ("provider", "string"), ("reason", "string"), ("settings", "object")),
            ["ReleaseReviewAssignRequest"] = Object(("by", "string"), ("expected", "string"), ("product", "string"), ("decision", "string")),
            ["ReleaseReviewBriefResponse"] = Object(("text", "string"), ("hash", "string"), ("brief", "object"), ("reviewer", "string"), ("assignment", "object"), ("problem", "object"), ("requestedProgress", "string"), ("ok", "boolean")),
            ["WorkMovePlanRequest"] = Object(("by", "string"), ("expected", "string"), ("expectedWork", "object"), ("to", "string"), ("expectedTarget", "string"), ("version", "string")),
            ["WorkMovePlanResponse"] = Object(("written", "array"), ("problem", "object"), ("ok", "boolean")),
            ["ReleaseSubmitRequest"] = releaseSubmit,
            ["ReleaseObserveRequest"] = Object(("version", "string"), ("repository", "string"), ("by", "string"), ("qualified", "array"), ("limitations", "array"), ("signing", "string"), ("cancel", "string"), ("product", "string"), ("provider", "string"), ("withdrawal", "string"), ("resume", "string"), ("previewRecovery", "boolean"), ("reconcile", "boolean")),
            ["ProviderRow"] = Object(("provider", "string"), ("kind", "string"), ("implementation", "string"), ("contract", "string"), ("status", "string"), ("operations", "array"), ("limitations", "array"), ("settings", "array"), ("destination", "string"), ("locations", "array"), ("execution", "object")),
            ["RunStartRequest"] = WithSearch(Object(("assignment", "string"), ("launcher", "string"), ("agent", "string"), ("by", "string"), ("repository", "string"), ("goal", "string"), ("branch", "string"), ("base", "string"), ("wallMinutes", "integer"), ("settings", "object"), ("configuration", "string"), ("execution", "object"), ("allocation", "object"), ("contextPackage", "string"), ("prompt", "object"))),
            ["SearchRequest"] = SearchRequestSchema(),
            ["SearchExcerpt"] = Required(Object(("start", "integer"), ("length", "integer"), ("text", "string"), ("label", "string")), "start", "length", "text", "label"),
            ["SearchCandidate"] = SearchCandidateSchema(),
            ["SearchResponse"] = SearchResponseSchema(),
            ["SearchIndexRequest"] = Object(("rebuild", "boolean")),
            ["SearchSegment"] = Required(Object(("audience", "string"), ("passages", "integer"), ("records", "string"), ("documents", "string")), "audience", "passages", "records", "documents"),
            ["SearchIndexResponse"] = SearchIndexResponseSchema(),
            ["SearchReplayRequest"] = Object(("selection", "object"), ("record", "string"), ("selectionHash", "string")),
            ["SearchReplayOutcome"] = SearchReplayOutcomeSchema(),
            ["SearchReplayResponse"] = SearchReplayResponseSchema(),
            ["ContextRequest"] = ContextRequestSchema(false),
            ["BriefContextRequest"] = ContextRequestSchema(true),
            ["ContextResponse"] = Required(Object(("text", "string"), ("package", "object"), ("problem", "object")), "text"),
            ["BriefResponse"] = Required(Object(("markdown", "string"), ("json", "object"), ("markdownMeasurement", "object"), ("problem", "object"), ("jsonMeasurement", "object")), "markdown", "json"),
            ["RunStopRequest"] = Object(("by", "string"), ("reason", "string"), ("graceSeconds", "integer"), ("expectedOperationHash", "string"), ("expectedStopReason", "string")),
            ["RunReconcileRequest"] = reconcileRequest,
            ["RunReconcileItem"] = Object(("run", "string"), ("status", "string"), ("settlement", "string"), ("observedAt", "string"), ("observation", "string"), ("observedBy", "string"), ("liveness", "string")),
            ["RunReconcileResponse"] = reconcileResponse,
            ["RunSettleRequest"] = Object(("by", "string"), ("recordsChecked", "boolean")),
            ["RunSettleResponse"] = Object(("run", "string"), ("status", "string"), ("message", "string"), ("ok", "boolean"), ("operation", "object"), ("problem", "object")),
            ["HarnessQualifyRequest"] = Object(("launcher", "string"), ("by", "string"), ("settings", "object"), ("requireConfinement", "boolean")),
            ["RunResponse"] = Object(("run", "string"), ("status", "string"), ("message", "string"), ("ok", "boolean"), ("operation", "object"), ("cap", "object"), ("workspace", "string"), ("problem", "object"), ("notices", "array")),
            ["RunStopResponse"] = Object(("run", "string"), ("state", "string"), ("message", "string"), ("ok", "boolean"), ("stop", "object"), ("problem", "object")),
            ["RunRow"] = Object(("run", "string"), ("identity", "string"), ("launcher", "string"), ("agent", "string"), ("assignment", "string"), ("goal", "string"), ("workspace", "string"), ("status", "string"), ("cap", "object"), ("usage", "object"), ("charged", "object"), ("stop", "object"), ("heartbeat", "string"), ("observed", "boolean"), ("generic", "boolean"), ("liveness", "object"), ("scope", "object"), ("signals", "array"), ("execution", "object"), ("executionObserved", "object"), ("requestedProgress", "object"), ("operationHash", "string"), ("operationRevision", "string"), ("retainedSourcePins", "array"), ("machine", "string"), ("settlementProblem", "object")),
            ["RunsResponse"] = Object(("runs", "array"), ("goals", "array"), ("readingRunsByMachine", "array"), ("exposureStops", "array"), ("exposureRefusals", "array")),
            ["ReleaseResponse"] = releaseResponse,
            ["ReleaseRecovery"] = Object(("stopOperation", "string"), ("request", "string"), ("requestHash", "string"),
                ("evidence", "string"), ("nextAction", "string"), ("rendering", "object")),
            ["ReleaseCheckDetails"] = releaseCheck,
            ["ReleaseObjection"] = Object(("code", "string"), ("location", "string"), ("message", "string"), ("nextAction", "string")),
            ["UpgradeRequest"] = upgradeRequest,
            ["ExportRequest"] = Object(("output", "string"), ("by", "string")),
            ["McpAuthorizeRequest"] = Required(Object(("principal", "string"), ("by", "string"), ("scope", "string"), ("days", "integer"), ("renew", "string")), "by", "scope"),
            ["McpApprovalIssued"] = Required(Object(("code", "string"), ("endpoint", "string"), ("principal", "string"), ("scope", "string"),
                ("expiresAt", "string"), ("attempts", "integer")), "code", "endpoint", "principal", "scope", "expiresAt", "attempts"),
            ["PairingIssueRequest"] = Object(("principal", "string"), ("by", "string"), ("profiles", "array")),
            ["PairingHello"] = Object(("handle", "string"), ("nonce", "string"), ("presence", "boolean")),
            ["PairingConfirm"] = Object(("handle", "string"), ("runtimeNonce", "string"), ("device", "object"), ("signature", "string"), ("mac", "string"), ("presenceDevice", "object"), ("presenceSignature", "string")),
            ["CertificateRotateRequest"] = Object(("compromised", "boolean"), ("reason", "string"), ("identity", "boolean")),
            ["ObjectBytes"] = new JsonObject { ["type"] = "string", ["format"] = "binary" },
            ["WriteOutcome"] = writeOutcome,
            ["TriggeredCheckpoint"] = triggeredCheckpoint,
            ["HistoryCheckpointRequest"] = Object(("by", "string"), ("adopt", "boolean"), ("check", "boolean"), ("expectPlan", "string")),
            ["HistoryCheckpointResponse"] = Required(Object(("trigger", "string"), ("applied", "boolean"), ("adopted", "boolean"), ("witnessed", "integer"), ("listed", "integer"), ("heads", "array"),
                ("anchored", "array"), ("notCounting", "array"), ("byRevokedDevices", "array"), ("deletedInHistory", "array"), ("unavailable", "string"), ("written", "object"), ("planHash", "string"), ("uncommitted", "array"), ("authorityChanges", "array"), ("byRemovedRoles", "array")),
                "trigger", "applied", "adopted", "witnessed", "listed", "heads", "anchored", "notCounting", "byRevokedDevices", "deletedInHistory"),
            ["FirstAuthorityRequest"] = Object(("by", "string"), ("device", "string"), ("admission", "string"), ("check", "boolean"), ("expectPlan", "string")),
            ["FirstAuthorityCandidate"] = Required(Object(("admission", "string"), ("hash", "string"), ("at", "string"), ("path", "string"), ("device", "string"), ("name", "string"),
                ("platform", "string"), ("custody", "string"), ("presence", "string"), ("principal", "string"), ("nameable", "boolean"), ("notNameable", "string"), ("named", "boolean"),
                ("reads", "boolean"), ("witnessedFirst", "boolean"), ("revoked", "boolean"), ("admits", "integer"), ("recordsSigned", "integer"), ("signatureVerifies", "boolean"),
                ("signatureProblem", "string")),
                "admission", "hash", "at", "path", "nameable", "named", "reads", "witnessedFirst", "revoked", "admits", "recordsSigned", "signatureVerifies"),
            ["FirstAuthorityChange"] = Required(Object(("manifest", "string"), ("before", "string"), ("after", "string")), "manifest", "after"),
            ["FirstAuthorityResponse"] = Required(Object(("rootOperator", "string"), ("named", "string"), ("firstAuthority", "string"), ("adopted", "boolean"), ("unsettled", "boolean"),
                ("findings", "array"), ("candidates", "array"), ("change", "object"), ("planHash", "string"), ("applied", "boolean"), ("remaining", "array")),
                "adopted", "unsettled", "findings", "candidates", "applied", "remaining"),
            ["Problem"] = Object(("code", "string"), ("message", "string"), ("findings", "array")),
        };
    }

    private static JsonObject SchemaReference(string schema) => new() { ["$ref"] = "#/components/schemas/" + schema };

    // The history checkpoint a trigger wrote with the act, or why none was (0.9.2): a member named checkpoint, omitted when no trigger applied.
    private static JsonObject WithCheckpoint(JsonObject schema)
    {
        schema["properties"]!["checkpoint"] = new JsonObject { ["$ref"] = "#/components/schemas/TriggeredCheckpoint" };
        return schema;
    }

    private static string RequestSchema(string path) => path switch
    {
        "/v1/estate-policies" => "PolicyChangeRequest",
        "/v1/estate-policies/hash" => "PolicyHashRequest",
        "/v1/estate-policies/{key}/revisions" => "PolicyChangeRequest",
        "/v1/estate-policies/{key}/retire" => "PolicyChangeRequest",
        "/v1/estate-policies/{key}/exceptions" => "PolicyChangeRequest",
        "/v1/estate-policies/{key}/exceptions/{id}/revoke" => "PolicyChangeRequest",
        "/v1/writing-exceptions" => "PolicyChangeRequest",
        "/v1/writing-exceptions/{id}/remove" => "WritingExceptionRemoveRequest",
        "/v1/work/{key}/placement" => "WorkPlaceRequest",

        "/v1/attention/acknowledge" => "AttentionAcknowledgeRequest",
        "/v1/communication" => "CommunicationSetRequest",
        "/v1/prompts" => "PromptSaveRequest",
        "/v1/resources/read" => "ResourceRequest",
        "/v1/events/select" => "EventSelectRequest",
        "/v1/presence/prompts" => "PresencePromptsRequest",
        "/v1/presence" => "PresenceRegisterRequest",
        "/v1/context/prepare" => "ContextRequest",
        "/v1/context/brief" => "BriefContextRequest",
        "/v1/search" => "SearchRequest",
        "/v1/search/index" => "SearchIndexRequest",
        "/v1/search/replay" => "SearchReplayRequest",
        "/v1/prompts/preferences" => "PromptPreferenceRequest",
        "/v1/prompts/copy" => "PromptCopyRequest",
        "/v1/prompts/use" => "PromptUseRequest",
        "/v1/communication/delegations" => "CommunicationDelegateRequest",
        "/v1/status/observations" => "EstateObserveRequest",
        "/v1/handoff/desktop" => "DesktopHandoffRequest",
        "/v1/handoff/desktop/open" => "DesktopHandoffOpenRequest",
        "/v1/handoff/desktop/remove" => "DesktopHandoffRemoveRequest",
        "/v1/resume" => "HandoffPackage",
        "/v1/records" => "NewRecordRequest",
        "/v1/records/prepare" => "NewRecordRequest",
        "/v1/records/signed" => "SignedRecordRequest",
        "/v1/work/new" => "WorkNewRequest",
        "/v1/work/assign" => "AssignRequest",
        "/v1/work/attempt" => "AttemptRequest",
        "/v1/work/progress" => "WorkProgressRequest",
        "/v1/work/result" => "ResultRequest",
        "/v1/work/review" => "ResultReviewRequest",
        "/v1/work/amend" => "AmendRequest",
        "/v1/standing/outputs" => "StandingOutputRequest",
        "/v1/work/takeover" => "TakeoverRequest",
        "/v1/goals/{id}/step" or "/v1/goals/{id}/step/check" => "GoalStepRequest",
        "/v1/devices" => "DeviceCreateRequest",
        "/v1/devices/admit" => "AdmitRequest",
        "/v1/devices/rename" => "DeviceRenameRequest",
        "/v1/devices/rotate" => "DeviceRotateRequest",
        "/v1/devices/recovery" => "DeviceRecoveryRequest",
        "/v1/documents/{id}/reviews" => "DocumentReviewRequest",
        "/v1/decisions/new" => "DecisionNewRequest",
        "/v1/documents/pin" => "DocumentPinRequest",
        "/v1/documents/new" => "DocumentNewRequest",
        "/v1/documents/pass/{version}/assignments" => "DocumentPassAssignRequest",
        "/v1/templates/render" => "TemplateRenderRequest",
        "/v1/documents/adopt" => "DocumentAdoptRequest",
        "/v1/goals" => "GoalProposeRequest",
        "/v1/goals/check" => "GoalProposeCheckRequest",
        "/v1/goals/{id}/activate" or "/v1/goals/{id}/pause" or "/v1/goals/{id}/resume" or "/v1/goals/{id}/stop" => "GoalActionRequest",
        "/v1/goals/{id}/evaluate" => "GoalEvaluateRequest",
        "/v1/goals/{id}/accept" => "GoalAcceptRequest",
        "/v1/goals/{id}/close" => "GoalCloseRequest",
        "/v1/goals/{id}/decide" => "GoalDecideRequest",
        "/v1/overlaps/preview" => "OverlapPreviewRequest",
        "/v1/devices/revoke" => "RevokeRequest",
        "/v1/runs" => "RunStartRequest",
        "/v1/runs/prepare" => "RunStartRequest",
        "/v1/harness-qualifications" => "HarnessQualifyRequest",
        "/v1/runs/{id}/stop" => "RunStopRequest",
        "/v1/runs/{id}/settle" => "RunSettleRequest",
        "/v1/runs/reconcile" => "RunReconcileRequest",
        "/v1/work/{key}/move-plan" => "WorkMovePlanRequest",
        "/v1/releases/withdraw" => "ReleaseWithdrawRequest",
        "/v1/releases/{version}/review-brief" => "ReleaseReviewAssignRequest",
        "/v1/releases/check" => "ReleaseSubmitRequest",
        "/v1/releases/submit" => "ReleaseSubmitRequest",
        "/v1/releases/observe" or "/v1/releases/recover" => "ReleaseObserveRequest",
        "/v1/changes/push" => "ChangesPushRequest",
        "/v1/operator/record" => "OperatorRecordRequest",
        "/v1/operator/unfinished" => "OperatorFinishRequest",
        "/v1/operator/unfinished/abandon" => "OperatorAbandonRequest",
        "/v1/operator/requests" => "OperatorRequestWriteRequest",
        "/v1/operator/asks/{id}/carry" => "OperatorRequestCarryRequest",
        "/v1/operator/requests/{id}/done" or "/v1/operator/requests/{id}/dismiss" => "OperatorRequestCloseRequest",
        "/v1/operator/close" => "OperatorCloseRequest",
        "/v1/operator/answers" => "OperatorAnswerRequest",
        "/v1/operator/act" => "OperatorActRequest",
        "/v1/changes/open" => "ChangesOpenRequest",
        "/v1/changes/merge" => "ChangesMergeRequest",
        "/v1/changes/scan" => "ChangesScanRequest",
        "/v1/changes/observe" => "ChangesObserveRequest",
        "/v1/changes/audit" => "ChangesAuditRequest",
        "/v1/packages/observe" => "PackagesObserveRequest",
        "/v1/packages/unlist" => "PackagesUnlistRequest",
        "/v1/packages/deprecate" => "PackagesDeprecateRequest",
        "/v1/security-reports/poll" => "SecurityReportsPollRequest",
        "/v1/security-reports/triage" => "SecurityReportTriageRequest",
        "/v1/runs/drill" => "StopDrillRequest",
        "/v1/observers/declare" => "ObserverDeclareRequest",
        "/v1/observers/report" => "ObserverReportRequest",
        "/v1/observers/withdraw" => "ObserverWithdrawRequest",

        "/v1/estate/upgrade" => "UpgradeRequest",
        "/v1/history/checkpoints" => "HistoryCheckpointRequest",
        "/v1/estate/first-authority" => "FirstAuthorityRequest",
        "/v1/estate/export" => "ExportRequest",
        "/v1/objects" => "ObjectBytes",
        "/v1/pairings" => "PairingIssueRequest",
        "/v1/runtime/mcp/authorize" => "McpAuthorizeRequest",
        "/v1/pairing/hello" => "PairingHello",
        "/v1/pairing/confirm" => "PairingConfirm",
        "/v1/runtime/certificate" => "CertificateRotateRequest",
        _ => "Problem",
    };

    private static string OperationId(string method, string path) =>
        method.ToLowerInvariant() + string.Concat(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(s => char.ToUpperInvariant(s.Trim('{', '}')[0]) + s.Trim('{', '}')[1..]));

    private static string Summary(string method, string path) => (method, path) switch
    {
        ("GET", "/v1/attention") => "Observe the requesting principal's attention, including acknowledged items, with source freshness and independent presentation state.",
        ("POST", "/v1/attention/acknowledge") => "Acknowledge the exact current notice for the requesting principal. Stores unsigned presentation state, never a record or a resolution; retained in the local-network write ledger.",
        ("GET", "/v1/operator/requests") => "Every open operator request, oldest first; at most three complete requests delivered with the recommendation first, and all remaining identities queued in order. Reading writes nothing.",
        ("POST", "/v1/operator/requests") => "Record an operator request or a superseding draft with exact content hashes, destination and work or release subject. Revisions require the expected predecessor hash. Nothing is dispatched.",
        ("POST", "/v1/operator/asks/{id}/carry") => "Carry one exact open ask into a request, preserving its wording, requester and hash. The original remains readable and its decision semantics are unchanged.",
        ("POST", "/v1/operator/requests/{id}/done") => "Record one signed done outcome for an exact open request. An agent cites the operator's verbatim words. A publication retains its observed link. For a repository publication, the addressed operator closes the request without a link. The runtime reads the host's current visibility and pins the public resource revision when the host reports public. No acceptance, publication or other external effect occurs.",
        ("POST", "/v1/operator/requests/{id}/dismiss") => "Record one signed dismissal for an exact open request, with a reason. An agent cites the addressed operator's verbatim words. Prior records are retained.",
        ("POST", "/v1/documents/pin") => "Pin exact estate document bytes as the next revision, superseding the current pin. Unchanged bytes, generated documents, stale expected record ids and forked current pins refuse without writing. Does not edit the document.",
        ("GET", "/v1/companions") => "Installed readable coverage, exact collection snapshots and declared destinations; no adoption is inferred.",
        ("GET", "/v1/companions/render") => "Render one explicitly selected authorized item or collection; currentness describes its exact basis, not acceptance.",
        ("GET", "/v1/companions/sources") => "Read the exact permitted source basis without invoking a generator; local inspectors stay local.",
        ("GET", "/v1/companions/compare") => "Fresh byte and membership comparison without repair, generated pins or authored clearance.",
        ("GET", "/v1/estate-policies/access") => "PolicyAccess: admitted policy actions, with exact target bounds rechecked at submission.",
        ("POST", "/v1/estate-policies") => "PolicyDeclare: validate the expected hash and all source evidence, then sign as the acting principal.",
        ("POST", "/v1/estate-policies/{key}/revisions") => "PolicyRevise: validate the expected hash and all source evidence, then sign as the acting principal.",
        ("POST", "/v1/estate-policies/{key}/retire") => "PolicyRetire: validate the expected hash and all source evidence, then sign as the acting principal.",
        ("POST", "/v1/estate-policies/{key}/exceptions") => "PolicyExcept: validate the expected hash and all source evidence, then sign as the acting principal.",
        ("POST", "/v1/estate-policies/{key}/exceptions/{id}/revoke") => "PolicyRevokeException: validate the expected hash and all source evidence, then sign as the acting principal.",
        ("POST", "/v1/writing-exceptions") => "WritingExceptionAdd: validate the expected hash and all source evidence, then sign as the acting principal.",
        ("POST", "/v1/writing-exceptions/{id}/remove") => "WritingExceptionRemove: validate the expected hash and all source evidence, then sign as the acting principal.",
        ("POST", "/v1/work/{key}/move-plan") => "WorkMovePlan: compare the complete expected planned-work membership and all hashes, validate every successor, then store the batch. No writes on a conflict or validation refusal.",
        ("POST", "/v1/releases/withdraw") => "ReleaseWithdraw: validate the exact candidate withdrawal and draft-deletion intent together. Deletion remains the operator's step.",
        ("GET", "/v1/releases/{version}/review-brief") => "Prepare a full or focused review brief from exact release, merge, review and operator-decision records. Writes nothing.",
        ("POST", "/v1/releases/{version}/review-brief") => "Assign the exact prepared brief to the Reviewer after rechecking its hash. Starts no worker or provider effect.",
        ("POST", "/v1/work/{key}/placement") => "WorkPlace: validate the expected hash and all source evidence, then sign as the acting principal.",

        ("GET", "/v1/estate-policies") => "PolicyResponse: declarations, exception history and findings at recorded time, with the explicit basis; creates no record.",
        ("GET", "/v1/estate-policies/{key}/view") => "PolicyResponse for a key or revision id, including recurring-duty deadlines, completion evidence and exceptions.",
        ("GET", "/v1/estate-policies/kinds") => "Installed kind versions, implementation hashes, supported selections, sources and bounds.",
        ("POST", "/v1/estate-policies/hash") => "PolicyHash: hash a prepared policy or duty body with only basis omitted. Reads only the supplied body, requires no write authority and writes nothing; grants no approval.",
        ("GET", "/v1/estate-policies/evaluate") => "PolicyResponse evaluated from server sources, with optional canonical UTC asOf and exact release record preview; never authorizes submission.",
        ("GET", "/v1/writing-exceptions") => "WritingExceptionsResponse: registry history, authors, reasons, scopes, counts and exact warning and excepted locations with the basis.",
        ("GET", "/v1/writing-exceptions/{id}") => "WritingExceptionsResponse for one entry identity, including removal history and current matches; creates no record.",
        ("GET", "/v1/communication") => "The effective recipient profile with every contributing revision, conflicts and freshness. Query values override this view only. No record is authored.",
        ("POST", "/v1/communication") => "Replace or reset one scoped communication profile with its expected prior hash. Only its owner or an explicit delegate may change it; stale edits return conflict.",
        ("POST", "/v1/communication/delegations") => "A person grants or revokes permission to change one scope of their communication setting, with the expected prior hash.",
        ("GET", "/v1/health") => "The daemon's identity and what it serves.",
        ("GET", "/v1/status") => "Current status as human text and canonical JSON. Its compact attention references are derived from records alone. Run exposure intervals and stops also use this runtime's local evidence. From 0.9.7, liveWaitingWork gives current rows at the runtime read time used by goal next. Canonical json.runs[].waitingSteps gives the record-time snapshot, labeled with waitingStepsBasis and the run’s asOf.",
        ("POST", "/v1/status/observations") => "Record a person's explicit observation of estate status, with runtime-supplied timestamp and hashes of the record set, pin and status. Agents cannot author it; ordinary reads remain read-only.",
        ("POST", "/v1/resume") => "Compare a retained hand-over with current records, including every addition and supersession, missing or changed originals, the full estate pin and observed state. The world may have moved; grants no authority and restarts nothing.",
        ("GET", "/v1/handoff/desktop") => "DesktopHandoffsResponse: desktop handoffs prepared for this person, with observations of opening and current revision.",
        ("POST", "/v1/handoff/desktop") => "DesktopHandoffResponse: retain exact context idempotently for Workbench without granting authority.",
        ("POST", "/v1/handoff/desktop/open") => "DesktopHandoffResponse: observe a Workbench opening, independently of the underlying task's outcome.",
        ("POST", "/v1/handoff/desktop/remove") => "DesktopHandoffRemoveResponse: remove the retained handoff and its opening from Workbench.",
        ("GET", "/v1/handoff") => "HandoffResponse: a complete deterministic hand-over and measured package, or a problem naming every missing or invalid source. Read-only; all records retained; no synthesis or authority. Optional maxBytes refuses overflow.",
        ("GET", "/v1/context/work/{key}/brief") => "BriefResponse: measured agent brief; mandatory originals inline, named optional sources withheld unless a context allocation is given and they fit. Writes nothing.",
        ("GET", "/v1/context/work/{key}") => "ContextResponse: compute a deterministic work context package and exact originals; writes nothing.",
        ("GET", "/v1/context/original/{pin}") => "ContextReadResponse: self-contained pinned identity and exact bytes from immutable records or a matching working-tree document. Rechecks access and hashes; writes nothing.",
        ("GET", "/v1/context/{manifest}/sources/{source}") => "ContextReadResponse: legacy manifest handles return original-unavailable after access checking; prepare again for a self-contained pin.",
        ("POST", "/v1/context/prepare") => "ContextResponse for a work order with up to five searches: the top three new candidates of each become optional sources pinned by exact hash, after the explicit selection, and the manifest (vericairn.context-manifest/2) records every selection. Grants no authority; writes nothing.",
        ("POST", "/v1/context/brief") => "BriefResponse: the measured agent brief with up to five searches, as POST /v1/context/prepare adds them. Writes nothing.",
        ("POST", "/v1/search") => "SearchResponse: keyword search of the machine-local index, only of the segments the reader may read, with the vericairn.search-selection/1 record of it. Candidates are untrusted data; writes no record.",
        ("POST", "/v1/search/index") => "SearchIndexResponse: bring the machine-local index up to date with the records and pins, or rebuild it; the segments the caller may read. Writes no record.",
        ("POST", "/v1/search/replay") => "SearchReplayResponse: rerun recorded selections on exactly their basis, this copy's or their commit's from local history, and compare; otherwise say why, never approximating. Writes nothing.",
        ("GET", "/v1/progress") => "The progress report: where the estate stands, the work orders by state, each published release and what it contained, what comes next by release, the next eligible work and what waits on the operator; text and canonical JSON with compact current attention references. Record-derived sections agree for the same records; repository checks, latest local agent claims and worker observations are labelled separately and can differ by runtime.",
        ("GET", "/v1/validate") => "Validate every record and the manifest.",
        ("GET", "/v1/check") => "Validate and run the repository checks.",
        ("GET", "/v1/records/{id}") => "A record by id.",
        ("GET", "/v1/records") => "The current records of one type, oldest first.",
        ("POST", "/v1/records") => "Author a record; signed with the author's admitted device on the runtime's machine; rejected with findings when the estate would be invalid.",
        ("POST", "/v1/records/prepare") => "Prepare a record for the requesting device or an admitted presence device of the same principal named in signingDevice. The runtime fixes its id, time and form; writes nothing.",
        ("POST", "/v1/records/signed") => "Write a prepared record with the requesting device's signature or that of an admitted presence device of the same principal named in device. When preparation named a signingDevice, the signature must be from that device. A cut acknowledges its exact renderedHash. The runtime rechecks required presence and the rendering before storing the record.",
        ("POST", "/v1/decisions/new") => "Record an operator answer with its words, answer time and exact changed design document pins.",
        ("GET", "/v1/decisions") => "Current decisions.",
        ("GET", "/v1/decisions/basis") => "The estate's current basis for an answer: the repository's head commit and the design documents changed since a base commit, or since the head. Reads the repository only; writes nothing.",
        ("GET", "/v1/decisions/{id}") => "One decision by the id of any of its revisions.",
        ("GET", "/v1/work/{key}/brief") => "The brief of a work order: everything a contributor needs, from the records alone.",
        ("GET", "/v1/work/{key}") => "What an observer sees of a work order.",
        ("POST", "/v1/work/new") => "Create a work order from fields, with the same validation, refusals and author signing as POST /v1/records for work-order.",
        ("POST", "/v1/work/assign") => "Delegate a work order to a contributor under a brief.",
        ("POST", "/v1/work/attempt") => "Record the start of an attempt.",
        ("GET", "/v1/progress/{id}") => "Read the current agent claim, request and freshness for an attempt or run, beside worker liveness. Missing requested updates yield progress-overdue attention and never stop a run.",
        ("POST", "/v1/work/progress") => "Publish the contributor's latest progress claim on its own attempt. Active notes replace local state. A completed phase is recorded once, and an identical retry returns its record. For a withheld MCP completion, retry through the bound run, unbound stdio session or authenticated network device that wrote it. Claims never establish worker liveness, scope or acceptance.",
        ("POST", "/v1/work/result") => "Submit a result with exact duty proof bindings; a duty result requires the current attempt hash and an admitted signature.",
        ("GET", "/v1/release-bases/{hash}") => "Read retained exact release-admission inputs and findings; historical evidence grants no new authority.",
        ("POST", "/v1/work/review") => "Review the expected exact result revision with its evidence read, signed as the acting principal; no acceptance is recorded.",
        ("POST", "/v1/work/amend") => "Request an amendment; it authorizes nothing.",
        ("POST", "/v1/standing/outputs") => "From 0.9.4: record one output of a standing agent's occurrence, a possibility, an ask or a publication request, by the contributor of the assignment that carries it; the runtime names what raised it, and another principal disposes of it.",
        ("POST", "/v1/work/takeover") => "Hand a step an agent holds over to a person: a new assignment of the step to the person, carrying the agent's brief with the agent's assignment among its sources, which holds the step from then on; every run of the agent's assignment still in flight is asked to stop, each stop's facts reported as observed. Recorded by a person only, the one taking the step over, the sponsor of its goal or an operator, never by an agent.",
        ("GET", "/v1/devices") => "Devices known to the estate and whether this machine holds their keys.",
        ("GET", "/v1/devices/{id}/revocation-reach") => "Read the serving runtime's revocation observations for a device. On signed profiles this is an administrator's read.",
        ("POST", "/v1/devices") => "Create a device on the runtime's machine.",
        ("POST", "/v1/devices/admit") => "Admit a device.",
        ("POST", "/v1/devices/rename") => "Rename a device, keeping its identity.",
        ("POST", "/v1/devices/rotate") => "Give a device a new key, keeping its identity.",
        ("POST", "/v1/devices/revoke") => "Revoke a device's admission from now on.",
        ("POST", "/v1/devices/recovery") => "Make the operator's recovery device: its key is written once, encrypted, for offline keeping, and an admitted device of the operator admits it.",
        ("GET", "/v1/releases") => "Current release records.",
        ("GET", "/v1/documents") => "The declared living documents with their derived state: current, due with every trigger newer than the latest clearance, or unavailable with the contributions no installed pack provides.",
        ("GET", "/v1/templates") => "Available exact template contracts. Installing or reading a template grants no authority.",
        ("POST", "/v1/templates/render") => "Read-only preparation or checking against a separately bound exact subject and recorded adoption; complete required content at every depth, without review or acceptance.",
        ("POST", "/v1/documents/new") => "Create a document and its living declaration from an exact template version. Records all effective choices and explicit overrides; existing files are never overwritten. A receipt with a problem requires reconciliation before retrying.",
        ("POST", "/v1/documents/adopt") => "Preview or attach an exact template to existing authored bytes. Expected content and declaration hashes guard adoption; existing checks, history and migration review requirements remain in force.",
        ("GET", "/v1/documents/{id}/sections") => "Each section's derived state, required fidelity, exact sources, checks and evaluator judgments. A passed check grants no authority.",
        ("GET", "/v1/documents/{id}/sections/{section}/brief") => "The complete measured section brief. Optional maxBytes refuses overflow without truncating required originals; commit selects the external repository revision.",
        ("GET", "/v1/documents/pass/{version}") => "The documents still due for this exact publication, their covered paths and release changes, assignments and proposed front-document patches. Reads records and local registered clones; writes, fetches and commits nothing.",
        ("POST", "/v1/documents/pass/{version}/assignments") => "Assign the exact displayed selection to a reviewer through an ordinary work order and assignment, validated together. Rechecks current publication and due declarations; clears no document and applies no patch.",
        ("POST", "/v1/documents/{id}/reviews") => "Review a living document by its declaration: the runtime reads the content, records the covered paths' identity and the triggers the review answers, runs the declared checks, and refuses a clearance a failed check or the declaration's clearedBy forbids.",
        ("GET", "/v1/events") => "Follow the estate's events after a cursor, as server-sent events or a long poll, narrowed by kind, record type, subject, recipient and category. Delivery is at least once within retention; each event passes the audience check at delivery. Writes nothing.",
        ("GET", "/v1/events/{key}") => "Read an event by key or recheck a paired device's Remote notification occurrence. Writes nothing.",
        ("POST", "/v1/events/select") => "From 0.9.2: a long poll of the events after a cursor, as GET /v1/events answers one, that also says for each event which of up to 32 selections it passes, so one read serves a follower with many interests, such as an MCP session's subscriptions. A device's read holds one of its own slots; on the local socket a read that waits holds one of the MCP servers' own four, taken in turns. Never streams; writes nothing.",
        ("GET", "/v1/asks") => "What waits on a principal (to), or on every principal: the asks still open or notified, oldest first, at most three delivered to each with the recommendation first and the consequence of leaving it unanswered, the rest waiting in order (vericairn.asks/1). Reading it answers nothing: an ask is answered by a decision of the principal it is put to that names it, never by waiting.",
        ("GET", "/v1/goals") => "The estate's current goals: each one's current revision, title, status and sponsor.",
        ("GET", "/v1/operator/actions") => "Every open operator ask, pending operator acceptance and recorded waiting reserved action, with reasons, dependencies, exact record-authoring commands and required JSON input (vericairn.operator-actions/1). Text follows communication settings, defaulting to the estate's root operator; JSON always contains the complete queue. Record errors suppress authoring commands. This read neither signs nor records, inspects keys or calls providers. Not exposed through MCP.",
        ("GET", "/v1/operator/close") => "Read every current work order whose latest result is completed, has current passing reviews and has no acceptance of that exact result. Includes the exit question, result summary, review summaries and independence, and exact record hashes. Reads sign and write nothing. Not exposed through MCP.",
        ("POST", "/v1/operator/close") => "Close the exact displayed selections with the operator's admitted signing device. Each acceptance pins its result and names every displayed passing review as its basis. All also pins complete candidate membership. Changed evidence, missing passing reviews and non-operators refuse the whole action without writes. Custody checks presence per signature, or from 0.9.4 once for an announced list of up to 16 acceptances under a presence session where the release helper and the macOS version allow it and neither the charter nor the device's owner asks per signature. Not exposed through MCP.",
        ("POST", "/v1/operator/unfinished/abandon") => "End the pinned unfinished operator action and keep the reason in this clone. The local operator connection is required. Existing records, branches and outward effects are retained. Workbench and Remote read the cleared state through the existing GET. Not exposed through MCP.",
        ("GET", "/v1/operator/answers") => "From 0.9.4: every ask waiting on an operator, or on the one named by to, that an act may answer with its recommendation: the exact ask revision, its recommendation and that recommendation's SHA-256 first, then the question, the consequence of leaving it unanswered, its options and state. Reading answers nothing.",
        ("POST", "/v1/operator/answers") => "From 0.9.4: answer the exact displayed asks with their recommendations in one act signed by the operator's own admitted device: one decision for each ask naming the act, decidedAt the act's time, stored together. A changed ask or recommendation refuses the whole act; all also pins the complete membership of the asks waiting on the operator. Only the operator the asks are put to, a person, performs it; never through MCP.",
        ("GET", "/v1/operator/act") => "From 0.9.4: every operator item whose command is ready for the operator named by by, or the root operator: acceptances of reviewed results, answers with their recommendations, a goal's, a release candidate's, a milestone's and a milestone result's acceptance, and action and publication requests' closes, each with what its signature records, its exact subject and basis, and whether it may be dismissed. Repository publications appear among the held items with their separate operator done command. Reading signs nothing.",
        ("POST", "/v1/operator/act") => "From 0.9.4: sign the operator's chosen items in one reviewed act on their own admitted device: each item chosen to sign, wait or, for a request, dismiss with a reason; the records of the signed and dismissed items are authored completely, signed under one presence check per announced list of up to 16 exact records where sessions apply, and stored together; nothing outside the choices is signed. Close repository publications separately with operator done. Closing any other publication as done requires its observed link. A missing link or a changed item refuses the whole act; all also pins the complete list. Only a person holding the operator role performs it; never through MCP.",
        ("POST", "/v1/goals") => "Propose a goal, or a revision of one (supersedes), from the goal record's body; a proposal authorizes and funds nothing, and a revision starts again from its sponsor's activation. Anyone may propose a new goal; a revision is recorded only by the sponsor of the revision it supersedes when the sponsor is a person, and by an operator when an agent sponsors it. The body's limits.deadline is validated and recorded but not yet enforced; goal next and goal step hold a run of a flow at limits.consecutiveFailures, which is otherwise validated and recorded but not enforced, and a direct worker run is not held by it.",
        ("POST", "/v1/goals/check") => "Preview the draft goal inputs and reachable step routes, assignment briefs, exposure facts, hand-offs, labels and verdicts. For a standing draft, also preview its declared needs. Grant availability uses the runtime's current time and local routing. Signs, records and dispatches nothing.",
        ("GET", "/v1/goals/{id}") => "A goal by the id of any of its revisions: its objective, sponsor, status and granted budget, each condition's verdict (met, not-met or unknown) with the records it read beside its current evaluation's verdict, its steps, and what stands between it and its acceptance.",
        ("GET", "/v1/overlaps") => "From 0.9.4: the overlap check's view (vericairn.overlaps/1): the active assignments by repository, each with its effective permitted paths (its interpretable patterns less its exclusions, and in the estate's own repository less records/ and objects/) and why it is active, and every overlap of two of them with its patterns, witnesses (up to 20 tracked paths at the registered clone's main line, else the shortest valid path either could create), resolution and the concurrent-paths policies whose selection it meets. Read-only; the clone's answers are this machine's, labeled so.",
        ("POST", "/v1/overlaps/preview") => "From 0.9.4: a draft brief's overlaps with the active assignments before it is recorded, as the overlap check's view shows them. Records nothing.",
        ("GET", "/v1/goals/{id}/next") => "A goal's steps routed from the runtime's machine (vericairn.next/1): each step's state, what holds each planned one, and for each eligible one the principal its role's roster reaches (an agent where a launcher for its harness, its admitted key and the goal's budget allow, a person where needed, a reserved action only to one who holds it) or why none is available, with whether the budget allows it and the custody guard for an agent; the goal's ledger and asks. From 0.9.7, each flow step shows placed orders that contribute to its unmet done predicates. An unmet predicate can have an empty waiting list. Read-only; it never falls back to a principal the roster does not name.",
        ("GET", "/v1/goals/{id}/due") => "From 0.9.4, read a standing agent's state, triggers and next due times, period caps and spend, concurrency and failure pause, and each occurrence with its key and state (due, deferred with its reason, running, assigned, settled, disposed or held) in vericairn.due/1. The asOf parameter sets the UTC time for occurrence evaluation and defaults to the runtime's current time. From 0.9.7, a proposed standing agent also shows its declared needs. Grant availability uses the runtime's current time and local routing. Reading writes no estate records.",
        ("POST", "/v1/goals/{id}/step/check") => "Preview the next step of an active flow run and its assignment's permitted paths. Reads the same route as goal step. Signs, records and dispatches nothing.",
        ("POST", "/v1/goals/{id}/step") => "Take an active goal's next step, one at a time, as an operator, the goal's sponsor when a person, or a principal holding local-engineering: its first eligible step whose route acts, routed from the runtime's machine. An agent's step goes on with the assignment that holds it, or is assigned to the agent together with its run's intent after the worker's whole preflight, and its run starts through the worker; every refusal before the intent, custody, the budget, the repository, the launcher or the workspace, records nothing, the assignment included. A person's step is assigned to the person and asked of them, the recommendation first, the two recorded together; a step no principal is available for is asked of the sponsor, never given to a contributor the roster does not name. It activates, funds, accepts and answers nothing.",
        ("POST", "/v1/goals/{id}/activate") => "Activate a proposed goal, which grants its budget: by its sponsor, a person who holds the operator role or a grant of the spending scope, or by an operator when an agent sponsors it; an agent never activates a goal.",
        ("POST", "/v1/goals/{id}/pause") => "Pause an active goal; its sponsor's, or an operator's for a goal an agent sponsors. Prevents new runs but does not stop runs already in flight; request each run's stop separately.",
        ("POST", "/v1/goals/{id}/resume") => "Resume a paused, budget-limited or blocked goal, which grants its budget again; by whoever may activate it.",
        ("POST", "/v1/goals/{id}/stop") => "Stop a goal: its sponsor, or an operator for a goal an agent sponsors, ends it as abandoned and prevents new runs. Runs already in flight are not stopped; request each run's stop separately.",
        ("POST", "/v1/goals/{id}/evaluate") => "Record a goal's evaluation, condition by condition: the runtime's verdict for each record predicate and the evaluator's for each evidence statement, with the records each read, by a principal other than any step's author.",
        ("POST", "/v1/goals/{id}/accept") => "Accept a goal at its current revision: by its sponsor when the sponsor is a person, or the principal the sponsor delegated an ordinary goal's acceptance to, and by an operator, only an operator, when an agent sponsors it; never by its evaluator or a step's author, and only once its current evaluation finds every condition met and every record predicate holds. From 0.9.4 a reason, or reasons for single steps, also close the goal's run with its unsettled steps, as close does.",
        ("POST", "/v1/goals/{id}/decide") => "From 0.9.4: record the decision of a run's decision step: the principal holding the step's assignment, the person or the agent its role reached, records the path or paths its transition takes, the reasons and the evidence by hash, as the result of that assignment, signed by its own device. Choosing a path performs nothing reserved; it only makes the steps the path leads to eligible, which goal step takes. A decision the flow requires of a person, or one never delegated, is refused for an agent.",
        ("POST", "/v1/goals/{id}/close") => "From 0.9.4: close a goal's run that will not complete, recording each step it has not settled, neither done nor off, with its reason in a goal-status of closed; none of them counts as done. By who decides for the goal, a person; an agent's close is refused. Neither accepts nor stops the goal.",
        ("GET", "/v1/providers") => "The provider and adapter implementations available to the runtime on its machine, with their declared settings, destinations and served locations: release providers, source adapters, coding-agent launchers and workspace providers.",
        ("GET", "/v1/launchers") => "The coding-agent launchers available to the runtime on its machine, providers of vericairn.launcher.agent/1, with their settings and limitations; a generic launcher is labeled as not complete agent support.",
        ("POST", "/v1/harness-qualifications") => "Machine-local only: an authorized human qualifies one exact installed native harness version from six local probe digests. From 0.9.5, the runtime can launch the harness with a synthetic confinement challenge. The confinement probe is diagnostic in 0.9.5. requireConfinement refuses for both shipped launchers while RUN-10 takes up the confinement redesign. Paired local-network devices are refused before probing; local socket and signed loopback retain their authority checks. Raw probe output stays out of the record. Remote cannot qualify a harness.",
        ("GET", "/v1/runs") => "The agent runs, each with its cap recorded before it started, its observed usage once settled, what it is charged (its cap for every unit not reported, and while in flight), a stop's facts and worker-observed signals with severity and attention references; and the ledger of every goal with a run or active now.",
        ("POST", "/v1/runs/prepare") => "Prepare a run's workspace alone, on the runtime's machine, so that a person can install dependencies before the agent starts: the same refusals as a run's start before anything is recorded, then the workspace prepared and registered with the brief exported, and nothing more: no harness probe, no setup command, no record, no dispatch. A later run of the same assignment and branch takes the workspace up and refuses before its intent when something changed there outside the assignment's permitted changes or a new link appeared. Refused over the local network.",
        ("POST", "/v1/runs") => "Start a coding agent's run on an assignment (vericairn.worker/1): refused while the goal is not active or its budget is spent, when the worker can reach a person's unattended key or an unattended key whose owner is unknown, and before anything is recorded when the launcher cannot run. From 0.9.5, a custody exception leaves the launch guard in force. On admission, the runtime prepares the workspace, records the intent with the cap, launches the harness and observes and settles the run. The principal recording the run (by) is the operator, the goal's sponsor when the sponsor is a person, or a principal with the local-engineering scope. Nothing is accepted.",
        ("POST", "/v1/runs/{id}/stop") => "Ask a run to stop: the request, its transmission to the harness, the harness's acknowledgment, an escalation after the grace period and the observed containment are separate facts; a stop that is not observed is reported as requested.",
        ("POST", "/v1/runs/reconcile") => "Omit settlements to preview open unconfined runs whose recorded processes the runtime observes gone. Each row reports the liveness check and who wrote the exit observation. Supply the complete exact list to reconcile under one verified presence check on a device unlisted by every open unconfined run. A paired client supplies its presenceDevice to prepare the exact observation for device signing.",
        ("POST", "/v1/runs/{id}/settle") => "Settle an exited run from the worker's retained local observation, by whoever may stop it. Records observed usage and releases the branch. In-flight and already-settled runs are refused; missing, unreadable or insufficient observations remain unresolved with a reason.",
        ("POST", "/v1/releases/check") => "Evaluate every submission objection and its next action at the exact commit and product hash. Signs, records, retains and dispatches nothing, and requires no presence. A check grants no submission authority.",
        ("POST", "/v1/releases/submit") => "Submit a release as intent before effect: the operation record is written, then the build is dispatched through the provider the request names or the product declares; nothing is published, and a provider with no implementation here is refused.",
        ("POST", "/v1/presence") => "From 0.9.4 (ID-11): register an agent or service principal's session and return its lease (90 seconds by default, 30 to 900) and heartbeat interval, a third of the lease. Its transport renews it, never its model; a person is never tracked by a connection. A device registers only its own principal. Runtime state, never a record.",
        ("POST", "/v1/presence/{lease}/heartbeat") => "From 0.9.4 (ID-11): renew a lease, by the principal and device that registered it only. A lapsed lease the runtime still keeps is restored, and the asks its lapse raised are withdrawn.",
        ("DELETE", "/v1/presence/{lease}") => "From 0.9.4 (ID-11): release a lease when its session ends, by its holder only; a release is no lapse.",
        ("GET", "/v1/presence") => "From 0.9.4 (ID-11): the sessions this runtime registered, live and lapsed, beside liveness and progress claims as a separate fact; never a lease identity. Reading writes nothing.",
        ("POST", "/v1/presence/prompts") => "From 0.9.3 (FIX-124): read the presence notices of operator actions on this machine after a position, waiting up to 25 seconds for one: each action's announcement of every record it will sign, \"Signature k of n\" with what each prompt signs, any signatures it adds and how many it signed. From 0.9.4 an action's presence session announces its terms before the check, then its nonce, each signature under it, any renewal and its end. Local socket only; writes nothing. Not exposed through MCP.",
        ("POST", "/v1/changes/push") => "Record and hold the exact standalone push intent. Bind the outgoing commits, carried payload and checked destination when the installed Domain Pack can inspect them. Records a reason when material is unavailable. Dispatches nothing in 0.9.7. Repository is required for products with multiple entries. Worktree can name a checkout of the registered clone on the runtime machine. Requires repository-write authority.",
        ("GET", "/v1/operator/unfinished") => "Read this clone's unfinished operator action from its local checkpoint and its records: the signed record's id, type and subject, branch, head, pull request and stage, the recorded merge and latest target-run observation, whether its records alone can finish it, and what finishing it needs. Reading signs, observes and writes nothing. Not exposed through MCP.",
        ("POST", "/v1/operator/unfinished") => "Finish this clone's unfinished operator action from its own records: once its merge is recorded, a passing target run at the merge commit, already recorded or observed now under the merge's original identity, completes it and clears the clone's unfinished mark. Nothing is signed, branched, committed, pushed, opened or merged; any other action is refused with what finishing it needs. waitSeconds bounds the wait for pending target checks from 0 to 240 (default 120). Not exposed through MCP.",
        ("POST", "/v1/operator/record") => "Sign the operator's own record on their admitted device, commit that record alone on a new estate branch, and scan, push, open, wait and merge through recorded changes operations. Requires a clean repository-synced estate at record format 3 and declared checks. Identical input resumes the original action; uncertain effects are observed before retry. waitSeconds bounds each check phase from 0 to 240 (default 120). Synchronous only; not exposed through MCP.",
        ("POST", "/v1/changes/open") => "Record intent and open a pull request from an exact head with a recorded successful scanned push. Repository is required for products with multiple entries.",
        ("POST", "/v1/changes/merge") => "Record intent and checks, refuse missing or unsuccessful checks, merge pinned to the head, and observe the target run. Repository is required for products with multiple entries. A failed target run raises an operator ask.",
        ("POST", "/v1/changes/scan") => "Record an aggregate whole-history scan of every advertised ref. Supply a repository resource ID without a product, or a declaration key with a product. Repository is optional for a product with one entry. A repository becomes public in the records only after a passing scan of its current refs. One that is already public needs one completed scan on record before its first guarded or checked push, whatever it finds. Requires repository-write authority.",
        ("POST", "/v1/changes/observe") => "Observe a change at its original provider and head, recover an exact audit's ask, cancel an intent, or resume a stopped intent with a rendered operator approval.",
        ("POST", "/v1/changes/audit") => "Record the declared target's first-parent history against checked merges and raise an operator ask for discrepancies. The operator can name the exact starting commit.",
        ("POST", "/v1/packages/observe") => "Record nuget.org public API state and response digests for a product's packages or an original account-holder intent. An absent version is not found, never unlisted.",
        ("POST", "/v1/packages/unlist") => "Record unlisting intent and return the exact nuget.org step for the account holder. An identical rerun keeps the original intent; no registry write or API key is used.",
        ("POST", "/v1/security-reports/poll") => "Read every repository a product's security-reports declaration names now, through its reader, as the operator; nothing is recorded or posted. Keeps each advisory's identifier, state, severity and response hash on this machine, never its text.",
        ("POST", "/v1/security-reports/triage") => "Record the operator's triage of one observed advisory revision, named by identifier, repository and content hash, with its disposition and reason. A changed revision needs triage again.",
        ("POST", "/v1/runs/drill") => "From 0.9.4 (OPS-21): the timed stop drill. The runtime's worker starts a scratch run that ignores the stop it is sent, asks it to stop as POST /v1/runs/{id}/stop does with the grace given, and records the milliseconds from the stop to the observed containment and to the run's last write as a stop-drill verification of the estate, signed by the acting principal's device held on the runtime's machine. Containment not within the limit (60 seconds by default) fails the drill, which is required attention; the drill then escalates the stop itself. Local socket only.",
        ("GET", "/v1/observers") => "From 0.9.4 (OPS-20): the automated observers declared on the runtime's machine for this estate, each with its kind, interval, grace, latest report and state as of the runtime's clock. Silence past the interval plus the grace, a failed report and a report that it could not observe are each attention for the operator. Reading changes nothing.",
        ("POST", "/v1/observers/declare") => "From 0.9.4 (OPS-20): the operator declares an automated observer on the runtime's machine, or declares it again, with its kind, the interval it reports at and the grace its silence is allowed. Kept on that machine; nothing is recorded.",
        ("POST", "/v1/observers/report") => "From 0.9.4 (OPS-20): one report of a declared observer: passed, failed, or not-observing with its reason (quota-exhausted, schedule-disabled or unavailable), which is attention, never a pass. Kept on the runtime's machine; nothing is recorded.",
        ("POST", "/v1/observers/withdraw") => "From 0.9.4 (OPS-20): the operator withdraws a declared observer with a reason, so that its silence stops being attention. Nothing is recorded.",
        ("POST", "/v1/packages/deprecate") => "Record exact deprecation intent and return the account holder's nuget.org step. Observe the original operation afterwards to record the outcome.",
        ("POST", "/v1/releases/observe") => "Observe the original provider run and draft or its publication, cancel an intent, or observe a draft deletion. Recovery modes require POST /v1/releases/recover.",
        ("POST", "/v1/releases/recover") => "Choose one recovery mode: previewRecovery to preview an exposure stop without recording or dispatching, resume with exact rendered operator approval and verified non-dispatch, or reconcile without repeating dispatch. Older runtimes refuse this route.",
        ("POST", "/v1/estate/upgrade") => "Plan or apply an upgrade to a published release.",
        ("POST", "/v1/estate/export") => "Write a verified export to a path on the runtime's machine; no keys or authority travel with it.",
        ("GET", "/v1/reconcile") => "Reconcile tasks left by diverged copies.",
        ("GET", "/v1/recover/inspect") => "What this copy holds, for recovery.",
        ("GET", "/v1/objects") => "Objects held.",
        ("POST", "/v1/objects") => "Store bytes as an object named by their hash.",
        ("GET", "/v1/objects/verify") => "Verify every object against its name.",
        ("GET", "/v1/objects/{hash}") => "An object's verified bytes.",
        ("POST", "/v1/shutdown") => "Ask the daemon to stop; closing a client never stops it.",
        ("POST", "/v1/runtime/mcp/authorize") => "Issue one administrator's approval code for an MCP token device. Local socket only.",
        ("POST", "/v1/pairings") => "Issue a pairing code under an administrator's authority (the operator, or a principal with the administer scope whose admitted device here signs the admission) for a principal and the connectivity profiles its device will be permitted: 16 characters, 80 secret bits, for ten minutes, five attempts and one device. On the runtime's own machine only.",
        ("POST", "/v1/pairing/hello") => "Start a pairing over the local network with a code's handle and a nonce: the runtime answers with its identity, the certificate on this connection, the device record it will write, and its MAC with the code's runtime key.",
        ("POST", "/v1/pairing/confirm") => "Complete a pairing: the device's key, descriptive identity and signature of its record, with its MAC with the code's device key; the runtime records the device and its admission, and answers with its MAC over the whole exchange. From 0.9.0 a confirmation may also carry the presence device the challenge offered, which is recorded and admitted with it under the same code, or neither is.",
        ("GET", "/v1/runtime/identity") => "The runtime identity's proof for a nonce: its signature over the estate, the certificate this connection presented and the nonce, which a paired device checks before any other request.",
        ("POST", "/v1/runtime/certificate") => "Replace the runtime certificate now: paired devices keep working, since the runtime identity signs the new one; for a compromise every other open connection is closed too, and identity replaces the runtime identity as well, after which every device pairs again. On the runtime's own machine only.",
        _ => string.Empty,
    };

    private static JsonObject Required(JsonObject schema, params string[] names)
    {
        schema["required"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray());
        return schema;
    }

    private static JsonObject Strings(string description, int? maxItems = null)
    {
        var schema = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = description };
        if (maxItems is int max) schema["maxItems"] = max;
        return schema;
    }

    private static JsonObject WithSearch(JsonObject schema)
    {
        schema["properties"]!["search"] = Strings("Up to five search queries whose top three new candidates each join the run's package as optional sources that grant no authority; the run's intent records each selection.", 5);
        return schema;
    }

    private static JsonObject SearchRequestSchema()
    {
        JsonObject schema = Required(Object(("query", "string"), ("limit", "integer"), ("allowStale", "boolean"), ("principal", "string"), ("method", "string")), "query");
        schema["properties"]!["method"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("keyword", "semantic"), ["default"] = "keyword", ["description"] = "Semantic search needs a semantic search Adapter, which this release does not include; it is refused with its reason." };
        schema["properties"]!["query"]!["maxLength"] = 1024;
        schema["properties"]!["query"]!["description"] = "At most 1,024 UTF-8 bytes: words, double-quoted phrases and the filters type:, kind:, path:, key:, since:, before: and history. Anything else, including engine syntax, is matched as text.";
        schema["properties"]!["limit"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50, ["default"] = 10 };
        schema["properties"]!["principal"]!["description"] = "The principal the search is for; it narrows what the caller may read and never widens it. A device-signed request names its own principal or none.";
        return schema;
    }

    private static JsonObject SearchCandidateSchema()
    {
        JsonObject schema = Required(Object(("rank", "integer"), ("score", "integer"), ("kind", "string"), ("state", "string"), ("title", "string"), ("source", "object"),
            ("pin", "string"), ("fields", "array"), ("audience", "string"), ("excerpt", "object"), ("reason", "string"), ("key", "string")), "rank", "score", "kind", "state", "title", "source", "pin", "fields", "audience");
        schema["properties"]!["kind"]!["enum"] = new JsonArray("record", "document", "knowledge");
        schema["properties"]!["state"]!["enum"] = new JsonArray("selected", "duplicate", "below-limit", "excluded", "index-fault");
        schema["properties"]!["fields"]!["items"] = new JsonObject { ["type"] = "string" };
        schema["properties"]!["excerpt"] = SchemaReference("SearchExcerpt");
        schema["properties"]!["score"]!["description"] = "BM25 from the candidate's own audience segment, times 10,000, rounded half away from zero.";
        return schema;
    }

    private static JsonObject SearchResponseSchema()
    {
        JsonObject schema = Required(Object(("text", "string"), ("selection", "object"), ("candidates", "array"), ("current", "boolean"), ("more", "boolean"),
            ("completeness", "string"), ("problem", "object"), ("trust", "string")), "text", "candidates", "current", "more");
        schema["properties"]!["candidates"]!["items"] = SchemaReference("SearchCandidate");
        schema["properties"]!["selection"]!["description"] = "The vericairn.search-selection/1 record of the search, with its own hash.";
        return schema;
    }

    private static JsonObject SearchIndexResponseSchema()
    {
        JsonObject schema = Required(Object(("text", "string"), ("method", "string"), ("revision", "string"), ("current", "boolean"), ("segments", "array"),
            ("indexBytes", "integer"), ("sourceBytes", "integer"), ("elapsedMilliseconds", "integer"), ("problem", "object"), ("unavailable", "array")), "text", "method", "current", "segments");
        schema["properties"]!["segments"]!["items"] = SchemaReference("SearchSegment");
        schema["properties"]!["unavailable"]!["items"] = new JsonObject { ["type"] = "string" };
        return schema;
    }

    private static JsonObject SearchReplayOutcomeSchema()
    {
        JsonObject schema = Required(Object(("selection", "string"), ("replayed", "boolean"), ("matches", "boolean"), ("basis", "string"), ("message", "string"), ("differences", "array")),
            "selection", "replayed", "basis", "message", "differences");
        schema["properties"]!["basis"]!["enum"] = new JsonArray("current", "copy", "commit", "unavailable");
        schema["properties"]!["differences"]!["items"] = new JsonObject { ["type"] = "string" };
        schema["properties"]!["matches"]!["nullable"] = true;
        return schema;
    }

    private static JsonObject SearchReplayResponseSchema()
    {
        JsonObject schema = Required(Object(("text", "string"), ("outcomes", "array"), ("problem", "object")), "text", "outcomes");
        schema["properties"]!["outcomes"]!["items"] = SchemaReference("SearchReplayOutcome");
        return schema;
    }

    private static JsonObject ContextRequestSchema(bool brief)
    {
        JsonObject schema = brief
            ? Object(("workOrder", "string"), ("maxBytes", "integer"), ("recipient", "string"), ("assignment", "string"), ("view", "object"), ("principal", "string"))
            : Object(("workOrder", "string"), ("maxBytes", "integer"), ("principal", "string"));
        schema["properties"]!["search"] = Strings("Up to five search queries; the top three new candidates of each become optional sources pinned by exact hash that grant no authority.", 5);
        return Required(schema, "workOrder");
    }

    private const string EventPrincipalDescription = "The principal read for: on the local socket the operating-system user reads for it, by default the operator; a device reads only for its own principal and may omit it.";

    private static JsonArray EventParameters()
    {
        var parameters = new JsonArray(
            new JsonObject { ["name"] = "after", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "A cursor from an event, a long poll or a state read's eventsCursor; the journal's head when omitted. A cursor that cannot be honored answers reset." },
            new JsonObject { ["name"] = "Last-Event-ID", ["in"] = "header", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = "A reconnecting stream's newest id; it supersedes after." },
            new JsonObject { ["name"] = "principal", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string" }, ["description"] = EventPrincipalDescription },
            new JsonObject { ["name"] = "wait", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = EventVocabulary.MaxWaitSeconds, ["default"] = EventVocabulary.DefaultWaitSeconds }, ["description"] = "A long poll's longest wait in seconds; it answers as soon as an event is delivered." });
        parameters.Add(new JsonObject { ["name"] = "delivery", ["in"] = "query", ["required"] = false, ["schema"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("remote") }, ["description"] = "For a paired network notification stream with at least one category, apply Remote delivery to the signed device's principal. The response confirms it with Vericairn-Event-Delivery: remote. The optional " + EventVocabulary.RemotePathHeader + " response header reports the authenticated path, local-network or relay. Older runtimes omit this header." });

        foreach ((string name, string description, IReadOnlyList<string>? values) in new (string, string, IReadOnlyList<string>?)[]
        {
            ("kind", "Event kinds, repeated, including due reminders and presence leases.", EventVocabulary.Kinds),
            ("type", "Subject types, such as record types, repeated.", null),
            ("subject", "Record ids, repeated; a goal matches its work orders, steps and runs.", null),
            ("to", "Principals concerned, repeated.", null),
            ("category", "Attention categories, repeated.", EventVocabulary.Categories),
        })
        {
            var items = new JsonObject { ["type"] = "string" };
            if (values is not null) items["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray());
            parameters.Add(new JsonObject { ["name"] = name, ["in"] = "query", ["required"] = false, ["explode"] = true, ["schema"] = new JsonObject { ["type"] = "array", ["maxItems"] = EventVocabulary.MaxFilterValues, ["items"] = items }, ["description"] = description });
        }

        return parameters;
    }

    private static JsonObject EventReferenceSchema()
    {
        JsonObject reference = Object(("type", "string"), ("id", "string"), ("hash", "string"));
        reference["required"] = new JsonArray("type", "id");
        reference["properties"]!["hash"]!["nullable"] = true;
        reference["description"] = "A record by type, id and hash, or a derived subject by its kind and an opaque sha256 digest.";
        return reference;
    }

    private static JsonObject EventEnvelopeSchema()
    {
        JsonObject envelope = Object(("format", "string"), ("key", "string"), ("cursor", "string"), ("kind", "string"), ("change", "string"), ("at", "string"),
            ("subject", "object"), ("sources", "array"), ("to", "string"), ("category", "string"), ("occurrence", "string"));
        envelope["required"] = new JsonArray("format", "key", "cursor", "kind", "change", "at", "subject", "sources");
        envelope["description"] = "vericairn.event/1: a hint, never authority, carrying no body, title, summary, path, secret or command.";
        envelope["properties"]!["format"]!["enum"] = new JsonArray(EventVocabulary.Format);
        envelope["properties"]!["kind"]!["enum"] = new JsonArray(EventVocabulary.Kinds.Select(k => (JsonNode)k).ToArray());
        envelope["properties"]!["change"]!["enum"] = new JsonArray(EventVocabulary.Changes.Select(c => (JsonNode)c).ToArray());
        envelope["properties"]!["category"]!["enum"] = new JsonArray(EventVocabulary.Categories.Select(c => (JsonNode)c).ToArray());
        envelope["properties"]!["category"]!["nullable"] = true;
        envelope["properties"]!["to"]!["nullable"] = true;
        envelope["properties"]!["subject"] = SchemaReference("EventReference");
        envelope["properties"]!["sources"]!["items"] = SchemaReference("EventReference");
        envelope["properties"]!["sources"]!["maxItems"] = EventVocabulary.MaxSources;
        return envelope;
    }

    private static JsonObject EventsResponseSchema()
    {
        JsonObject response = Object(("events", "array"), ("cursor", "string"), ("reset", "boolean"), ("problem", "object"));
        response["required"] = new JsonArray("events", "cursor", "reset");
        response["properties"]!["events"]!["items"] = SchemaReference("EventEnvelope");
        response["properties"]!["problem"]!["nullable"] = true;
        response["description"] = "The events after the cursor the reader may read, and the cursor to continue from; with reset, re-read state first.";
        return response;
    }

    private static JsonObject EventFilterSchema()
    {
        JsonObject filter = Object(("kinds", "array"), ("types", "array"), ("subjects", "array"), ("to", "array"), ("categories", "array"));
        foreach (string name in new[] { "kinds", "types", "subjects", "to", "categories" })
        {
            filter["properties"]![name]!["items"] = new JsonObject { ["type"] = "string" };
            filter["properties"]![name]!["maxItems"] = EventVocabulary.MaxFilterValues;
        }

        filter["nullable"] = true;
        filter["description"] = "Every non-empty list narrows; a value in any one of a list's entries matches. Subjects are record ids; a goal matches its work orders, steps and runs.";
        return filter;
    }

    private static JsonObject EventSelectRequestSchema()
    {
        JsonObject request = Object(("after", "string"), ("filter", "object"), ("selections", "array"), ("principal", "string"), ("wait", "integer"));
        request["properties"]!["filter"] = EventFilterSchema();
        JsonObject selection = Object(("filter", "object"), ("since", "string"));
        selection["required"] = new JsonArray("filter");
        selection["properties"]!["filter"] = EventFilterSchema();
        selection["properties"]!["since"]!["description"] = "A cursor the reader holds: only events after it pass. One that cannot be honored bounds nothing.";
        request["properties"]!["selections"]!["items"] = selection;
        request["properties"]!["selections"]!["maxItems"] = EventVocabulary.MaxSelections;
        request["properties"]!["wait"]!["minimum"] = 0;
        request["properties"]!["wait"]!["maximum"] = EventVocabulary.MaxWaitSeconds;
        request["description"] = "A selecting long poll: what the read delivers, the narrower selections each delivered event is judged by, and how long to wait (20 seconds by default).";
        return request;
    }

    private static JsonObject PresencePromptsRequestSchema()
    {
        JsonObject request = Object(("after", "integer"), ("wait", "integer"));
        request["properties"]!["after"]!["nullable"] = true;
        request["properties"]!["after"]!["description"] = "The position the reader holds; the runtime's newest when omitted, so the read delivers only what comes next.";
        request["properties"]!["wait"]!["minimum"] = 0;
        request["properties"]!["wait"]!["maximum"] = PresenceNoticeVocabulary.MaxWaitSeconds;
        request["description"] = "A read of the presence notices after a position, waiting up to wait seconds (0 by default) for one.";
        return request;
    }

    private static JsonObject PresencePromptsResponseSchema()
    {
        JsonObject response = Required(Object(("notices", "array"), ("cursor", "integer"), ("problem", "object")), "notices", "cursor");
        response["properties"]!["notices"]!["items"] = SchemaReference("PresenceNotice");
        response["properties"]!["problem"]!["nullable"] = true;
        response["description"] = "The presence notices after the position given, oldest first, and the position to continue from.";
        return response;
    }

    private static JsonObject PresenceNoticeSchema()
    {
        JsonObject notice = Required(Object(("sequence", "integer"), ("kind", "string"), ("action", "string"), ("count", "integer"), ("made", "integer"), ("signatures", "array"), ("text", "string"), ("index", "integer"),
            ("session", "object"), ("shortHash", "string"), ("device", "string"), ("deviceName", "string")),
            "sequence", "kind", "action", "count", "made", "signatures", "text");
        notice["properties"]!["kind"]!["enum"] = new JsonArray(PresenceNoticeVocabulary.Kinds.Select(k => (JsonNode)k).ToArray());
        notice["properties"]!["signatures"]!["items"] = SchemaReference("PresenceSignature");
        notice["properties"]!["index"]!["nullable"] = true;
        notice["properties"]!["index"]!["description"] = "For a prompt, which signature it is, from 1; from 0.9.4 also for a signature under a presence session.";
        // From 0.9.4: the presence session the notice is about, for announced and renewed of a session's list, session, signed and ended;
        // null on every other notice.
        notice["properties"]!["session"] = new JsonObject { ["type"] = "object", ["nullable"] = true, ["allOf"] = new JsonArray(SchemaReference("PresenceSessionNotice")) };
        notice["properties"]!["shortHash"]!["nullable"] = true;
        notice["properties"]!["shortHash"]!["description"] = "From 0.9.4: for signed and a prompt of a record, the first twelve hexadecimal digits of the signed record's content hash.";
        notice["properties"]!["device"]!["nullable"] = true;
        notice["properties"]!["device"]!["description"] = "From 0.9.6: for a prompt, the id of the admitted device whose owner's presence it waits for.";
        notice["properties"]!["deviceName"]!["nullable"] = true;
        notice["properties"]!["deviceName"]!["description"] = "From 0.9.6: for a prompt, that device's recorded name, when it has one.";
        notice["description"] = "announced lists every record before the first prompt; added lists those added before their prompts; prompt names the signature being asked for; finished says how many were signed. "
            + "From 0.9.4 an action that signs under a presence session raises announced with the session's terms before its check, session with the nonce once the check is asked, "
            + "signed for each signature under it, renewed with new terms and the reason for a renewal, and ended with why the session ended. A client computes the fingerprint the "
            + "system dialog shows from the nonce and terms it received before it, and warns instead for terms it receives with the nonce or after it.";
        return notice;
    }

    private static JsonObject PresenceEntryDescriptionSchema()
    {
        JsonObject description = Required(Object(("entry", "integer"), ("type", "string"), ("key", "string"), ("purpose", "string"), ("changes", "string"), ("flagged", "boolean")),
            "entry", "type", "key", "purpose");
        description["properties"]!["changes"]!["nullable"] = true;
        description["description"] = "From 0.9.4: the runtime's description of one entry of a session's list, which the terms do not cover; a client shows it as the runtime's.";
        return description;
    }

    private static JsonObject PresenceSessionNoticeSchema()
    {
        JsonObject session = Required(Object(("id", "string"), ("limitSeconds", "integer"), ("terms", "string"), ("descriptions", "array"), ("nonce", "string"), ("secondsLeft", "integer"), ("reason", "string")),
            "id", "limitSeconds");
        session["properties"]!["limitSeconds"]!["minimum"] = 60;
        session["properties"]!["limitSeconds"]!["maximum"] = 300;
        foreach (string name in new[] { "terms", "descriptions", "nonce", "secondsLeft", "reason" }) session["properties"]![name]!["nullable"] = true;
        session["properties"]!["terms"]!["description"] = "For announced and renewed: the terms' exact compact canonical text (vericairn.presence-session/1), types, hashes, counts and fixed values, never a record's bytes.";
        session["properties"]!["descriptions"]!["items"] = SchemaReference("PresenceEntryDescription");
        session["properties"]!["nonce"]!["description"] = "For session: the helper's 16-byte nonce in base64url without padding.";
        session["properties"]!["reason"]!["description"] = "For renewed: why, in words. For ended: " + string.Join(", ", PresenceNoticeVocabulary.EndReasons) + ".";
        session["description"] = "From 0.9.4: a presence session as a notice names it. The descriptions are the runtime's own words, which the terms do not cover.";
        return session;
    }

    private static JsonObject EventSelectResponseSchema()
    {
        JsonObject response = Object(("events", "array"), ("selected", "array"), ("cursor", "string"), ("reset", "boolean"), ("problem", "object"));
        response["required"] = new JsonArray("events", "selected", "cursor", "reset");
        response["properties"]!["events"]!["items"] = SchemaReference("EventEnvelope");
        response["properties"]!["selected"]!["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" } };
        response["properties"]!["problem"]!["nullable"] = true;
        response["description"] = "The events after the cursor the reader may read, for each the indices of the selections it passes, and the cursor to continue from; with reset, re-read state first.";
        return response;
    }

    private static JsonObject Object(params (string Name, string Type)[] properties)
    {
        var props = new JsonObject();
        foreach ((string name, string type) in properties)
        {
            var property = new JsonObject { ["type"] = type };
            // OpenAPI 3.0 requires an item schema even when the item type is unconstrained.
            if (type == "array") property["items"] = new JsonObject();
            props[name] = property;
        }

        return new JsonObject { ["type"] = "object", ["properties"] = props };
    }

    private static JsonObject GoalNextResponseSchema()
    {
        JsonObject step = Object(("waitingWork", "array"));
        step["properties"]!["waitingWork"]!["items"] = SchemaReference("WaitingWorkOrder");
        step["properties"]!["waitingWork"]!["description"] = "Current waiting placed work, ordered by work order key and shown once per step instance in a live run. Current acceptances count toward the verdict and stay out of the list. Retired orders can appear when they exceed a maximum or can enter the state needed by a minimum. An unmet predicate can have an empty list. Older runtimes and steps outside a flow may omit this field.";

        JsonObject next = Object(("format", "string"), ("steps", "array"));
        next["properties"]!["format"]!["enum"] = new JsonArray("vericairn.next/1");
        next["properties"]!["steps"]!["items"] = step;
        JsonObject response = Required(Object(("text", "string"), ("json", "object")), "text", "json");
        response["properties"]!["json"] = next;
        return response;
    }

    private static JsonObject StatusResponseSchema()
    {
        JsonObject historical = Object(("asOf", "string"), ("waitingStepsBasis", "string"), ("waitingSteps", "array"));
        historical["properties"]!["asOf"]!["description"] = "The time of the newest record used to derive this run's canonical snapshot.";
        historical["properties"]!["waitingStepsBasis"]!["enum"] = new JsonArray("record-time");
        historical["properties"]!["waitingSteps"]!["items"] = WaitingStepSchema(live: false);
        historical["properties"]!["waitingSteps"]!["description"] = "Waiting steps as of the run's record-time snapshot. The rows and actors can differ from a later live read.";

        JsonObject canonical = Object(("runs", "array"));
        canonical["properties"]!["runs"]!["items"] = historical;
        JsonObject live = Required(Object(("asOf", "string"), ("steps", "array")), "asOf", "steps");
        live["description"] = "Optional live waiting work alongside canonical JSON. An empty steps array means there are no current rows.";
        live["properties"]!["asOf"]!["description"] = "The runtime clock at this read, the same basis as goal next.";
        live["properties"]!["steps"]!["items"] = WaitingStepSchema(live: true);

        JsonObject response = Required(Object(("text", "string"), ("json", "object"), ("hasErrors", "boolean"),
            ("eventsCursor", "string"), ("requestedProgress", "array"), ("exposureRefusals", "array")), "text", "json", "hasErrors");
        response["properties"]!["json"] = canonical;
        response["properties"]!["requestedProgress"]!["items"] = SchemaReference("RequestedProgress");
        response["properties"]!["exposureRefusals"]!["items"] = ExposureRefusalSchema();
        response["properties"]!["liveWaitingWork"] = live;
        return response;
    }

    private static JsonObject ExposureRefusalSchema()
    {
        JsonObject refusal = Required(Object(("at", "string"), ("goal", "string"), ("assignment", "string"), ("step", "string"),
            ("code", "string"), ("reason", "string"), ("facts", "array")), "at", "code", "reason", "facts");
        foreach (string field in new[] { "goal", "assignment", "step" })
            refusal["properties"]![field]!["nullable"] = true;
        refusal["properties"]!["facts"]!["items"] = Required(Object(("severity", "string"), ("code", "string"),
            ("location", "string"), ("message", "string")), "severity", "code", "location", "message");
        return refusal;
    }

    private static JsonObject WaitingStepSchema(bool live)
    {
        JsonObject step = Object(("name", "string"), ("title", "string"), ("waitingWork", "array"));
        step["properties"]!["waitingWork"]!["items"] = SchemaReference("WaitingWorkOrder");
        if (live) step["properties"]!["goalTitle"] = new JsonObject { ["type"] = "string" };
        return step;
    }

    private static JsonObject WaitingWorkOrderSchema()
    {
        JsonObject work = Required(Object(("key", "string"), ("title", "string"), ("state", "string"),
            ("waitsOn", "string"), ("waitsOnName", "string"), ("action", "string")), "key", "title", "state");
        work["properties"]!["state"]!["description"] = "The order's state as evaluated by the predicate, including accepted (earlier revision) when acceptance is for an earlier revision.";
        work["properties"]!["waitsOn"]!["nullable"] = true;
        work["properties"]!["waitsOn"]!["description"] = "Principal id of the next actor authorized on the projection’s time basis, when one is known.";
        work["properties"]!["waitsOnName"]!["nullable"] = true;
        work["properties"]!["waitsOnName"]!["description"] = "Display name of the next actor authorized on the projection’s time basis, when one is known.";
        work["properties"]!["action"]!["description"] = "A change that can clear this order's contribution to the unmet predicate. Older runtimes may omit this field.";
        return work;
    }

    private static JsonObject RequestedProgressSchema()
    {
        JsonObject schema = Object(("assignment", "string"), ("attempt", "string"), ("by", "string"), ("agent", "string"),
            ("run", "string"), ("claim", "object"), ("request", "object"), ("source", "object"), ("freshness", "string"),
            ("asOf", "string"), ("quietSeconds", "integer"), ("cadenceSeconds", "integer"), ("overdue", "boolean"),
            ("closed", "boolean"), ("liveness", "object"), ("workerObserved", "boolean"), ("problem", "string"), ("claimPin", "string"));
        schema["properties"]!["claim"] = SchemaReference("WorkProgressClaim");
        schema["properties"]!["claimPin"]!["description"] = "Exact pin of the current interim claim, omitted when no pin is retained.";
        DescribeWireNulls<RequestedProgress>(schema);
        return schema;
    }

    private static void DescribeWireNulls<T>(JsonObject schema)
    {
        JsonObject properties = schema["properties"]!.AsObject();
        foreach (JsonPropertyInfo member in ProtocolJson.Options.GetTypeInfo(typeof(T)).Properties)
        {
            // A reference takes its nullability from its target. OpenAPI 3.0 requires an explicit type beside nullable.
            if (!member.IsGetNullable || properties[member.Name] is not JsonObject property || !property.ContainsKey("type"))
                continue;
            var ignore = member.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), inherit: false)
                .OfType<JsonIgnoreAttribute>().SingleOrDefault();
            if (ignore?.Condition is not (JsonIgnoreCondition.Always or JsonIgnoreCondition.WhenWriting
                or JsonIgnoreCondition.WhenWritingDefault or JsonIgnoreCondition.WhenWritingNull))
                property["nullable"] = true;
        }
    }
}
