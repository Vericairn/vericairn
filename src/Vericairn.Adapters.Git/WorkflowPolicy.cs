// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Records.Types;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Vericairn.Adapters.Git;

// This is the offline policy for checked pushes, the guard and the product's CI. Its descriptions omit YAML and allow-list
// values, since a refusal can appear in an operation record. CI separately checks the recorded identities and pinned commits against GitHub.
internal static partial class WorkflowPolicy
{
    internal const string Workflows = ".github/workflows";
    internal const string Actions = ".github/actions";
    private const string DefaultAllowList = Workflows + "/actions.allow";
    private const string RegistryImage = "docker://";
    private const string ProductHost = "github.com";
    private const string ProductRepository = "/Vericairn/vericairn";
    internal const string ProductDestination = "https://" + ProductHost + ProductRepository;

    // The declaration validator requires a reason and decision for the explicit opt-out.
    internal static string? AllowList(JsonElement declaration)
    {
        if (declaration.ValueKind == JsonValueKind.Undefined || !declaration.TryGetProperty("settings", out JsonElement settings)
            || !settings.TryGetProperty("workflows", out JsonElement workflows))
            return DefaultAllowList;
        if (workflows.ValueKind == JsonValueKind.String && workflows.ValueEquals("none")) return null;
        return workflows.GetProperty("allowList").GetString()!;
    }

    internal static bool IsWorkflow(string path) => path.StartsWith(Workflows + "/", StringComparison.Ordinal)
        && !path.AsSpan(Workflows.Length + 1).Contains('/')
        && (path.EndsWith(".yml", StringComparison.Ordinal) || path.EndsWith(".yaml", StringComparison.Ordinal));

    internal static bool IsAction(string path) => path.StartsWith(Actions + "/", StringComparison.Ordinal)
        && (path.EndsWith("/action.yml", StringComparison.Ordinal) || path.EndsWith("/action.yaml", StringComparison.Ordinal));

    // Use the verified receiver of the planned effect. The product's CI selects the same receiver explicitly.
    internal static bool IsProductDestination(string? destination)
    {
        if (!Uri.TryCreate(destination, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort
            || !uri.IdnHost.TrimEnd('.').Equals(ProductHost, StringComparison.OrdinalIgnoreCase))
            return false;

        string path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        return path.Equals(ProductRepository, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? Check(string? allowList, IReadOnlyDictionary<string, string> documents, bool productPolicy)
    {
        if (allowList is null && documents.Keys.Any(IsWorkflow))
            return "The workflow action allow list is missing at the commit being checked.";

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        // Owner names and owner/repository names occupy distinct keys.
        var productIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var lines = new StringReader(allowList ?? string.Empty);
        for (int line = 1; lines.ReadLine() is { } text; line++)
        {
            string entry = text.Split('#', 2)[0].Trim();
            if (entry.Length == 0) continue;
            Match parsed = AllowListEntry().Match(entry);
            string action = parsed.Groups["action"].Value;
            Match repository = RepositoryPin().Match(action);
            Group ownerId = parsed.Groups["ownerId"];
            if (!parsed.Success || !repository.Success && (!ContainerPin().IsMatch(action) || ownerId.Success)
                || !allowed.Add(action))
                return $"The workflow action allow list has an invalid or duplicate pin on line {line}.";
            if (!productPolicy || !repository.Success) continue;
            if (!ProductOwnerPermitted(action))
                return $"The workflow action owner is not permitted on allow-list line {line}.";
            if (!ownerId.Success)
                return $"A product workflow repository pin must record its owner and repository IDs on allow-list line {line}.";
            if (!RecordIdentity(productIds, repository.Groups["owner"].Value, ownerId.Value)
                || !RecordIdentity(productIds, repository.Groups["repository"].Value, parsed.Groups["repositoryId"].Value))
                return $"The product workflow action allow list records inconsistent IDs on line {line}.";
        }

        foreach ((string path, string text) in documents.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            try
            {
                Mapping root = new YamlDocumentReader(text).Read();
                if (IsWorkflow(path))
                    CheckWorkflow(root, allowed, documents);
                else
                    CheckAction(root, allowed, documents);
            }
            catch (YamlException)
            {
                return "A committed workflow or action contains invalid or unsupported YAML.";
            }
            catch (PolicyRefusal refusal)
            {
                return refusal.Message;
            }
        }

        return null;
    }

    // The product's owner restriction also applies in the CI-08 identity script.
    private static bool ProductOwnerPermitted(string action) =>
        action.StartsWith("actions/", StringComparison.Ordinal) || action.StartsWith("github/", StringComparison.Ordinal)
        || action.StartsWith("NuGet/login@", StringComparison.Ordinal);

    private static bool RecordIdentity(Dictionary<string, string> ids, string name, string id) =>
        ids.TryAdd(name, id) || ids[name] == id;

    private static void CheckWorkflow(Mapping root, HashSet<string> allowed, IReadOnlyDictionary<string, string> documents)
    {
        if (root.Fields.GetValueOrDefault("on") is { } triggers)
        {
            IEnumerable<string> names = triggers switch
            {
                Scalar scalar => [scalar.Value],
                Sequence sequence => sequence.Items.Select(item => item is Scalar scalar ? scalar.Value : throw BadTrigger()),
                Mapping mapping => mapping.Fields.Keys,
                _ => throw BadTrigger(),
            };
            if (names.Any(name => name is "pull_request_target" or "workflow_run"))
                throw new PolicyRefusal("A committed workflow uses a forbidden trigger.");
        }

        if (root.Fields.GetValueOrDefault("permissions") is not { } permissions)
            throw new PolicyRefusal("Every committed workflow must declare top-level permissions.");
        CheckPermissions(permissions);
        if (root.Fields.GetValueOrDefault("jobs") is not Mapping jobs) return;
        foreach (Mapping job in jobs.Fields.Values.OfType<Mapping>())
        {
            if (job.Fields.GetValueOrDefault("permissions") is { } jobPermissions)
                CheckPermissions(jobPermissions);
            CheckReference(job, reusable: true, allowed, documents);
            CheckSteps(job, allowed, documents);
        }
    }

    private static void CheckAction(Mapping root, HashSet<string> allowed, IReadOnlyDictionary<string, string> documents)
    {
        if (root.Fields.GetValueOrDefault("runs") is not Mapping runs
            || runs.Fields.GetValueOrDefault("using") is not Scalar runtime) return;
        if (runtime.Value.Equals("composite", StringComparison.OrdinalIgnoreCase))
            CheckSteps(runs, allowed, documents);
        else if (runtime.Value.Equals("docker", StringComparison.OrdinalIgnoreCase)
            && runs.Fields.GetValueOrDefault("image") is Scalar image
            && image.Value.StartsWith(RegistryImage, StringComparison.OrdinalIgnoreCase))
            CheckContainer(image.Value, allowed);
    }

    private static PolicyRefusal BadTrigger() => new("A committed workflow has an invalid YAML trigger declaration.");

    private static void CheckPermissions(Node permissions)
    {
        if (permissions is Scalar { Value: "write-all" })
            throw new PolicyRefusal("A committed workflow grants write-all permissions.");
        if (permissions is not (Mapping or Scalar { Value: "read-all" }))
            throw new PolicyRefusal("A committed workflow has an invalid YAML permissions declaration.");
    }

    private static void CheckSteps(Mapping owner, HashSet<string> allowed, IReadOnlyDictionary<string, string> documents)
    {
        if (owner.Fields.GetValueOrDefault("steps") is Sequence steps)
            foreach (Mapping step in steps.Items.OfType<Mapping>())
                CheckReference(step, reusable: false, allowed, documents);
    }

    private static void CheckReference(Mapping owner, bool reusable, HashSet<string> allowed, IReadOnlyDictionary<string, string> documents)
    {
        if (owner.Fields.GetValueOrDefault("uses") is not { } reference) return;
        if (reference is not Scalar scalar)
            throw new PolicyRefusal("A workflow or action uses an invalid YAML action reference.");

        string action = scalar.Value;
        if (action.StartsWith("./", StringComparison.Ordinal))
        {
            string path = action[2..];
            if (Patterns.RelativePath.IsMatch(path))
            {
                if (reusable && IsWorkflow(path) && documents.ContainsKey(path)) return;
                if (!reusable && path.StartsWith(Actions + "/", StringComparison.Ordinal)
                    && documents.ContainsKey(path + "/action.yml") != documents.ContainsKey(path + "/action.yaml")) return;
            }
            throw new PolicyRefusal("A local action or reusable workflow does not resolve to one committed policy file.");
        }

        if (action.StartsWith(RegistryImage, StringComparison.OrdinalIgnoreCase))
        {
            CheckContainer(action, allowed);
            return;
        }
        if (!RepositoryPin().IsMatch(action))
            throw new PolicyRefusal("An external action or reusable workflow must be pinned to a full commit SHA.");
        RequireAllowed(action, allowed);
    }

    private static void CheckContainer(string image, HashSet<string> allowed)
    {
        if (!ContainerPin().IsMatch(image)) throw new PolicyRefusal("A container action must name a full SHA-256 digest.");
        RequireAllowed(image, allowed);
    }

    private static void RequireAllowed(string action, HashSet<string> allowed)
    {
        if (!allowed.Contains(action))
            throw new PolicyRefusal("An external action or container pin is absent from the workflow action allow list.");
    }

    // Identity fields are optional for other destinations. Product policy requires them for repository pins.
    [GeneratedRegex(@"\A(?<action>\S+)(?:[ \t]+owner=(?<ownerId>[1-9][0-9]{0,18})[ \t]+repository=(?<repositoryId>[1-9][0-9]{0,18}))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex AllowListEntry();

    [GeneratedRegex(@"\A(?<repository>(?<owner>[A-Za-z0-9_.-]+)/[A-Za-z0-9_.-]+)(?:/[A-Za-z0-9_.-]+)*@[0-9a-fA-F]{40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryPin();

    [GeneratedRegex(@"\Adocker://[A-Za-z0-9][A-Za-z0-9./:_-]*@sha256:[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerPin();

    private sealed class PolicyRefusal(string message) : Exception(message);
    private abstract record Node;
    private sealed record Scalar(string Value) : Node;
    private sealed record Sequence(List<Node> Items) : Node;
    private sealed record Mapping(Dictionary<string, Node> Fields) : Node;

    // Workflows use YAML's nodes, not its type binding. The plain key 'on' is a literal and never a boolean.
    // Bound nesting, reject ambiguous keys and resolve only previously completed anchors, which makes the alias graph acyclic.
    private sealed class YamlDocumentReader(string text)
    {
        private readonly Parser parser = new(new StringReader(text));
        private readonly Dictionary<AnchorName, Node> anchors = [];
        private const int MaximumDepth = 64;

        internal Mapping Read()
        {
            try
            {
                parser.Consume<StreamStart>();
                parser.Consume<DocumentStart>();
                Node root = ReadNode(0);
                parser.Consume<DocumentEnd>();
                parser.Consume<StreamEnd>();
                return root as Mapping ?? throw new YamlException("Expected a mapping.");
            }
            catch (InvalidOperationException error)
            {
                // YamlDotNet 16.3.0's scanner can throw this on an unterminated flow sequence.
                throw new YamlException("The YAML scanner could not read the document.", error);
            }
        }

        private Node ReadNode(int depth)
        {
            if (depth > MaximumDepth) throw new YamlException("The document nests too deeply.");
            if (parser.TryConsume<AnchorAlias>(out AnchorAlias? alias))
                return anchors.TryGetValue(alias.Value, out Node? anchored) ? anchored : throw new YamlException("Unknown or recursive YAML alias.");

            if (parser.Current is not NodeEvent current || !current.Tag.IsEmpty)
                throw new YamlException("Expected an untagged node.");
            Node node;
            switch (current)
            {
                case YamlDotNet.Core.Events.Scalar scalar:
                    parser.Consume<YamlDotNet.Core.Events.Scalar>();
                    node = new Scalar(scalar.Value);
                    break;
                case SequenceStart:
                    parser.Consume<SequenceStart>();
                    var items = new List<Node>();
                    while (!parser.TryConsume<SequenceEnd>(out _)) items.Add(ReadNode(depth + 1));
                    node = new Sequence(items);
                    break;
                case MappingStart:
                    parser.Consume<MappingStart>();
                    var fields = new Dictionary<string, Node>(StringComparer.Ordinal);
                    while (!parser.TryConsume<MappingEnd>(out _))
                    {
                        if (ReadNode(depth + 1) is not Scalar { Value: not "<<" } key || !fields.TryAdd(key.Value, ReadNode(depth + 1)))
                            throw new YamlException("Unsupported or duplicate YAML mapping key.");
                    }
                    node = new Mapping(fields);
                    break;
                default:
                    throw new YamlException("Expected a scalar, sequence, or mapping.");
            }

            if (!current.Anchor.IsEmpty && !anchors.TryAdd(current.Anchor, node))
                throw new YamlException("Duplicate YAML anchor.");
            return node;
        }
    }
}
