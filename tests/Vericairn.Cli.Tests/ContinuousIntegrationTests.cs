// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Cli.Tests;

/// <summary>
/// Repository-map rule 6 asks for a secret scan before every push to a public repository, and continuous integration ran none.
/// A branch pushed to a public repository is visible at once, so secret-scan.yml scans every branch push, pull request and
/// manual run, apart from ci.yml's build: gitleaks' own release, pinned by version and by the SHA-256 its checksums file gives,
/// over the commits the event brings, failing on any finding with its secret redacted, and nothing the scanned commits carry
/// can silence one.
/// </summary>
public class ContinuousIntegrationTests
{
    // gitleaks_8.30.1_linux_x64.tar.gz in gitleaks_8.30.1_checksums.txt of the v8.30.1 release on GitHub.
    private const string GitleaksVersion = "8.30.1";
    private const string GitleaksSha256 = "551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb";
    private static readonly string[] ProjectDirectories = ["src", "tests", "tools"];

    [Fact]
    public void EveryJobHasAnExplicitTimeLimit()
    {
        foreach (string file in WorkflowFiles())
        {
            foreach (string job in Jobs(Read(file)))
            {
                Assert.DoesNotContain("continue-on-error", job, StringComparison.Ordinal);
                string[] properties = job.Split('\n').Where(line => line.StartsWith("    ", StringComparison.Ordinal)
                    && line.Length > 4 && line[4] != ' ').ToArray();
                if (properties.Any(line => line.StartsWith("    uses:", StringComparison.Ordinal)))
                {
                    // GitHub forbids a timeout on a reusable-workflow caller. Its runnable jobs are checked in package.yml.
                    Assert.Contains("    uses: ./.github/workflows/package.yml", properties);
                    Assert.DoesNotContain(properties, line => line.StartsWith("    timeout-minutes:", StringComparison.Ordinal));
                    continue;
                }

                Assert.Contains(properties, line => line.StartsWith("    runs-on:", StringComparison.Ordinal));
                string timeout = Assert.Single(properties, line => line.StartsWith("    timeout-minutes:", StringComparison.Ordinal));
                // A release is dispatched once, so its test jobs alone have more than an hour.
                bool releaseTests = Path.GetFileName(file) == "release.yml" && job.TrimStart().StartsWith("verify:", StringComparison.Ordinal);
                Assert.Matches(releaseTests ? "^    timeout-minutes: 90$" : "^    timeout-minutes: (?:[1-5][0-9]|60)$", timeout);
            }
        }
    }

    [Theory]
    [InlineData("ci.yml", "queue-tested:", 10)]
    [InlineData("ci.yml", "plan:", 10)]
    [InlineData("ci.yml", "workflow-policy:", 15)]
    [InlineData("ci.yml", "build-test:", 60)]
    [InlineData("ci.yml", "dotnet-11:", 30)]
    [InlineData("ci.yml", "remote-ios:", 45)]
    [InlineData("ci.yml", "remote-android:", 45)]
    [InlineData("ci.yml", "docs-check:", 30)]
    [InlineData("ci.yml", "ci-gate:", 10)]
    [InlineData("retry.yml", "runner-failures:", 10)]
    [InlineData("release.yml", "verify:", 90)]
    [InlineData("package.yml", "enclave-helper:", 20)]
    [InlineData("package.yml", "package:", 45)]
    [InlineData("package.yml", "published-cli:", 30)]
    [InlineData("release.yml", "draft:", 20)]
    [InlineData("nuget.yml", "publish:", 20)]
    [InlineData("mcp-registry.yml", "publish:", 45)]
    [InlineData("secret-scan.yml", "secret-scan:", 15)]
    public void JobTimeLimitsLeaveRoomForNormalRuns(string file, string job, int minutes)
    {
        string workflow = Read(Path.Combine(RepositoryRoot(), ".github", "workflows", file));
        AssertTimeout(Block(workflow, job, 2), 4, minutes);
    }

    [Fact]
    public void EveryPackageInstallAndDownloadHasATenMinuteTimeLimit()
    {
        string[] installs = WorkflowFiles().SelectMany(file => Steps(Read(file))).Where(InstallsOrDownloadsPackages).ToArray();
        Assert.NotEmpty(installs);
        foreach (string step in installs)
        {
            AssertTimeout(step, 8, 10);
            Assert.DoesNotContain("continue-on-error", step, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void WindowsNativeHookFixturesUseTheHostedVisualCppToolchain()
    {
        string github = Path.Combine(RepositoryRoot(), ".github");
        foreach ((string file, string job) in new[] { ("ci.yml", "build-test:"), ("release.yml", "verify:") })
        {
            string workflow = Read(Path.Combine(github, "workflows", file));
            string windows = Block(Block(workflow, job, 2), "- name: Test with the hosted Visual C++ toolchain", 6);
            Assert.Contains("if: runner.os == 'Windows'", windows, StringComparison.Ordinal);
            Assert.Contains("shell: pwsh", windows, StringComparison.Ordinal);
            Assert.Contains("run: ./.github/workflows/test-windows.ps1 --share", windows, StringComparison.Ordinal);
        }
        string setup = Read(Path.Combine(github, "workflows", "run-windows-share.ps1"));
        Assert.Contains("-requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64", setup, StringComparison.Ordinal);
        Assert.Contains("Launch-VsDevShell.ps1", setup, StringComparison.Ordinal);
        Assert.Contains("Test-Path -LiteralPath $compiler -PathType Leaf", setup, StringComparison.Ordinal);
        Assert.Contains("$env:VERICAIRN_TEST_NATIVE_C_COMPILER = $compiler", setup, StringComparison.Ordinal);
        Assert.Contains("python .github/workflows/run-tests-windows.py --run-tests @args", setup, StringComparison.Ordinal);
    }

    [Fact]
    public void PullRequestsUseTheCheckedPushWorkflowPolicy()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        Assert.True(File.Exists(Path.Combine(workflows, "actions.allow")));
        string ci = Read(Path.Combine(workflows, "ci.yml"));
        string policy = Block(ci, "workflow-policy:", 2);
        string check = Block(policy, "- name: Check workflows with the checked-push policy", 6);
        Assert.Contains("dotnet test --project tests/Vericairn.Runtime.Tests/Vericairn.Runtime.Tests.csproj --configuration Release --no-restore", check, StringComparison.Ordinal);
        Assert.Contains("-- --filter-class Vericairn.Runtime.Tests.WorkflowPolicyCheckoutTests\n", check, StringComparison.Ordinal);
        Assert.DoesNotContain("if:", check, StringComparison.Ordinal);
        string restore = Block(policy, "- name: Restore (locked)", 6);
        Assert.Contains("dotnet restore tests/Vericairn.Runtime.Tests/Vericairn.Runtime.Tests.csproj --locked-mode", restore, StringComparison.Ordinal);
        Assert.Contains("global-json-file: global.json", Assert.Single(Steps(policy), step => step.Contains("uses: actions/setup-dotnet@", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("workflow-policy", Block(ci, "ci-gate:", 2), StringComparison.Ordinal);
        Assert.Contains("ruby .github/scripts/test-workflow-actions.rb", policy, StringComparison.Ordinal);
        Assert.Contains("python3 -m unittest discover", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryPublishingJobWaitsForTheOperatorInTheProtectedReleaseEnvironment()
    {
        // CI-08: two package compromises this month shipped through the projects' own trusted-publishing workflows, with valid
        // provenance. The operator creates the environment release with themselves as required reviewer and binds nuget.org's
        // Trusted Publishing policy to it; the workflows name it and hold no credential.
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        foreach (string file in new[] { "nuget.yml", "mcp-registry.yml" })
        {
            string publish = Block(Read(Path.Combine(workflows, file)), "publish:", 2);
            Assert.Contains("\n    environment: release\n", publish, StringComparison.Ordinal);
            Assert.Contains("      id-token: write\n", publish, StringComparison.Ordinal);
        }

        int gated = 0;
        foreach (string file in WorkflowFiles())
        {
            string text = Read(file);
            // One protected environment, named, never configured or bypassed from a workflow.
            foreach (string line in text.Split('\n').Where(line => line.TrimStart().StartsWith("environment:", StringComparison.Ordinal)))
                Assert.Equal("    environment: release", line);
            foreach (string job in Jobs(text))
            {
                // A later publishing job, such as Homebrew's or winget's, requests an identity token or reads a secret.
                bool publishes = job.Contains("id-token: write", StringComparison.Ordinal) || job.Contains("secrets.", StringComparison.Ordinal);
                Assert.Equal(publishes, job.Contains("\n    environment: release\n", StringComparison.Ordinal));
                if (publishes) gated++;
            }
        }
        Assert.Equal(2, gated);
    }

    [Fact]
    public void TheAllowListRecordsEachGitHubActionsOwnerAndRepositoryIdsAndCiChecksThem()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        string[] entries = Read(Path.Combine(workflows, "actions.allow")).Split('\n').Where(line => line.Length > 0 && !line.StartsWith('#')).ToArray();
        Assert.NotEmpty(entries);
        foreach (string entry in entries.Where(entry => !entry.StartsWith("docker://", StringComparison.Ordinal)))
            Assert.Matches(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)*@[0-9a-f]{40} owner=[1-9][0-9]* repository=[1-9][0-9]*(?: #.*)?$", entry);
        Assert.Contains("actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 owner=44036562 repository=197814629 # v7.0.1", entries);
        Assert.Contains("NuGet/login@8d196754b4036150537f80ac539e15c2f1028841 owner=968310 repository=1037624552 # v1.2.0", entries);

        string policy = Block(Read(Path.Combine(workflows, "ci.yml")), "workflow-policy:", 2);
        string identities = Block(policy, "- name: Check each allowed action's owner and repository ids and its pinned commit at GitHub", 6);
        Assert.Contains("GH_TOKEN: ${{ github.token }}\n", identities, StringComparison.Ordinal);
        Assert.Contains("run: ruby .github/scripts/check-workflow-actions.rb --identities\n", identities, StringComparison.Ordinal);
        string checker = Read(Path.Combine(RepositoryRoot(), ".github", "scripts", "check-workflow-actions.rb"));
        Assert.Contains("repository['id'] != entry[:repository_id] || repository.dig('owner', 'id') != entry[:owner_id]", checker, StringComparison.Ordinal);
        Assert.Contains("repos/#{entry[:owner]}/#{entry[:repository]}/commits/#{entry[:commit]}", checker, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void APinnedWorkflowLinterRunsInCiAndFailsOnItsFindings()
    {
        string policy = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "ci.yml")), "workflow-policy:", 2);
        const string installName = "- name: Install the pinned workflow linter";
        const string lintName = "- name: Lint every workflow";
        string install = Block(policy, installName, 6);
        Assert.Contains("set -eu\n", install, StringComparison.Ordinal);
        Assert.Contains("\"https://github.com/rhysd/actionlint/releases/download/v1.7.12/actionlint_1.7.12_linux_amd64.tar.gz\"\n", install, StringComparison.Ordinal);
        Assert.Contains("echo \"8aca8db96f1b94770f1b0d72b6dddcb1ebb8123cb3712530b08cc387b349a3d8  actionlint.tar.gz\" | sha256sum -c -\n", install, StringComparison.Ordinal);
        Assert.Contains("\"https://github.com/koalaman/shellcheck/releases/download/v0.11.0/shellcheck-v0.11.0.linux.x86_64.tar.gz\"\n", install, StringComparison.Ordinal);
        Assert.Contains("echo \"b7af85e41cc99489dcc21d66c6d5f3685138f06d34651e6d34b42ec6d54fe6f6  shellcheck.tar.gz\" | sha256sum -c -\n", install, StringComparison.Ordinal);
        string lint = Block(policy, lintName, 6);
        Assert.Contains("run: '\"$RUNNER_TEMP/lint/actionlint\" -shellcheck \"$RUNNER_TEMP/lint/shellcheck\" -pyflakes= .github/workflows/*.yml'\n", lint, StringComparison.Ordinal);
        Assert.DoesNotContain("if:", lint, StringComparison.Ordinal);
        Assert.DoesNotContain("||", lint, StringComparison.Ordinal);
        Assert.True(policy.IndexOf(installName, StringComparison.Ordinal) < policy.IndexOf(lintName, StringComparison.Ordinal));
        // Every intended ShellCheck exception is disabled on its own line beside the comment that says why.
        foreach (string file in WorkflowFiles())
            foreach (string line in Read(file).Split('\n').Where(line => line.Contains("shellcheck disable", StringComparison.Ordinal)))
                Assert.Equal("          # shellcheck disable=SC2016", line);
    }

    [Fact]
    public void ThePackagingPathVerifiesThePackagesAndNugetRunsOnlyForPublication()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        string workflow = Read(Path.Combine(workflows, "nuget.yml"));
        // A job skipped on every pull request is a check that never passes, which a checked merge refuses.
        string triggers = Block(workflow, "on:", 0);
        Assert.DoesNotContain("pull_request", triggers, StringComparison.Ordinal);
        Assert.DoesNotContain("merge_group", triggers, StringComparison.Ordinal);
        Assert.Contains("\n  release:\n", triggers, StringComparison.Ordinal);
        Assert.Contains("\n  workflow_dispatch:\n", triggers, StringComparison.Ordinal);
        Assert.DoesNotContain("id-token", Block(workflow, "permissions:", 0), StringComparison.Ordinal);
        Assert.DoesNotContain("\n  verify:\n", workflow, StringComparison.Ordinal);
        const string verifier = "python3 .github/scripts/verify-packages.py";
        string publish = Block(workflow, "publish:", 2);
        Assert.Contains("if: github.event_name == 'release' || github.event_name == 'workflow_dispatch'", publish, StringComparison.Ordinal);
        Assert.Contains("id-token: write", publish, StringComparison.Ordinal);
        Assert.Contains(verifier + " packages", publish, StringComparison.Ordinal);
        Assert.True(publish.IndexOf(verifier, StringComparison.Ordinal) < publish.IndexOf("NuGet/login@", StringComparison.Ordinal));
        Assert.DoesNotContain("dotnet pack", publish, StringComparison.Ordinal);

        string package = Block(Read(Path.Combine(workflows, "package.yml")), "package:", 2);
        Assert.Contains("dotnet restore --locked-mode", package, StringComparison.Ordinal);
        Assert.Contains("dotnet pack --no-restore --configuration Release --output dist", package, StringComparison.Ordinal);
        Assert.Contains(verifier + " dist", package, StringComparison.Ordinal);
        int sums = package.IndexOf("sha256sum -- * > SHA256SUMS", StringComparison.Ordinal);
        Assert.True(sums > 0 && sums < package.IndexOf(verifier, StringComparison.Ordinal));
        foreach (string forbidden in new[] { "NuGet/login", "nuget push", "id-token", "gh release" })
            Assert.DoesNotContain(forbidden, package, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryBranchPushAndPullRequestIsScannedForSecretsByAPinnedAndVerifiedGitleaks()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        string workflow = Read(Path.Combine(workflows, "secret-scan.yml"));

        // Every branch push, pull request, merge queue group and manual run, in a workflow of its own; the build stays in ci.yml,
        // without the scan. The merge queue's temporary branches are scanned by their merge_group run, not again as pushes.
        string triggers = Block(workflow, "on:", 0);
        Assert.Contains("\n  push:\n    branches: ['**', '!gh-readonly-queue/**']\n", triggers, StringComparison.Ordinal);
        Assert.Contains("\n  pull_request:\n", triggers, StringComparison.Ordinal);
        Assert.Contains("\n  merge_group:\n", triggers, StringComparison.Ordinal);
        Assert.Contains("\n  workflow_dispatch:\n", triggers, StringComparison.Ordinal);
        Assert.Contains("\npermissions:\n  contents: read\n", workflow, StringComparison.Ordinal);
        // ci.yml installs the same pinned gitleaks for the secret scan's own tests, and scans nothing with it.
        string ci = Read(Path.Combine(workflows, "ci.yml"));
        Assert.DoesNotContain("gitleaks\" detect", ci, StringComparison.Ordinal);
        Assert.DoesNotContain("gitleaks git", ci, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  secret-scan:", ci, StringComparison.Ordinal);
        string install = Block(ci, "- name: Install gitleaks for the scanner's tests", 6);
        Assert.Contains($"GITLEAKS_VERSION: {GitleaksVersion}\n", install, StringComparison.Ordinal);
        Assert.Contains($"GITLEAKS_SHA256: {GitleaksSha256}\n", install, StringComparison.Ordinal);
        Assert.Contains("sha256sum --check --strict", install, StringComparison.Ordinal);
        Assert.Contains("\n  build-test:\n", ci, StringComparison.Ordinal);

        // One job on Linux, which nothing gates but a push that deletes a branch.
        Assert.Equal(["  secret-scan:"], Block(workflow, "jobs:", 0).Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal) && l.Length > 2 && l[2] != ' '));
        string scan = Block(workflow, "secret-scan:", 2);
        Assert.Contains("\n    if: ${{ !github.event.deleted }}\n", scan, StringComparison.Ordinal);
        Assert.Contains("\n    runs-on: ubuntu-latest\n", scan, StringComparison.Ordinal);
        Assert.DoesNotContain("strategy:", scan, StringComparison.Ordinal);
        Assert.DoesNotContain("needs:", scan, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", scan, StringComparison.Ordinal);

        // gitleaks' own release archive, pinned by version and checked against the SHA-256 written here before it is unpacked
        // and run; the job uses no action beyond the pinned checkout (gitleaks-action needs a license key for an organization)
        // and no secret.
        Assert.Contains($"\n      GITLEAKS_VERSION: {GitleaksVersion}\n", scan, StringComparison.Ordinal);
        Assert.Contains($"\n      GITLEAKS_SHA256: {GitleaksSha256}\n", scan, StringComparison.Ordinal);
        Assert.Contains("archive=\"gitleaks_${GITLEAKS_VERSION}_linux_x64.tar.gz\"", scan, StringComparison.Ordinal);
        Assert.Contains("\"https://github.com/gitleaks/gitleaks/releases/download/v${GITLEAKS_VERSION}/$archive\"", scan, StringComparison.Ordinal);
        int verified = scan.IndexOf("echo \"$GITLEAKS_SHA256  $dir/$archive\" | sha256sum --check --strict\n", StringComparison.Ordinal);
        int unpacked = scan.IndexOf("tar -xzf \"$dir/$archive\"", StringComparison.Ordinal);
        int detect = scan.IndexOf("\"$RUNNER_TEMP/gitleaks/gitleaks\" detect ", StringComparison.Ordinal);
        Assert.True(verified > 0 && unpacked > verified && detect > unpacked, "The archive is verified before it is unpacked, and unpacked before it runs.");
        Assert.Equal(["actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1"], scan.Split('\n').Where(l => l.TrimStart().StartsWith("- uses: ", StringComparison.Ordinal) || l.TrimStart().StartsWith("uses: ", StringComparison.Ordinal)).Select(l => l[(l.IndexOf("uses: ", StringComparison.Ordinal) + 6)..]));
        Assert.DoesNotContain(workflow.Split('\n'), l => l.Contains("uses:", StringComparison.Ordinal) && l.Contains("gitleaks", StringComparison.Ordinal));
        Assert.DoesNotContain("secrets.", scan, StringComparison.Ordinal);

        // The commits each event brings, read with the whole history at hand and no token left in the clone: a pull request's;
        // a push's, or a new branch's own, or the whole history when the default branch's previous tip is gone; everything for a
        // manual run. An unreadable range fails the job, since gitleaks itself reports no leaks when git cannot read its range,
        // and so does an empty one, except for a push.
        Assert.Contains("\n          fetch-depth: 0\n", scan, StringComparison.Ordinal);
        Assert.Contains("\n          persist-credentials: false\n", scan, StringComparison.Ordinal);
        Assert.Contains("PR_BASE: ${{ github.event.pull_request.base.sha }}", scan, StringComparison.Ordinal);
        Assert.Contains("PR_HEAD: ${{ github.event.pull_request.head.sha }}", scan, StringComparison.Ordinal);
        Assert.Contains("GROUP_BASE: ${{ github.event.merge_group.base_sha }}", scan, StringComparison.Ordinal);
        Assert.Contains("GROUP_HEAD: ${{ github.event.merge_group.head_sha }}", scan, StringComparison.Ordinal);
        Assert.Contains("PUSH_BEFORE: ${{ github.event.before }}", scan, StringComparison.Ordinal);
        Assert.Contains("PUSH_AFTER: ${{ github.event.after }}", scan, StringComparison.Ordinal);
        Assert.Contains("DEFAULT_BRANCH: ${{ github.event.repository.default_branch }}", scan, StringComparison.Ordinal);
        Assert.Contains("pull_request) range=\"$PR_BASE..$PR_HEAD\" ;;", scan, StringComparison.Ordinal);
        Assert.Contains("merge_group) range=\"$GROUP_BASE..$GROUP_HEAD\" ;;", scan, StringComparison.Ordinal);
        Assert.Contains("if git cat-file -e \"$PUSH_BEFORE^{commit}\" 2> /dev/null; then range=\"$PUSH_BEFORE..$PUSH_AFTER\"\n", scan, StringComparison.Ordinal);
        Assert.Contains("elif [ \"$GITHUB_REF\" = \"refs/heads/$DEFAULT_BRANCH\" ]; then range=--all\n", scan, StringComparison.Ordinal);
        Assert.Contains("else range=\"origin/$DEFAULT_BRANCH..$PUSH_AFTER\"\n", scan, StringComparison.Ordinal);
        Assert.Contains("*) range=--all ;;", scan, StringComparison.Ordinal);
        int counted = scan.IndexOf("count=$(git rev-list --count \"$range\")", StringComparison.Ordinal);
        int empty = scan.IndexOf("if [ \"$count\" -eq 0 ]; then", StringComparison.Ordinal);
        int pushed = scan.IndexOf("if [ \"$EVENT\" = push ]; then", StringComparison.Ordinal);
        int refused = scan.IndexOf("exit 1\n", StringComparison.Ordinal);
        Assert.True(counted > 0 && empty > counted && pushed > empty && refused > pushed && detect > refused, "The range is read, and an empty one passed only for a push, before gitleaks runs.");

        // Every finding fails the job with its secret redacted, and nothing the scanned commits carry silences one: gitleaks
        // reads no .gitleaks.toml or .gitleaksignore from the git directory or the ignore path, and gitleaks:allow is ignored.
        string command = scan[detect..].Replace("\\\n", " ", StringComparison.Ordinal).Split('\n')[0];
        foreach (string option in new[] { "--source .git ", "--gitleaks-ignore-path \"$RUNNER_TEMP/gitleaks\" ", "--ignore-gitleaks-allow ", "--redact ", "--log-opts=\"$range\"" })
        {
            Assert.Contains(option, command, StringComparison.Ordinal);
        }

        // Only the exact product configuration may be supplied; another config flag still fails the bypass checks below.
        const string productConfig = "--config \"$GITHUB_WORKSPACE/src/Vericairn.Adapters.Git/gitleaks.toml\" ";
        Assert.Contains(productConfig, command, StringComparison.Ordinal);
        Assert.Equal(2, command.Split(productConfig, StringSplitOptions.None).Length);
        command = command.Remove(command.IndexOf(productConfig, StringComparison.Ordinal), productConfig.Length);
        foreach (string option in new[] { "--no-git", "--exit-code", "--baseline-path", "--config", "--enable-rule", "--max-target-megabytes", "--report" })
        {
            Assert.DoesNotContain(option, command, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ThePackageJobChecksOutTheHistoryItsDocumentationComparisonReads()
    {
        string package = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "package.yml")), "package:", 2);

        // A set's references are pinned to the commit that generated them, and the comparison proves that the release commit's
        // build sources agree with that commit; a shallow checkout lacks it, so 0.8.0's first release run stopped there.
        int checkout = package.IndexOf("- uses: actions/checkout@", StringComparison.Ordinal);
        int history = package.IndexOf("\n          fetch-depth: 0\n", StringComparison.Ordinal);
        int compare = package.IndexOf("--project tools/Vericairn.DocsTool -- compare", StringComparison.Ordinal);
        Assert.True(checkout > 0 && history > checkout && compare > history, "The package job checks out the complete history before it compares the documentation set.");
        // A release checks its own set, which release preparation freezes before the release build, so frozen or not; a change
        // compares a provisional set generated from its build once its version's set is frozen or before it exists.
        string docs = Block(package, "- name: Check the documentation set", 6);
        Assert.Contains("docs check \"$docs\" --documents docs/releases/documents.json", docs, StringComparison.Ordinal);
        Assert.Contains("if [ \"$RELEASE\" = true ] && [ ! -d \"$docs\" ]; then", docs, StringComparison.Ordinal);
        Assert.Contains("elif [ -d \"$docs\" ] && { [ \"$RELEASE\" = true ] || [ \"$frozen\" = false ]; }; then", docs, StringComparison.Ordinal);
        Assert.Contains("-- generate --out \"$docs\"", docs, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBillOfMaterialsUsesAPinnedToolAndDescribesWhatTheDistributablesShip()
    {
        string package = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "package.yml")), "package:", 2);

        // The components report reads CycloneDX specifications 1.2 to 1.6. The tool, installed unpinned, moved to 1.7 by default,
        // so 0.8.0's third release run stopped retaining its readable build reports.
        int step = package.IndexOf("- name: Software bill of materials", StringComparison.Ordinal);
        Assert.True(step > 0, "The package job writes the software bill of materials.");
        string sbom = package[step..package.IndexOf("- name: Documentation set", step, StringComparison.Ordinal)];
        Assert.Contains("dotnet tool install --global CycloneDX --version 6.3.1\n", sbom, StringComparison.Ordinal);
        Assert.Contains(" --spec-version 1.6 --disable-package-restore\n", sbom, StringComparison.Ordinal);
        // Until 0.8.1 the bill described the solution's locked portable graph while the bundles were resolved live and discarded.
        Assert.True(package.IndexOf("- name: Restore the distributables (locked)", StringComparison.Ordinal) < step);
        Assert.Contains("python3 .github/scripts/verify-sbom.py sbom/bom.json src/Vericairn.Cli/packages.distributable.lock.json src/Vericairn.Workbench/packages.distributable.lock.json", sbom, StringComparison.Ordinal);
        int packs = sbom.IndexOf("python3 .github/scripts/runtime-packs.py sbom/bom.json artifacts/runtime-packs --version \"$VERSION\"\n", StringComparison.Ordinal);
        int verify = sbom.IndexOf("python3 .github/scripts/verify-sbom.py", StringComparison.Ordinal);
        int copy = sbom.IndexOf("cp sbom/bom.json", StringComparison.Ordinal);
        Assert.True(packs > 0 && verify > packs && copy > verify);
        Assert.Contains("--runtime-packs artifacts/runtime-packs --version \"$VERSION\"\n", sbom, StringComparison.Ordinal);
        Assert.Contains("cp sbom/bom.json \"dist/vericairn-$VERSION-sbom.cdx.json\"\n", sbom, StringComparison.Ordinal);
        string targets = Read(Path.Combine(RepositoryRoot(), "src", "Directory.Build.targets"));
        Assert.Contains("../tools/BundledPacks.targets", targets, StringComparison.Ordinal);
        Assert.Contains("'$(MSBuildProjectName)' == 'Vericairn.Cli' Or '$(MSBuildProjectName)' == 'Vericairn.Workbench'", targets, StringComparison.Ordinal);
        string evidence = Read(Path.Combine(RepositoryRoot(), "tools", "BundledPacks.targets"));
        Assert.Contains("AfterTargets=\"Publish\"", evidence, StringComparison.Ordinal);
        Assert.Contains("@(ResolvedRuntimePack)", evidence, StringComparison.Ordinal);
        Assert.Contains("@(ResolvedSingleFileHostPack)", evidence, StringComparison.Ordinal);
        Assert.Contains("%(NuGetPackageId)|%(NuGetPackageVersion)", evidence, StringComparison.Ordinal);
        string checker = Read(Path.Combine(RepositoryRoot(), ".github", "scripts", "runtime-packs.py"));
        const string platforms = "linux-x64 linux-arm64 osx-x64 osx-arm64 win-x64 win-arm64";
        Assert.Contains("RIDS = (" + string.Join(", ", platforms.Split(' ').Select(rid => "\"" + rid + "\"")) + ")", checker, StringComparison.Ordinal);
        Assert.Contains("PYTHONDONTWRITEBYTECODE: '1'", package, StringComparison.Ordinal);
        string evidenceTest = Block(package, "- name: Test resolved publish pack evidence", 6);
        Assert.Contains("run: python3 .github/scripts/test-publish-evidence.py\n", evidenceTest, StringComparison.Ordinal);
        Assert.DoesNotContain("if:", evidenceTest, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", evidenceTest, StringComparison.Ordinal);
    }

    [Fact]
    public void PackagingRequiresTheLatestPublishedBaselineAndExplicitExpectedApiChanges()
    {
        string root = RepositoryRoot();
        string package = Block(Read(Path.Combine(root, ".github", "workflows", "package.yml")), "package:", 2);
        string resolve = Block(package, "- name: Resolve the latest published API baselines", 6);
        string pack = Block(package, "- name: Pack Community NuGet packages", 6);
        Assert.Contains("run: python3 .github/scripts/api-baselines.py artifacts/api-baselines\n", resolve, StringComparison.Ordinal);
        Assert.True(package.IndexOf(resolve, StringComparison.Ordinal) < package.IndexOf(pack, StringComparison.Ordinal));
        Assert.Contains("-p:VericairnApiBaselineRoot=\"$GITHUB_WORKSPACE/artifacts/api-baselines\"\n", pack, StringComparison.Ordinal);
        Assert.Contains("python3 .github/scripts/test-api-validation.py", package, StringComparison.Ordinal);
        foreach (string step in new[] { resolve, pack, Block(package, "- name: Test the API compatibility gate with local packages", 6) })
        {
            Assert.DoesNotContain("if:", step, StringComparison.Ordinal);
            Assert.DoesNotContain("continue-on-error", step, StringComparison.Ordinal);
            Assert.DoesNotContain("||", step, StringComparison.Ordinal);
        }
        string targets = Read(Path.Combine(root, "src", "Directory.Build.targets"));
        foreach (string setting in new[] { "<EnablePackageValidation>true", "<RunApiCompat>true", "<DisablePackageBaselineValidation>false",
                     "<ApiCompatGenerateSuppressionFile>false", "<ApiCompatPermitUnnecessarySuppressions>false" })
            Assert.Contains(setting, targets, StringComparison.Ordinal);
        Assert.Contains("BeforeTargets=\"RunPackageValidation\"", targets, StringComparison.Ordinal);
        Assert.Contains("<ApiCompatSuppressionFile Include=\"$(_VericairnApiExpected)\"", targets, StringComparison.Ordinal);
        Assert.Contains("<Delete Files=\"$(_ApiCompatValidatePackageSemaphoreFile)\"", targets, StringComparison.Ordinal);
        Assert.DoesNotContain("NoWarn", targets, StringComparison.Ordinal);
        foreach (string project in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            System.Xml.Linq.XDocument document = System.Xml.Linq.XDocument.Load(project);
            if (document.Descendants("IsPackable").SingleOrDefault()?.Value != "true" || document.Descendants("PackAsTool").SingleOrDefault()?.Value == "true") continue;
            string id = document.Descendants("PackageId").Single().Value;
            Assert.True(File.Exists(Path.Combine(root, ".github", "api-compatibility", id + ".xml")), $"{id} requires explicit expected API changes.");
        }
    }

    [Fact]
    public void EveryChangeRunsTheReleasesPackagingPathFromItsLockedPlatformGraphs()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        // One definition: a release-only step cannot first fail during a release, as three of 0.8.0's release runs did.
        string ci = Block(Read(Path.Combine(workflows, "ci.yml")), "package:", 2);
        Assert.Contains("    uses: ./.github/workflows/package.yml\n", ci, StringComparison.Ordinal);
        Assert.Contains("      release: false\n", ci, StringComparison.Ordinal);
        // CI-12: in the full gate, which every merge queue group runs before main moves.
        Assert.Contains(FullGate, ci, StringComparison.Ordinal);
        string release = Block(Read(Path.Combine(workflows, "release.yml")), "package:", 2);
        Assert.Contains("    uses: ./.github/workflows/package.yml\n", release, StringComparison.Ordinal);
        Assert.Contains("      release: true\n", release, StringComparison.Ordinal);
        Assert.DoesNotContain("Publish the single-file applications", Read(Path.Combine(workflows, "ci.yml")), StringComparison.Ordinal);

        string package = Block(Read(Path.Combine(workflows, "package.yml")), "package:", 2);
        string restore = Block(package, "- name: Restore the distributables (locked)", 6);
        Assert.Contains("--locked-mode -p:VericairnDistributable=true -p:SelfContained=true -p:PublishSingleFile=true", restore, StringComparison.Ordinal);
        foreach (string step in new[] { "- name: Publish self-contained distributables", "- name: Publish Workbench distributables" })
        {
            string publish = Block(package, step, 6);
            Assert.Contains("--no-restore", publish, StringComparison.Ordinal);
            Assert.Contains("-p:VericairnDistributable=true -p:PublishSingleFile=true", publish, StringComparison.Ordinal);
            Assert.DoesNotContain("RestoreLockedMode=false", publish, StringComparison.Ordinal);
            Assert.DoesNotContain("git checkout --", publish, StringComparison.Ordinal);
        }
        Assert.Contains("git diff --exit-code -- '*.lock.json'", package, StringComparison.Ordinal);
        foreach (string project in new[] { "Vericairn.Cli", "Vericairn.Workbench", "Vericairn.Relay" })
        {
            using System.Text.Json.JsonDocument locks = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "src", project, "packages.distributable.lock.json")));
            foreach (string rid in new[] { "linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64" })
                Assert.True(locks.RootElement.GetProperty("dependencies").TryGetProperty("net10.0/" + rid, out _), $"{project} locks its {rid} graph.");
        }
    }

    [Fact]
    public void TheRelayShipsInChecksummedArchivesForEverySupportedPlatform()
    {
        string root = RepositoryRoot();
        const string project = "src/Vericairn.Relay/Vericairn.Relay.csproj";
        Assert.Contains($"<Project Path=\"{project}\" />", Read(Path.Combine(root, "Vericairn.slnx")), StringComparison.Ordinal);

        string workflows = Path.Combine(root, ".github", "workflows");
        string package = Block(Read(Path.Combine(workflows, "package.yml")), "package:", 2);
        Assert.Contains(project, Block(package, "- name: Restore the distributables (locked)", 6), StringComparison.Ordinal);
        string relay = Block(package, "- name: Publish the relay distributables", 6);
        Assert.Contains("linux-x64 linux-arm64 osx-x64 osx-arm64 win-x64 win-arm64", relay, StringComparison.Ordinal);
        Assert.Contains($"dotnet publish {project} --no-restore", relay, StringComparison.Ordinal);
        Assert.Contains("-p:VericairnDistributable=true -p:PublishSingleFile=true", relay, StringComparison.Ordinal);
        Assert.Contains("dist/vericairn-relay-$VERSION-$rid.zip", relay, StringComparison.Ordinal);
        Assert.Contains("dist/vericairn-relay-$VERSION-$rid.tar.gz", relay, StringComparison.Ordinal);

        Assert.True(package.IndexOf(relay, StringComparison.Ordinal) < package.IndexOf("- name: Checksums and notes", StringComparison.Ordinal));
        Assert.Contains("(cd dist && sha256sum -- * > SHA256SUMS)", package, StringComparison.Ordinal);
        string draft = Block(Read(Path.Combine(workflows, "release.yml")), "- name: Create the draft release", 6);
        foreach (string rid in new[] { "linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64" })
        {
            string extension = rid.StartsWith("win-", StringComparison.Ordinal) ? "zip" : "tar.gz";
            Assert.Contains($"\"dist/vericairn-relay-$VERSION-{rid}.{extension}\"", draft, StringComparison.Ordinal);
        }
        Assert.Contains("src/Vericairn.Relay/packages.distributable.lock.json --runtime-packs", package, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePackageJobRunsItsPublishedSingleFileCommandLineOnACommandThatStartsAProcess()
    {
        string package = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "package.yml")), "package:", 2);

        // The tests run framework-dependent code, which resolves native libraries that a self-contained single-file build does not:
        // 0.8.1's candidate passed them all and its macOS and Linux command lines could start no process. Only the published build shows it.
        int publish = package.IndexOf("- name: Publish self-contained distributables", StringComparison.Ordinal);
        int run = package.IndexOf("- name: Run the published single-file command line", StringComparison.Ordinal);
        Assert.True(publish > 0 && run > publish, "The package job runs the command line it has just published.");
        Assert.Contains("\n    runs-on: ubuntu-latest\n", package, StringComparison.Ordinal);
        string step = Block(package, "- name: Run the published single-file command line", 6);
        Assert.Contains("set -eu\n", step, StringComparison.Ordinal);
        Assert.Contains("out/linux-x64/bin/vericairn sources inspect \"$GITHUB_WORKSPACE\"\n", step, StringComparison.Ordinal);
    }

    [Fact]
    public void MacAndWindowsRunThePackageJobsOwnArchivesAndPropagateProcessFailures()
    {
        string workflow = Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "package.yml"));
        string job = Block(workflow, "published-cli:", 2);
        Assert.Contains("\n    needs: [package]\n", job, StringComparison.Ordinal);
        Assert.Contains("\n      fail-fast: false\n", job, StringComparison.Ordinal);
        Assert.Contains("\n    runs-on: ${{ matrix.os }}\n", job, StringComparison.Ordinal);
        Assert.Equal("      matrix:\n        include:\n          - os: macos-latest\n            rid: osx-arm64\n          - os: windows-latest\n            rid: win-x64\n", Block(job, "matrix:", 6));
        Assert.Contains("uses: actions/download-artifact@9000827ccba6bdab643e8b6fd33ac0654aef8333", job, StringComparison.Ordinal);
        Assert.Contains("name: vericairn-${{ needs.package.outputs.version }}\n          path: dist\n", job, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", job, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet publish", job, StringComparison.Ordinal);
        Assert.DoesNotContain("\n    if:", job, StringComparison.Ordinal);
        string mac = Block(job, "- name: Run the published macOS command line", 6);
        Assert.Contains("if: runner.os == 'macOS'\n", mac, StringComparison.Ordinal);
        Assert.Contains("shell: bash\n", mac, StringComparison.Ordinal);
        Assert.Contains("set -eu\n", mac, StringComparison.Ordinal);
        Assert.Contains("tar -xzf \"dist/vericairn-$VERSION-$RID.tar.gz\" -C smoke\n", mac, StringComparison.Ordinal);
        Assert.Contains("smoke/bin/vericairn sources inspect \"$GITHUB_WORKSPACE\"\n", mac, StringComparison.Ordinal);
        string windows = Block(job, "- name: Run the published Windows command line", 6);
        Assert.Contains("if: runner.os == 'Windows'\n", windows, StringComparison.Ordinal);
        Assert.Contains("shell: pwsh\n", windows, StringComparison.Ordinal);
        Assert.Contains("$ErrorActionPreference = 'Stop'\n", windows, StringComparison.Ordinal);
        Assert.Contains("Expand-Archive -LiteralPath \"dist/vericairn-$env:VERSION-$env:RID.zip\" -DestinationPath smoke\n", windows, StringComparison.Ordinal);
        Assert.Contains("& ./smoke/bin/vericairn.exe --version\n          if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }\n", windows, StringComparison.Ordinal);
        Assert.Contains("& ./smoke/bin/vericairn.exe sources inspect \"$env:GITHUB_WORKSPACE\"\n          if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }\n", windows, StringComparison.Ordinal);
        foreach (string step in new[] { mac, windows })
        {
            Assert.Contains("VERSION: ${{ needs.package.outputs.version }}\n", step, StringComparison.Ordinal);
            Assert.Contains("RID: ${{ matrix.rid }}\n", step, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DependabotProposesActionAndNuGetUpdatesMonthlyAfterACooldownAndLeavesApprovalToTheWorkflowPolicy()
    {
        // CI-09: a compromised version is usually found within days, so nothing is proposed until it is 7 days old.
        // Dependabot does not apply the cooldown to security updates, which stay unblocked.
        string github = Path.Combine(RepositoryRoot(), ".github");
        Assert.Equal("version: 2\nupdates:\n"
            + "  - package-ecosystem: github-actions\n    directory: /\n    schedule:\n      interval: monthly\n    cooldown:\n      default-days: 7\n"
            + "    groups:\n      github-actions:\n        patterns: ['*']\n    open-pull-requests-limit: 1\n"
            + "  - package-ecosystem: nuget\n    directory: /\n    schedule:\n      interval: monthly\n    cooldown:\n      default-days: 7\n"
            + "    groups:\n      nuget:\n        patterns: ['*']\n    open-pull-requests-limit: 1\n", Read(Path.Combine(github, "dependabot.yml")));
        string policy = Read(Path.Combine(github, "scripts", "check-workflow-actions.rb"));
        Assert.Contains("!OWNER.match?(action)", policy, StringComparison.Ordinal);
        Assert.Contains("{40}", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePackageJobRequiresEqualLibraryAssembliesAcrossEveryPublishedPlatform()
    {
        string package = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "package.yml")), "package:", 2);
        const string name = "- name: Compare every platform's library assemblies";
        int compare = package.IndexOf(name, StringComparison.Ordinal);
        int cli = package.IndexOf("- name: Publish self-contained distributables", StringComparison.Ordinal);
        int workbench = package.IndexOf("- name: Publish Workbench distributables", StringComparison.Ordinal);
        int checksums = package.IndexOf("- name: Checksums and notes", StringComparison.Ordinal);
        Assert.True(cli > 0 && workbench > cli && compare > workbench && checksums > compare,
            "Every CLI and Workbench bundle is compared before the package job accepts its artifacts.");
        string step = Block(package, name, 6);
        Assert.Contains("set -eu\n", step, StringComparison.Ordinal);
        Assert.Contains("python3 -m unittest discover -s tools -p 'test_distributable_libraries.py'\n", step, StringComparison.Ordinal);
        Assert.Contains("python3 tools/verify-distributable-libraries.py out out-workbench\n", step, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", package, StringComparison.Ordinal);
        Assert.DoesNotContain("if:", step, StringComparison.Ordinal);
        Assert.DoesNotContain("||", step, StringComparison.Ordinal);
        // The checker must cover exactly the RIDs each publishing loop ships, not a subset that could hide a differing build.
        string checker = Read(Path.Combine(RepositoryRoot(), "tools", "verify-distributable-libraries.py"));
        const string platforms = "linux-x64 linux-arm64 osx-x64 osx-arm64 win-x64 win-arm64";
        foreach (string publish in new[] { "- name: Publish self-contained distributables", "- name: Publish Workbench distributables" })
            Assert.Contains("for rid in " + platforms + "; do", Block(package, publish, 6), StringComparison.Ordinal);
        Assert.Contains("RIDS = (" + string.Join(", ", platforms.Split(' ').Select(rid => "\"" + rid + "\"")) + ")", checker, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryCheckoutKeepsNoCredentialsAndOnlyTheDraftStepCanWrite()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        foreach (string file in Directory.GetFiles(workflows, "*.yml"))
        {
            string text = Read(file);
            foreach (string checkout in Steps(text).Where(step => step.Contains("uses: actions/checkout@", StringComparison.Ordinal)))
                Assert.Contains("persist-credentials: false", checkout, StringComparison.Ordinal);
            if (Path.GetFileName(file) != "release.yml") Assert.DoesNotContain("contents: write", text, StringComparison.Ordinal);
        }

        string release = Read(Path.Combine(workflows, "release.yml"));
        Assert.Single(release.Split('\n'), line => line.Trim() == "contents: write");
        string draft = Block(release, "draft:", 2);
        Assert.Contains("      contents: write\n", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("actions/checkout", draft, StringComparison.Ordinal);
        Assert.Contains("GH_TOKEN: ${{ github.token }}", Block(draft, "- name: Create the draft release", 6), StringComparison.Ordinal);
        Assert.Single(release.Split('\n'), line => line.Contains("github.token", StringComparison.Ordinal));
        Assert.DoesNotContain("github.token", Read(Path.Combine(workflows, "package.yml")), StringComparison.Ordinal);
    }

    [Fact]
    public void TheDraftAttachesEveryFileSha256SumsNamesAndFailsWhenOneIsMissing()
    {
        // FIX-140: 0.9.3's SHA256SUMS named vericairn-0.9.3-companions.zip, which the draft did not attach.
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        string step = Block(Block(Read(Path.Combine(workflows, "release.yml")), "draft:", 2), "- name: Create the draft release", 6);
        Assert.Contains(" \"dist/vericairn-$VERSION-companions.zip\" ", step.Replace('\n', ' '), StringComparison.Ordinal);
        Assert.Contains("dist/*.nupkg dist/*.snupkg dist/SHA256SUMS\n", step, StringComparison.Ordinal);
        int create = step.IndexOf("gh release create ", StringComparison.Ordinal);
        int compare = step.IndexOf("missing=$(comm -23 listed.txt attached.txt)", StringComparison.Ordinal);
        Assert.True(create > 0 && compare > create, "The membership check reads the draft once it exists.");
        Assert.Contains("export LC_ALL=C\n", step, StringComparison.Ordinal);
        Assert.Contains("cut -c 67- dist/SHA256SUMS | sort -u > listed.txt\n", step, StringComparison.Ordinal);
        Assert.Contains("gh release view \"v$VERSION\" --json assets -q '.assets[].name' | sort -u > attached.txt\n", step, StringComparison.Ordinal);
        Assert.Contains("if [ -n \"$missing\" ]; then\n", step, StringComparison.Ordinal);
        Assert.Contains("printf '%s\\n' \"$missing\"\n            exit 1\n", step, StringComparison.Ordinal);
        // The package job writes the archive into dist before SHA256SUMS lists it, and the notes describe it.
        string package = Block(Read(Path.Combine(workflows, "package.yml")), "package:", 2);
        int reports = package.IndexOf("- name: Retain and verify readable build reports", StringComparison.Ordinal);
        int sums = package.IndexOf("(cd dist && sha256sum -- * > SHA256SUMS)", StringComparison.Ordinal);
        Assert.True(reports > 0 && sums > reports);
        Assert.Contains("Release evidence: vericairn-$VERSION-companions.zip holds", package, StringComparison.Ordinal);
    }

    [Fact]
    public void NoWorkflowInterpolatesAnInputOrEventValueIntoAScript()
    {
        // 0.8.0's package job interpolated the dispatch input version unquoted into a bash step.
        foreach (string file in Directory.GetFiles(Path.Combine(RepositoryRoot(), ".github", "workflows"), "*.yml"))
            foreach (string script in Scripts(Read(file)))
                foreach (string untrusted in new[] { "${{ inputs.", "${{ github.event", "${{ github.head_ref", "${{ secrets.", "${{ vars.", "${{ steps." })
                    Assert.False(script.Contains(untrusted, StringComparison.Ordinal), $"{Path.GetFileName(file)} interpolates {untrusted} into a script.");
    }

    [Fact]
    public void EveryToolThePackagingPathInstallsIsPinned()
    {
        string package = Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "package.yml"));
        string[] installs = package.Split('\n').Where(line => line.TrimStart().StartsWith("dotnet tool install", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(installs);
        Assert.All(installs, line => Assert.Matches(@"--version \d+\.\d+\.\d+\s*$", line));
        foreach (string unpinned in new[] { "pip install", "npm install", "npx ", "apt-get install", "brew install", "curl ", "wget " })
            Assert.DoesNotContain(unpinned, package, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryProjectIsInTheSolutionContinuousIntegrationBuilds()
    {
        // A project outside the solution builds only as a reference, in its default configuration, so a Release pack without a
        // build could not find it; DIST-02's registry provider first met this.
        // Remote's iOS and Android heads build only with their platform's workload: they are in src/Vericairn.Mobile.slnx instead (not
        // at the root, so a plain dotnet build there still means Vericairn.slnx), and EveryMobileHeadBuildsInItsPlatformsJob checks
        // that CI builds each of them.
        string root = RepositoryRoot();
        string solution = Read(Path.Combine(root, "Vericairn.slnx"));
        string[] mobile = MobileProjects();
        string[] projects = ProjectDirectories.SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.csproj", SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(projects);
        string[] missing = projects.Where(project => !solution.Contains($"Path=\"{project}\"", StringComparison.Ordinal)
            && !mobile.Contains(project, StringComparer.Ordinal)).ToArray();
        Assert.True(missing.Length == 0, "In neither Vericairn.slnx nor src/Vericairn.Mobile.slnx: " + string.Join(", ", missing));
        Assert.Single(Directory.GetFiles(root, "*.slnx"));
        string[] both = projects.Where(project => solution.Contains($"Path=\"{project}\"", StringComparison.Ordinal)
            && mobile.Contains(project, StringComparer.Ordinal)).ToArray();
        Assert.True(both.Length == 0, "In both solutions: " + string.Join(", ", both));
    }

    [Theory]
    [InlineData("remote-ios:", "macos-latest", "src/Vericairn.Remote.iOS/Vericairn.Remote.iOS.csproj", "ios")]
    [InlineData("remote-android:", "ubuntu-latest", "src/Vericairn.Remote.Android/Vericairn.Remote.Android.csproj", "android")]
    public void EveryMobileHeadBuildsInItsPlatformsJob(string job, string runner, string project, string workload)
    {
        string[] mobile = MobileProjects();
        Assert.Contains(project, mobile);
        Assert.Equal(2, mobile.Length);
        string steps = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "ci.yml")), job, 2);
        Assert.Contains($"\n    runs-on: {runner}\n", steps, StringComparison.Ordinal);
        Assert.Contains($"run: dotnet workload install {workload} --version ", steps, StringComparison.Ordinal);
        Assert.Contains($"dotnet restore {project} --locked-mode", steps, StringComparison.Ordinal);
        Assert.Contains($"dotnet build {project} --no-restore --configuration Release", steps, StringComparison.Ordinal);
        // CI-12: the phone heads build in the full gate (a merge queue group, a push, a manual run), not for a pull request.
        Assert.Contains(FullGate, steps, StringComparison.Ordinal);
        Assert.DoesNotContain("if:", steps.Replace(FullGate, "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void EveryTestStepRetriesAFailedTestOnceAndReportsIt()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        Assert.True(File.Exists(Path.Combine(RepositoryRoot(), ".github", "scripts", "run-tests.py")));
        Assert.True(File.Exists(Path.Combine(workflows, "run-tests-windows.py")));
        // CI-12: ci.yml's shares come from the shard plan for the leg's platform, and each leg keeps its test reports.
        const string plan = " --platform ${{ matrix.os }} --reports artifacts/test-reports";
        foreach ((string file, string job, string options) in new[] { ("ci.yml", "build-test:", plan), ("release.yml", "verify:", "") })
        {
            string steps = Block(Read(Path.Combine(workflows, file)), job, 2);
            Assert.Contains("        run: python .github/scripts/run-tests.py --share ${{ matrix.share }}" + options + "\n", steps, StringComparison.Ordinal);
            string windows = Assert.Single(Steps(steps), step => Scripts(step).Any(script => script.Contains("test-windows.ps1", StringComparison.Ordinal)));
            Assert.StartsWith("      - name: Test with the hosted Visual C++ toolchain\n", windows, StringComparison.Ordinal);
            Assert.Contains("        run: ./.github/workflows/test-windows.ps1 --share ${{ matrix.share }}" + options, windows.Split('\n'));
            Assert.Contains("            python3 .github/scripts/run-tests.py --share ${{ matrix.share }}" + options + "'\n", steps, StringComparison.Ordinal);
            Assert.Equal(3, steps.Split('\n').Count(line => line.Contains("--share ${{ matrix.share }}", StringComparison.Ordinal)));
            Assert.DoesNotContain("dotnet test --no-build", steps, StringComparison.Ordinal);
        }
        string docs = Block(Read(Path.Combine(workflows, "ci.yml")), "docs-check:", 2);
        Assert.Contains("        run: python3 .github/scripts/run-tests.py --docs\n", docs, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet test --no-build", docs, StringComparison.Ordinal);
    }

    [Fact]
    public void HostedLinuxQualifiesTheKeptHookNoExecRows()
    {
        string root = RepositoryRoot();
        string workflow = Read(Path.Combine(root, ".github", "workflows", "ci.yml"));
        string step = Assert.Single(Steps(Block(workflow, "build-test:", 2)),
            candidate => candidate.StartsWith("      - name: Test kept hooks with a noexec temporary root\n", StringComparison.Ordinal));
        Assert.Contains("runner.os == 'Linux' && matrix.share == 1", step, StringComparison.Ordinal);
        Assert.Contains("sudo -n mount -t tmpfs", step, StringComparison.Ordinal);
        Assert.Contains("sudo -n umount --", step, StringComparison.Ordinal);
        Assert.Contains("env -i PATH=", step, StringComparison.Ordinal);
        Assert.Contains("python3 .github/scripts/run-tests.py --linux-noexec", step, StringComparison.Ordinal);
        string runner = Read(Path.Combine(root, ".github", "scripts", "run-tests.py"));
        Assert.Contains("LinuxKeptHooksRunWithANoExecTemporaryRoot", runner, StringComparison.Ordinal);
    }

    [Fact]
    public void HostedLinuxRequiresNativePrePushEventQualification()
    {
        string root = RepositoryRoot();
        string workflow = Read(Path.Combine(root, ".github", "workflows", "ci.yml"));
        string step = Assert.Single(Steps(Block(workflow, "build-test:", 2)),
            candidate => candidate.StartsWith("      - name: Qualify the pre-push event switch with Git 2.98\n", StringComparison.Ordinal));
        Assert.Contains("runner.os == 'Linux' && matrix.share == 1", step, StringComparison.Ordinal);
        Assert.Contains("git-2.98.0.rc2.tar.xz", step, StringComparison.Ordinal);
        Assert.Contains("sha256sum --check --strict", step, StringComparison.Ordinal);
        Assert.Matches(@"rust_archive=rust-\d+\.\d+\.\d+-x86_64-unknown-linux-gnu\.tar\.xz\n", step);
        Assert.Matches(@"rust_sha512=[0-9a-f]{128}\n", step);
        int rustVerified = step.IndexOf("\"$rust_sha512\" \"$fixture/$rust_archive\" | sha512sum --check --strict", StringComparison.Ordinal);
        int rustExtracted = step.IndexOf("tar -xJf \"$fixture/$rust_archive\"", StringComparison.Ordinal);
        int rustInstalled = step.IndexOf("bash \"$fixture/rust-source/install.sh\" --prefix=\"$fixture/rust\"", StringComparison.Ordinal);
        int build = step.IndexOf("env -i PATH=\"$fixture/rust/bin:/usr/bin:/bin\"", StringComparison.Ordinal);
        Assert.True(rustVerified >= 0 && rustVerified < rustExtracted && rustExtracted < rustInstalled && rustInstalled < build,
            "The pinned Rust archive must be verified before it supplies the isolated Git build path.");
        Assert.Contains("--components=rustc,rust-std-x86_64-unknown-linux-gnu,cargo", step, StringComparison.Ordinal);
        Assert.Contains("CARGO_NET_OFFLINE=true", step, StringComparison.Ordinal);
        Assert.Contains("env -i PATH=\"$fixture/install/bin:$PATH\"", step, StringComparison.Ordinal);
        Assert.DoesNotContain("GITHUB_PATH", step, StringComparison.Ordinal);
        Assert.Contains("python3 .github/scripts/run-tests.py --git-pre-push-events", step, StringComparison.Ordinal);
        string runner = Read(Path.Combine(root, ".github", "scripts", "run-tests.py"));
        Assert.Contains("PersistedPrePushDisablementPreventsEnrollingAClone", runner, StringComparison.Ordinal);
        Assert.Contains("DoctorHonorsPrePushEventIncludesAndLaterEnablement", runner, StringComparison.Ordinal);
        Assert.Contains("CheckedHandoffUsesTheLinkedWorktreesPrePushEventSetting", runner, StringComparison.Ordinal);
        Assert.Contains("\"--minimum-expected-tests\", \"7\", \"--fail-skips\", \"on\"", runner, StringComparison.Ordinal);
        Assert.Contains("DisabledPrePushEventInvalidatesWorkspaceCoverage", runner, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ci.yml", "build-test:")]
    [InlineData("release.yml", "verify:")]
    public void EveryPlatformBuildsOnceInEachOfItsIndependentTestShares(string file, string job)
    {
        string steps = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", file)), job, 2);
        if (file == "ci.yml")
        {
            // CI-12: the plan job's matrix, every share of every platform the shard plan names for the full gate (ci-plan.py),
            // Linux's for a pull request. The build waits only on the lookup and the plan, which take seconds.
            Assert.Equal("      matrix: ${{ fromJSON(needs.plan.outputs.matrix) }}\n", Block(steps, "matrix:", 6));
            Assert.Contains(BuildGate, steps, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("      matrix:\n        os: [ubuntu-latest, macos-latest, windows-latest]\n        share: [1, 2, 3]\n", Block(steps, "matrix:", 6));
        }

        Assert.Contains("\n      fail-fast: false\n", steps, StringComparison.Ordinal);
        Assert.Contains("\n    runs-on: ${{ matrix.os }}\n", steps, StringComparison.Ordinal);
        Assert.DoesNotContain("max-parallel:", steps, StringComparison.Ordinal);
        Assert.DoesNotContain("needs:", steps.Replace(BuildGate, "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", steps, StringComparison.Ordinal);
        foreach (string step in new[] { "Restore (locked)", "Build" })
        {
            string build = Block(steps, "- name: " + step, 6);
            Assert.DoesNotContain("if:", build, StringComparison.Ordinal);
            Assert.Contains(step == "Build" ? "dotnet build --no-restore --configuration Release" : "dotnet restore --locked-mode", build, StringComparison.Ordinal);
            Assert.Single(steps.Split('\n'), line => line == "      - name: " + step);
        }

        string companions = Block(steps, "- name: Verify retained companion inputs and bytes", 6);
        Assert.Contains("        if: matrix.share == 1\n", companions, StringComparison.Ordinal);
        Assert.Contains("run: python tests/companion-build.py", companions, StringComparison.Ordinal);
    }

    [Fact]
    public void NonTestBuildChecksRunInOneSharePerPlatform()
    {
        string steps = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "ci.yml")), "build-test:", 2);
        foreach (string name in new[] { "Smoke the CLI", "Pack the Community packages", "Install the tool and SDK from the local feed" })
        {
            string step = Block(steps, "- name: " + name, 6);
            Assert.Contains("        if: matrix.share == 1\n", step, StringComparison.Ordinal);
            Assert.Single(steps.Split('\n'), line => line == "      - name: " + name);
        }
    }

    [Theory]
    [InlineData("ci.yml", "build-test:")]
    [InlineData("release.yml", "verify:")]
    public void EverySharePreparesThePlatformPrerequisitesBeforeTesting(string file, string job)
    {
        string steps = Block(Read(Path.Combine(RepositoryRoot(), ".github", "workflows", file)), job, 2);
        string enclave = Block(steps, "- name: Build the Secure Enclave helper", 6);
        Assert.Contains("        if: runner.os == 'macOS'\n", enclave, StringComparison.Ordinal);
        Assert.Contains("swiftc -O -o artifacts/enclave/vericairn-enclave", enclave, StringComparison.Ordinal);
        Assert.Contains("VERICAIRN_ENCLAVE_HELPER=", enclave, StringComparison.Ordinal);
        Assert.DoesNotContain("matrix.share", enclave, StringComparison.Ordinal);
        // From 0.9.4 (ID-15) both workflows require the enclave, so the enclave and presence session tests fail rather than skip.
        Assert.Contains("VERICAIRN_EXPECT_ENCLAVE=1", enclave, StringComparison.Ordinal);
        if (file == "release.yml")
        {
            Assert.Contains("          artifacts/enclave/vericairn-enclave available\n", enclave, StringComparison.Ordinal);
        }

        string service = Block(steps, "- name: Install a secret service", 6);
        Assert.Contains("        if: runner.os == 'Linux'\n", service, StringComparison.Ordinal);
        Assert.Contains("gnome-keyring libsecret-tools dbus-daemon", service, StringComparison.Ordinal);
        Assert.DoesNotContain("matrix.share", service, StringComparison.Ordinal);
        string linux = Block(steps, "- name: Test, with a secret service", 6);
        Assert.Contains("        if: runner.os == 'Linux'\n", linux, StringComparison.Ordinal);
        Assert.Contains("VERICAIRN_EXPECT_SECRET_SERVICE: \"1\"", linux, StringComparison.Ordinal);
        Assert.Contains("dbus-run-session -- bash", linux, StringComparison.Ordinal);
        Assert.Contains("gnome-keyring-daemon --unlock", linux, StringComparison.Ordinal);
        Assert.Contains("secret-tool lookup", linux, StringComparison.Ordinal);
        string mac = Block(steps, "- name: Test", 6);
        Assert.Contains("        if: runner.os == 'macOS'\n", mac, StringComparison.Ordinal);
        string windows = Block(steps, "- name: Test with the hosted Visual C++ toolchain", 6);
        Assert.Contains("        if: runner.os == 'Windows'\n", windows, StringComparison.Ordinal);
        Assert.Contains("        shell: pwsh\n", windows, StringComparison.Ordinal);
        Assert.True(steps.IndexOf(enclave, StringComparison.Ordinal) < steps.IndexOf("- name: Test\n", StringComparison.Ordinal));
        Assert.True(steps.IndexOf(service, StringComparison.Ordinal) < steps.IndexOf("- name: Test, with a secret service\n", StringComparison.Ordinal));

        if (file == "ci.yml")
        {
            string probe = Block(steps, "- name: Verify Windows test cleanup", 6);
            Assert.Contains("        if: runner.os == 'Windows' && matrix.share == 5\n", probe, StringComparison.Ordinal);
            Assert.Contains("        timeout-minutes: 1\n", probe, StringComparison.Ordinal);
            Assert.Contains("        shell: pwsh\n", probe, StringComparison.Ordinal);
            Assert.Contains("        run: python .github/workflows/run-tests-windows.py --probe\n", probe, StringComparison.Ordinal);
            Assert.Contains(probe + windows, steps, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void WindowsCompilerSetupRunsTheContainedShareAndReturnsItsExitCode()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        string launcher = Read(Path.Combine(workflows, "test-windows.ps1"));
        Assert.Contains("[Diagnostics.Stopwatch]::GetTimestamp()", launcher, StringComparison.Ordinal);
        Assert.Contains("python .github/workflows/run-tests-windows.py @args\nexit $LASTEXITCODE", launcher,
            StringComparison.Ordinal);
        string setup = Read(Path.Combine(workflows, "run-windows-share.ps1"));
        const string compiler = "$env:VERICAIRN_TEST_NATIVE_C_COMPILER = $compiler";
        const string run = "python .github/workflows/run-tests-windows.py --run-tests @args";
        Assert.Contains(compiler + "\n" + run + "\nexit $LASTEXITCODE\n", setup, StringComparison.Ordinal);
        Assert.Single(setup.Split('\n'), line => line.StartsWith("python ", StringComparison.Ordinal));
    }

    [Fact]
    public void TheReleaseEvidenceWaitsForEveryPlatformAndShare()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        string release = Read(Path.Combine(workflows, "release.yml"));
        Assert.Contains("\n    needs: [verify]\n", Block(release, "package:", 2), StringComparison.Ordinal);
        Assert.Contains("\n    needs: [package]\n", Block(release, "draft:", 2), StringComparison.Ordinal);
        Assert.DoesNotContain("always()", release, StringComparison.Ordinal);
        string package = Block(Read(Path.Combine(workflows, "package.yml")), "package:", 2);
        Assert.Contains("\n    needs: [enclave-helper]\n", package, StringComparison.Ordinal);
        Assert.DoesNotContain("always()", package, StringComparison.Ordinal);
        Assert.Contains("built and tested on ubuntu-latest, macos-latest and windows-latest, with every test class in exactly one of three shares per platform.", package, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePullRequestRunsTheLightPlanAndTheMergeQueueTheFullGateUnderOneRequiredCheck()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        // A required check that a pull request or a queued group never reports would hold it for good, so both workflows whose
        // checks the branches require run on merge_group as on a pull request.
        foreach (string file in new[] { "ci.yml", "secret-scan.yml" })
        {
            string triggers = Block(Read(Path.Combine(workflows, file)), "on:", 0);
            Assert.Contains("\n  pull_request:\n", triggers, StringComparison.Ordinal);
            Assert.Contains("\n  merge_group:\n", triggers, StringComparison.Ordinal);
        }

        // CI-12: the plan decides what each event runs, and every job's condition is one of the plan's: the full gate (both
        // Remote builds and the packaging path), build-test and .NET 11, or the documentation check. The plan and the
        // workflow policy run whenever the lookup does not skip the commit.
        string ci = Read(Path.Combine(workflows, "ci.yml"));
        var conditions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["queue-tested"] = "",
            ["plan"] = QueueGate,
            ["workflow-policy"] = QueueGate,
            ["remote-ios"] = FullGate,
            ["remote-android"] = FullGate,
            ["build-test"] = BuildGate,
            ["dotnet-11"] = BuildGate,
            ["package"] = FullGate,
            ["docs-check"] = "\n    needs: [plan]\n    if: needs.plan.outputs.docs == 'true'\n",
            ["ci-gate"] = "\n    if: always()\n",
        };
        string[] jobs = Jobs(ci).ToArray();
        Assert.Equal(conditions.Keys.Order(StringComparer.Ordinal), jobs.Select(JobName).Order(StringComparer.Ordinal));
        foreach (string job in jobs)
        {
            string name = JobName(job);
            string[] ifs = job.Split('\n').Where(line => line.StartsWith("    if:", StringComparison.Ordinal)).ToArray();
            if (conditions[name].Length == 0)
                Assert.Empty(ifs);
            else
                Assert.Contains(conditions[name], job, StringComparison.Ordinal);
            Assert.True(ifs.Length <= 1, name);
        }

        // The plan: the full gate for every event but a pull request, whatever it changes.
        string plan = Read(Path.Combine(RepositoryRoot(), ".github", "scripts", "ci-plan.py"));
        Assert.Contains("    full = event != \"pull_request\"\n", plan, StringComparison.Ordinal);
        Assert.Contains("    platforms = PLATFORMS if full else LIGHT\n", plan, StringComparison.Ordinal);
        Assert.Contains("PLATFORMS = (\"ubuntu-latest\", \"macos-latest\", \"windows-latest\")", plan, StringComparison.Ordinal);
        Assert.Contains("LIGHT = (\"ubuntu-latest\",)", plan, StringComparison.Ordinal);
        Assert.Contains("\"git\", \"diff\", \"--name-only\", \"--no-renames\", \"-z\", \"HEAD^1\", \"HEAD\"", plan, StringComparison.Ordinal);
        string planJob = Block(ci, "plan:", 2);
        Assert.Contains("\n          fetch-depth: 2\n", planJob, StringComparison.Ordinal);
        Assert.Contains("run: python3 .github/scripts/ci-plan.py --event \"$EVENT\" >> \"$GITHUB_OUTPUT\"\n", planJob, StringComparison.Ordinal);
        foreach (string output in new[] { "full", "build", "docs", "matrix" })
            Assert.Contains($"      {output}: ${{{{ steps.plan.outputs.{output} }}}}\n", planJob, StringComparison.Ordinal);

        // The packaging path's own jobs depend on no event, and secret-scan's one job skips only a push that deletes a branch.
        foreach (string job in Jobs(Read(Path.Combine(workflows, "package.yml"))))
            Assert.DoesNotContain(job.Split('\n'), line => line.StartsWith("    if:", StringComparison.Ordinal));
        Assert.Single(Read(Path.Combine(workflows, "secret-scan.yml")).Split('\n'), line => line.StartsWith("    if:", StringComparison.Ordinal));

        // Releases and publications run only when a person starts them or publishes a release, never for the queue.
        foreach (string file in new[] { "release.yml", "nuget.yml", "mcp-registry.yml", "retry.yml" })
            Assert.DoesNotContain("merge_group", Block(Read(Path.Combine(workflows, file)), "on:", 0), StringComparison.Ordinal);
    }

    [Fact]
    public void TheRequiredCheckPassesOnlyWhenEveryJobTheEventRunsPassed()
    {
        // CI-12: ci-gate is the one ci.yml check the branches require. It needs every other job and runs whatever they did:
        // without always(), a gate skipped because a job it needs failed would report as passing.
        string ci = Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "ci.yml"));
        string gate = Block(ci, "ci-gate:", 2);
        string[] others = Jobs(ci).Select(JobName).Where(name => name != "ci-gate").ToArray();
        string needs = Assert.Single(gate.Split('\n'), line => line.StartsWith("    needs: [", StringComparison.Ordinal));
        Assert.Equal(others.Order(StringComparer.Ordinal), needs["    needs: [".Length..^1].Split(", ").Order(StringComparer.Ordinal));
        Assert.Contains("\n    if: always()\n", gate, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", gate, StringComparison.Ordinal);
        // Its one action checks out the tested commit's shard plan alone, keeping no credentials, which the step reads as data.
        string checkout = Assert.Single(gate.Split('\n'), line => line.Contains("uses:", StringComparison.Ordinal));
        Assert.StartsWith("      - uses: actions/checkout@", checkout, StringComparison.Ordinal);
        string fetch = Assert.Single(Steps(gate), item => item.Contains("uses: actions/checkout@", StringComparison.Ordinal));
        Assert.EndsWith("\n        with:\n          persist-credentials: false\n          sparse-checkout: .github/test-shards.json\n          sparse-checkout-cone-mode: false", fetch.TrimEnd('\n'), StringComparison.Ordinal);
        string step = Block(gate, "- name: Require every job this event runs", 6);
        Assert.Contains("NEEDS: ${{ toJSON(needs) }}\n", step, StringComparison.Ordinal);
        Assert.Contains("EVENT: ${{ github.event_name }}\n", step, StringComparison.Ordinal);
        Assert.Contains("set -eu\n", step, StringComparison.Ordinal);
        // The lookup must pass, and a push the queue tested passes with everything else skipped; no other event may skip.
        Assert.Contains("          expect queue-tested success\n", step, StringComparison.Ordinal);
        Assert.Contains("          if [ \"$skip\" = true ] && [ \"$EVENT\" = push ]; then\n", step, StringComparison.Ordinal);
        Assert.Contains("for job in plan workflow-policy build-test dotnet-11 remote-ios remote-android package docs-check; do expect \"$job\" skipped; done\n", step, StringComparison.Ordinal);
        Assert.Contains("          elif [ \"$skip\" = true ]; then\n", step, StringComparison.Ordinal);
        // Every other event but a pull request: the full gate whatever the plan says, each platform's shares exactly 1 to the
        // count the shard plan gives it.
        Assert.Contains("          elif [ \"$EVENT\" != pull_request ]; then\n", step, StringComparison.Ordinal);
        Assert.Contains("for job in plan workflow-policy build-test dotnet-11 remote-ios remote-android package; do expect \"$job\" success; done\n            expect docs-check skipped\n", step, StringComparison.Ordinal);
        Assert.Contains("            if [ \"$planned\" != \"true true false\" ]; then failed=1; fi\n", step, StringComparison.Ordinal);
        Assert.Contains("            for os in ubuntu-latest macos-latest windows-latest; do shares \"$os\"; done\n", step, StringComparison.Ordinal);
        Assert.Contains("[range(1; . + 1)] else \"unusable\" end' .github/test-shards.json) || wanted=unreadable\n", step, StringComparison.Ordinal);
        Assert.Contains("            if [ \"$actual\" != \"$wanted\" ]; then failed=1; fi\n", step, StringComparison.Ordinal);
        // A pull request: the plan, the workflow policy and either build-test plus .NET 11 or the documentation check.
        Assert.Contains("            expect plan success\n            expect workflow-policy success\n", step, StringComparison.Ordinal);
        Assert.Contains("on() { if [ \"$(output plan \"$1\")\" = true ]; then echo success; else echo skipped; fi; }\n", step, StringComparison.Ordinal);
        Assert.Contains("            expect build-test \"$(on build)\"\n            expect dotnet-11 \"$(on build)\"\n            expect docs-check \"$(on docs)\"\n", step, StringComparison.Ordinal);
        Assert.Contains("for job in remote-ios remote-android package; do expect \"$job\" skipped; done\n", step, StringComparison.Ordinal);
        Assert.Contains("            if [ \"$(output plan build)\" = \"$(output plan docs)\" ]; then failed=1; fi\n", step, StringComparison.Ordinal);
        Assert.Contains("            if [ \"$(output plan build)\" = true ]; then shares ubuntu-latest; fi\n", step, StringComparison.Ordinal);
        // .github/scripts/test_ci_gate.py runs this script on simulated needs.
        Assert.Contains("            if [ \"$actual\" != \"$2\" ]; then failed=1; fi\n", step, StringComparison.Ordinal);
        Assert.EndsWith("\n          exit \"$failed\"", step.TrimEnd('\n'), StringComparison.Ordinal);
    }

    [Fact]
    public void ADocumentationOnlyPullRequestRunsTheDocumentationCheckOnTheSameBuild()
    {
        string ci = Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "ci.yml"));
        string docs = Block(ci, "docs-check:", 2);
        Assert.Contains("\n    runs-on: ubuntu-latest\n", docs, StringComparison.Ordinal);
        Assert.Contains("run: dotnet restore --locked-mode", Block(docs, "- name: Restore (locked)", 6), StringComparison.Ordinal);
        Assert.Contains("run: dotnet build --no-restore --configuration Release", Block(docs, "- name: Build", 6), StringComparison.Ordinal);
        Assert.Contains("run: python3 .github/scripts/run-tests.py --docs\n", Block(docs, "- name: Test the classes that read the documentation", 6), StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", docs, StringComparison.Ordinal);
        // The selection reads the sources that find the repository root and name docs/, README.md or ROADMAP.md.
        string selection = Read(Path.Combine(RepositoryRoot(), ".github", "scripts", "docs_classes.py"));
        Assert.Contains("ROOT_MARKER = '\"Vericairn.slnx\"'", selection, StringComparison.Ordinal);
        Assert.Contains("READS = re.compile(r'\"(?:docs|README\\.md|ROADMAP\\.md)\"|\"docs/')", selection, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseBranchesAreTreatedAsMainAndTheirRulesetRequiresTheSameChecksWithoutTheQueue()
    {
        // CI-12: a push to a release branch is looked up and built as a push to main is; merge_group and pull_request have no
        // branch filter, so a release branch's queue groups and pull requests run as main's do.
        string github = Path.Combine(RepositoryRoot(), ".github");
        string ci = Read(Path.Combine(github, "workflows", "ci.yml"));
        Assert.Contains("\n  push:\n    branches: [main, 'release/*']\n  pull_request:\n", Block(ci, "on:", 0), StringComparison.Ordinal);
        Assert.DoesNotContain("branches", Block(ci, "on:", 0).Split("  pull_request:")[1], StringComparison.Ordinal);

        // The rulesets the builder applies (README.md beside the workflows): the default branch's and release/*'s require the
        // gate and the secret scan from GitHub Actions. GitHub refuses a merge queue on a wildcard ref (CI-14), so release/*'s
        // ruleset, applied as 28004737, holds the default branch's rules but its queue, and each release branch's own ruleset
        // from the template requires the same queue on its exact ref.
        using var main = Ruleset("default-branch-merge-queue.json");
        using var release = Ruleset("release-branches.json");
        // CI-15: the name the operator applied (28004737) and the README's commands name.
        Assert.Equal("release-branches", release.RootElement.GetProperty("name").GetString());
        Assert.Equal(["~DEFAULT_BRANCH"], Refs(main, "include"));
        Assert.Equal(["refs/heads/release/*"], Refs(release, "include"));
        // release/0.3 predates ci-gate and the secret scan, so the rules would leave it unmergeable; it stays outside them.
        Assert.Equal(["refs/heads/release/0.3"], Refs(release, "exclude"));
        Assert.Empty(Refs(main, "exclude"));
        Assert.Equal(["deletion", "non_fast_forward", "pull_request", "required_status_checks", "merge_queue"], RuleTypes(main));
        Assert.Equal(["deletion", "non_fast_forward", "pull_request", "required_status_checks"], RuleTypes(release));
        Assert.Equal(RuleTexts(main).Take(4), RuleTexts(release));
        string checks = RuleTexts(release).Single(rule => rule.StartsWith("{\"type\":\"required_status_checks\"", StringComparison.Ordinal));
        Assert.Contains("\"required_status_checks\":[{\"context\":\"ci-gate\",\"integration_id\":15368},{\"context\":\"secret-scan\",\"integration_id\":15368}]", checks, StringComparison.Ordinal);
        Assert.Contains("\n  ci-gate:\n", ci, StringComparison.Ordinal);
        Assert.Contains("\n  secret-scan:\n", Read(Path.Combine(github, "workflows", "secret-scan.yml")), StringComparison.Ordinal);
        foreach (string field in new[] { "target", "enforcement", "bypass_actors" })
            Assert.Equal(main.RootElement.GetProperty(field).GetRawText(), release.RootElement.GetProperty(field).GetRawText());
    }

    [Fact]
    public void NoRulesetPairsAMergeQueueWithAWildcardRef()
    {
        // CI-14: GitHub refused CI-12's release-branches ruleset, a merge queue on refs/heads/release/*, with "Wildcard ref names
        // are not supported when merge queue is enabled". Every ruleset here, the template included, that requires a queue names
        // only exact refs: no fnmatch pattern character and not ~ALL. ~DEFAULT_BRANCH is the one default branch.
        string[] queued = Directory.GetFiles(Path.Combine(RepositoryRoot(), ".github", "rulesets"), "*.json")
            .Where(file =>
            {
                using var ruleset = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                if (!RuleTypes(ruleset).Contains("merge_queue"))
                    return false;
                foreach (string pattern in Refs(ruleset, "include").Concat(Refs(ruleset, "exclude")))
                    Assert.False(Wildcard(pattern), $"{Path.GetFileName(file)}: {pattern}");
                return true;
            })
            .Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["default-branch-merge-queue.json", "release-branch-merge-queue.template.json"], queued);
        Assert.True(Wildcard("refs/heads/release/*"));
        Assert.False(Wildcard("refs/heads/release/0.9.4"));
    }

    [Fact]
    public void TheReleaseBranchMergeQueueTemplateHasOneExactRefThePlaceholder()
    {
        // CI-14: each release branch's merge-queue ruleset is the template with @VERSION@ filled in by the apply step. Its one
        // ref is the placeholder's exact branch, and its one rule is the default branch's merge queue, parameters and all.
        const string placeholder = "@VERSION@";
        string template = Read(Path.Combine(RepositoryRoot(), ".github", "rulesets", "release-branch-merge-queue.template.json"));
        using var main = Ruleset("default-branch-merge-queue.json");
        using (var ruleset = System.Text.Json.JsonDocument.Parse(template))
        {
            Assert.Equal(["refs/heads/release/" + placeholder], Refs(ruleset, "include"));
            Assert.Empty(Refs(ruleset, "exclude"));
            Assert.False(Wildcard(Refs(ruleset, "include")[0]));
            Assert.Equal("release-" + placeholder + "-merge-queue", ruleset.RootElement.GetProperty("name").GetString());
            Assert.Equal(["merge_queue"], RuleTypes(ruleset));
            Assert.Equal(RuleTexts(main).Where(rule => rule.StartsWith("{\"type\":\"merge_queue\"", StringComparison.Ordinal)), RuleTexts(ruleset));
            foreach (string field in new[] { "target", "enforcement", "bypass_actors" })
                Assert.Equal(main.RootElement.GetProperty(field).GetRawText(), ruleset.RootElement.GetProperty(field).GetRawText());
        }
        // The placeholder stands in the name and the ref and nowhere else, so filling it in for release/0.9.4 gives the ruleset
        // the operator applied as 28004740.
        Assert.Equal(2, template.Split(placeholder).Length - 1);
        using var filled = System.Text.Json.JsonDocument.Parse(template.Replace(placeholder, "0.9.4", StringComparison.Ordinal));
        Assert.Equal("release-0.9.4-merge-queue", filled.RootElement.GetProperty("name").GetString());
        Assert.Equal(["refs/heads/release/0.9.4"], Refs(filled, "include"));
    }

    private static System.Text.Json.JsonDocument Ruleset(string file)
        => System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), ".github", "rulesets", file)));

    private static string[] Refs(System.Text.Json.JsonDocument ruleset, string list)
        => ruleset.RootElement.GetProperty("conditions").GetProperty("ref_name").GetProperty(list).EnumerateArray().Select(item => item.GetString()!).ToArray();

    private static string[] RuleTypes(System.Text.Json.JsonDocument ruleset)
        => ruleset.RootElement.GetProperty("rules").EnumerateArray().Select(rule => rule.GetProperty("type").GetString()!).ToArray();

    private static string[] RuleTexts(System.Text.Json.JsonDocument ruleset) => ruleset.RootElement.GetProperty("rules").EnumerateArray().Select(rule => rule.GetRawText()
        .Replace(" ", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal)).ToArray();

    // A ruleset ref condition is an fnmatch pattern; ~ALL matches every branch.
    private static bool Wildcard(string pattern) => pattern.IndexOfAny(['*', '?', '[']) >= 0 || pattern == "~ALL";

    [Fact]
    public void TheRulesetRollbackSendsOnlyTheFieldsTheRulesetEndpointsTake()
    {
        // The apply procedure beside the workflows saves the default branch's live ruleset through a filter, so the rollback's
        // PUT sends the six fields the committed rulesets send and none of the read-only ones GitHub's answer adds. The
        // release branches' ruleset is created next, once the change has merged and every covered branch carries its
        // workflows, and then each release branch's merge-queue ruleset from the template, with its version filled in (CI-14);
        // either create is undone by deleting the ruleset it made (CI-15).
        string github = Path.Combine(RepositoryRoot(), ".github");
        string procedure = Read(Path.Combine(github, "workflows/README.md"));
        const string fields = "{name, target, enforcement, conditions, bypass_actors, rules}";
        const string saved = "<scratch>/default-branch-merge-queue.live.json";
        const string ruleset = "repos/Vericairn/vericairn/rulesets";
        int save = procedure.IndexOf($"\ngh api {ruleset}/27077099 --jq '{fields}' > {saved}\n", StringComparison.Ordinal);
        int replace = procedure.IndexOf($"\ngh api --method PUT {ruleset}/27077099 --input .github/rulesets/default-branch-merge-queue.json\n", StringComparison.Ordinal);
        int restore = procedure.IndexOf($"\ngh api --method PUT {ruleset}/27077099 --input {saved}\n", StringComparison.Ordinal);
        int add = procedure.IndexOf($"\ngh api --method POST {ruleset} --input .github/rulesets/release-branches.json\n", StringComparison.Ordinal);
        int queue = procedure.IndexOf($"\nsed 's/@VERSION@/<version>/g' .github/rulesets/release-branch-merge-queue.template.json | gh api --method POST {ruleset} --input -\n", StringComparison.Ordinal);
        // CI-15: each create's undo follows them, a DELETE by the id the create returned.
        int undo = procedure.IndexOf($"\ngh api --method DELETE {ruleset}/<id>\n", StringComparison.Ordinal);
        Assert.Contains("Never delete 27077099,", procedure, StringComparison.Ordinal);
        Assert.Contains("once it is cut and carries `ci.yml` and\n`secret-scan.yml`", procedure, StringComparison.Ordinal);
        Assert.True(save >= 0 && save < replace && replace < restore && restore < add && add < queue && queue < undo, $"{save} {replace} {restore} {add} {queue} {undo}");
        string[] writable = fields.Trim('{', '}').Split(", ").Order(StringComparer.Ordinal).ToArray();
        string[] files = Directory.GetFiles(Path.Combine(github, "rulesets")).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["default-branch-merge-queue.json", "release-branch-merge-queue.template.json", "release-branches.json"], files);
        foreach (string file in files)
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(github, "rulesets", file)));
            Assert.Equal(writable, document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ARunThatOnlyItsRunnersFailedIsRerunOnceAndNeverATestFailure()
    {
        // CI-12: a default-branch poll re-runs a first attempt's failed jobs once when every job that did not pass is
        // a runner failure in setup. The builder's queue script handles merge queue groups separately.
        string workflow = Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "retry.yml"));
        Assert.Equal("on:\n  schedule:\n    - cron: '2-57/5 * * * *'\n\n", Block(workflow, "on:", 0));
        Assert.Contains("\npermissions:\n  contents: read\n", workflow, StringComparison.Ordinal);
        Assert.Contains("\nconcurrency:\n  group: retry-ci-runner-failures\n  cancel-in-progress: false\n", workflow, StringComparison.Ordinal);
        string job = Assert.Single(Jobs(workflow));
        Assert.Equal("runner-failures", JobName(job));
        Assert.Contains("\n    permissions:\n      actions: write\n      checks: read\n      contents: read\n    steps:\n", job, StringComparison.Ordinal);
        // The scheduled run checks out the default branch's own scripts.
        string checkout = Assert.Single(Steps(job), step => step.Contains("uses: actions/checkout@", StringComparison.Ordinal));
        Assert.DoesNotContain("ref:", checkout, StringComparison.Ordinal);
        Assert.DoesNotContain("repository:", checkout, StringComparison.Ordinal);
        Assert.Contains("persist-credentials: false\n", checkout, StringComparison.Ordinal);
        Assert.Contains("          sparse-checkout: .github/scripts", checkout.Split('\n'));
        Assert.Contains("run: python3 .github/scripts/runner-failures.py --repository \"$REPOSITORY\" --discover --rerun\n", job, StringComparison.Ordinal);
        Assert.Contains("RUNNER_FAILURES_CHECKPOINT: ${{ runner.temp }}/ci-runner-retry/checkpoint.json", job, StringComparison.Ordinal);
        string checkpoint = Assert.Single(Steps(job), step => step.Contains("uses: actions/upload-artifact@", StringComparison.Ordinal));
        Assert.Contains("if: ${{ !cancelled() }}", checkpoint, StringComparison.Ordinal);
        Assert.Contains("name: ci-runner-retry-checkpoint", checkpoint, StringComparison.Ordinal);
        Assert.Contains("path: ${{ runner.temp }}/ci-runner-retry/checkpoint.json", checkpoint, StringComparison.Ordinal);
        string script = Read(Path.Combine(RepositoryRoot(), ".github", "scripts", "runner-failures.py"));
        Assert.Contains("rerun-failed-jobs", script, StringComparison.Ordinal);
        Assert.Contains("if attempt != 1:", script, StringComparison.Ordinal);
        // A cancelled or timed-out job, which GitHub's re-run of failed jobs also takes, refuses the re-run; so does a newer
        // attempt or, for a pull request, a newer run of its branch.
        Assert.Contains("SETTLED = (\"success\", \"skipped\")", script, StringComparison.Ordinal);
        Assert.Contains("unsettled = [job for job in jobs if job.get(\"name\") != GATE and job.get(\"conclusion\") not in SETTLED]", script, StringComparison.Ordinal);
        Assert.Contains("refused = still_current(repository, run, attempt)", script, StringComparison.Ordinal);
        Assert.Contains("    if not all(is_setup(step) for step in reached):\n        return None\n", script, StringComparison.Ordinal);
    }

    private const string QueueGate = "\n    needs: [queue-tested]\n    if: needs.queue-tested.outputs.skip != 'true'\n";
    // The full gate's jobs outside build-test decide on the event, as the plan does, and wait only on the lookup.
    private const string FullGate = "\n    needs: [queue-tested]\n    if: needs.queue-tested.outputs.skip != 'true' && github.event_name != 'pull_request'\n";
    private const string BuildGate = "\n    needs: [plan]\n    if: needs.plan.outputs.build == 'true'\n";

    private static string JobName(string job) => job[2..job.IndexOf(':', StringComparison.Ordinal)];

    [Fact]
    public void MainsPushRunIsSkippedOnlyForACommitTheMergeQueuePassed()
    {
        // CI-07: a merge queue moves main to the exact commit its group's run tested, so main's push run would repeat a passed
        // run. Each commit on main keeps exactly one passing three-platform run: the queue's, or else its own push run.
        // From CI-12 the plan, the workflow policy and the full gate's jobs outside build-test wait on the lookup and every other
        // job on the plan, so a push the queue tested skips them all; ci-gate then passes with them skipped.
        string ci = Read(Path.Combine(RepositoryRoot(), ".github", "workflows", "ci.yml"));
        string[] jobs = Jobs(ci).ToArray();
        Assert.StartsWith("  queue-tested:\n", jobs[0], StringComparison.Ordinal);
        foreach (string job in jobs.Skip(1).Where(job => JobName(job) != "ci-gate"))
            Assert.True(job.Contains(QueueGate, StringComparison.Ordinal) || job.Contains(FullGate, StringComparison.Ordinal)
                || job.Contains("\n    needs: [plan]\n", StringComparison.Ordinal), JobName(job));
        Assert.Contains(QueueGate, Block(ci, "plan:", 2), StringComparison.Ordinal);

        string lookup = jobs[0];
        Assert.DoesNotContain("needs:", lookup, StringComparison.Ordinal);
        Assert.DoesNotContain("uses:", lookup, StringComparison.Ordinal);
        // It reads runs and nothing else, and checks nothing out.
        Assert.Contains("\n    permissions:\n      actions: read\n    outputs:\n", lookup, StringComparison.Ordinal);
        Assert.Contains("      skip: ${{ steps.lookup.outputs.skip }}\n", lookup, StringComparison.Ordinal);
        string step = Block(lookup, "- name: Find a passing merge queue run of this exact commit", 6);
        Assert.Contains("GH_TOKEN: ${{ github.token }}", step, StringComparison.Ordinal);
        Assert.Contains("COMMIT: ${{ github.sha }}", step, StringComparison.Ordinal);
        // Skipping starts false and turns true only on a push whose exact commit has a successful merge_group run of ci.yml.
        Assert.Contains("          skip=false\n          if [ \"$EVENT\" = push ]; then\n", step, StringComparison.Ordinal);
        Assert.Contains("repos/$REPOSITORY/actions/workflows/ci.yml/runs?head_sha=$COMMIT&event=merge_group&status=success&per_page=1", step, StringComparison.Ordinal);
        Assert.Single(step.Split('\n'), line => line.Contains("skip=true", StringComparison.Ordinal));
        // A lookup that fails or answers something unexpected builds in full.
        Assert.Contains("--jq '.total_count') || count=0\n", step, StringComparison.Ordinal);
        Assert.Contains("case \"$count\" in ''|*[!0-9]*) count=0 ;; esac\n", step, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", lookup, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyAPullRequestRunThatANewerCommitSupersedesIsCancelled()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        // A newer commit cancels its pull request's run in progress; a push, a queued group and a manual run each have a group
        // of their own, so none is cancelled or held back.
        const string concurrency = "\nconcurrency:\n"
            + "  group: ${{ github.workflow }}-${{ github.event_name == 'pull_request' && format('pull-request-{0}', github.event.pull_request.number) || format('run-{0}', github.run_id) }}\n"
            + "  cancel-in-progress: ${{ github.event_name == 'pull_request' }}\n";
        foreach (string file in new[] { "ci.yml", "secret-scan.yml" })
        {
            string workflow = Read(Path.Combine(workflows, file));
            Assert.Contains(concurrency, workflow, StringComparison.Ordinal);
            Assert.Single(workflow.Split('\n'), line => line.Contains("concurrency:", StringComparison.Ordinal));
            Assert.Single(workflow.Split('\n'), line => line.Contains("cancel-in-progress", StringComparison.Ordinal));
        }

        // Release, packaging and publication workflows run independently. The retry polls serialize without canceling an active poll.
        foreach (string file in new[] { "release.yml", "package.yml", "nuget.yml", "mcp-registry.yml" })
        {
            string workflow = Read(Path.Combine(workflows, file));
            Assert.DoesNotContain(workflow.Split('\n'), line => line.TrimStart().StartsWith("concurrency:", StringComparison.Ordinal));
            Assert.DoesNotContain("cancel-in-progress", workflow, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NuGetCachesMatchTheirLockFilesExactlyAndNeverReachAReleaseOrTheLocalFeedCheck()
    {
        string workflows = Path.Combine(RepositoryRoot(), ".github", "workflows");
        // Only setup-dotnet's own cache: it restores on an exact key and saves only after the job succeeds. No other cache action
        // and no partial key can bring in a package graph another lock file resolved, and nothing caches build output.
        foreach (string file in WorkflowFiles())
        {
            string text = Read(file);
            Assert.DoesNotContain("actions/cache", text, StringComparison.Ordinal);
            Assert.DoesNotContain("restore-keys", text, StringComparison.Ordinal);
        }

        const string portable = "\n          cache-dependency-path: |\n            global.json\n            **/packages.lock.json";
        string ci = Read(Path.Combine(workflows, "ci.yml"));
        string build = Block(ci, "build-test:", 2);
        Assert.EndsWith("\n          cache: true" + portable, Assert.Single(Steps(build), IsSetupDotnet), StringComparison.Ordinal);
        // CI-12: the documentation check restores the same portable graph and shares build-test's cache.
        Assert.EndsWith("\n          cache: true" + portable, Assert.Single(Steps(Block(ci, "docs-check:", 2)), IsSetupDotnet), StringComparison.Ordinal);
        // The phone heads' restores also download the runtime packs of the workload set this workflow pins.
        foreach (string job in new[] { "remote-ios:", "remote-android:" })
            Assert.EndsWith("\n          cache: true" + portable + "\n            .github/workflows/ci.yml",
                Assert.Single(Steps(Block(ci, job, 2)), IsSetupDotnet), StringComparison.Ordinal);
        // A change's packaging run caches its portable and distributable graphs; a release downloads every package afresh.
        string package = Block(Read(Path.Combine(workflows, "package.yml")), "package:", 2);
        Assert.EndsWith("\n          cache: ${{ !inputs.release }}" + portable + "\n            **/packages.distributable.lock.json",
            Assert.Single(Steps(package), IsSetupDotnet), StringComparison.Ordinal);
        Assert.Equal(5, WorkflowFiles().Sum(file => Read(file).Split('\n').Count(line => line.TrimStart().StartsWith("cache:", StringComparison.Ordinal))));
        Assert.DoesNotContain("cache", Read(Path.Combine(workflows, "release.yml")), StringComparison.Ordinal);

        // Every restore stays locked, so NuGet compares each package's SHA-512 with its lock file, cached or downloaded.
        foreach (string file in WorkflowFiles())
            foreach (string line in Read(file).Split('\n').Where(line => line.Contains("dotnet restore", StringComparison.Ordinal)))
                Assert.Contains("--locked-mode", line, StringComparison.Ordinal);
        Assert.Contains("<RestoreLockedMode Condition=\"'$(CI)' == 'true'\">true</RestoreLockedMode>", Read(Path.Combine(RepositoryRoot(), "Directory.Build.props")), StringComparison.Ordinal);

        // The local feed check reads no cache: an empty source list and a fresh package folder make the local packages its only source.
        string feed = Block(build, "- name: Install the tool and SDK from the local feed", 6);
        Assert.Contains("with tempfile.TemporaryDirectory(dir=os.environ[\"RUNNER_TEMP\"]) as temporary:\n", feed, StringComparison.Ordinal);
        Assert.Contains("config.write_text('<configuration><packageSources><clear /></packageSources></configuration>')\n", feed, StringComparison.Ordinal);
        Assert.Contains("os.environ[\"NUGET_PACKAGES\"] = str(scratch / \"cache\")\n", feed, StringComparison.Ordinal);

        static bool IsSetupDotnet(string step) => step.Contains("- uses: actions/setup-dotnet@", StringComparison.Ordinal);
    }

    private static string[] WorkflowFiles()
    {
        string[] files = Directory.GetFiles(Path.Combine(RepositoryRoot(), ".github", "workflows"))
            .Where(file => Path.GetExtension(file) is ".yml" or ".yaml").ToArray();
        Assert.NotEmpty(files);
        return files;
    }

    private static IEnumerable<string> Jobs(string yaml)
    {
        string[] keys = Block(yaml, "jobs:", 0).Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal)
            && line.Length > 2 && line[2] != ' ' && line[2] != '#').ToArray();
        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            // These checks share Block's explicit indentation convention; an unrecognized job cannot be silently skipped.
            Assert.Matches(@"^  [A-Za-z_][A-Za-z0-9_-]*:$", key);
            yield return Block(yaml, key.Trim(), 2);
        }
    }

    private static void AssertTimeout(string block, int indent, int minutes)
    {
        string prefix = new string(' ', indent) + "timeout-minutes:";
        string timeout = Assert.Single(block.Split('\n'), line => line.StartsWith(prefix, StringComparison.Ordinal));
        Assert.Equal(prefix + " " + minutes.ToString(System.Globalization.CultureInfo.InvariantCulture), timeout);
    }

    private static bool InstallsOrDownloadsPackages(string step)
    {
        if (step.Contains("uses: actions/setup-", StringComparison.Ordinal)
            || step.Contains("uses: actions/download-artifact@", StringComparison.Ordinal)
            || step.Contains(".github/scripts/api-baselines.py", StringComparison.Ordinal)) return true;

        // Names cover scripted installers such as the local-feed check; commands also catch newly added or renamed steps.
        string first = step.Split('\n')[0];
        foreach (string verb in new[] { "Install ", "Restore ", "Download ", "Set up " })
            if (first.StartsWith("      - name: " + verb, StringComparison.Ordinal)) return true;

        foreach (string line in step.Split('\n'))
        {
            string command = line.TrimStart();
            foreach (string prefix in new[] { "- run: ", "run: ", "sudo " })
                if (command.StartsWith(prefix, StringComparison.Ordinal)) command = command[prefix.Length..];
            foreach (string install in new[] { "apt ", "apt-get ", "brew install ", "choco install ", "winget install ",
                         "curl ", "wget ", "dotnet restore", "dotnet tool install ", "dotnet tool restore", "dotnet tool update ",
                         "npm ci", "npm install", "pip install ", "pip3 install ", "python -m pip install ", "python3 -m pip install " })
                if (command.StartsWith(install, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    /// <summary>Each step of a workflow: from its "- " line to the next step or the end of its job.</summary>
    private static IEnumerable<string> Steps(string yaml)
    {
        string[] lines = yaml.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith("- ", StringComparison.Ordinal) || !lines[i].StartsWith("      - ", StringComparison.Ordinal)) continue;
            int end = i + 1;
            while (end < lines.Length && (lines[end].Length == 0 || lines[end].StartsWith("        ", StringComparison.Ordinal))) end++;
            yield return string.Join('\n', lines[i..end]);
        }
    }

    /// <summary>Every script a workflow runs: each run value, inline or as a block.</summary>
    private static IEnumerable<string> Scripts(string yaml)
    {
        string[] lines = yaml.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (!trimmed.StartsWith("run:", StringComparison.Ordinal)) continue;
            int indent = lines[i].Length - trimmed.Length;
            int end = i + 1;
            while (end < lines.Length && (lines[end].Length == 0 || lines[end].TakeWhile(c => c == ' ').Count() > indent)) end++;
            yield return string.Join('\n', lines[i..end]);
        }
    }

    // The projects of src/Vericairn.Mobile.slnx, as repository-relative paths; the solution names them relative to itself.
    private static string[] MobileProjects() => System.Xml.Linq.XDocument.Load(Path.Combine(RepositoryRoot(), "src", "Vericairn.Mobile.slnx"))
        .Descendants("Project").Select(project => "src/" + (string)project.Attribute("Path")!).ToArray();

    private static string Read(string path) => File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>A key's block in a workflow: its own line and every following line indented deeper, blank lines included.</summary>
    private static string Block(string yaml, string key, int indent)
    {
        string own = new string(' ', indent) + key;
        string[] lines = yaml.Split('\n');
        int start = Array.FindIndex(lines, l => l == own || l.StartsWith(own + " ", StringComparison.Ordinal));
        Assert.True(start >= 0, $"The workflow has no '{key}' indented by {indent}.");
        int end = start + 1;
        while (end < lines.Length && (lines[end].Length == 0 || lines[end].TakeWhile(c => c == ' ').Count() > indent))
        {
            end++;
        }

        return string.Join('\n', lines[start..end]) + "\n";
    }

    private static string RepositoryRoot()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        Assert.NotNull(root);
        return root;
    }
}
