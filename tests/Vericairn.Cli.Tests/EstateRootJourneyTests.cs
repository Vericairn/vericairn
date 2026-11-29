// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.AccessControl;
using System.Security.Principal;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class EstateRootJourneyTests
{
    [Theory]
    [InlineData("clone")]
    [InlineData("ancestor")]
    public void EstateCommandsOpenTheCloneThroughTheSelectedLink(string linkedDirectory)
    {
        string scratch = CliHarness.TempDirectory("estate-root");
        string parent = Path.Combine(scratch, "parent");
        string root = Path.Combine(parent, "clone");
        string link = Path.Combine(scratch, "selected");
        bool linked = false;
        try
        {
            Initialize(root);
            bool linkToClone = linkedDirectory == "clone";
            EstateLinkJourneyTests.CreateDirectoryLink(link, linkToClone ? root : parent);
            linked = true;
            string selectedRoot = linkToClone ? link : Path.Combine(link, "clone");
            AssertReadable(selectedRoot, scratch);
        }
        finally
        {
            if (linked) Directory.Delete(link);
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void EstateCommandsDoNotNeedReadAccessToAnAncestor()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix mode bits are required.");
            return;
        }

        string scratch = CliHarness.TempDirectory("estate-traverse");
        string parent = Path.Combine(scratch, "parent");
        string root = Path.Combine(parent, "clone");
        try
        {
            Initialize(root);
            UnixFileMode previous = File.GetUnixFileMode(parent);
            File.SetUnixFileMode(parent, UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            try
            {
                bool readable;
                try { readable = Directory.EnumerateFileSystemEntries(parent).Any(); }
                catch (UnauthorizedAccessException) { readable = false; }
                Assert.SkipWhen(readable, "This account can read an ancestor without read permission.");
                AssertReadable(root, scratch);
            }
            finally
            {
                File.SetUnixFileMode(parent, previous);
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void EstateCommandsCanUseATraverseOnlyWindowsAncestor()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows ACLs are required.");
            return;
        }

        string scratch = CliHarness.TempDirectory("estate-traverse-windows");
        var parent = new DirectoryInfo(Path.Combine(scratch, "parent"));
        string root = Path.Combine(parent.FullName, "clone");
        try
        {
            Initialize(root);
            string writable = Directory.CreateDirectory(Path.Combine(parent.FullName, "writable")).FullName;
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            SecurityIdentifier user = identity.User!;
            DirectorySecurity previous = parent.GetAccessControl(AccessControlSections.Access);
            DirectorySecurity restricted = parent.GetAccessControl(AccessControlSections.Access);
            restricted.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Traverse, AccessControlType.Allow));
            restricted.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.ListDirectory | FileSystemRights.ReadAttributes,
                AccessControlType.Deny));
            parent.SetAccessControl(restricted);
            try
            {
                Assert.Throws<UnauthorizedAccessException>(() => parent.EnumerateFileSystemInfos().ToArray());
                AssertReadable(root, scratch);

                string archive = Path.Combine(scratch, "export.zip");
                string destination = Path.Combine(writable, "new", "restored");
                CliHarness.Ok("estate", "restore", "--from", archive, "--to", destination);
                Assert.True(File.Exists(Path.Combine(destination, "estate", "manifest.json")));
            }
            finally
            {
                parent.SetAccessControl(previous);
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void RestoreOpensTheSelectedParentThroughItsLink()
    {
        string scratch = CliHarness.TempDirectory("restore-parent");
        string clone = Path.Combine(scratch, "clone");
        string parent = Path.Combine(scratch, "parent");
        string link = Path.Combine(scratch, "selected");
        bool linked = false;
        try
        {
            Initialize(clone);
            string archive = Path.Combine(scratch, "export.zip");
            CliHarness.Ok("--estate", clone, "estate", "export", "--out", archive);
            Directory.CreateDirectory(parent);
            EstateLinkJourneyTests.CreateDirectoryLink(link, parent);
            linked = true;

            CliHarness.Ok("estate", "restore", "--from", archive, "--to", Path.Combine(link, "new", "restored"));
            Assert.True(File.Exists(Path.Combine(parent, "new", "restored", "estate", "manifest.json")));
        }
        finally
        {
            if (linked) Directory.Delete(link);
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void ASelectedRootThatIsNotADirectoryFailsCleanly()
    {
        string scratch = CliHarness.TempDirectory("estate-root-file");
        try
        {
            string file = Path.Combine(scratch, "file");
            File.WriteAllText(file, "ordinary file");

            CliHarness.Outcome refused = CliHarness.Run("--estate", file, "estate", "check");
            Assert.Equal(2, refused.Code);
            Assert.Empty(refused.Out);
            Assert.Equal("error: The selected directory could not be opened.\n", refused.Err);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    private static void Initialize(string root)
    {
        Directory.CreateDirectory(root);
        CliHarness.Ok("--estate", root, "estate", "init", "--name", "Example", "--slug", "example",
            "--purpose", "Check the selected clone root.", "--operator-name", "Operator", "--organization", "Example",
            "--commit", new string('a', 40));
    }

    private static void AssertReadable(string root, string scratch)
    {
        CliHarness.Ok("--estate", root, "estate", "check");
        CliHarness.Ok("--estate", root, "status");
        string archive = Path.Combine(scratch, "export.zip");
        CliHarness.Ok("--estate", root, "estate", "export", "--out", archive);
        Assert.True(File.Exists(archive));
    }
}
