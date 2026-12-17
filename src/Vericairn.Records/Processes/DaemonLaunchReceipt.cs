// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

using Vericairn.Records.Estate;

namespace Vericairn.Records.Processes;

/// <summary>The launcher records its child before waiting for the daemon's own health response.</summary>
internal sealed record DaemonLaunchReceipt(int ProcessId, long CreationMarker, Guid InstanceId, string? SocketPath = null)
{
    internal const string RequestVariable = "VERICAIRN_DAEMON_LAUNCH_REQUEST";
    private const string Version = "1";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string DirectoryIn(string runtimeDirectory) => Path.Combine(runtimeDirectory, "daemon-launches");

    internal static string DirectoryFor(string root) =>
        DirectoryIn(Path.GetDirectoryName(EstateLocations.EndpointFilePath(root))!);

    internal static string PathFor(string root, Guid instanceId) =>
        PathIn(Path.GetDirectoryName(EstateLocations.EndpointFilePath(root))!, instanceId);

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
        string directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string socket = SocketPath is null ? "-" : Convert.ToBase64String(Utf8.GetBytes(SocketPath));
            File.WriteAllText(temporary, FormattableString.Invariant($"{Version} {ProcessId} {CreationMarker} {InstanceId:N} {socket}"));
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static DaemonLaunchReceipt? Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // A receipt includes at most a socket path that fits sockaddr_un. Bound the read even for malformed evidence.
            Span<byte> bytes = stackalloc byte[512];
            int length = file.ReadAtLeast(bytes, bytes.Length, false);
            if (length == bytes.Length) return null;

            string[] fields = Utf8.GetString(bytes[..length]).Split(' ');
            if (fields is not [Version, string processId, string creationMarker, string instanceId, string socket]
                || !int.TryParse(processId, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0
                || !long.TryParse(creationMarker, NumberStyles.None, CultureInfo.InvariantCulture, out long marker) || marker <= 0
                || !Guid.TryParseExact(instanceId, "N", out Guid id) || id == Guid.Empty)
            {
                return null;
            }

            string? socketPath = socket == "-" ? null : Utf8.GetString(Convert.FromBase64String(socket));
            return socketPath is null || IsLaunchSocket(socketPath, id) ? new(pid, marker, id, socketPath) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Remove only this launch's artifacts, after the caller has observed its exit or closed its listener.</summary>
    internal static void RemoveArtifacts(string runtimeDirectory, Guid instanceId, string? socketPath)
    {
        // Leave the receipt available for another attempt if unlinking the socket fails.
        if (!OperatingSystem.IsWindows() && socketPath is not null && IsLaunchSocket(socketPath, instanceId))
            DeleteIfPresent(socketPath);
        DeleteIfPresent(PathIn(runtimeDirectory, instanceId));
    }

    private static void DeleteIfPresent(string path)
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }

    internal static void ReclaimStale(string runtimeDirectory, Action<string>? log = null)
    {
        string directory = DirectoryIn(runtimeDirectory);
        if (!Directory.Exists(directory)) return;

        try
        {
            foreach (string path in Directory.EnumerateFiles(directory))
            {
                string name = Path.GetFileName(path);
                if (!Guid.TryParseExact(name, "N", out Guid id) || name != id.ToString("N")
                    || Read(path) is not { } receipt || receipt.InstanceId != id
                    || !DaemonLaunchProcess.IsProvenDead(receipt))
                {
                    continue;
                }

                try { RemoveArtifacts(runtimeDirectory, id, receipt.SocketPath); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    log?.Invoke($"Could not remove the daemon launch artifacts: {exception.Message}");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Could not read the daemon launch directory: {exception.Message}");
        }
    }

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
