// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Cli.Tests;

public sealed partial class ChangeFragmentTests
{
    [Theory]
    [InlineData("docs/operator-guide.md", "FIX-15 claims", "records it as uncertain before querying the provider")]
    [InlineData("docs/limitations-and-platforms.md", "FIX-15 claims", "records it as uncertain before querying the provider")]
    [InlineData("docs/limitations-and-platforms.md", "The GitHub Releases provider runs", "identifies a dispatched run by listing recent runs")]
    public void ReleaseRecoveryReplacesObsoleteHeldGuideRules(string guide, string anchor, string obsolete)
    {
        string root = RepositoryRoot();
        string? section = ReleaseRecoveryFragment(root, guide);
        if (section is null)
        {
            Assert.DoesNotContain(obsolete, AppliedReleaseRecoveryGuide(root, guide), StringComparison.Ordinal);
            return;
        }

        string original = File.ReadAllText(Path.Combine(root, guide)).ReplaceLineEndings("\n");
        string oldParagraph = Assert.Single(original.Split("\n\n"), paragraph => paragraph.StartsWith(anchor, StringComparison.Ordinal));
        Assert.Contains(obsolete, oldParagraph.ReplaceLineEndings(" "), StringComparison.Ordinal);
        string placement = Assert.Single(section.Split("\n### ").Skip(1), placement =>
        {
            string heading = placement.Split('\n', 2)[0];
            return heading.Contains("replace", StringComparison.OrdinalIgnoreCase) && heading.Contains(anchor, StringComparison.Ordinal);
        });
        Assert.DoesNotContain(obsolete, Unquote(placement), StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseRecoveryGuideNamesOperatorAuthorityAndTheExactHostedProofProfile()
    {
        string root = RepositoryRoot();
        string operatorGuide = Guidance("docs/operator-guide.md");
        Assert.Contains("current operator", operatorGuide, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("verified non-dispatch", operatorGuide, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("candidate", operatorGuide, StringComparison.OrdinalIgnoreCase);

        string api = Guidance("docs/api-v1.md");
        Assert.Contains("addressed operator", api, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("admitted", api, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("device", api, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("local", api, StringComparison.OrdinalIgnoreCase);

        string providerGuide = Guidance("docs/limitations-and-platforms.md");
        Assert.Contains("first-party", providerGuide, StringComparison.Ordinal);
        Assert.Contains("`release.yml`", providerGuide, StringComparison.Ordinal);
        Assert.Contains("package.yml", providerGuide, StringComparison.Ordinal);
        Assert.Contains("Checksums and notes", providerGuide, StringComparison.Ordinal);
        Assert.Contains("asset digests", providerGuide, StringComparison.Ordinal);

        string Guidance(string guide) => ReleaseRecoveryFragment(root, guide) is { } section
            ? Unquote(section) : AppliedReleaseRecoveryGuide(root, guide);
    }

    [Fact]
    public void ReleaseObservationPresenceDistinguishesAnOrdinaryIntentFromAStop()
    {
        string root = RepositoryRoot();
        const string guide = "docs/operator-guide.md";
        const string rowStart = "| `release observe` of a finished build (`candidate`) |";
        string guidance;
        if (ReleaseRecoveryFragment(root, guide) is { } section)
        {
            string placement = Assert.Single(section.Split("\n### ").Skip(1), placement =>
                placement.Split('\n', 2)[0].Contains($"replace the row beginning \"{rowStart}\"", StringComparison.Ordinal));
            guidance = Unquote(placement);
        }
        else
        {
            guidance = File.ReadAllText(Path.Combine(root, "docs", Frozen(root).Contains("0.9.7")
                ? "releases/0.9.7/operator-guide.md" : "operator-guide.md"));
        }

        Assert.Contains("ordinary intent without a receipt", guidance, StringComparison.Ordinal);
        Assert.Contains("A verified non-dispatch stop stays held", guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docs/operator-guide.md", "`release observe --withdrawal`")]
    [InlineData("docs/api-v1.md", "`withdrawal` mode")]
    public void ReleaseObservationKeepsTheSeparateDraftDeletionAuthority(string guide, string mode)
    {
        string root = RepositoryRoot();
        string guidance = ReleaseRecoveryFragment(root, guide) is { } section
            ? Unquote(section) : AppliedReleaseRecoveryGuide(root, guide);
        Assert.Contains(mode, guidance, StringComparison.Ordinal);
        Assert.Contains("deletion intent's record authority", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkbenchGuideNamesTheProviderReadsAndRecoveryActions()
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "workbench.md")).ReplaceLineEndings(" ");
        Assert.DoesNotContain("A refusal causes no build or provider call.", guide, StringComparison.Ordinal);
        Assert.Contains("Tag and ruleset reads can precede a protected-tag refusal.", guide, StringComparison.Ordinal);
        Assert.Contains("Open exact release recovery", guide, StringComparison.Ordinal);
        Assert.Contains("Reconcile the original release", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void GitHubReleaseRequestAuthenticationAndRedirectsBelongTo097()
    {
        string root = RepositoryRoot();
        const string guide = "docs/operator-guide.md";
        string previous = File.ReadAllText(Path.Combine(root, "docs", "releases", "0.9.6", "operator-guide.md"));
        Assert.DoesNotContain("each authenticated API request", ReleaseProviderParagraph(previous), StringComparison.Ordinal);

        if (ReleaseRecoveryFragment(root, guide) is { } section)
        {
            string held = File.ReadAllText(Path.Combine(root, guide));
            Assert.DoesNotContain("each authenticated API request", ReleaseProviderParagraph(held), StringComparison.Ordinal);
            string placement = Assert.Single(section.Split("\n### ").Skip(1), heading =>
                heading.StartsWith("In \"Release procedure\", replace the paragraph beginning \"A release of a software product is recorded", StringComparison.Ordinal));
            AssertProviderChange(Unquote(placement));
        }
        else
        {
            AssertProviderChange(ReleaseProviderParagraph(File.ReadAllText(Path.Combine(root, "docs", "releases", "0.9.7", "operator-guide.md"))));
        }

        static string ReleaseProviderParagraph(string guide) => Assert.Single(guide.ReplaceLineEndings("\n").Split("\n\n"),
            paragraph => paragraph.StartsWith("A release of a software product is recorded", StringComparison.Ordinal));

        static void AssertProviderChange(string paragraph)
        {
            Assert.Contains("From 0.9.7", paragraph, StringComparison.Ordinal);
            Assert.Contains("each authenticated API request", paragraph, StringComparison.Ordinal);
            Assert.Contains("job log and release asset downloads", paragraph, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("The runtime judges hosted evidence before recording uncertainty", "first revised to uncertain")]
    [InlineData("Only verified non-dispatch makes the original identity eligible for another claim", "a retry needs `--reconciliation`")]
    public void SoftwareGuideMatchesReleaseRecoveryOrderAndRetryFence(string expected, string obsolete)
    {
        string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "software.md")).ReplaceLineEndings(" ");
        Assert.Contains(expected, guide, StringComparison.Ordinal);
        Assert.DoesNotContain(obsolete, guide, StringComparison.Ordinal);
    }

    private static string? ReleaseRecoveryFragment(string root, string guide)
    {
        string path = Path.Combine(root, "docs", "changes", "0.9.7", "CODE-179.md");
        return File.Exists(path) ? Assert.Single(File.ReadAllText(path).ReplaceLineEndings("\n").Split("\n## "),
            section => section.StartsWith(guide + "\n", StringComparison.Ordinal)) : null;
    }

    private static string AppliedReleaseRecoveryGuide(string root, string guide)
    {
        string path = Frozen(root).Contains("0.9.7")
            ? Path.Combine(root, "docs", "releases", "0.9.7", Path.GetFileName(guide))
            : Path.Combine(root, guide);
        return File.ReadAllText(path).ReplaceLineEndings(" ");
    }
}
