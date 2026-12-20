// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Adapters.Git;

namespace Vericairn.Runtime.Tests;

// FIX-235: the scope audit's physical directory identity reads each platform's stat layout. On x64 macOS the plain lstat
// symbol is the legacy 32-bit-inode call, so reading the 64-bit-inode offsets from it called every directory something else.
public sealed class WorkspaceDirectoryIdentityTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vericairn-directory-identity-").FullName;

    [Fact]
    public void AnOrdinaryDirectoryHasAStableIdentity()
    {
        string first = WorkspaceScopeAudit.DirectoryIdentity(root);

        Assert.False(string.IsNullOrEmpty(first));
        Assert.Equal(first, WorkspaceScopeAudit.DirectoryIdentity(root));
    }

    [Fact]
    public void TwoDirectoriesHaveDifferentIdentities()
    {
        string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;

        Assert.NotEqual(WorkspaceScopeAudit.DirectoryIdentity(root), WorkspaceScopeAudit.DirectoryIdentity(other));
    }

    [Fact]
    public void ARegularFileIsNotAWorkspaceDirectory()
    {
        string file = Path.Combine(root, "file.txt");
        File.WriteAllText(file, "content");

        Assert.Throws<IOException>(() => WorkspaceScopeAudit.DirectoryIdentity(file));
    }

    [Fact]
    public void ALinkToADirectoryIsNotAWorkspaceDirectory()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic-link creation requires a Windows privilege not granted by this fixture.");
        string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        string link = Path.Combine(root, "link");
        Directory.CreateSymbolicLink(link, target);

        Assert.Throws<IOException>(() => WorkspaceScopeAudit.DirectoryIdentity(link));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
