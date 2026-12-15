// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal sealed partial class GitLocalPushReceiver
{
    /// <summary>A single candidate pack outside the receiver's ordinary Git object search.</summary>
    internal sealed class PackQuarantine : IDisposable
    {
        private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        private readonly OpenedDirectory objects;
        private readonly string name;
        private readonly string pack;
        private readonly string keep;
        private readonly string[] files;
        private readonly List<PackMember> members = [];
        private OpenedDirectory? folder;
        private OpenedDirectory? staged;
        private OpenedDirectory? destination;
        private string? keepIdentity;

        private PackQuarantine(OpenedDirectory objects, string pack)
        {
            this.objects = objects;
            this.pack = pack;
            name = "tmp_objdir-vericairn-" + Guid.NewGuid().ToString("N");
            keep = pack + ".keep";
            files = [pack + ".pack", pack + ".idx"];
        }

        internal string ObjectDirectory => Path.Combine(".", "objects", name);

        internal string Index => Path.Combine(ObjectDirectory, "pack", pack + ".idx");

        internal static PackQuarantine Stage(OpenedDirectory objects, string source, string pack)
        {
            var quarantine = new PackQuarantine(objects, pack);
            try
            {
                quarantine.Copy(source);
                return quarantine;
            }
            catch
            {
                quarantine.Dispose();
                throw;
            }
        }

        private void Copy(string source)
        {
            folder = objects.CreateDirectory(name, PrivateDirectory);
            staged = folder.CreateDirectory("pack", PrivateDirectory);
            destination = objects.OpenOrCreateDirectory("pack");
            foreach (string leaf in files)
            {
                using FileStream input = File.OpenRead(Path.Combine(source, leaf));
                using (FileStream output = new(staged.CreateFile(leaf, PrivateFile), FileAccess.Write))
                {
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                byte[] digest = Hash(staged, leaf);
                bool present = destination.HasEntry(leaf);
                if (present && !Hash(destination, leaf).AsSpan().SequenceEqual(digest))
                    throw new IOException("The receiving repository already has different bytes for this pack.");
                members.Add(new(leaf, digest, present));
            }

            if (!destination.HasEntry(keep))
            {
                // Prevent pruning between the checked pack installation and ref publication.
                using SafeFileHandle marker = destination.CreateFile(keep, PrivateFile);
                keepIdentity = FileIdentity(marker);
            }
        }

        internal bool IsCurrent()
        {
            using OpenedDirectory named = objects.OpenDirectory(name);
            using OpenedDirectory candidate = folder!.OpenDirectory("pack");
            using OpenedDirectory installed = objects.OpenDirectory("pack");
            if (named.Identity != folder.Identity || candidate.Identity != staged!.Identity
                || installed.Identity != destination!.Identity || !destination.HasEntry(keep))
                return false;
            foreach (PackMember member in members)
            {
                if (!Hash(staged, member.Name).AsSpan().SequenceEqual(member.Digest)) return false;
                if (member.AlreadyPresent != destination.HasEntry(member.Name)) return false;
                if (member.AlreadyPresent && !Hash(destination, member.Name).AsSpan().SequenceEqual(member.Digest)) return false;
            }
            return true;
        }

        internal void Publish()
        {
            foreach (PackMember member in members)
                if (!member.AlreadyPresent) staged!.Move(member.Name, destination!, member.Name, overwrite: false);
        }

        private static byte[] Hash(OpenedDirectory location, string leaf)
        {
            using FileStream file = new(location.OpenFile(leaf, location.Classify(leaf), out _), FileAccess.Read);
            return SHA256.HashData(file);
        }

        public void Dispose()
        {
            try
            {
                if (destination is { } installed && keepIdentity is { } expected && installed.HasEntry(keep))
                {
                    using (SafeFileHandle current = installed.OpenFile(keep, installed.Classify(keep), out _))
                        if (FileIdentity(current) != expected) return;
                    installed.Remove(keep);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A keep marker can outlive an interrupted publication.
            }
            finally
            {
                destination?.Dispose();
                DiscardStaging();
            }
        }

        private void DiscardStaging()
        {
            try
            {
                if (staged is { } candidate)
                {
                    string identity = candidate.Identity;
                    try { foreach (string file in files) candidate.Remove(file); }
                    finally { candidate.Dispose(); }
                    RemoveNamedFolder(folder!, "pack", identity);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The staged files are outside Git's normal object lookup.
            }
            finally
            {
                if (folder is { } quarantine)
                {
                    string identity = quarantine.Identity;
                    quarantine.Dispose();
                    try { RemoveNamedFolder(objects, name, identity); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }

        private static void RemoveNamedFolder(OpenedDirectory parent, string leaf, string expected)
        {
            using (OpenedDirectory current = parent.OpenDirectory(leaf))
                if (current.Identity != expected) return;
            parent.RemoveEmptyDirectory(leaf);
        }

        private sealed record PackMember(string Name, byte[] Digest, bool AlreadyPresent);
    }
}
