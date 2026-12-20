// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Tests;

public sealed class TestDirectoryCleanupTests : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-test-cleanup-");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectoryLinkIsRemovedWithoutTouchingItsTarget(bool rootLink)
    {
        DirectoryInfo target = scratch.CreateSubdirectory("outside");
        string marker = Path.Combine(target.FullName, "marker.txt");
        File.WriteAllText(marker, "retained");
        string retainedLink = Path.Combine(target.FullName, "retained-link");
        EstateExportTests.DirectoryLink(retainedLink, scratch.CreateSubdirectory("link-target").FullName);

        string root = Path.Combine(scratch.FullName, "cleanup");
        string link = rootLink ? root : Path.Combine(Directory.CreateDirectory(Path.Combine(root, "nested")).FullName, "link");
        EstateExportTests.DirectoryLink(link, target.FullName);

        TestDirectoryCleanup.Delete(root, clearReadOnlyFiles: true);

        Assert.DoesNotContain(scratch.EnumerateFileSystemInfos(), entry => entry.FullName == root);
        Assert.Equal("retained", File.ReadAllText(marker));
        Assert.NotNull(new DirectoryInfo(retainedLink).LinkTarget);
    }

    [Fact]
    public void ReadOnlyGitObjectsAreRemoved()
    {
        DirectoryInfo root = scratch.CreateSubdirectory("checkout");
        DirectoryInfo git = root.CreateSubdirectory(".git");
        if (OperatingSystem.IsWindows()) git.Attributes |= FileAttributes.Hidden;
        string path = Path.Combine(git.CreateSubdirectory("objects/01").FullName, "object");
        File.WriteAllText(path, "fixture object");
        FileAttributes attributes = File.GetAttributes(path);
        File.SetAttributes(path, attributes | FileAttributes.ReadOnly);

        try
        {
            TestDirectoryCleanup.Delete(root.FullName, clearReadOnlyFiles: true);

            Assert.False(Directory.Exists(root.FullName));
        }
        finally
        {
            if (File.Exists(path)) File.SetAttributes(path, attributes);
        }
    }

    [Fact]
    public void DanglingDirectoryLinkIsRemoved()
    {
        string target = scratch.CreateSubdirectory("target").FullName;
        string link = Path.Combine(scratch.FullName, "dangling");
        EstateExportTests.DirectoryLink(link, target);
        Directory.Delete(target);

        TestDirectoryCleanup.Delete(link);

        Assert.Empty(scratch.EnumerateFileSystemInfos());
    }

    public void Dispose() => TestDirectoryCleanup.Delete(scratch.FullName);
}
