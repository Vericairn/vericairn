// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

using Vericairn.Records.Estate;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Records.Processes;

/// <summary>The launcher records its child before waiting for the daemon's own health response.</summary>
internal sealed record DaemonLaunchReceipt(int ProcessId, long CreationMarker, Guid InstanceId, string? SocketPath = null)
{
    internal const string RequestVariable = "VERICAIRN_DAEMON_LAUNCH_REQUEST";
    private const string Version = "1";
    private const string LaunchDirectory = "daemon-launches";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string DirectoryIn(string runtimeDirectory) => Path.Combine(runtimeDirectory, LaunchDirectory);

    private static string RuntimeDirectoryFor(string root) => Path.GetDirectoryName(EstateLocations.EndpointFilePath(root))!;

    internal static string DirectoryFor(string root) =>
        DirectoryIn(RuntimeDirectoryFor(root));

    internal static string PathFor(string root, Guid instanceId) =>
        PathIn(RuntimeDirectoryFor(root), instanceId);

    internal static string PathIn(string runtimeDirectory, Guid instanceId) =>
        Path.Combine(DirectoryIn(runtimeDirectory), instanceId.ToString("N"));

    internal static string? LaunchAddress(string kind, string address, Guid instanceId)
    {
        if (instanceId == Guid.Empty) return null;
        return kind switch
        {
            "pipe" => "vericairn-launch-" + instanceId.ToString("N"),
            // Encode all 128 bits in 22 ASCII bytes to fit in the local socket directory.
            "unix" when Path.GetDirectoryName(address) is { Length: > 0 } directory =>
                Path.Combine(directory, SocketName(instanceId)),
            _ => null,
        };
    }

    private static string SocketName(Guid instanceId) => System.Buffers.Text.Base64Url.EncodeToString(instanceId.ToByteArray());

    private static bool IsLaunchSocket(string path, Guid instanceId) => Path.IsPathFullyQualified(path)
        && !path.Contains('\0') && Path.GetFileName(path) == SocketName(instanceId);

    internal static void Publish(string path, Process process, Guid instanceId) =>
        new DaemonLaunchReceipt(process.Id, ReadCreationMarker(process), instanceId).Publish(path);

    internal void Publish(string path)
    {
        string runtimeDirectory = Path.GetDirectoryName(Path.GetDirectoryName(path))!;
        using OpenedDirectory directory = OpenReceiptDirectory(runtimeDirectory, create: true);
        Publish(directory, Path.GetFileName(path), Serialize());
    }

    private string Serialize()
    {
        string socket = SocketPath is null ? "-" : Convert.ToBase64String(Utf8.GetBytes(SocketPath));
        return FormattableString.Invariant($"{Version} {ProcessId} {CreationMarker} {InstanceId:N} {socket}");
    }

    private static void Publish(OpenedDirectory directory, string name, string contents)
    {
        string temporary = name + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var handle = directory.CreateFile(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        try
        {
            using (var file = new FileStream(handle, FileAccess.Write)) file.Write(Utf8.GetBytes(contents));
            directory.Move(temporary, directory, name, overwrite: false);
        }
        finally { directory.Remove(temporary); }
    }

    private static OpenedDirectory OpenReceiptDirectory(string runtimeDirectory, bool create = false)
    {
        OpenedDirectory directory = OpenUnredirectedRoot(DirectoryIn(runtimeDirectory),
            windowsRelativeEntries: OperatingSystem.IsWindows(), createPrivate: create);
        try
        {
            directory.RequirePrivateUnixDirectory();
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    internal static DaemonLaunchReceipt? ReadFor(string root, Guid id) => ReadIn(RuntimeDirectoryFor(root), id);

    internal static DaemonLaunchReceipt? ReadIn(string runtimeDirectory, Guid id)
    {
        try
        {
            using OpenedDirectory directory = OpenReceiptDirectory(runtimeDirectory);
            return Read(directory, id);
        }
        catch (Exception exception) when (EvidenceUnavailable(exception))
        {
            return null;
        }
    }

    private static bool EvidenceUnavailable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or FormatException or DecoderFallbackException;

    private static string ReadText(OpenedDirectory directory, string name)
    {
        using var file = new FileStream(directory.OpenFile(name, directory.Classify(name), out _), FileAccess.Read);
        // A receipt includes at most a socket path that fits sockaddr_un. Bound the read even for malformed evidence.
        Span<byte> bytes = stackalloc byte[512];
        int length = file.ReadAtLeast(bytes, bytes.Length, false);
        if (length == bytes.Length) throw new IOException("the daemon launch evidence exceeds its byte limit.");
        return Utf8.GetString(bytes[..length]);
    }

    private static DaemonLaunchReceipt? Read(OpenedDirectory directory, Guid expected)
    {
        string[] fields = ReadText(directory, expected.ToString("N")).Split(' ');
        if (fields is not [Version, string processId, string creationMarker, string instanceId, string socket]
            || !int.TryParse(processId, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0
            || !long.TryParse(creationMarker, NumberStyles.None, CultureInfo.InvariantCulture, out long marker) || marker <= 0
            || expected == Guid.Empty || instanceId != expected.ToString("N"))
        {
            return null;
        }

        string? socketPath = socket == "-" ? null : Utf8.GetString(Convert.FromBase64String(socket));
        return socketPath is null || (!OperatingSystem.IsWindows() && IsLaunchSocket(socketPath, expected))
            ? new(pid, marker, expected, socketPath) : null;
    }

    private string ProofName => InstanceId.ToString("N") + ".socket";

    /// <summary>Records ownership only after the daemon successfully binds its own Unix listening socket.</summary>
    internal void RecordBoundSocket(string runtimeDirectory, OpenedDirectory socketDirectory)
    {
        socketDirectory.RequirePrivateUnixDirectory();
        SocketIdentity identity = socketDirectory.ReadSocketIdentity(SocketName(InstanceId))
            ?? throw new IOException("the bound daemon launch socket is absent.");
        using OpenedDirectory receipts = OpenReceiptDirectory(runtimeDirectory);
        if (Read(receipts, InstanceId) != this)
            throw new IOException("the daemon launch receipt changed before its socket was recorded.");

        string proof = FormattableString.Invariant($"{Serialize()} {identity.Device} {identity.Inode} {identity.ChangedSeconds} {identity.ChangedNanoseconds}");
        Publish(receipts, ProofName, proof);
    }

    private SocketIdentity? ReadSocketProof(OpenedDirectory directory)
    {
        string proof;
        try { proof = ReadText(directory, ProofName); }
        catch (FileNotFoundException) { return null; }

        string prefix = Serialize() + " ";
        if (proof.StartsWith(prefix, StringComparison.Ordinal)
            && proof[prefix.Length..].Split(' ') is [var device, var inode, var seconds, var nanoseconds]
            && ulong.TryParse(device, NumberStyles.None, CultureInfo.InvariantCulture, out ulong dev)
            && ulong.TryParse(inode, NumberStyles.None, CultureInfo.InvariantCulture, out ulong ino)
            && long.TryParse(seconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long sec)
            && long.TryParse(nanoseconds, NumberStyles.None, CultureInfo.InvariantCulture, out long nsec)
            && nsec < 1_000_000_000)
        {
            return new SocketIdentity(dev, ino, sec, nsec);
        }

        throw new IOException("the bound socket evidence does not match the daemon launch receipt.");
    }

    /// <summary>Removes verified artifacts after the caller has observed exit or closed the listener.</summary>
    internal void RemoveArtifacts(string runtimeDirectory, string? trustedSocketDirectory, Action<string>? log = null)
    {
        try
        {
            using OpenedDirectory receipts = OpenReceiptDirectory(runtimeDirectory);
            if (Read(receipts, InstanceId) != this)
                throw new IOException("the daemon launch receipt has changed.");
            RemoveArtifacts(receipts, trustedSocketDirectory);
        }
        catch (Exception exception) when (EvidenceUnavailable(exception))
        {
            LogPreserved(log, InstanceId, exception.Message);
        }
    }

    private void RemoveArtifacts(OpenedDirectory receipts, string? trustedSocketDirectory)
    {
        if (SocketPath is not null)
        {
            if (trustedSocketDirectory is null || !string.Equals(Path.GetDirectoryName(SocketPath),
                    Path.TrimEndingDirectorySeparator(trustedSocketDirectory), StringComparison.Ordinal))
                throw new IOException("the socket is outside the expected private runtime directory.");

            using OpenedDirectory sockets = OpenUnredirectedRoot(trustedSocketDirectory);
            sockets.RequirePrivateUnixDirectory();
            SocketIdentity? proof = ReadSocketProof(receipts);
            sockets.RemoveSocket(SocketName(InstanceId), proof);
            if (proof is not null) receipts.Remove(ProofName);
        }

        receipts.Remove(InstanceId.ToString("N"));
    }

    internal static void ReclaimStale(string runtimeDirectory, string? trustedSocketDirectory, Action<string>? log = null)
    {
        try
        {
            using OpenedDirectory directory = OpenReceiptDirectory(runtimeDirectory);
            foreach (string name in directory.Names())
            {
                if (!Guid.TryParseExact(name, "N", out Guid id) || name != id.ToString("N")) continue;
                try
                {
                    if (Read(directory, id) is not { } receipt)
                        throw new IOException("the daemon launch receipt could not be verified.");
                    if (DaemonLaunchProcess.IsProvenDead(receipt))
                        receipt.RemoveArtifacts(directory, trustedSocketDirectory);
                }
                catch (Exception exception) when (EvidenceUnavailable(exception))
                {
                    LogPreserved(log, id, exception.Message);
                }
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // Most runtimes have no detached launch state yet.
        }
        catch (Exception exception) when (EvidenceUnavailable(exception))
        {
            log?.Invoke($"Left the daemon launch directory in place: {exception.Message}");
        }
    }

    private static void LogPreserved(Action<string>? log, Guid id, string reason) =>
        log?.Invoke($"Left daemon launch {id:N} artifacts in place: {reason}");

    internal bool Matches(Process process)
    {
        try
        {
            return process.Id == ProcessId && !process.HasExited && ReadCreationMarker(process) == CreationMarker;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    internal static long ReadCreationMarker(Process process)
    {
        if (!OperatingSystem.IsLinux())
        {
            // Windows and macOS expose the creation timestamp of the process itself.
            return process.StartTime.ToUniversalTime().Ticks;
        }

        return ReadLinuxIdentity(process).CreationMarker;
    }

    internal static (long CreationMarker, bool Exited) ReadLinuxIdentity(Process process)
    {
        // Field 22 is the kernel's fixed tick count since boot. Process.StartTime adds a boot time estimate
        // computed separately by each reader. The parenthesized command can itself contain spaces and parentheses.
        string stat = File.ReadAllText(FormattableString.Invariant($"/proc/{process.Id}/stat"));
        int commandEnd = stat.LastIndexOf(')');
        string[] fields = stat[(commandEnd + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (commandEnd < 0 || fields.Length < 20 || !long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out long marker))
        {
            throw new IOException("The kernel did not report the daemon process creation marker.");
        }

        // A process can have exited before its parent removes the entry from /proc.
        return (marker, fields[0] is "Z" or "X" or "x");
    }
}
