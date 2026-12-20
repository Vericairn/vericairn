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
