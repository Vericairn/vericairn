// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Processes;

namespace Vericairn.Records.Tests;

public sealed class RegularFileHandleTests
{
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
}
