// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Templates;

/// <summary>The Software Domain Pack's declaration and evidence bindings for a release check.</summary>
internal static class SoftwareReleaseVerification
{
    internal const string BindingId = "vericairn.software/release-verification";
    internal const string GitHubReleaseEvent = "workflow_dispatch";
    private const string Field = "verification";

    internal static FlowDoneBindings Bindings { get; } = new(
        new HashSet<string>(["value.commit", "value.method", "value.repository", "value.source", "value.origin", "value.revision"], StringComparer.Ordinal),
        Bind);

    internal static void Validate(ValidationContext context, BodyReader release)
    {
        if (!release.Since(3, Field) || release.Nested(Field, false) is not BodyReader verification)
        {
            return;
        }

        string? repository = verification.Ulid("repository", true);
        if (repository is not null && (context.Find(repository) is not { Type: "resource", Supersedes: null } resource
            || EstateModel.BodyString(resource, "kind") != "repository"))
        {
            verification.RelationshipError("product.release-verification", "repository", "Name a repository resource by its original identity.");
        }

        BodyReader? ci = verification.Nested("ci", false);
        if (ci is not null)
        {
            string? method = ci.Text("method", true, 200, Patterns.Slug, "the verification method");
            string? workflow = ci.Text("workflow", true, 200);
            if (method == "command")
            {
                ci.Error("product.release-verification", "method", "The command method belongs to a local check.");
            }

            if (method == "github-actions")
            {
                if (workflow is not null && !SoftwareVerificationSource.IsGitHubId(workflow))
                {
                    ci.Error("product.release-verification", "workflow", "Use GitHub Actions' positive workflow database ID as a string.");
                }

                string? trigger = ci.Text("event", ci.Has("workflowHash"), 40);
                ci.Hash("workflowHash", ci.Has("event"));
                if (trigger is not null && trigger != GitHubReleaseEvent)
                {
                    ci.Error("product.release-verification", "event", "Use workflow_dispatch for a release workflow with a reviewed exact-checkout contract.");
                }
            }

            ci.NoOtherKeys();
        }

        BodyReader? local = verification.Nested("local", false);
        if (local is not null)
        {
            IReadOnlyList<string>? command = local.StringArray("command", true, allowEmpty: false);
            if (command is { Count: > 64 } || command is { Count: > 0 }
                && (string.IsNullOrWhiteSpace(command[0]) || string.Join(' ', command).Length > 4000))
            {
                local.Error("product.release-verification", "command", "Name a program and its arguments, with at most 64 entries and 4,000 characters in the displayed command.");
            }

            local.NoOtherKeys();
        }

        if (ci is null && local is null)
        {
            verification.Error("product.release-verification", "ci", "Declare CI, a local check, or both.");
        }

        verification.NoOtherKeys();
    }

    internal static void ValidateAuthor(ValidationContext context)
    {
        JsonElement previous = context.Find(context.Record.Supersedes) is RecordEnvelope prior ? Declaration(prior) : default;
        JsonElement current = Declaration(context.Record);
        if ((previous.ValueKind != JsonValueKind.Undefined || current.ValueKind != JsonValueKind.Undefined)
            && Text(previous) != Text(current) && !context.HasRole(context.Record.By, Roles.Operator)
            && !context.HasScope(context.Record.By, Scopes.Administer))
        {
            context.Error("product.release-verification-author", "Only the operator or a principal with the 'administer' scope can change a product's release verification declaration.");
        }

        static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.Undefined ? null : CanonicalJson.Serialize(value);
    }

    private static JsonElement Declaration(RecordEnvelope product) => TJson.Object(TJson.Object(product.Body, "release"), Field);

    private static FlowDoneBindings.Values Bind(EstateModel model, RecordEnvelope goal, FlowDefinition flow, RecordEnvelope? result)
    {
        JsonElement output = TJson.Array(result?.Body ?? default, "outputs").FirstOrDefault(o => TJson.Text(o, "name") == "frozen-index");
        if (result is null || EstateModel.BodyString(result, "outcome") != "completed"
            || TJson.Text(output, "hash") is null || TJson.Text(output, "mediaType") != "application/json")
        {
            return new(null, "The completed result must hand on the frozen index and name its release commit.");
        }

        JsonElement change = TJson.Object(result.Body, "change");
        if (TJson.Text(change, "head") is not string commit || !Patterns.Commit.IsMatch(commit))
        {
            return new(null, "The frozen-index result must name its release commit in change.head.");
        }

        string? productId = FlowRuns.Product(model, goal, flow);
        JsonElement declaration = productId is not null && model.ById.TryGetValue(productId, out RecordEnvelope? product)
            ? Declaration(model.Latest(product)) : default;
        if (TJson.Text(declaration, "repository") is not string repositoryId
            || !model.ById.TryGetValue(repositoryId, out RecordEnvelope? repository)
            || model.Latest(repository) is not { Type: "resource" } current
            || EstateModel.BodyString(current, "kind") != "repository"
            || SoftwareVerificationSource.Repository(current) is not string origin)
        {
            return new(null, $"Release commit {commit} needs the product's declared CI or local check and its repository.");
        }

        if (TJson.Text(change, "repository") != repositoryId)
        {
            return new(null, $"The frozen-index result names release commit {commit} in a different repository than the product's verification declaration ({repositoryId}).");
        }

        JsonElement ci = TJson.Object(declaration, "ci");
        if (ci.ValueKind == JsonValueKind.Object)
        {
            if (TJson.Text(ci, "method") is string method && method != "command" && TJson.Text(ci, "workflow") is string workflow)
            {
                if (method == "github-actions")
                {
                    if (TJson.Text(ci, "event") != GitHubReleaseEvent || TJson.Text(ci, "workflowHash") is not string workflowHash
                        || !ContentHash.IsValid(workflowHash))
                    {
                        return new(null, $"Waiting for a passing verification of release commit {commit} from the declared CI ({method} workflow {workflow} in {origin}). The declaration needs its reviewed {GitHubReleaseEvent} workflow hash.");
                    }

                    return Bound(method, workflow, $"the declared CI ({method} workflow {workflow} on {GitHubReleaseEvent} in {origin})",
                        record => MatchesCi(record, method, origin, commit, workflow) && MatchesGitHubCheckout(record, workflowHash));
                }

                return Bound(method, workflow, $"the declared CI ({method} workflow {workflow} in {origin})",
                    record => MatchesCi(record, method, origin, commit, workflow));
            }

            return new(null, $"Release commit {commit} needs a complete CI declaration.");
        }

        JsonElement command = TJson.Object(TJson.Object(declaration, "local"), "command");
        if (command.ValueKind == JsonValueKind.Array && command.GetArrayLength() > 0
            && command.EnumerateArray().All(argument => argument.ValueKind == JsonValueKind.String))
        {
            string commandLine = string.Join(' ', command.EnumerateArray().Select(argument => argument.GetString()));
            return Bound("command", SoftwareVerificationSource.Command(command),
                $"the declared local check ({CanonicalJson.Serialize(command)} in {origin})",
                record => MatchesLocal(record, command, commandLine));
        }

        return new(null, $"Release commit {commit} needs a declared local check because the product declares no CI.");

        FlowDoneBindings.Values Bound(string method, string source, string description, Func<RecordEnvelope, bool> matches) => new(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["value.commit"] = commit,
                ["value.method"] = method,
                ["value.repository"] = repositoryId,
                ["value.revision"] = current.ComputedHash,
                ["value.source"] = source,
                ["value.origin"] = origin,
            },
            $"Waiting for a passing verification of release commit {commit} from {description}.", matches,
            record => $"Verification {record.Id} of release commit {commit} can be evaluated only on the machine that observed it.");
    }

    private static bool MatchesLocal(RecordEnvelope record, JsonElement command, string commandLine) =>
        TJson.Text(record.Body, "evidenceClass") == "observation"
        && TJson.Text(record.Body, "observer") == "automation"
        && TJson.Text(record.Body, "command") == commandLine
        && record.Body.TryGetProperty("exitCode", out JsonElement exitCode)
        && exitCode.ValueKind == JsonValueKind.Number && exitCode.TryGetInt32(out int code) && code == 0
        && record.Body.TryGetProperty(VerificationType.CommandArguments, out JsonElement observed)
        && JsonElement.DeepEquals(observed, command);

    private static bool MatchesCi(RecordEnvelope record, string method, string origin, string commit, string workflow)
    {
        JsonElement body = record.Body;
        JsonElement report = TJson.Object(body, "environment");
        if (TJson.Text(body, "evidenceClass") != "report" || TJson.Text(body, "observer") != "provider"
            || TJson.Text(report, "runProvider") is not { Length: > 0 } provider
            || method == "github-actions" && provider != "github-releases"
            || TJson.Text(report, "runWorkflow") != workflow || TJson.Text(report, "runHead") != commit
            || TJson.Text(report, "runStatus") != "completed" || TJson.Text(report, "runConclusion") != "success"
            || TJson.Text(report, "runId") is not { Length: > 0 } runId
            || TJson.Text(report, "runUrl") is not string runUrl)
        {
            return false;
        }

        return TJson.Array(body, "evidence").Any(item =>
            TJson.Text(item, "location") == runUrl)
            && (method == "github-actions"
                ? SoftwareVerificationSource.GitHubRunRepository(runUrl, runId) == origin
                : Uri.TryCreate(runUrl, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps);
    }

    private static bool MatchesGitHubCheckout(RecordEnvelope record, string workflowHash)
    {
        JsonElement report = TJson.Object(record.Body, "environment");
        return TJson.Text(report, "runEvent") == GitHubReleaseEvent
            && TJson.Text(report, "runWorkflowHash") == workflowHash
            && TJson.Text(report, "runAttempt") is string attempt
            && SoftwareVerificationSource.IsGitHubId(attempt);
    }
}
