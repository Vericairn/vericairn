// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Security.Cryptography;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

/// <summary>The opened bare repository used by a reviewed local push.</summary>
internal sealed partial class GitLocalPushReceiver : IDisposable
{
    private readonly string path;
    private readonly OpenedDirectory root;
    private readonly OpenedDirectory objects;
    private readonly OpenedDirectory refs;
    private readonly string rootIdentity;

    private GitLocalPushReceiver(string path, OpenedDirectory root, OpenedDirectory objects, OpenedDirectory refs,
        string rootIdentity, string identity)
    {
        this.path = path;
        this.root = root;
        this.objects = objects;
        this.refs = refs;
        this.rootIdentity = rootIdentity;
        Identity = identity;
    }

    internal string Identity { get; }

    internal static GitLocalPushReceiver Open(string path)
    {
        OpenedDirectory? root = null;
        OpenedDirectory? objects = null;
        OpenedDirectory? refs = null;
        try
        {
            root = OpenUnredirectedRoot(path, windowsRelativeEntries: OperatingSystem.IsWindows());
            string identity = root.Identity;
            objects = root.OpenDirectory("objects");
            refs = root.OpenDirectory("refs");
            using var config = root.OpenFile("config", root.Classify("config"), out _);
            using var head = root.OpenFile("HEAD", root.Classify("HEAD"), out _);
            return new(path, root, objects, refs, identity,
                $"local-git:{identity}/{objects.Identity}/{refs.Identity}/{FileIdentity(config)}/{FileIdentity(head)}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            refs?.Dispose();
            objects?.Dispose();
            root?.Dispose();
            throw new ProviderRefusedException("The local receiving repository could not be verified.", error);
        }
    }

    /// <summary>A reviewed local transaction supports standard bare repositories with no receiver-specific rules.</summary>
    internal bool SupportsTransaction(GitHardening hardening, Func<ProcessStartInfo, ProcessResult> run)
    {
        try
        {
            if (root.HasEntry("commondir") || root.HasEntry("logs") || HasAlternates()) return false;
            if (root.HasEntry("hooks"))
            {
                using OpenedDirectory hooks = root.OpenDirectory("hooks");
                if (hooks.Names().Any(name => !name.EndsWith(".sample", StringComparison.Ordinal))) return false;
            }

            ProcessResult config = run(Command(hardening, "config", "--local", "--no-includes", "--null", "--list"));
            if (config is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) return false;
            string[] entries = config.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return entries.Contains("core.bare\ntrue") && entries.Contains("core.repositoryformatversion\n0")
                && entries.All(SupportedConfig)
                && entries.Select(entry => entry[..entry.IndexOf('\n', StringComparison.Ordinal)]).Distinct(StringComparer.Ordinal).Count() == entries.Length;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool HasAlternates()
    {
        if (!objects.HasEntry("info")) return false;
        using OpenedDirectory info = objects.OpenDirectory("info");
        return info.HasEntry("alternates") || info.HasEntry("http-alternates");
    }

    private static bool SupportedConfig(string entry)
    {
        int split = entry.IndexOf('\n', StringComparison.Ordinal);
        if (split <= 0) return false;
        return entry[..split] is "core.repositoryformatversion" or "core.bare" or "core.filemode"
            or "core.ignorecase" or "core.precomposeunicode" or "core.symlinks"
            || entry[..split] is "remote.origin.url" or "remote.origin.fetch"
            || entry == "core.logallrefupdates\nfalse";
    }

    internal ProcessStartInfo Command(GitHardening hardening, params string[] arguments)
    {
        ProcessStartInfo info = GitPushAdapter.Local(path, hardening, ["--git-dir=.", .. arguments]);
        info.Environment["GIT_COMMON_DIR"] = ".";
        info.Environment["GIT_OBJECT_DIRECTORY"] = Path.Combine(".", "objects");
        if (OperatingSystem.IsWindows()) return info;

        // The child receives its current directory from the kernel. Verify that directory before executing
        // Git in it. Git and its ref locks use paths relative to this same cwd even if its name is moved.
        string git = ProgramPath.TryResolve(info.FileName)
            ?? throw new ProviderRefusedException("The Git executable could not be resolved. Nothing was pushed.");
        string[] argumentsForGit = [.. info.ArgumentList];
        info.ArgumentList.Clear();
        info.FileName = "/bin/sh";
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(OperatingSystem.IsMacOS()
            ? "set -e; test \"$(/usr/bin/stat -f '%d:%i' .)\" = \"$1\"; shift; exec \"$@\""
            : "set -e; test \"$(/usr/bin/stat -c '%d:%i' .)\" = \"$1\"; shift; exec \"$@\"");
        info.ArgumentList.Add("vericairn-receiver");
        info.ArgumentList.Add(rootIdentity);
        info.ArgumentList.Add(git);
        foreach (string argument in argumentsForGit) info.ArgumentList.Add(argument);
        return info;
    }

    internal void ConfirmAddress()
    {
        try
        {
            using GitLocalPushReceiver current = Open(path);
            if (current.Identity == Identity) return;
        }
        catch (ProviderRefusedException error)
        {
            throw new PushPreparationChangedException("The reviewed receiving repository is no longer available at its address.", error);
        }
        throw new PushPreparationChangedException("The reviewed receiving repository changed.");
    }

    /// <summary>Install the only pack the runtime prepared for the approved receiver, keeping it from pruning until the ref commit.</summary>
    internal IDisposable PublishPack(string stagedPack, string pack)
    {
        OpenedDirectory destination = objects.OpenOrCreateDirectory("pack");
        string keep = pack + ".keep";
        bool created = false;
        try
        {
            if (!destination.HasEntry(keep))
            {
                // Git only requires the keep file's existence. Do not remove a keep file placed by another writer.
                using var marker = destination.CreateFile(keep, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                created = true;
            }
            Publish(".pack");
            Publish(".idx");
            return new PackKeep(destination, keep, created);
        }
        catch
        {
            destination.Dispose();
            throw;
        }

        void Publish(string extension)
        {
            string name = pack + extension;
            using FileStream source = File.OpenRead(Path.Combine(stagedPack, name));
            if (destination.HasEntry(name))
            {
                using FileStream existing = new(destination.OpenFile(name, destination.Classify(name), out _), FileAccess.Read);
                if (!SHA256.HashData(source).SequenceEqual(SHA256.HashData(existing)))
                    throw new IOException("The receiving repository already has different bytes for this pack.");
                return;
            }

            string staging = "vericairn-" + Guid.NewGuid().ToString("N");
            try
            {
                using (FileStream output = new(destination.CreateFile(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite), FileAccess.Write))
                {
                    source.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                destination.Move(staging, destination, name, overwrite: false);
            }
            finally
            {
                destination.Remove(staging);
            }
        }
    }

    private sealed class PackKeep(OpenedDirectory directory, string name, bool created) : IDisposable
    {
        public void Dispose()
        {
            try { if (created) directory.Remove(name); }
            finally { directory.Dispose(); }
        }
    }

    public void Dispose()
    {
        refs.Dispose();
        objects.Dispose();
        root.Dispose();
    }
}
