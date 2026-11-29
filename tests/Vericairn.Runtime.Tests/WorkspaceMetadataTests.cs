// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("process umask")]
public class WorkspaceMetadataTests
{
    [Theory]
    [InlineData(".gitignore")]
    [InlineData("brief.md")]
    public void UnixMetadataIsCreatedWithExactOwnerMode(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows uses ACLs for worker metadata.");
            return;
        }
        DirectoryInfo workspace = Directory.CreateTempSubdirectory("vericairn-metadata-mode-");
        uint previous = Umask(0x12); // 022
        try
        {
            string metadata = Path.Combine(workspace.FullName, ".vericairn");
            string path = Path.Combine(metadata, name);
            foreach (string brief in new[] { "first brief", "replacement brief" })
            {
                WorkspaceMetadata.Write(workspace.FullName, brief);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(metadata));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            _ = Umask(previous);
            TestDirectoryCleanup.Delete(workspace.FullName);
        }
    }

    [Fact]
    public void WindowsMetadataIsCreatedWithAnOwnerOnlyAcl()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test checks Windows ACLs.");
            return;
        }
        DirectoryInfo workspace = Directory.CreateTempSubdirectory("vericairn-metadata-acl-");
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            SecurityIdentifier owner = Assert.IsType<SecurityIdentifier>(identity.User);
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            DirectoryInfo metadata = workspace.CreateSubdirectory(".vericairn");
            DirectorySecurity directoryAccess = metadata.GetAccessControl();
            directoryAccess.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.Read,
                InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
            metadata.SetAccessControl(directoryAccess);

            foreach (string brief in new[] { "first brief", "replacement brief" })
            {
                WorkspaceMetadata.Write(workspace.FullName, brief);
                foreach (string name in new[] { ".gitignore", "brief.md" })
                {
                    FileSecurity access = new FileInfo(Path.Combine(metadata.FullName, name)).GetAccessControl();
                    Assert.Equal(owner, access.GetOwner(typeof(SecurityIdentifier)));
                    Assert.True(access.AreAccessRulesProtected);
                    FileSystemAccessRule allowed = Assert.Single(access.GetAccessRules(true, true, typeof(SecurityIdentifier))
                        .OfType<FileSystemAccessRule>());
                    Assert.Equal(AccessControlType.Allow, allowed.AccessControlType);
                    Assert.Equal(owner, allowed.IdentityReference);
                }
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(workspace.FullName);
        }
    }

    [Fact]
    public void NativeCreateUsesRequestedModeAndUmask()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test exercises the Unix openat mode.");
            return;
        }
        DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-openat-mode-");
        uint previous = Umask(0x12); // 022
        try
        {
            using SafeFileHandle directory = DirectoryHandles.OpenUnix(scratch.FullName);
            UnixFileOpenFlags native = UnixFileOpenFlags.Current;
            int flags = UnixFileOpenFlags.WriteOnly | native.Create | native.Exclusive | native.NoFollow | native.CloseOnExec;

            // Exercise the same call site with distinct modes so a stale 0600 stack slot cannot satisfy the test.
            foreach (int mode in new[] { 0x180, 0x1a0, 0x1b6 }) // 0600, 0640, 0666
            {
                using var file = new SafeFileHandle(UnixFileOpen.CreateAt((int)directory.DangerousGetHandle(),
                    $"file-{mode}", flags, (UnixFileMode)mode), ownsHandle: true);
                Assert.False(file.IsInvalid);
                Assert.Equal((UnixFileMode)(mode & ~0x12), File.GetUnixFileMode(file));
            }
        }
        finally
        {
            _ = Umask(previous);
            TestDirectoryCleanup.Delete(scratch.FullName);
        }
    }

    [Fact]
    public void NativeDirectoryOpenRefusesLinksAndNonDirectories()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("This test exercises the Unix directory open.");
        DirectoryInfo scratch = Directory.CreateTempSubdirectory("vericairn-metadata-open-");
        try
        {
            string file = Path.Combine(scratch.FullName, "ordinary-file");
            string alias = Path.Combine(scratch.FullName, "directory-link");
            File.WriteAllText(file, "ordinary contents");
            Directory.CreateSymbolicLink(alias, scratch.CreateSubdirectory("ordinary-directory").FullName);

            Assert.Throws<IOException>(() => DirectoryHandles.OpenUnix(file).Dispose());
            Assert.Throws<IOException>(() => DirectoryHandles.OpenUnix(alias).Dispose());
        }
        finally
        {
            TestDirectoryCleanup.Delete(scratch.FullName);
        }
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("brief.md")]
    [InlineData(".gitignore")]
    [InlineData("dangling")]
    [InlineData("nested")]
    public void MetadataRefusesEveryLinkAndNeverOverwritesItsTarget(string kind)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "vericairn-metadata-" + Guid.NewGuid().ToString("N"));
        string workspace = Path.Combine(scratch, "workspace");
        string outside = Path.Combine(scratch, "outside");
        string own = Path.Combine(workspace, ".vericairn");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        string victim = Path.Combine(outside, "victim");
        File.WriteAllText(victim, "untouched");
        try
        {
            try
            {
                if (kind == "directory")
                {
                    Directory.CreateSymbolicLink(own, outside);
                }
                else
                {
                    Directory.CreateDirectory(own);
                    if (kind == "nested")
                    {
                        Directory.CreateDirectory(Path.Combine(own, "nested"));
                        Directory.CreateSymbolicLink(Path.Combine(own, "nested", "link"), outside);
                    }
                    else
                    {
                        File.CreateSymbolicLink(Path.Combine(own, kind == "dangling" ? "brief.md" : kind), kind == "dangling" ? Path.Combine(outside, "missing") : victim);
                    }
                }
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                Assert.Skip("Creating Windows symbolic links requires Developer Mode or the symlink privilege.");
            }

            Assert.ThrowsAny<IOException>(() => WorkspaceMetadata.Write(workspace, "must not reach outside"));
            Assert.Equal("untouched", File.ReadAllText(victim));
            Assert.False(File.Exists(Path.Combine(outside, "brief.md")));
            Assert.False(File.Exists(Path.Combine(outside, "missing")));
        }
        finally
        {
            TestDirectoryCleanup.Delete(scratch);
        }
    }

    [Fact]
    public void RegularAndHiddenMetadataCanBeReplacedWithoutLeavingTemporaryFiles()
    {
        string workspace = Path.Combine(Path.GetTempPath(), "vericairn-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            string brief = WorkspaceMetadata.Write(workspace, "first");
            Assert.Equal("first", File.ReadAllText(brief));
            if (OperatingSystem.IsWindows())
            {
                foreach (string path in Directory.EnumerateFiles(Path.GetDirectoryName(brief)!))
                {
                    File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden | FileAttributes.System);
                }
            }

            Assert.Equal(brief, WorkspaceMetadata.Write(workspace, "second"));
            Assert.Equal("second", File.ReadAllText(brief));
            Assert.Equal([".gitignore", "brief.md"], Directory.EnumerateFiles(Path.GetDirectoryName(brief)!).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("libc", EntryPoint = "umask")]
    private static extern uint Umask(uint mask);
#pragma warning restore SYSLIB1054
}
