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
