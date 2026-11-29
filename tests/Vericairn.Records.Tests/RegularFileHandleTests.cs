// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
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

            using FileStream file = Assert.IsAssignableFrom<FileStream>(EstateFiles.TryOpen(root.FullName, "objects/" + name));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EstateReadReleasesItsLockWhileAChildStillHasTheDescriptor(bool disposeAsync)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            Assert.Skip("This test exercises Unix flock ownership across process starts.");
            return;
        }

        DirectoryInfo root = Directory.CreateTempSubdirectory("vericairn-estate-fork-");
        try
        {
            string entry = Path.Combine(root.CreateSubdirectory("estate").FullName, "entry");
            File.WriteAllText(entry, "estate lock test\n");
            using FileStream file = Assert.IsAssignableFrom<FileStream>(EstateFiles.TryOpen(root.FullName, "estate/entry"));

            // Extend the fork-to-exec window by keeping a duplicate past exec. The child's signal confirms it
            // still holds the same open file description when the estate stream closes, without a timing race.
            // The estate descriptor itself remains close-on-exec.
            int descriptor = DuplicateDescriptor(file.SafeFileHandle);
            Assert.True(descriptor >= 0, "Could not duplicate the estate file descriptor.");
            using var inherited = new SafeFileHandle(descriptor, ownsHandle: true);
            var start = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                ArgumentList =
                {
                    "-c",
                    """
                    IFS= read -r marker < "/dev/fd/$1" || exit 1
                    printf '%s\n' "$marker"
                    IFS= read -r done || :
                    """,
                    "estate-lock-test",
                    descriptor.ToString(CultureInfo.InvariantCulture),
                },
            };
            using Process child = await Task.Factory.StartNew(() => Process.Start(start)
                ?? throw new InvalidOperationException("Could not start the lock test child."),
                TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try
            {
                inherited.Dispose();
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                handshake.CancelAfter(TestTiming.HangTimeout);
                Assert.Equal("estate lock test", await child.StandardOutput.ReadLineAsync(handshake.Token));
                Assert.Throws<IOException>(() =>
                {
                    using var held = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None);
                });
                if (disposeAsync) await file.DisposeAsync();
                else file.Dispose();

                using var exclusive = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None);
                Assert.False(child.HasExited);
            }
            finally
            {
                child.StandardInput.Close();
                if (!child.WaitForExit(TestTiming.HangTimeout))
                {
                    child.Kill();
                    child.WaitForExit(TestTiming.HangTimeout);
                    Assert.Fail("The lock test child did not exit after its input closed.");
                }
            }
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
    [DllImport("libc", EntryPoint = "dup")]
    private static extern int DuplicateDescriptor(SafeFileHandle file);

    [DllImport("libc", EntryPoint = "fcntl")]
    private static extern int GetFileStatusFlags(SafeFileHandle file, int command);
#pragma warning restore SYSLIB1054
}
