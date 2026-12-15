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
    internal bool SupportsTransaction(GitHardening hardening, Func<ProcessStartInfo, ProcessResult> run) =>
        ReadTransactionRules(hardening, run) is not null;

    internal byte[]? ReadTransactionRules(GitHardening hardening, Func<ProcessStartInfo, ProcessResult> run)
    {
        try
        {
            if (!SupportsReceiverLayout()) return null;
            byte[] contents = ReadConfig();
            string copy = Path.Combine(hardening.Control, "receiver-config");
            File.WriteAllBytes(copy, contents);
            ProcessResult config = run(GitPushAdapter.Local(hardening.Control, hardening,
                ["config", "--file", copy, "--no-includes", "--null", "--list"]));
            if (config is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) return null;
            string[] entries = config.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return entries.Contains("core.bare\ntrue") && entries.Contains("core.repositoryformatversion\n0")
                && entries.All(SupportedConfig)
                && entries.Select(entry => entry[..entry.IndexOf('\n', StringComparison.Ordinal)]).Distinct(StringComparer.Ordinal).Count() == entries.Length
                ? SHA256.HashData(contents) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal bool HasTransactionRules(byte[] rules) =>
        SupportsReceiverLayout() && SHA256.HashData(ReadConfig()).AsSpan().SequenceEqual(rules);

    private byte[] ReadConfig()
    {
        Entry entry = root.Classify("config");
        if (entry.Length > 1024 * 1024) throw new IOException("The local receiver configuration exceeds the observation limit.");
        using FileStream input = new(root.OpenFile("config", entry, out _), FileAccess.Read);
        byte[] contents = new byte[entry.Length];
        input.ReadExactly(contents);
        if (input.ReadByte() != -1) throw new IOException("The local receiver configuration changed during observation.");
        return contents;
    }

    private bool SupportsReceiverLayout()
    {
        if (root.HasEntry("commondir") || root.HasEntry("logs") || root.HasEntry("shallow") || HasAlternates()) return false;
        if (!root.HasEntry("hooks")) return true;
        using OpenedDirectory hooks = root.OpenDirectory("hooks");
        return hooks.Names().All(name => name.EndsWith(".sample", StringComparison.Ordinal));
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

    internal bool NamedRefsAreCurrent(RefLocation target, RefLocation topic) =>
        target.ParentsAreCurrent(refs) && topic.ParentsAreCurrent(refs);

    internal PackQuarantine StagePack(string stagedPack, string pack) => PackQuarantine.Stage(objects, stagedPack, pack);

    public void Dispose()
    {
        refs.Dispose();
        objects.Dispose();
        root.Dispose();
    }
}
