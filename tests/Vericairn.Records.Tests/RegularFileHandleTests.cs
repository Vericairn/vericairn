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
            string path = Path.Combine(root.CreateSubdirectory("objects").FullName, name);
            File.WriteAllBytes(path, contents);

            using FileStream file = Assert.IsAssignableFrom<FileStream>(EstateFiles.TryOpen(root.FullName, "objects/" + name));
            AssertBlockingFileStatus(file.SafeFileHandle, path, UnixFileOpenFlags.ReadOnly);
            Assert.Equal(digest, SHA256.HashData(file));
            file.Position = 0;
            Assert.Equal(contents, EstateFiles.ReadAllBytes(file));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnchoredCreateCanOverwriteBytesAfterSeeking(bool exactMode)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("vericairn-estate-create-");
        try
        {
            const string name = "entry";
            string path = Path.Combine(root.FullName, name);
            using RegularFileHandle.OpenedDirectory directory = RegularFileHandle.OpenRoot(root.FullName);
            using (SafeFileHandle handle = directory.CreateFile(name, UnixFileMode.UserRead | UnixFileMode.UserWrite, exactMode))
            {
                AssertBlockingFileStatus(handle, path, UnixFileOpenFlags.WriteOnly);
                using var file = new FileStream(handle, FileAccess.Write, bufferSize: 1);
                file.Write([1, 2, 3]);
                file.Position = 1;
                file.WriteByte(4);
            }
            Assert.Equal(new byte[] { 1, 4, 3 }, File.ReadAllBytes(path));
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

    private static void AssertBlockingFileStatus(SafeFileHandle file, string path, int access)
    {
        if (!OperatingSystem.IsWindows())
        {
            // The kernel reports different flags on each Unix ABI. Compare all of them with a
            // direct blocking open so unexpected flags from a bad fcntl call also fail the test.
            UnixFileOpenFlags flags = UnixFileOpenFlags.Current;
            using var expected = new SafeFileHandle(OpenUnixFile(path, access | flags.NoFollow | flags.CloseOnExec | flags.NoControllingTerminal), ownsHandle: true);
            Assert.False(expected.IsInvalid);
            // EstateFiles takes a shared lock, which macOS also reports in F_GETFL.
            bool sharedRead = access == UnixFileOpenFlags.ReadOnly;
            if (sharedRead)
            {
                const int sharedNonBlocking = 1 | 4; // LOCK_SH | LOCK_NB
                Assert.Equal(0, LockFileRetryingInterrupts(expected, sharedNonBlocking));
            }
            try
            {
                const int getFileStatus = 3; // F_GETFL
                int expectedStatus = GetFileStatusFlags(expected, getFileStatus);
                Assert.True(expectedStatus >= 0);
                Assert.Equal(expectedStatus, GetFileStatusFlags(file, getFileStatus));
            }
            finally
            {
                if (sharedRead)
                {
                    // Release before close in case a concurrent child inherited the open file description.
                    const int unlock = 8; // LOCK_UN
                    Assert.Equal(0, LockFileRetryingInterrupts(expected, unlock));
                }
            }
        }
        Assert.False(file.IsAsync);
    }

    private static int LockFileRetryingInterrupts(SafeFileHandle file, int operation)
    {
        const int interrupted = 4; // EINTR
        int result;
        do { result = LockFile(file, operation); }
        while (result != 0 && Marshal.GetLastPInvokeError() == interrupted);
        return result;
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("libc", EntryPoint = "dup")]
    private static extern int DuplicateDescriptor(SafeFileHandle file);

#pragma warning disable CA2101 // Explicit UTF-8 Unix path.
    [DllImport("libc", EntryPoint = "open")]
    private static extern int OpenUnixFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
#pragma warning restore CA2101
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int LockFile(SafeFileHandle file, int operation);
    [DllImport("libc", EntryPoint = "fcntl")]
    private static extern int GetFileStatusFlags(SafeFileHandle file, int command);
#pragma warning restore SYSLIB1054
}
