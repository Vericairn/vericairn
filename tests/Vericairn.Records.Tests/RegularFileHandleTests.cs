// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Processes;

namespace Vericairn.Records.Tests;

public sealed class RegularFileHandleTests
{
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
