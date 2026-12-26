// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class WorkflowPolicyCheckoutTests
{
    private const string AllowList = ".github/workflows/actions.allow";
    private const string WorkflowFile = ".github/workflows/check.yml";
    private const string LocalWorkflowFile = ".github/workflows/reusable.yaml";
    private const string CompositeFile = ".github/actions/prepare/action.yml";
    private const string ValidWorkflow = "on: push\npermissions: {}\njobs: {}\n";
    private const string ForbiddenWorkflow = "on: workflow_run\npermissions: {}\njobs: {}\n";

    [Fact]
    public void ProductCheckoutUsesTheSamePolicyAsAPush()
    {
        string checkout = FindCheckout();
        string head = GitHistory.Run(checkout, "rev-parse", "--verify", "HEAD^{commit}").Trim();
        string policyJob = GitHistory.Run(checkout, "show", head + ":.github/workflows/ci.yml");
        Assert.Contains("  workflow-policy:", policyJob, StringComparison.Ordinal);
        string? finding = new GitPushAdapter().CheckWorkflowTree(checkout, head, AllowList, WorkflowPolicy.ProductDestination);
        Assert.True(finding is null, finding);
    }

    [Theory]
    [InlineData("other/action", "https://github.com/Vericairn/vericairn.git")]
    [InlineData("actions-lookalike/checkout", "https://GITHUB.COM/vericairn/VERICAIRN")]
    [InlineData("NuGet/other", "https://github.com:443/Vericairn/vericairn/")]
    [InlineData("NuGet/login/other", "https://github.com/Vericairn/vericairn.git")]
    public void ProductPushAndCiRefuseAnUnpermittedAllowListOwner(string name, string destination)
    {
        string sha = new('a', 40);
        string approved = $"actions/checkout@{sha} owner=1 repository=2\n"
            + $"github/codeql-action/init@{sha} owner=3 repository=4\n"
            + $"NuGet/login@{sha} owner=5 repository=6\n"
            + "docker://registry.example.invalid/tool@sha256:" + new string('b', 64) + "\n";
        string unapproved = name + "@" + sha;
        using var repo = new Repository(history =>
        {
            history.Commit("Allowed owners and a container digest", Blob(AllowList, approved), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Add a pin from an unpermitted owner", Blob(AllowList, approved + unapproved + " owner=7 repository=8\n"));
            history.Commit("Use the unpermitted pin", Blob(WorkflowFile, ActionWorkflow(unapproved)));
        });

        string product = WorkflowPolicy.ProductDestination;
        const string otherRepository = "https://github.com/example/vericairn.git";
        // A checked push uses its verified receiver even when the checkout records a different origin.
        GitHistory.Run(repo.Root, "config", "remote.origin.url", otherRepository);
        Assert.Null(repo.Tree(0, destination: product));
        Assert.Null(repo.PushTo(1, 2, otherRepository));
        Assert.Multiple(
            () => Assert.Contains("owner is not permitted", repo.Tree(1, destination: product), StringComparison.Ordinal),
            () => Assert.Contains("owner is not permitted", repo.PushTo(0, 1, destination), StringComparison.Ordinal),
            () => Assert.Contains("owner is not permitted", repo.Tree(2, destination: product), StringComparison.Ordinal),
            () => Assert.Contains("owner is not permitted", repo.PushTo(1, 2, destination), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("missing IDs", "must record its owner and repository IDs")]
    [InlineData("conflicting repository IDs", "records inconsistent IDs")]
    [InlineData("conflicting owner IDs", "records inconsistent IDs")]
    [InlineData("consistent IDs", null)]
    [InlineData("UTF-8 byte order mark", null)]
    [InlineData("leading nonbreaking space", null)]
    [InlineData("CR and CRLF line endings", null)]
    [InlineData("vertical tab between identity fields", "invalid or duplicate pin", false)]
    [InlineData("NUL before a pin", "invalid or duplicate pin", false)]
    public void ProductPushAndCiCheckTheSameRecordedActionIdentities(string scenario, string? diagnostic, bool otherDestinationPasses = true)
    {
        string path = Path.Combine(FindCheckout(), ".github", "scripts", "workflow-identity-cases.json");
        using JsonDocument cases = JsonDocument.Parse(File.ReadAllText(path));
        string entries = string.Join("\n", cases.RootElement.GetProperty(scenario).EnumerateArray().Select(line => line.GetString())) + "\n";

        using var repo = new Repository(history =>
        {
            history.Commit("Workflow without external actions", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Change only the allow list", Blob(AllowList, entries));
        });

        string product = WorkflowPolicy.ProductDestination;
        string? checkedPush = repo.PushTo(0, 1, product);
        string? ciTree = repo.Tree(1, destination: product);
        string? otherPush = repo.PushTo(0, 1, "https://github.com/example/other");
        Assert.Equal(otherDestinationPasses ? null : checkedPush, otherPush);
        Assert.Equal(checkedPush, ciTree);
        if (diagnostic is null)
            Assert.Null(checkedPush);
        else
            Assert.Contains(diagnostic, checkedPush, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pull_request_target")]
    [InlineData("workflow_run")]
    [InlineData("[push, pull_request_target]")]
    [InlineData("[push, 'workflow_run']")]
    [InlineData("{push: {}, pull_request_target: {}}")]
    [InlineData("\n  push: {}\n  'workflow_run': {workflows: [Build]}")]
    public void EveryTriggerSyntaxRefusesForbiddenEvents(string events)
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Safe triggers", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Forbidden trigger", Blob(WorkflowFile, $"'on': {events}\npermissions: {{}}\njobs: {{}}\n"));
        });
        Assert.Null(repo.Tree(0));
        Assert.Contains("forbidden trigger", repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(repo.Tree(1), repo.Push(0, 1));
    }

    [Theory]
    [InlineData("on: push\njobs: {}\n", "top-level permissions")]
    [InlineData("on: push\npermissions: 'write-all'\njobs: {}\n", "write-all")]
    [InlineData("on: push\npermissions: read-all\njobs: {build: {permissions: write-all}}\n", "write-all")]
    public void WorkflowPermissionsMustBeExplicitAndCannotGrantWriteAll(string workflow, string diagnostic)
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Explicit permissions", Blob(AllowList, ""), Blob(WorkflowFile, "on: push\npermissions: {contents: write}\njobs: {}\n"));
            history.Commit("Forbidden permissions", Blob(WorkflowFile, workflow));
        });
        Assert.Null(repo.Tree(0));
        Assert.Contains(diagnostic, repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("on: [push\npermissions: {}\n")]
    [InlineData("on: push\non: workflow_run\npermissions: {}\n")]
    [InlineData("on: push\npermissions: {}\npermissions: write-all\n")]
    [InlineData("on: push\npermissions: {}\njobs: {build: {uses: first, uses: second}}\n")]
    [InlineData("on: *missing\npermissions: {}\n")]
    [InlineData("on: &loop [*loop]\npermissions: {}\n")]
    [InlineData("on: push\npermissions: {}\n---\non: workflow_run\npermissions: {}\n")]
    public void MalformedOrAmbiguousYamlRefusesThePush(string workflow)
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Unambiguous workflow", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Ambiguous workflow", Blob(WorkflowFile, workflow));
        });
        Assert.Null(repo.Tree(0));
        Assert.NotNull(repo.Push(0, 1));
    }

    [Fact]
    public void ARepeatedEmptyKeyGetsTheSameYamlRefusalOnPushAndInTheCommittedTree()
    {
        const string refusal = "A committed workflow or action contains invalid or unsupported YAML.";
        // YamlDotNet 16.3.0 dropped the first empty key's value and missed the second key. 18.1.2 reads both.
        const string workflow = "on: push\npermissions: {}\njobs:\n  build:\n    : first\n    : second\n";
        using var repo = new Repository(history =>
        {
            history.Commit("Unambiguous workflow", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Repeat an empty key", Blob(WorkflowFile, workflow));
        });
        Assert.Null(repo.Tree(0));
        Assert.Equal(refusal, repo.Push(0, 1));
        Assert.Equal(refusal, repo.Tree(1));
    }

    // GHSA-r5w3-c3gf-w53h: hashing YAML nodes recursively can exhaust the stack on a deeply nested or aliased key. The policy
    // reads parser events with bounded nesting and plain-text keys, so each shape gets the ordinary YAML refusal. The last key is
    // the advisory's own: a sequence that contains its own alias.
    [Fact]
    public void ADeeplyNestedOrAliasedKeyGetsTheOrdinaryYamlRefusal()
    {
        const string refusal = "A committed workflow or action contains invalid or unsupported YAML.";
        static string Workflow(string anchors, string key) => $"on: push\npermissions: {{}}\n{anchors}jobs:\n  ? {key}\n  : {{}}\n";
        string nested = new string('[', 100_000) + new string(']', 100_000);
        // Each anchor nests the one before it 60 levels down, within the policy's nesting bound and its 1 MiB file limit.
        string anchors = "a0: &a0 [step]\n" + string.Concat(Enumerable.Range(1, 6_000).Select(anchor =>
            $"a{anchor}: &a{anchor} {new string('[', 60)}*a{anchor - 1}{new string(']', 60)}\n"));
        using var repo = new Repository(history =>
        {
            history.Commit("Valid workflow", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Key nested 100,000 levels", Blob(WorkflowFile, Workflow("", nested)));
            history.Commit("Key aliased 360,000 levels", Blob(WorkflowFile, Workflow(anchors, "*a6000")));
            history.Commit("Key that contains its own alias", Blob(WorkflowFile, Workflow("", "&a [*a]")));
        });
        Assert.Null(repo.Tree(0));
        Assert.Multiple(
            () => Assert.Equal(refusal, repo.Push(0, 1)),
            () => Assert.Equal(refusal, repo.Tree(1)),
            () => Assert.Equal(refusal, repo.Push(1, 2)),
            () => Assert.Equal(refusal, repo.Tree(2)),
            () => Assert.Equal(refusal, repo.Push(2, 3)),
            () => Assert.Equal(refusal, repo.Tree(3)));
    }

    // YamlDotNet 16.3.0 refused these files as invalid YAML. The policy takes 18.1.2's reading, so each gets the ordinary judgment:
    // a literal block whose first line holds only spaces, up to its content's indentation, and an empty key.
    [Theory]
    [InlineData("a literal block after spaces", "allowed content", null)]
    [InlineData("a literal block after spaces", "an unpinned action", "full commit SHA")]
    [InlineData("a literal block after spaces", "a forbidden trigger", "forbidden trigger")]
    [InlineData("a literal block after spaces", "write-all permissions", "write-all")]
    [InlineData("an empty key in a job", "allowed content", null)]
    [InlineData("an empty key in a job", "an unpinned action", "full commit SHA")]
    [InlineData("an empty key in a job", "a forbidden trigger", "forbidden trigger")]
    [InlineData("an empty key in a job", "write-all permissions", "write-all")]
    [InlineData("an empty job name", "allowed content", null)]
    [InlineData("an empty job name", "an unpinned action", "full commit SHA")]
    [InlineData("an empty top-level key", "allowed content", null)]
    [InlineData("an empty top-level key", "an unpinned action", "full commit SHA")]
    [InlineData("an empty top-level key", "a forbidden trigger", "forbidden trigger")]
    [InlineData("an empty top-level key", "write-all permissions", "write-all")]
    public void AShapeTheEarlierYamlReaderRefusedGetsTheOrdinaryJudgment(string shape, string content, string? diagnostic)
    {
        string pinned = "example/action@" + new string('a', 40);
        string step = "      - uses: " + (content == "an unpinned action" ? "example/action@main" : pinned) + "\n";
        string trigger = content == "a forbidden trigger" ? "workflow_run" : "push";
        string permissions = content == "write-all permissions" ? "write-all" : "read-all";
        string rest = shape switch
        {
            "a literal block after spaces" => "    steps:\n      - run: |\n" + new string(' ', 10) + "\n          echo safe\n" + step,
            "an empty key in a job" => "    : ignored\n    steps:\n" + step,
            "an empty job name" => "  :\n    steps:\n" + step,
            // 16.3.0 refused an empty top-level key after a nested block mapping or sequence, and read it after other values.
            "an empty top-level key" => "    steps:\n" + step + ": ignored\n",
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Unknown shape."),
        };
        using var repo = new Repository(history =>
        {
            history.Commit("Valid workflow", Blob(AllowList, pinned + "\n"), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Workflow with the shape", Blob(WorkflowFile,
                $"jobs:\n  build:\n    runs-on: ubuntu-latest\n{rest}on: {trigger}\npermissions: {permissions}\n"));
        });
        Assert.Null(repo.Tree(0));
        string? verdict = repo.Tree(1);
        if (diagnostic is null)
            Assert.Null(verdict);
        else
            Assert.Contains(diagnostic, verdict, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(verdict, repo.Push(0, 1));
    }

    [Fact]
    public void AliasedValuesReceiveTheSameCheckAndScriptTextIsIgnored()
    {
        const string safe = """
            name: &event push
            on: *event
            permissions: read-all
            jobs:
              run:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      echo 'uses: example/action@main'
                      echo 'permissions: write-all'
                      echo 'on: workflow_run'
            # uses: example/action@main
            """;
        string sha = new('a', 40);
        string action = "example/action@" + sha;
        string safeAction = "name: &action " + action + "\n" + ActionWorkflow("*action");
        using var repo = new Repository(history =>
        {
            history.Commit("Alias of a safe trigger", Blob(AllowList, action + "\n"), Blob(WorkflowFile, safe));
            history.Commit("Alias of a forbidden trigger", Blob(WorkflowFile, safe.Replace("&event push", "&event workflow_run", StringComparison.Ordinal)));
            history.Commit("Alias of a pinned action", Blob(WorkflowFile, safeAction));
            history.Commit("Alias of an unpinned action", Blob(WorkflowFile, safeAction.Replace(sha, "main", StringComparison.Ordinal)));
        });
        Assert.Null(repo.Tree(0));
        Assert.Contains("forbidden trigger", repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
        Assert.Null(repo.Push(1, 2));
        Assert.Contains("full commit SHA", repo.Push(2, 3), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ActionsAndReusableWorkflowsRequireTheirExactAllowListedFullCommit()
    {
        string sha = new('a', 40);
        string other = new('b', 40);
        string action = "example/actions/build@" + sha;
        string reusable = "example/workflows/.github/workflows/check.yml@" + sha;
        string list = action + " # first-party fixture\n" + reusable + "\n";
        using var repo = new Repository(history =>
        {
            history.Commit("Pinned step", Blob(AllowList, list), Blob(WorkflowFile, ActionWorkflow(action)));
            history.Commit("Pinned reusable workflow", Blob(WorkflowFile, ReusableWorkflow(reusable)));
            history.Commit("Short commit", Blob(WorkflowFile, ActionWorkflow("example/actions/build@" + sha[..39])));
            history.Commit("Unlisted commit", Blob(WorkflowFile, ActionWorkflow("example/actions/build@" + other)));
            history.Commit("Unlisted reusable workflow", Blob(WorkflowFile, ReusableWorkflow(reusable.Replace(sha, other, StringComparison.Ordinal))));
            history.Commit("Different action path", Blob(WorkflowFile, ActionWorkflow(action.Replace("/build@", "/release@", StringComparison.Ordinal))));
            history.Commit("Expressions do not name one commit", Blob(WorkflowFile, ActionWorkflow("'example/actions/build@${{ inputs.ref }}'")));
        });
        Assert.Null(repo.Tree(0));
        Assert.Null(repo.Push(0, 1));
        Assert.Contains("full commit SHA", repo.Push(1, 2), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allow list", repo.Push(2, 3), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allow list", repo.Push(3, 4), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allow list", repo.Push(4, 5), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("full commit SHA", repo.Push(5, 6), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void QuotedFlowAndFoldedUsesReceiveTheSamePinCheck()
    {
        string allowed = "example/action@" + new string('a', 40);
        string folded = "on: [push]\npermissions: {}\njobs:\n  build:\n    uses: >-\n      " + allowed + "\n";
        using var repo = new Repository(history =>
        {
            history.Commit("Allowed quoted uses in a flow mapping", Blob(AllowList, allowed + "\n"), Blob(WorkflowFile, ReusableWorkflow(allowed)));
            history.Commit("Allowed folded uses", Blob(WorkflowFile, folded));
            history.Commit("Unlisted folded uses", Blob(WorkflowFile, folded.Replace("example/action", "example/other", StringComparison.Ordinal)));
        });
        Assert.Null(repo.Tree(0));
        Assert.Null(repo.Push(0, 1));
        Assert.Contains("allow list", repo.Push(1, 2), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AContainerActionRequiresAnExactAllowListedDigest()
    {
        const string image = "docker://registry.example.invalid/team/tool";
        string pin = "@sha256:" + new string('a', 64);
        string exact = image + pin;
        using var repo = new Repository(history =>
        {
            history.Commit("Pinned image", Blob(AllowList, exact + "\n"), Blob(WorkflowFile, ActionWorkflow(exact)));
            history.Commit("Tagged image", Blob(WorkflowFile, ActionWorkflow(image + ":stable")));
            history.Commit("Short digest", Blob(WorkflowFile, ActionWorkflow(exact[..^1])));
            history.Commit("Different registry image", Blob(WorkflowFile, ActionWorkflow(image + "-other" + pin)));
        });
        Assert.Null(repo.Tree(0));
        Assert.Contains("digest", repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("digest", repo.Push(1, 2), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allow list", repo.Push(2, 3), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("docker", "docker://")]
    [InlineData("Docker", "DOCKER://")]
    public void ALocalDockerActionRequiresAnExactAllowListedRegistryDigest(string runtime, string scheme)
    {
        const string registry = "registry.example.invalid/team/tool";
        string digest = "@sha256:" + new string('a', 64);
        string pinned = "docker://" + registry + digest;
        using var repo = new Repository(history =>
        {
            history.Commit("Build the local Dockerfile", Blob(AllowList, pinned + "\n"),
                Blob(WorkflowFile, ActionWorkflow("./.github/actions/prepare")),
                Blob(".github/actions/prepare/Dockerfile", "FROM scratch\n"),
                Blob(CompositeFile, Manifest("Dockerfile")));
            history.Commit("Use the approved registry image", Blob(CompositeFile, Manifest(pinned)));
            history.Commit("Use a mutable registry tag", Blob(CompositeFile, Manifest(scheme + registry + ":stable")));
            history.Commit("Use an unlisted registry image", Blob(CompositeFile, Manifest("docker://" + registry + "-other" + digest)));
        });

        Assert.Null(repo.Tree(0));
        Assert.Null(repo.Push(0, 1));
        string? tagged = repo.Push(1, 2);
        Assert.Contains("digest", tagged, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(repo.Tree(2), tagged);
        string? unlisted = repo.Push(1, 3);
        Assert.Contains("allow list", unlisted, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(repo.Tree(3), unlisted);

        string Manifest(string image) => $"name: prepare\nruns: {{using: {runtime}, image: '{image}'}}\n";
    }

    [Fact]
    public void LocalReusableWorkflowsAndCompositeActionsAreCheckedTransitively()
    {
        string action = "example/action@" + new string('a', 40);
        string validReusable = ActionWorkflow("./.github/actions/prepare").Replace("on: push", "on: workflow_call", StringComparison.Ordinal);
        using var repo = new Repository(history =>
        {
            history.Commit("Local workflow calls local action", Blob(AllowList, action + "\n"),
                Blob(WorkflowFile, ReusableWorkflow("./" + LocalWorkflowFile)), Blob(LocalWorkflowFile, validReusable), Blob(CompositeFile, Composite(action)));
            history.Commit("Composite references an unlisted action", Blob(CompositeFile, Composite(action.Replace("example/action", "example/other", StringComparison.Ordinal))));
            history.Commit("Reusable workflow changes its trigger", Blob(CompositeFile, Composite(action)),
                Blob(LocalWorkflowFile, validReusable.Replace("workflow_call", "workflow_run", StringComparison.Ordinal)));
            history.Commit("Referenced action is missing", [CompositeFile], Blob(LocalWorkflowFile, validReusable));
            history.Commit("Referenced workflow is missing", [LocalWorkflowFile], Blob(CompositeFile, Composite(action)));
        });
        Assert.Null(repo.Tree(0));
        Assert.Contains("allow list", repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("forbidden trigger", repo.Push(1, 2), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("local", repo.Push(2, 3), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("local", repo.Push(3, 4), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Composite")]
    [InlineData("COMPOSITE")]
    public void CompositeActionRuntimeSpellingDoesNotChangeThePolicy(string runtime)
    {
        string approved = "example/action@" + new string('a', 40);
        string unlisted = "example/action@" + new string('b', 40);
        using var repo = new Repository(history =>
        {
            history.Commit("Use an approved composite action step", Blob(AllowList, approved + "\n"),
                Blob(WorkflowFile, ActionWorkflow("./.github/actions/prepare")), Blob(CompositeFile, Composite(approved, runtime)));
            history.Commit("Use an unlisted composite action step", Blob(CompositeFile, Composite(unlisted, runtime)));
        });

        Assert.Null(repo.Tree(0));
        string? refusal = repo.Push(0, 1);
        Assert.Contains("allow list", refusal, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(repo.Tree(1), refusal);
    }

    [Theory]
    [InlineData("./elsewhere")]
    [InlineData("./.github/workflows/../workflows/reusable.yaml")]
    [InlineData("./.github/actions/prepare/../prepare")]
    public void ALocalReferenceCannotLeaveOrTraverseItsPolicyDirectory(string reference)
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Local policy files", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow),
                Blob(LocalWorkflowFile, "on: workflow_call\npermissions: {}\njobs: {}\n"),
                Blob(CompositeFile, "runs: {using: composite, steps: [{run: 'echo safe', shell: bash}]}\n"),
                Blob("elsewhere/action.yml", "runs: {using: composite, steps: [{run: 'echo safe', shell: bash}]}\n"));
            history.Commit("Unsupported local path", Blob(WorkflowFile, ActionWorkflow(reference)));
        });
        Assert.Null(repo.Tree(0));
        Assert.Contains("local", repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnlyActionReferencesAreCheckedAndLocalNonCompositeActionsAreAllowed()
    {
        const string workflow = """
            on:
              workflow_dispatch:
                inputs:
                  uses:
                    type: string
            permissions: {}
            jobs:
              prepare:
                runs-on: ubuntu-latest
                steps:
                  - uses: ./.github/actions/script
                    with:
                      uses: plain text
                  - uses: ./.github/actions/container
            """;
        using var repo = new Repository(history =>
        {
            history.Commit("Valid input names and local actions", Blob(AllowList, ""), Blob(WorkflowFile, workflow),
                Blob(".github/actions/script/action.yml", "runs: {using: node24, main: index.js}"),
                Blob(".github/actions/container/action.yml", "runs: {using: docker, image: Dockerfile}"));
        });
        Assert.Null(repo.Tree(0));
    }

    [Fact]
    public void AnActionOnlyHeadNeedsNoAllowListUnlessTheActionHasExternalReferences()
    {
        using var repo = new Repository(history =>
        {
            history.Commit("No workflows", Blob("README.md", "Documentation\n"));
            history.Commit("Local code only", Blob(CompositeFile, "runs: {using: composite, steps: [{run: 'echo safe', shell: bash}]}"));
            history.Commit("Uses external code", Blob(CompositeFile, Composite("example/action@" + new string('a', 40))));
        });
        Assert.Null(repo.Push(0, 1));
        Assert.Contains("allow list", repo.Push(1, 2), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnAllowListOnlyChangeRechecksTheCommittedWorkflows()
    {
        const string custom = "configuration/action-approvals";
        string action = "example/action@" + new string('a', 40);
        using var repo = new Repository(history =>
        {
            history.Commit("Two allow lists", Blob(WorkflowFile, ActionWorkflow(action)), Blob(AllowList, action + "\n"), Blob(custom, action + "\n"));
            history.Commit("Remove the default approval", Blob(AllowList, "# no approved actions\n"));
            history.Commit("Remove the custom approval", Blob(custom, "# no approved actions\n"));
        });
        Assert.Null(repo.Tree(0));
        Assert.Null(repo.Tree(0, custom));
        Assert.Contains("allow list", repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
        Assert.Null(repo.Push(0, 1, custom));
        Assert.Contains("allow list", repo.Push(1, 2, custom), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(WorkflowFile)]
    [InlineData(CompositeFile)]
    public void AnAllowListPathDoesNotHideAPolicyDocument(string path)
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Start without policy files", Blob("README.md", "Documentation\n"));
            history.Commit("Add an allow list at a policy document path", Blob(path, "# no approved actions\n"));
        });

        Assert.Null(repo.Tree(0, path));
        string? refusal = repo.Push(0, 1, path);
        Assert.NotNull(refusal);
        Assert.Equal(repo.Tree(1, path), refusal);
    }

    [Fact]
    public void AnUnrelatedRangeSkipsPolicyButARevertedWorkflowChangeChecksItsHead()
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Existing workflow", Blob(AllowList, ""), Blob(WorkflowFile, ForbiddenWorkflow));
            history.Commit("Update an unrelated file", Blob("README.md", "Documentation\n"));
            history.Commit("Update the workflow", Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Restore the workflow", Blob(WorkflowFile, ForbiddenWorkflow));
            history.Commit("Remove the last workflow", [WorkflowFile]);
        });
        Assert.NotNull(repo.Tree(0));
        Assert.Null(repo.Push(0, 1));
        Assert.Null(repo.Push(1, 2));
        Assert.Contains("forbidden trigger", repo.Push(1, 3), StringComparison.OrdinalIgnoreCase);
        Assert.Null(repo.Push(3, 4));
    }

    [Fact]
    public void ARepositoryWithoutWorkflowsNeedsNoAllowListButAddingAWorkflowDoes()
    {
        using var repo = new Repository(history =>
        {
            history.Commit("No workflows", Blob("README.md", "Documentation\n"));
            history.Commit("Workflow directory documentation", Blob(".github/workflows/README.md", "Instructions\n"));
            history.Commit("First workflow without an allow list", Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Declare an empty allow list", Blob(AllowList, "# Workflow uses no external actions.\n"));
            history.Commit("Remove the allow list", [AllowList]);
        });
        Assert.Null(repo.Push(0, 1));
        Assert.Contains("allow list", repo.Push(1, 2), StringComparison.OrdinalIgnoreCase);
        Assert.Null(repo.Push(2, 3));
        Assert.Contains("allow list", repo.Push(3, 4), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NeitherAnUncommittedFixNorAnUncommittedAllowListCanAdmitAHead()
    {
        using var repo = new Repository(history =>
        {
            history.Commit("No workflows", Blob("README.md", "Documentation\n"));
            history.Commit("Add a forbidden workflow", Blob(AllowList, ""), Blob(WorkflowFile, ForbiddenWorkflow));
            history.Commit("Add safe workflow without an allow list", [AllowList], Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Add a committed allow list", Blob(AllowList, ""));
        });
        GitHistory.Run(repo.Root, "checkout", "--quiet", "--detach", repo.Commits[3]);
        File.WriteAllText(Path.Combine(repo.Root, WorkflowFile), ForbiddenWorkflow);
        Assert.Contains("forbidden trigger", repo.Push(0, 1), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allow list", repo.Push(0, 2), StringComparison.OrdinalIgnoreCase);
        Assert.Null(repo.Push(0, 3));
    }

    [Theory]
    [InlineData(AllowList)]
    [InlineData(WorkflowFile)]
    [InlineData(CompositeFile)]
    public void AWorkflowPolicyInputMustBeARegularGitBlob(string path)
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Regular sources", Blob(AllowList, ""), Blob(WorkflowFile, ActionWorkflow("./.github/actions/prepare")),
                Blob(CompositeFile, "runs: {using: composite, steps: [{run: 'echo safe', shell: bash}]}\n"));
            history.Commit("Replace policy input with a symlink", Blob(path, "README.md", "120000"));
        });
        Assert.Null(repo.Tree(0));
        Assert.NotNull(repo.Push(0, 1));
    }

    [Fact]
    public void UnreadableCommitPathsFailClosed()
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Initial files", Blob("README.md", "Documentation\n"));
            history.Commit("Add a safe workflow", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
        });
        string missing = new('0', 40);
        var adapter = new GitPushAdapter();
        Assert.Null(repo.Push(0, 1));
        Assert.NotNull(adapter.CheckWorkflowPolicy(repo.Root, new("fixture", "target", repo.Commits[1], missing, null, repo.Commits[0]), AllowList));
        Assert.NotNull(adapter.CheckWorkflowTree(repo.Root, missing, AllowList));
    }

    [Fact]
    public void ALinkedWorktreeChecksItsExactCommittedWorkflow()
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Start without workflows", Blob("README.md", "Documentation\n"));
            history.Commit("Add an allowed workflow", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Change to a forbidden trigger", Blob(WorkflowFile, ForbiddenWorkflow));
        });
        string worktree = Path.Combine(repo.Root, "linked worktree");
        GitHistory.Run(repo.Root, "worktree", "add", "--detach", worktree, repo.Commits[1]);
        string path = Path.Combine(worktree, WorkflowFile);
        var adapter = new GitPushAdapter();
        File.WriteAllText(path, ForbiddenWorkflow);

        Assert.Null(adapter.CheckWorkflowTree(worktree, repo.Commits[1], AllowList));
        Assert.Contains("forbidden trigger", adapter.CheckWorkflowTree(worktree, repo.Commits[2], AllowList), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AWorkflowFromOneMergeParentIsCheckedAtThePushedHead()
    {
        using var repo = new Repository(history =>
        {
            history.Commit("Recorded branch head", Blob(AllowList, ""), Blob(WorkflowFile, ValidWorkflow));
            history.Commit("Target branch changed its workflow", Blob(WorkflowFile, ForbiddenWorkflow));
        });
        string tree = GitHistory.Run(repo.Root, "rev-parse", repo.Commits[1] + "^{tree}").Trim();
        string merged = GitHistory.Run(repo.Root, "-c", "user.name=Workflow fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit-tree", tree, "-p", repo.Commits[0], "-p", repo.Commits[1], "-m", "Combine branch and target").Trim();
        var plan = new PushPlan("fixture", "target", merged, repo.Commits[0], repo.Commits[0], repo.Commits[1]);
        Assert.Contains("forbidden trigger", new GitPushAdapter().CheckWorkflowPolicy(repo.Root, plan, AllowList), StringComparison.OrdinalIgnoreCase);
    }

    private static string FindCheckout()
    {
        string? checkout = AppContext.BaseDirectory;
        while (checkout is not null && !File.Exists(Path.Combine(checkout, "Vericairn.slnx")))
            checkout = Path.GetDirectoryName(checkout);
        Assert.NotNull(checkout);
        return checkout;
    }

    private static (string Mode, string Path, byte[] Bytes) Blob(string path, string text, string mode = "100644") =>
        ExactCommitReadTests.File(path, text, mode);

    private static string ActionWorkflow(string action) => $$"""
        on: push
        permissions: read-all
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: {{action}}
        """;

    private static string ReusableWorkflow(string action) => $$"""
        on: push
        permissions: {}
        jobs: { call: { 'uses': '{{action}}' } }
        """;

    private static string Composite(string action, string runtime = "composite") => $$"""
        name: prepare
        runs:
          using: {{runtime}}
          steps:
            - uses: {{action}}
        """;

    private sealed class Repository : IDisposable
    {
        private readonly GitPushAdapter adapter = new();

        internal Repository(Action<GitHistory> build)
        {
            Root = Directory.CreateTempSubdirectory("vc-workflow-policy-").FullName;
            try
            {
                GitHistory.Run(Root, "init", "--quiet");
                GitHistory.Run(Root, "config", "core.autocrlf", "false");
                GitHistory.Import(Root, build);
                Commits = GitHistory.Commits(Root);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal string Root { get; }
        internal string[] Commits { get; }
        internal string? Tree(int head, string allowList = AllowList, string? destination = null) =>
            adapter.CheckWorkflowTree(Root, Commits[head], allowList, destination);

        internal string? Push(int start, int head, string allowList = AllowList) =>
            adapter.CheckWorkflowPolicy(Root, Plan(start, head), allowList);

        internal string? PushTo(int start, int head, string destination)
        {
            PushPolicyCheck? policy = ((IPushPolicySource)adapter).PolicyForPush(destination, null, out _);
            Assert.NotNull(policy);
            return policy.ReadAndCheck(Root, Plan(start, head));
        }

        private PushPlan Plan(int start, int head) => new("fixture", "target", Commits[head], Commits[start], null, Commits[start]);

        public void Dispose()
        {
            try
            {
                // Git writes read-only objects, which Windows refuses to delete.
                TestDirectoryCleanup.Delete(Root, clearReadOnlyFiles: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Keep teardown failures from replacing the fixture's error or the test result.
            }
        }
    }
}
