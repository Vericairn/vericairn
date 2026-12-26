// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vericairn.Cli.Tests;

/// <summary>
/// From 0.9.4 (OPS-17; the estate's design/measured-work.md § 12): a change hands its text for a held guide to its release's
/// documentation-set change as a fragment at <c>docs/changes/&lt;version&gt;/&lt;KEY&gt;.md</c>, laid out as docs/changes/README.md
/// says, and a version whose documentation set is frozen has no fragment left. The layout is checked over the repository's own
/// fragments and over constructed ones, so that the check is exercised whether or not a fragment is waiting.
/// </summary>
public sealed partial class ChangeFragmentTests
{
    /// <summary>The held guides other than the compatibility notes, in the order a fragment names them.</summary>
    internal static readonly string[] HeldGuides = ["docs/operator-guide.md", "docs/limitations-and-platforms.md", "docs/api-v1.md"];

    [Fact]
    public void TheRepositorysFragmentsFollowTheLayoutAndNoneOutlivesItsFrozenSet()
    {
        string root = RepositoryRoot();
        Assert.True(File.Exists(Path.Combine(root, "docs", "changes", "README.md")), "docs/changes/README.md describes the fragment layout.");
        IReadOnlyList<string> problems = Problems(root);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void TargetAuditGuidanceNamesTheFullRangeQueueOwnershipAndBetweenAuditLimit()
    {
        string root = RepositoryRoot();
        string fragment = Path.Combine(root, "docs", "changes", "0.9.7", "CODE-103.md");
        string guidance = File.Exists(fragment) ? File.ReadAllText(fragment)
            : File.ReadAllText(Path.Combine(root, "docs", "releases", "0.9.7", "operator-guide.md"));
        guidance = guidance.ReplaceLineEndings(" ").Replace("> ", "", StringComparison.Ordinal);
        Assert.Contains("the whole newly reachable range", guidance, StringComparison.Ordinal);
        Assert.Contains("the checked merge of the pull request it lands", guidance, StringComparison.Ordinal);
        Assert.Contains("A landing erased between two audits is outside the audit", guidance, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void StandingProposalPreviewBelongsToTheFeatureRelease()
    {
        string root = RepositoryRoot();
        Assert.False(File.Exists(Path.Combine(root, "docs", "changes", "0.9.6", "CODE-114.md")),
            "The 0.9.6 patch does not ship the standing proposal preview.");
        if (Frozen(root).Contains("0.9.7")) return;

        string fragment = File.ReadAllText(Path.Combine(root, "docs", "changes", "0.9.7", "CODE-114.md"));
        Assert.Contains("## docs/api-compatibility-0.9.7.md", fragment, StringComparison.Ordinal);
        Assert.Contains("From 0.9.7 (CODE-114), use `goal propose --check`", fragment, StringComparison.Ordinal);
        Assert.Contains("From 0.9.7 (CODE-114), `POST /v1/goals/check`", fragment, StringComparison.Ordinal);
        Assert.Contains("requires a 0.9.7 or later template reader", fragment, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Journey", "D07-A")]
    public void StandingProposalCompatibilityNotesNameThePublicApiAndKnownScope()
    {
        string root = RepositoryRoot();
        string[] fragments = Directory.GetFiles(Path.Combine(root, "docs", "changes"), "CODE-114.md", SearchOption.AllDirectories);
        string notes = fragments.Length == 0
            ? File.ReadAllText(Path.Combine(root, "docs", "api-compatibility-0.9.7.md"))
            : Assert.Single(File.ReadAllText(Assert.Single(fragments)).ReplaceLineEndings("\n").Split("\n## "),
                section => section.StartsWith("docs/api-compatibility-", StringComparison.Ordinal));
        foreach (string entry in new[] { "GoalProposeCheckResponse.Needs", "Vericairn.Protocol.StandingProposalNeed",
            "StandingProposalNeed.RenderText()", "Scopes.Publication", "Scopes.Known", "publication" })
        {
            Assert.Contains($"`{entry}`", notes, StringComparison.Ordinal);
        }

        Assert.Contains("authority record reference", notes, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Journey", "D07-A")]
    [InlineData("software.md", "From 0.9.7 (CODE-114), the researcher and duty-carrier previews")]
    [InlineData("templates.md", "From 0.9.7 (CODE-114), a standing flow can declare a top-level `needs` array.")]
    [InlineData("templates.md", "requires a 0.9.7 or later template reader")]
    [InlineData("workbench.md", "## Standing proposals in Goals (0.9.7)")]
    public void StandingProposalGuidesNameTheFeatureRelease(string guide, string expected)
    {
        string text = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", guide)).ReplaceLineEndings(" ");
        Assert.Contains(expected, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix192ScopesTheOrderingFindingToPinsThatWriteGeneratedRevisionHistories()
    {
        string root = RepositoryRoot();
        const string release = "0.9.7";
        string fragment = Path.Combine(root, "docs", "changes", release, "FIX-192.md");
        Assert.False(File.Exists(Path.Combine(root, "docs", "changes", "0.9.6", "FIX-192.md")), "FIX-192 ships in 0.9.7.");

        string path = Path.Combine(root, "docs", "operator-guide.md");
        if (Frozen(root).Contains(release))
            path = Path.Combine(root, "docs", "releases", release, "operator-guide.md");
        else if (File.Exists(fragment))
            path = fragment;

        string text = File.ReadAllText(path).ReplaceLineEndings("\n");
        string guidance = Assert.Single(text.Split("\n\n").Select(Unquote),
            paragraph => paragraph.StartsWith($"From {release} (FIX-192),", StringComparison.Ordinal));
        Assert.Contains("`record.id-order` finding when the pin would write a generated revision history", guidance, StringComparison.Ordinal);
        Assert.Contains("`--convert-revisions`", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix192DatesTheOrderingFindingInTheLivingDocumentsGuideToTheFeatureRelease()
    {
        string text = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "living-documents.md")).ReplaceLineEndings("\n");
        string guidance = Assert.Single(text.Split("\n\n"),
            paragraph => paragraph.Contains("`record.id-order` finding", StringComparison.Ordinal));
        Assert.StartsWith("From 0.9.7, when a pin would write a generated revision history", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void ReviewHandOverIsDocumentedAsA097Change()
    {
        string root = RepositoryRoot();
        string docs = Path.Combine(root, "docs");
        string cli = File.ReadAllText(Path.Combine(docs, "cli.md"));
        string events = File.ReadAllText(Path.Combine(docs, "events-and-presence.md"));
        Assert.Contains("From 0.9.7 (`FIX-176`)", cli, StringComparison.Ordinal);
        Assert.Contains("From 0.9.7 (`FIX-176`)", events, StringComparison.Ordinal);
        Assert.Contains("Built in 0.9.7 (`FIX-176`)", events, StringComparison.Ordinal);
        Assert.DoesNotContain("0.9.6 (`FIX-176`)", cli, StringComparison.Ordinal);
        Assert.DoesNotContain("0.9.6 (`FIX-176`)", events, StringComparison.Ordinal);

        string changes = Path.Combine(docs, "changes");
        Assert.False(File.Exists(Path.Combine(changes, "0.9.6", "FIX-176.md")), "FIX-176 belongs to 0.9.7.");
        string fragment = Path.Combine(changes, "0.9.7", "FIX-176.md");
        string[]? sections = File.Exists(fragment) ? File.ReadAllText(fragment).ReplaceLineEndings("\n").Split("\n## ") : null;
        foreach (string guide in HeldGuides)
        {
            string text = sections is null ? File.ReadAllText(Path.Combine(root, guide))
                : Assert.Single(sections, section => section.StartsWith(guide + "\n", StringComparison.Ordinal));
            Assert.Contains("From 0.9.7 (FIX-176)", text, StringComparison.Ordinal);
            Assert.DoesNotContain("0.9.6 (FIX-176)", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RuntimeInstallFragmentShipsIn097()
    {
        string root = RepositoryRoot();
        string changes = Path.Combine(root, "docs", "changes");
        Assert.False(File.Exists(Path.Combine(changes, "0.9.6", "FIX-196.md")));

        string fragment = Path.Combine(changes, "0.9.7", "FIX-196.md");
        if (!File.Exists(fragment) && Frozen(root).Contains("0.9.7"))
        {
            string frozenCompatibility = File.ReadAllText(
                Path.Combine(root, "docs", "releases", "0.9.7", "api-compatibility-0.9.7.md"));
            Assert.Contains("From 0.9.7 (FIX-196)", frozenCompatibility, StringComparison.Ordinal);
            return;
        }

        string text = File.ReadAllText(fragment);
        Assert.Equal(3, text.Split("From 0.9.7 (FIX-196)", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("From 0.9.6 (FIX-196)", text, StringComparison.Ordinal);
        Assert.Contains("## docs/api-compatibility-0.9.7.md", text, StringComparison.Ordinal);
        Assert.Contains("### Under the 0.9.7 changes", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RuntimeInstallGuidesUseThe097HeadingAndLinks()
    {
        string docs = Path.Combine(RepositoryRoot(), "docs");
        string cli = File.ReadAllText(Path.Combine(docs, "cli.md"));
        Assert.Contains("## `vericairn runtime install` (0.9.7)", cli, StringComparison.Ordinal);
        Assert.Contains("From 0.9.7 (FIX-196)", cli, StringComparison.Ordinal);
        Assert.DoesNotContain("From 0.9.6 (FIX-196)", cli, StringComparison.Ordinal);

        string install = File.ReadAllText(Path.Combine(docs, "install.md"));
        Assert.Contains("From 0.9.7 (FIX-196)", install, StringComparison.Ordinal);
        Assert.DoesNotContain("From 0.9.6 (FIX-196)", install, StringComparison.Ordinal);
        Assert.Contains("(cli.md#vericairn-runtime-install-097)", install, StringComparison.Ordinal);
        Assert.DoesNotContain("(cli.md#vericairn-runtime-install-096)", install, StringComparison.Ordinal);

        string software = File.ReadAllText(Path.Combine(docs, "software.md"));
        Assert.Contains("(cli.md#vericairn-runtime-install-097)", software, StringComparison.Ordinal);
        Assert.DoesNotContain("(cli.md#vericairn-runtime-install-096)", software, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix195DatesCheckedMergeRecoveryTo097()
    {
        string changes = Path.Combine(RepositoryRoot(), "docs", "changes");
        Assert.False(File.Exists(Path.Combine(changes, "0.9.6", "FIX-195.md")), "FIX-195 ships in 0.9.7.");

        string fragment = Path.Combine(changes, "0.9.7", "FIX-195.md");
        if (File.Exists(fragment))
        {
            string text = File.ReadAllText(fragment);
            Assert.Contains("From 0.9.7 (FIX-195)", text, StringComparison.Ordinal);
            Assert.Contains("## docs/api-compatibility-0.9.7.md", text, StringComparison.Ordinal);
            Assert.Contains("### Under the 0.9.7 changes", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void McpGuideShowsEveryCallbackOriginAndWarnsForHttpAndHttpsLoopback()
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "mcp.md")).ReplaceLineEndings(" ");
        Assert.Contains("Consent shows the client, its origin and the callback origin as written in the redirect", guide, StringComparison.Ordinal);
        Assert.Contains("For any loopback callback over HTTP or HTTPS, consent asks you to confirm", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix197ReplacesTheMcp04RedirectRuleInTheHeldApiGuide()
    {
        string root = RepositoryRoot();
        string guidePath = Path.Combine(root, "docs", "api-v1.md");
        string heldGuide = Unquote(File.ReadAllText(guidePath));
        string fixPath = Path.Combine(root, "docs", "changes", "0.9.5", "FIX-197.md");
        if (File.Exists(fixPath))
        {
            string mcpPath = Path.Combine(root, "docs", "changes", "0.9.5", "MCP-04.md");
            string original = File.ReadAllText(File.Exists(mcpPath) ? mcpPath : guidePath).ReplaceLineEndings("\n");
            const string paragraphStart = "From 0.9.5, the public HTTPS listener";
            const string oldRule = "Authorization uses the code flow, S256 PKCE, an exact registered redirect and resource binding at authorization and exchange.";
            string paragraph = Assert.Single(original.Split("\n\n").Select(Unquote),
                part => part.StartsWith(paragraphStart, StringComparison.Ordinal));
            Assert.Contains(oldRule, paragraph, StringComparison.Ordinal);

            string fixFragment = File.ReadAllText(fixPath).ReplaceLineEndings("\n");
            string placement = Assert.Single(fixFragment.Split("\n### "), part => part.StartsWith(
                $"In \"Network MCP at /mcp (0.9.2)\", after applying MCP-04, replace the sentence beginning \"Authorization uses the code flow\" in the paragraph beginning \"{paragraphStart}\"\n\n",
                StringComparison.Ordinal));
            string replacement = placement[(placement.IndexOf("\n\n", StringComparison.Ordinal) + 2)..];
            heldGuide = paragraph.Replace(oldRule, Unquote(replacement), StringComparison.Ordinal);
        }

        Assert.Contains("URI must match its registered value exactly, except that the port may vary for HTTP on the literal host `localhost` (case-insensitive), `127.0.0.1` or `[::1]`.", heldGuide, StringComparison.Ordinal);
        Assert.Contains("The token request must repeat the exact redirect URI used at authorization, including the port.", heldGuide, StringComparison.Ordinal);
        Assert.DoesNotContain("an exact registered redirect", heldGuide, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docs/mcp.md", null)]
    [InlineData("docs/api-v1.md", "docs/changes/0.9.5/FIX-197.md")]
    public void PublicMcpGuidanceDistinguishesRepeatedKeysFromUnsupportedAuthentication(string path, string? fragment)
    {
        string root = RepositoryRoot();
        string file = Path.Combine(root, path);
        if (fragment is not null && File.Exists(Path.Combine(root, fragment))) file = Path.Combine(root, fragment);
        string text = Unquote(File.ReadAllText(file));
        Assert.Contains("returns `invalid_client` for an `Authorization` header", text, StringComparison.Ordinal);
        Assert.Contains("Without that header, a form with repeated keys returns `invalid_request`.", text, StringComparison.Ordinal);
        Assert.Contains("A well-formed form with a client secret or an assertion field returns `invalid_client`.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docs/mcp.md", null)]
    [InlineData("docs/api-v1.md", "docs/changes/0.9.5/FIX-197.md")]
    public void PublicMcpGuidanceCoversApprovalOrderingAndUndeliveredCodes(string path, string? fragment)
    {
        string root = RepositoryRoot();
        string file = Path.Combine(root, path);
        if (fragment is not null && File.Exists(Path.Combine(root, fragment))) file = Path.Combine(root, fragment);
        string text = Unquote(File.ReadAllText(file));
        Assert.Contains("The runtime shows a scope refusal on its own page and consumes the proven approval code.", text, StringComparison.Ordinal);
        Assert.Contains("Choosing Deny on the consent page shows a runtime page that names the client and callback origin.", text, StringComparison.Ordinal);
        Assert.Contains("sends `access_denied` to the current transaction's exact callback URI, including its port, only if you choose Return to client.", text, StringComparison.Ordinal);
        Assert.Contains("admits the device, saves any dynamic registration and stores the authorization code before sending the redirect.", text, StringComparison.Ordinal);
        Assert.Contains("A failure to send the redirect leaves the completed approval in place.", text, StringComparison.Ordinal);
        Assert.Contains("An undelivered authorization code expires at most five minutes after approval, or sooner if the authorization expires earlier.", text, StringComparison.Ordinal);
        Assert.Contains("A newly admitted device has no access or refresh token", text, StringComparison.Ordinal);
        Assert.Contains("`vericairn mcp clients` and revoke it with `vericairn devices revoke <device>`", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix198ReplacesBothRemote10GatewayLimitParagraphs()
    {
        string root = RepositoryRoot();
        const string heading = "In \"Network MCP limits (0.9.2)\", after applying REMOTE-10, replace the paragraph beginning ";
        const string gatewayStart = "The gateway accepts up to 256 concurrent public connections";
        const string runtimeStart = "The runtime receives the address";
        string path = Path.Combine(root, "docs", "changes", "0.9.5", "FIX-198.md");
        string guide = File.ReadAllText(Path.Combine(root, "docs", "limitations-and-platforms.md")).ReplaceLineEndings("\n").TrimEnd();
        if (File.Exists(path))
        {
            string original = File.ReadAllText(Path.Combine(root, "docs", "changes", "0.9.5", "REMOTE-10.md")).ReplaceLineEndings("\n");
            string[] originalParagraphs = original.Replace("\n>\n", "\n\n", StringComparison.Ordinal)
                .Split("\n\n").Select(Unquote).ToArray();
            string[] placements = File.ReadAllText(path).ReplaceLineEndings("\n").Split("\n### ");
            foreach (string start in new[] { gatewayStart, runtimeStart })
            {
                Assert.Single(originalParagraphs, paragraph => paragraph.StartsWith(start, StringComparison.Ordinal));
                string replacement = Assert.Single(placements, part => part.StartsWith(heading + $"\"{start}\"\n\n", StringComparison.Ordinal));
                guide += "\n\n" + Unquote(replacement[(replacement.IndexOf("\n\n", StringComparison.Ordinal) + 2)..]);
            }
        }

        string[] paragraphs = guide.Split("\n\n").Select(Unquote).ToArray();
        string gateway = Assert.Single(paragraphs, paragraph => paragraph.StartsWith(gatewayStart, StringComparison.Ordinal));
        Assert.Contains("64 concurrent connections and 128 attempts", gateway, StringComparison.Ordinal);
        Assert.Contains("Up to eight connections per source can await a complete ClientHello.", gateway, StringComparison.Ordinal);
        Assert.Contains("136 concurrent streams and 272 starts", gateway, StringComparison.Ordinal);
        Assert.Contains("50 concurrent streams and 100 starts", gateway, StringComparison.Ordinal);
        Assert.Contains("144 concurrent streams", gateway, StringComparison.Ordinal);
        string runtime = Assert.Single(paragraphs, paragraph => paragraph.StartsWith(runtimeStart, StringComparison.Ordinal));
        Assert.Contains("three streams per source and 12 overall", runtime, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix198OperatorGuideDistinguishesGatewayConnectionLimits()
    {
        string root = RepositoryRoot();
        string fragment = Path.Combine(root, "docs", "changes", "0.9.5", "FIX-198.md");
        string guide = File.Exists(fragment)
            ? Assert.Single(File.ReadAllText(fragment).ReplaceLineEndings("\n").Split("\n## "),
                section => section.StartsWith("docs/operator-guide.md\n", StringComparison.Ordinal))
            : File.ReadAllText(Path.Combine(root, "docs", "operator-guide.md"));
        string text = Unquote(guide);
        Assert.Contains("50 streams per source per gateway name and 136 per name overall", text, StringComparison.Ordinal);
        Assert.Contains("64 raw connections across names, including up to eight awaiting a complete ClientHello.", text, StringComparison.Ordinal);
        Assert.Contains("128 MiB across the serving connections, plus parsed objects and transport state.", text, StringComparison.Ordinal);
        Assert.Contains("The relay's 30-minute forwarding lifetime can end a stream earlier.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicMcpGuideExplainsSameCodeRetry()
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "mcp.md")).ReplaceLineEndings(" ");
        Assert.Contains("the client can resend the same authorization code while it remains valid.", guide, StringComparison.Ordinal);
        Assert.Contains("The code expires at most five minutes after approval, or sooner if the authorization expires earlier, and can be exchanged successfully once.", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicMcpGuideSizesRequestAndForwardingMemory()
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "mcp.md")).ReplaceLineEndings(" ");
        Assert.Contains("up to 1 MiB of payload per MCP request before applying the concurrent call budget", guide, StringComparison.Ordinal);
        Assert.Contains("Across all 128 serving connections, allow for up to 128 MiB of admitted request payload", guide, StringComparison.Ordinal);
        Assert.Contains("32 KiB per connection or 8 MiB at the 256-connection cap", guide, StringComparison.Ordinal);
        Assert.Contains("64 KiB per connection, or 16 MiB of payload", guide, StringComparison.Ordinal);
        Assert.Contains("384 KiB across all 12 slots", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicMcpGuideExplainsRelayDeadlineForActiveStreams()
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "mcp.md")).ReplaceLineEndings(" ");
        Assert.Contains("30-minute forwarding lifetime runs from the start of forwarding and can end an active stream earlier.", guide, StringComparison.Ordinal);
    }

    private static string Unquote(string text) =>
        text.ReplaceLineEndings("\n").Replace("\n> ", "\n", StringComparison.Ordinal).TrimStart('>', ' ').ReplaceLineEndings(" ").TrimEnd();

    [Fact]
    public void Run07DocumentsTheDiagnosticAndItsFixtureLimits()
    {
        string root = RepositoryRoot();
        if (Frozen(root).Contains("0.9.5")) return;
        string fragment = File.ReadAllText(Path.Combine(root, "docs", "changes", "0.9.5", "RUN-07.md"));
        Assert.Contains("OPS-25 cannot produce a confined result for either shipped launcher on macOS or Linux in 0.9.5", fragment, StringComparison.Ordinal);
        Assert.Contains("`edit`, narrower Codex tool sets and retrieval stay refused there", fragment, StringComparison.Ordinal);
        Assert.Contains("alongside the harness temporary directory", fragment, StringComparison.Ordinal);
        Assert.Contains("run folder under the Vericairn home", fragment, StringComparison.Ordinal);
        Assert.Contains("disposable keychain, separate from the login keychain", fragment, StringComparison.Ordinal);
        Assert.Contains("single loopback listener", fragment, StringComparison.Ordinal);
        Assert.Contains("A deny-list sandbox covering those folders, or a proxy sandbox allowing only listed domains", fragment, StringComparison.Ordinal);
        Assert.Contains("trusts the exact harness binary to relay the probe's output faithfully", fragment, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docs/holds-reads-sends.md", "--resume", "--cancel")]
    [InlineData("docs/living-documents.md", "reach the outward-effect", "exact rendering")]
    [InlineData("docs/mcp.md", "runtime stops outward effects", "cut the exposure of an individual record")]
    [InlineData("docs/people-and-agents.md", "verifies rendered cuts of individual records", "Remote shows eligible cuts")]
    [InlineData("docs/policies.md", "outward-effect stop applies", "under every grant")]
    [InlineData("docs/progress-targets.md", "records that exposure on the signed operation", "provider receives no write on a stop")]
    [InlineData("docs/remote.md", "Remote displays checked-change stops", "then resume the pinned operation")]
    [InlineData("docs/software.md", "clear an individual earlier record", "runtime verifies the rendering and its own write receipt")]
    [InlineData("docs/templates.md", "`goal propose --check` reports the", "reachable step verdicts before recording the goal")]
    public void Goal15GuidesDescribeShippedExposureChecks(string path, string first, string second)
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), path));
        Assert.Contains(first, guide, StringComparison.Ordinal);
        Assert.Contains(second, guide, StringComparison.Ordinal);
    }

    [Fact]
    public void Goal15HandsTheHeldLimitationsGuideItsReleaseWording()
    {
        string root = RepositoryRoot();
        if (Frozen(root).Contains("0.9.5")) return;
        string fragment = File.ReadAllText(Path.Combine(root, "docs", "changes", "0.9.5", "GOAL-15.md"));
        string section = Assert.Single(fragment.Split("\n## "), part => part.StartsWith("docs/limitations-and-platforms.md", StringComparison.Ordinal));
        Assert.Contains("a standing output written by a reading run carries its outside exposure", section, StringComparison.Ordinal);
        Assert.Contains("each refresh or comment accounts for the records its text carries and stops", section, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLayoutGuideNamesEveryHeldGuideAndTheCompatibilityNotes()
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "changes", "README.md"));
        foreach (string held in HeldGuides) Assert.Contains($"`{held}`", guide, StringComparison.Ordinal);
        Assert.Contains("`docs/api-compatibility-<version>.md`", guide, StringComparison.Ordinal);
        Assert.Contains("`docs/changes/<version>/<KEY>.md`", guide, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docs/software.md", "To reconcile a run outside the batch")]
    [InlineData("docs/changes/0.9.5/RUN-06.md", "To reconcile a run individually")]
    public void IndividualReconciliationGuidanceNamesThePairedRequestAndLocalPresenceDevice(string path, string start)
    {
        string file = Path.Combine(RepositoryRoot(), path);
        if (path.StartsWith("docs/changes/", StringComparison.Ordinal) && !File.Exists(file)) return;
        string text = File.ReadAllText(file).ReplaceLineEndings("\n");
        string paragraph = Assert.Single(text.Split("\n\n"), part => part.Contains(start, StringComparison.Ordinal));

        Assert.Contains("`DeviceSignedRecords.WriteWithPresenceAsync`", paragraph, StringComparison.Ordinal);
        Assert.Contains("paired request device for the same person", paragraph, StringComparison.Ordinal);
        Assert.Contains("after the runs started", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("records new operation", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("eligible paired presence device", paragraph, StringComparison.OrdinalIgnoreCase);
    }

    // Two fixes can hand distinct valid fragments to the owner of the same compatibility notes.
    [Trait("Journey", "J121")]
    [Fact]
    public void AWellFormedFragmentPassesAndEachDepartureFromTheLayoutIsNamed()
    {
        using var repository = new Scratch();
        repository.Write("docs/changes/README.md", "# Per-change fragments\n");
        repository.Write("docs/releases/frozen-sha256.json", """{"format":"vericairn.frozen-docs/1","sets":{"0.9.3":{"README.md":"sha256:00"}}}""");
        repository.Write("docs/changes/0.9.4/POLICY-08.md", Fragment("POLICY-08", "0.9.4"));
        repository.Write("docs/changes/0.9.4/FIX-9.md", Fragment("FIX-9", "0.9.4"));
        Assert.Empty(Problems(repository.Root));

        repository.Write("docs/changes/0.9.4/lower-case.md", Fragment("lower-case", "0.9.4"));
        repository.Write("docs/changes/0.9.4/FIX-1.txt", "text");
        repository.Write("docs/changes/0.9.4/OPS-17.md", "# OPS-18: Another key\n\n## docs/cli.md\n\n### In \"x\"\n\n> Text.\n");
        repository.Write("docs/changes/0.9.4/FIX-2.md", "# FIX-2: Out of order\n\n## docs/api-v1.md\n\n### In \"x\"\n\n> Text.\n\n## docs/operator-guide.md\n\n### In \"y\"\n\n> Text.\n\n## docs/api-compatibility-0.9.3.md\n\n### In \"z\"\n\n> Text.\n");
        repository.Write("docs/changes/0.9.4/FIX-3.md", "# FIX-3: A machine path\n\n## docs/operator-guide.md\n\n### In \"x\"\n\n> Read /" + "Users/someone/clone first.\n");
        repository.Write("docs/changes/0.9.4/FIX-4.md", "# FIX-4: No placement\n\n## docs/operator-guide.md\n\n> Text.\n");
        repository.Write("docs/changes/0.9.4/FIX-7.md", "# FIX-7: Unquoted\n\n## docs/operator-guide.md\n\n### In \"x\"\n\nPlain text, not quoted.\n");
        repository.Write("docs/changes/0.9.4/FIX-8.md", "# FIX-8: A preamble\n\nSome text before any section.\n\n## docs/operator-guide.md\n\n### In \"x\"\n\n> Text.\n");
        repository.Write("docs/changes/0.9.3/FIX-5.md", Fragment("FIX-5", "0.9.3"));
        repository.Write("docs/changes/next/FIX-6.md", Fragment("FIX-6", "0.9.4"));
        repository.Write("docs/changes/stray.md", "# Stray\n");
        IReadOnlyList<string> problems = Problems(repository.Root);
        Assert.Contains("docs/changes/0.9.4/lower-case.md: a fragment is named for its change's work-order key, such as POLICY-08.md.", problems);
        Assert.Contains("docs/changes/0.9.4/FIX-1.txt: a fragment is named for its change's work-order key, such as POLICY-08.md.", problems);
        Assert.Contains("docs/changes/0.9.4/OPS-17.md: the first line is the title, \"# OPS-17: \" and a short description.", problems);
        Assert.Contains("docs/changes/0.9.4/OPS-17.md: \"## docs/cli.md\" names no held guide; a section names docs/operator-guide.md, docs/limitations-and-platforms.md, docs/api-v1.md or docs/api-compatibility-0.9.4.md.", problems);
        Assert.Contains("docs/changes/0.9.4/FIX-2.md: the held guides are named each at most once, in the layout's order.", problems);
        Assert.Contains("docs/changes/0.9.4/FIX-2.md: \"## docs/api-compatibility-0.9.3.md\" names no held guide; a section names docs/operator-guide.md, docs/limitations-and-platforms.md, docs/api-v1.md or docs/api-compatibility-0.9.4.md.", problems);
        Assert.Contains("docs/changes/0.9.4/FIX-3.md: a fragment names no machine path.", problems);
        Assert.Contains("docs/changes/0.9.4/FIX-4.md: each held guide's section places its text under a level-three heading saying where it goes.", problems);
        Assert.Contains("docs/changes/0.9.4/FIX-7.md: a placement's text is a block quote, every line of it beginning with >.", problems);
        Assert.Contains("docs/changes/0.9.4/FIX-8.md: nothing but blank lines comes between the title and the first held guide's section.", problems);
        Assert.Contains("docs/changes/0.9.3: the documentation set of 0.9.3 is frozen, so its fragments were applied and removed with it; FIX-5.md remains.", problems);
        Assert.Contains("docs/changes/next: a directory under docs/changes is named for the release in preparation, such as 0.9.4.", problems);
        Assert.Contains("docs/changes/stray.md: only README.md lives directly under docs/changes.", problems);
        Assert.DoesNotContain(problems, p => p.StartsWith("docs/changes/0.9.4/POLICY-08.md", StringComparison.Ordinal));
    }

    [Fact]
    public void AFragmentMayNameTheDesignItExtendsAfterItsHeldGuidePlacements()
    {
        const string reference = "\n## Design\n\nChecked changes § 9, “Push safety.”\n";
        string fragment = Fragment("CODE-100", "0.9.7");
        Assert.Empty(Layout(fragment + reference, "CODE-100", "0.9.7"));
    }

    // Each form a fragment may quote: a home-relative path that names no user, as the held guides name a user's own directories, a
    // path below a variable, a root named alone, a relative path and a web address. The roots are split so that no literal is one.
    [Theory]
    [InlineData("> A run is refused while the user's own `~/.agents` supplies skills.")]
    [InlineData("> A launchd agent (`~/Library/LaunchAgents`) or a systemd user unit (`~/.config/systemd/user`).")]
    [InlineData(@"> On Windows, below `~\AppData\Local`, `%USERPROFILE%\AppData` or `$env:USERPROFILE\AppData`.")]
    [InlineData("> In `$HOME/.config/vericairn`, `${HOME}/.config` or *~/.config*, never [the home](~/).")]
    [InlineData("> In `$TMPDIR/vericairn`, else `$XDG_RUNTIME_DIR/vericairn`, or `~/" + "tmp/x`.")]
    [InlineData("> The system `/" + "tmp` is permitted, as is `/" + "tmp/`, and files in /" + "tmp/.")]
    [InlineData("> Homes live below `/" + "Users` and `/" + "home/`, volumes below **/" + "Volumes/** and globs such as `/" + "Users/*/Library` name no one.")]
    [InlineData("> See docs/" + "home/guide.md, src/" + "tmp/x, ./" + "tmp/x and ../" + "Users/x.")]
    [InlineData("> See https://example.invalid/" + "home/x, a bare `file://` scheme and file:///etc/hosts.")]
    [InlineData("> Strike ~~this~~ and ~that~; it took ~10/s.")]
    public void AHomeRelativePathThatNamesNoUserAndARootNamedAlonePass(string quoted) => Assert.Empty(Quoting(quoted));

    // Each form that names one machine: a user's home on macOS, Linux and Windows, a volume, a temporary folder and a host, in plain text,
    // code, emphasis, links, file URLs, a table and after any mark a path can follow.
    [Theory]
    [InlineData("> Read /" + "Users/alice/clone first.")]
    [InlineData("> Read `/" + "Users/alice` first.")]
    [InlineData("> Read */" + "Users/alice* first.")]
    [InlineData("> Read [the clone](/" + "Users/alice/clone).")]
    [InlineData("> Read file:///" + "Users/alice/clone first.")]
    [InlineData(">/" + "Users/alice/clone")]
    [InlineData("> See /" + "home/alice/.config here.")]
    [InlineData("> See `/" + "home/<user>/.config` here.")]
    [InlineData("> See /" + "root/.config here.")]
    [InlineData("> See ~alice/clone or ~alice\\clone here.")]
    [InlineData("> See C:" + @"\Users\alice here.")]
    [InlineData("> See C:/" + "Users/alice here.")]
    [InlineData("> See file:///C:/" + "Users/alice here.")]
    [InlineData("> See /" + "Volumes/Data/estate here.")]
    [InlineData("> See _/" + "Volumes/Data_ here.")]
    [InlineData("> See **/" + "Volumes/Data** here.")]
    [InlineData("> See /" + "mnt/c/estates here.")]
    [InlineData("> See /" + "media/alice/usb here.")]
    [InlineData(@"> See D:\estates here.")]
    [InlineData(@"> See \\server\share\estate or `\\.\pipe\vericairn` here.")]
    [InlineData("> See file://server/share/estate here.")]
    [InlineData("> See file://localhost/" + "Users/alice here.")]
    [InlineData("> See /" + "tmp/scratch here.")]
    [InlineData("> See /" + "tmp/_build here.")]
    [InlineData("> See /" + "private/" + "tmp/scratch here.")]
    [InlineData("> See /" + "var/" + "tmp/scratch here.")]
    [InlineData("> See /" + "var/folders/ab/cd/T/x here.")]
    [InlineData("> See /" + "private/var/folders/ab/cd/T/x here.")]
    [InlineData("> After a colon:/" + "tmp/x, a comma,/" + "tmp/y or a quote \"/" + "tmp/z\".")]
    [InlineData("> | /" + "tmp/x | a cell |")]
    [InlineData("> |/" + "tmp/x|")]
    [InlineData("> In (/" + "tmp/x) or with --dir=/" + "tmp/x.")]
    public void APathNamingOneMachinesHomeVolumeOrTemporaryFolderIsRefusedWhereverItBegins(string quoted) =>
        Assert.Equal(["docs/changes/0.9.4/OPS-17.md: a fragment names no machine path."], Quoting(quoted));

    // The problems of a fragment that follows the layout, its one placement quoting the given line.
    private static IReadOnlyList<string> Quoting(string quoted)
    {
        using var repository = new Scratch();
        repository.Write("docs/changes/README.md", "# Per-change fragments\n");
        repository.Write("docs/changes/0.9.4/OPS-17.md", $"# OPS-17: A quoted path\n\n## docs/operator-guide.md\n\n### In \"x\"\n\n{quoted}\n");
        return Problems(repository.Root);
    }

    /// <summary>Every departure of a repository's <c>docs/changes</c> from the fragment layout, in a stable order; empty when it follows it.</summary>
    internal static IReadOnlyList<string> Problems(string root)
    {
        var problems = new List<string>();
        string changes = Path.Combine(root, "docs", "changes");
        if (!Directory.Exists(changes)) return problems;
        HashSet<string> frozen = Frozen(root);
        foreach (string entry in Directory.EnumerateFileSystemEntries(changes).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(entry);
            if (File.Exists(entry))
            {
                if (name != "README.md") problems.Add($"docs/changes/{name}: only README.md lives directly under docs/changes.");
                continue;
            }

            if (!Version().IsMatch(name))
            {
                problems.Add($"docs/changes/{name}: a directory under docs/changes is named for the release in preparation, such as 0.9.4.");
                continue;
            }

            List<string> fragments = [.. Directory.EnumerateFileSystemEntries(entry).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
            if (frozen.Contains(name) && fragments.Count > 0)
            {
                problems.Add($"docs/changes/{name}: the documentation set of {name} is frozen, so its fragments were applied and removed with it; {string.Join(", ", fragments)} remains.");
            }

            foreach (string fragment in fragments)
            {
                string path = $"docs/changes/{name}/{fragment}";
                string full = Path.Combine(entry, fragment);
                if (!File.Exists(full) || !fragment.EndsWith(".md", StringComparison.Ordinal) || !Key().IsMatch(fragment[..^3]))
                {
                    problems.Add($"{path}: a fragment is named for its change's work-order key, such as POLICY-08.md.");
                    continue;
                }

                problems.AddRange(Layout(File.ReadAllText(full).ReplaceLineEndings("\n"), fragment[..^3], name).Select(p => $"{path}: {p}"));
            }
        }

        return problems;
    }

    // What one fragment's text departs from: its title, what precedes the first section, its sections, their order, placements whose
    // text is a block quote, and machine paths. Each departure is named once.
    private static IEnumerable<string> Layout(string text, string key, string version)
    {
        const string Unplaced = "each held guide's section places its text under a level-three heading saying where it goes.";
        const string Quoted = "a placement's text is a block quote, every line of it beginning with >.";
        var problems = new List<string>();
        string[] lines = text.Split('\n');
        if (!lines[0].StartsWith($"# {key}: ", StringComparison.Ordinal) || lines[0].Length <= key.Length + 4) problems.Add($"the first line is the title, \"# {key}: \" and a short description.");
        int design = Array.IndexOf(lines, "## Design");
        if (design >= 0)
        {
            string[] reference = [.. lines.Skip(design + 1).Where(line => !string.IsNullOrWhiteSpace(line))];
            if (reference.Length != 1 || reference[0].TrimStart().StartsWith('#'))
                problems.Add("the optional Design section ends the fragment and names the design in one line.");
            lines = lines[..design];
        }
        string[] held = [.. HeldGuides, $"docs/api-compatibility-{version}.md"];
        var named = new List<int>();
        string? section = null;
        bool placement = false, quoted = false;
        foreach (string line in lines.Skip(1))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (section is not null && !placement) problems.Add(Unplaced);
                if (placement && !quoted) problems.Add(Quoted);
                section = line[3..].Trim();
                placement = quoted = false;
                int index = Array.IndexOf(held, section);
                if (index < 0) problems.Add($"\"{line}\" names no held guide; a section names {string.Join(", ", held[..^1])} or {held[^1]}.");
                else named.Add(index);
            }
            else if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                if (section is null) problems.Add("nothing but blank lines comes between the title and the first held guide's section.");
                if (placement && !quoted) problems.Add(Quoted);
                placement = true;
                quoted = false;
            }
            else if (line.Trim().Length > 0)
            {
                if (section is null) problems.Add("nothing but blank lines comes between the title and the first held guide's section.");
                else if (!placement) problems.Add(Unplaced);
                else if (line.StartsWith('>')) quoted = true;
                else problems.Add(Quoted);
            }
        }

        if (section is not null && !placement) problems.Add(Unplaced);
        if (placement && !quoted) problems.Add(Quoted);
        if (named.Count == 0) problems.Add("a fragment names at least one held guide in a level-two heading.");
        for (int i = 1; i < named.Count; i++)
        {
            if (named[i] <= named[i - 1])
            {
                problems.Add("the held guides are named each at most once, in the layout's order.");
                break;
            }
        }

        if (MachinePath().IsMatch(text)) problems.Add("a fragment names no machine path.");
        return problems.Distinct(StringComparer.Ordinal);
    }

    private static HashSet<string> Frozen(string root)
    {
        string index = Path.Combine(root, "docs", "releases", "frozen-sha256.json");
        if (!File.Exists(index)) return [];
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(index));
        return document.RootElement.TryGetProperty("sets", out JsonElement sets) ? [.. sets.EnumerateObject().Select(s => s.Name)] : [];
    }

    private static string Fragment(string key, string version) =>
        $"# {key}: A change\n\n## docs/operator-guide.md\n\n### In \"5. The work loop\", after the brief example\n\n> From {version}, a change.\n\n## docs/api-compatibility-{version}.md\n\n### Under the {version} changes\n\n> No public API change.\n";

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

    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z")]
    private static partial Regex Version();

    [GeneratedRegex(@"\A[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)*-[0-9]+\z")]
    private static partial Regex Key();

    // A machine path, as docs/changes/README.md states it: a name below a user's home root, a volume root or a temporary root (each
    // also below /private), a tilde followed by a user's name, a drive letter, a network share, or a file URL naming a host. It begins
    // where a path begins: at the start of a line or after any character but a letter, a digit, '.', '-', '~' or '}', so that a
    // relative path and one below a variable are not one. A name follows the root's slash, past any leading dots or underscores, so that
    // a root named alone, before white space, a closing mark or punctuation, is not one; neither is a home-relative path naming no user.
    [GeneratedRegex(@"(?<![A-Za-z0-9.~}-])(?:(?:(?:/private)?/(?:tmp|var/tmp|var/folders)|/(?:Users|home|root|Volumes|mnt|media))/[._]*[^\s/\\`'""()\[\]>*_|,;:.!?]" +
        @"|~[A-Za-z_][A-Za-z0-9_.-]*[/\\]|[A-Za-z]:[\\/]|\\\\[A-Za-z0-9.?$_-]+\\[A-Za-z0-9.$_-]|(?i:file)://[^\s/\\`'""()\[\]>*|,;!?])")]
    private static partial Regex MachinePath();

    private sealed class Scratch : IDisposable
    {
        public Scratch()
        {
            Root = Path.Combine(Path.GetTempPath(), "vericairn-fragments-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Write(string path, string text)
        {
            string full = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
        }
    }
}
