// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Adapters.Git.GitPushGuardShim;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal static partial class GitPushGuardHooks
{
    private const string SnapshotName = "vericairn-saved-hook-";
    private const string SnapshotUnavailable = "guard.unavailable: the saved pre-push hook needs a private executable snapshot.";
    private const string SnapshotAncestryProblem = "has unsafe snapshot ancestry";
    private const string SnapshotMarker = ".vericairn-snapshot";
    private const string CleanupWarning = "guard.cleanup: a private saved-hook snapshot could not be removed. Guard and doctor retry in the clone's hooks directory and current temporary root. A leftover in a different temporary root is retried when that root is used again.";

    [UnsupportedOSPlatform("windows")]
    private static string UnixSnapshotPrefix(Location location)
        => SnapshotName + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(location.Identity))) + "-";

    [UnsupportedOSPlatform("windows")]
    private static OpenedDirectory? OpenUnixTemporaryRoot(out string? path)
    {
        path = null;
        try
        {
            string physical = WorkspacePaths.Canonical(Path.GetTempPath());
            OpenedDirectory directory = OpenUnredirectedRoot(physical);
            path = physical;
            return directory;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or ProviderRefusedException)
        {
            return null;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static UnixSnapshot OpenUnixSnapshot(Location location, OpenedDirectory hooks, out bool cleanupPending)
    {
        string prefix = UnixSnapshotPrefix(location);
        OpenedDirectory? temporary = OpenUnixTemporaryRoot(out string? path);
        try
        {
            // The checkout management lock excludes another guard run or doctor for this checkout.
            cleanupPending = !RecoverUnixSnapshots(hooks, prefix);
            if (temporary is not null) cleanupPending |= !RecoverUnixSnapshots(temporary, prefix);
            string temporaryProblem = "could not be opened";
            if (temporary is not null && TryCreateUnixSnapshot(temporary, path!, prefix, out temporaryProblem) is { } preferred)
            {
                temporary = null; // The returned snapshot owns this handle.
                return preferred;
            }
            if (TryCreateUnixSnapshot(hooks, location.Hooks, prefix, out string hooksProblem) is { } fallback)
                return fallback with { OwnsParent = false };
            throw new ProviderRefusedException(SnapshotUnavailable + " "
                + $"The temporary root {temporaryProblem} and the hooks directory {hooksProblem}.");
        }
        finally { temporary?.Dispose(); }
    }

    [UnsupportedOSPlatform("windows")]
    private static UnixSnapshot? TryCreateUnixSnapshot(OpenedDirectory parent, string parentPath, string prefix, out string problem)
    {
        OpenedDirectory? directory = null;
        string leaf = prefix + Guid.NewGuid().ToString("N");
        try
        {
            if (parent.UnixExecutableStagingProblem() is { } reason)
            {
                problem = reason;
                return null;
            }
            if (!HasProtectedUnixSnapshotPath(parent, parentPath, stagingParent: true))
            {
                problem = SnapshotAncestryProblem;
                return null;
            }
            directory = parent.CreatePrivateUnixDirectory(leaf);
            if (!directory.IsPrivateUnixDirectory() || !directory.TryLockUnixExclusive(TimeSpan.Zero))
                throw new IOException("the saved-hook directory is not private and exclusively held.");
            WriteSnapshotEvidence(directory, leaf);
            problem = string.Empty;
            return new(parent, parentPath, directory, leaf);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (directory is not null)
            {
                try
                {
                    directory.Remove(SnapshotMarker);
                    parent.RemoveEmptyUnixDirectory(leaf, directory.Identity);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                finally { directory.Dispose(); }
            }
            problem = "could not create and verify a private snapshot directory";
            return null;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static bool HasProtectedUnixSnapshotPath(OpenedDirectory directory, string path, bool stagingParent = false)
    {
        try
        {
            using OpenedDirectory current = OpenUnredirectedRoot(path, protectUnixAncestry: true);
            if (stagingParent) current.RequireProtectedUnixName(UnixEffectiveUser());
            return current.Identity == directory.Identity;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    [UnsupportedOSPlatform("windows")]
    private static byte[] SnapshotEvidence(OpenedDirectory directory, string leaf)
        => Encoding.ASCII.GetBytes("vericairn-saved-hook/1\n" + leaf + "\n" + directory.Identity + "\n");

    [UnsupportedOSPlatform("windows")]
    private static void WriteSnapshotEvidence(OpenedDirectory directory, string leaf)
    {
        using var marker = new FileStream(directory.CreateFile(SnapshotMarker, UnixFileMode.UserRead, exactMode: true), FileAccess.Write);
        marker.Write(SnapshotEvidence(directory, leaf));
        marker.Flush(flushToDisk: true);
    }

    [UnsupportedOSPlatform("windows")]
    private static bool RecoverUnixSnapshots(OpenedDirectory parent, string prefix)
    {
        try
        {
            bool clean = true;
            foreach (string leaf in parent.Names().Where(name => name.StartsWith(prefix, StringComparison.Ordinal)
                && Guid.TryParseExact(name[prefix.Length..], "N", out _)))
            {
                try
                {
                    using OpenedDirectory directory = parent.OpenDirectory(leaf);
                    if (!directory.IsPrivateUnixDirectory() || !directory.HasEntry(SnapshotMarker)) continue;
                    using var marker = new FileStream(directory.OpenPinnedRead(SnapshotMarker), FileAccess.Read);
                    byte[] expected = SnapshotEvidence(directory, leaf);
                    byte[] evidence = new byte[expected.Length + 1];
                    int length = marker.ReadAtLeast(evidence, evidence.Length, throwOnEndOfStream: false);
                    if (length != expected.Length || !evidence.AsSpan(0, length).SequenceEqual(expected)) continue;
                    if (directory.TryLockUnixExclusive(TimeSpan.Zero))
                        clean &= RemoveUnixSnapshot(parent, directory, leaf, Identity(marker.SafeFileHandle), recover: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // An unverified entry is not ours to clean.
                }
            }
            return clean;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    [UnsupportedOSPlatform("windows")]
    private static bool RemoveUnixSnapshot(OpenedDirectory parent, OpenedDirectory directory, string leaf,
        string markerIdentity, bool recover, string? savedIdentity = null)
    {
        try
        {
            using OpenedDirectory current = parent.OpenDirectory(leaf);
            if (current.Identity != directory.Identity || !directory.IsPrivateUnixDirectory() || !parent.CanWriteUnixDirectory())
                return false;
            RequireEntry(directory, SnapshotMarker, markerIdentity);
            if (recover) directory.RemoveUnixContents(SnapshotMarker);
            else
            {
                // A hook may have left files of its own. Preserve the recovery marker and defer cleanup.
                if (directory.Names().Any(name => name != SnapshotMarker && name != Previous)) return false;
                if (savedIdentity is not null) directory.Remove(Previous, savedIdentity);
            }
            directory.Remove(SnapshotMarker, markerIdentity);
            try { parent.RemoveEmptyUnixDirectory(leaf, directory.Identity); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Retain evidence when late content or a permissions change blocks removal.
                using OpenedDirectory remaining = parent.OpenDirectory(leaf);
                if (remaining.Identity == directory.Identity) WriteSnapshotEvidence(directory, leaf);
                return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    [UnsupportedOSPlatform("windows")]
    private static string? CheckUnixSnapshot(Location location, OpenedDirectory hooks)
    {
        using UnixSnapshot snapshot = OpenUnixSnapshot(location, hooks, out bool cleanupPending);
        return snapshot.Remove() && !cleanupPending ? null : CleanupWarning;
    }

    [UnsupportedOSPlatform("windows")]
    private sealed record UnixSnapshot(OpenedDirectory Parent, string ParentPath, OpenedDirectory Directory, string Leaf) : IDisposable
    {
        internal bool OwnsParent { get; init; } = true;
        internal string Path => System.IO.Path.Combine(ParentPath, Leaf);
        internal string? SavedIdentity { get; set; }

        internal bool Remove()
        {
            try
            {
                using var marker = Directory.OpenPinnedRead(SnapshotMarker);
                return RemoveUnixSnapshot(Parent, Directory, Leaf, Identity(marker), recover: false, SavedIdentity);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }

        public void Dispose()
        {
            Directory.Dispose();
            if (OwnsParent) Parent.Dispose();
        }
    }
}
