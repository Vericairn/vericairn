// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Vericairn.Cli;

/// <summary>The launcher records its child before waiting for the daemon's own health response.</summary>
internal sealed record DaemonLaunchReceipt(int ProcessId, long CreationMarker, Guid InstanceId)
{
    internal static void Publish(string path, Process process, Guid instanceId)
    {
        var receipt = new DaemonLaunchReceipt(process.Id, ReadCreationMarker(process), instanceId);
        string temporary = path + "." + instanceId.ToString("N");
        try
        {
            File.WriteAllText(temporary, FormattableString.Invariant($"{receipt.ProcessId} {receipt.CreationMarker} {receipt.InstanceId:N}"));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static DaemonLaunchReceipt? Read(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return null; }

        string[] fields = text.Split(' ');
        if (fields is not [string processId, string creationMarker, string instanceId]
            || !int.TryParse(processId, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0
            || !long.TryParse(creationMarker, NumberStyles.None, CultureInfo.InvariantCulture, out long marker)
            || !Guid.TryParseExact(instanceId, "N", out Guid id) || id == Guid.Empty)
        {
            throw new InvalidDataException("The daemon launch receipt is invalid.");
        }

        return new DaemonLaunchReceipt(pid, marker, id);
    }

    internal bool Matches(Process process)
    {
        try
        {
            return process.Id == ProcessId && !process.HasExited && ReadCreationMarker(process) == CreationMarker;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException
            || (exception is InvalidOperationException or Win32Exception) && process.HasExited)
        {
            return false;
        }
    }

    private static long ReadCreationMarker(Process process)
    {
        if (!OperatingSystem.IsLinux())
        {
            // Windows and macOS expose the creation timestamp of the process itself.
            return process.StartTime.ToUniversalTime().Ticks;
        }

        // Field 22 is the kernel's fixed tick count since boot. Process.StartTime adds a boot time estimate
        // computed separately by each reader. The parenthesized command can itself contain spaces and parentheses.
        string stat = File.ReadAllText(FormattableString.Invariant($"/proc/{process.Id}/stat"));
        int commandEnd = stat.LastIndexOf(')');
        string[] fields = stat[(commandEnd + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (commandEnd < 0 || fields.Length < 20 || !long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out long marker))
        {
            throw new IOException("The kernel did not report the daemon process creation marker.");
        }

        return marker;
    }
}
