// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Vericairn.Records.Estate;
using Vericairn.Records.Processes;

namespace Vericairn.Records.Tests;

public sealed class RegularFileHandleTests
{
    [Fact]
    public void EstateReadCanRewindAfterHashingAnObject()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("vericairn-estate-rewind-");
        try
        {
            byte[] contents = [1, 2, 3];
            byte[] digest = SHA256.HashData(contents);
            string name = Convert.ToHexStringLower(digest);
            File.WriteAllBytes(Path.Combine(root.CreateSubdirectory("objects").FullName, name), contents);

            using FileStream file = Assert.IsType<FileStream>(EstateFiles.TryOpen(root.FullName, "objects/" + name));
            Assert.Equal(digest, SHA256.HashData(file));
            file.Position = 0;
            Assert.Equal(contents, EstateFiles.ReadAllBytes(file));

            if (!OperatingSystem.IsWindows())
            {
                // .NET 10 ignores O_NONBLOCK on a raw handle. Check the native flag as well as the rewind.
                int flags = GetFileStatusFlags(file.SafeFileHandle, 3); // F_GETFL
                Assert.True(flags >= 0);
                Assert.Equal(0, flags & UnixFileOpenFlags.Current.NonBlock);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void EstateReadRespectsAnExclusiveFileOpen()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("vericairn-estate-share-");
        try
        {
            string entry = Path.Combine(root.CreateSubdirectory("estate").FullName, "entry");
            byte[] contents = [1, 2, 3];
            File.WriteAllBytes(entry, contents);

            using (var locked = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.Throws<IOException>(() => EstateFiles.ReadAllBytes(root.FullName, "estate/entry"));
            }

            using (FileStream first = EstateFiles.TryOpen(root.FullName, "estate/entry")!)
            {
                Assert.Throws<IOException>(() =>
                {
                    using var exclusive = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None);
                });
                Assert.Equal(contents, EstateFiles.ReadAllBytes(root.FullName, "estate/entry"));
            }

            using var reopened = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void NativeOpenRefusesASymlinkSubstitutedAfterClassification()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("vericairn-regular-file-");
        try
        {
            string target = Path.Combine(root.FullName, "target");
            string entry = Path.Combine(root.FullName, "entry");
            File.WriteAllText(target, "target contents");
            File.WriteAllText(entry, "ordinary contents");

            using RegularFileHandle.OpenedDirectory directory = RegularFileHandle.OpenRoot(root.FullName);
            RegularFileHandle.Entry before = directory.Classify("entry");
            File.Delete(entry);
            try { File.CreateSymbolicLink(entry, target); }
            catch (Exception error) when (OperatingSystem.IsWindows()
                && (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
            {
                Assert.Skip("Creating a symbolic link requires Windows Developer Mode or symbolic link privileges.");
            }

            // Supply the original classification so the native open itself must reject the link.
            var refusal = Assert.Throws<RegularFileHandle.LinkRefusedException>(() =>
            {
                using var file = directory.OpenFile("entry", before, out _);
            });
            Assert.Equal("entry", Path.GetFileName(refusal.Path));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("libc", EntryPoint = "fcntl")]
    private static extern int GetFileStatusFlags(SafeFileHandle file, int command);
#pragma warning restore SYSLIB1054
}
