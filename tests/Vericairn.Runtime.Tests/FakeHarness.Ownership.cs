// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Vericairn.Runtime.Tests;

internal static partial class FakeHarness
{
    private const string OwnerFile = ".stand-in-owner";
    private const string LeaseArgument = "vericairn-stand-in-lease";
    private const string HostArgument = "vericairn-stand-in-host=";
    internal const int OwnerGoneExitCode = 71;

    private static readonly Lazy<string?> HostOwner = new(() => ProcessStart(Environment.ProcessId) is long started
        ? HostOwnerIdentity(Environment.ProcessId, started) : null);
    internal static string? CurrentHostOwner => HostOwner.Value;

    internal static string HostOwnerIdentity(int pid, long started) =>
        FormattableString.Invariant($"{HostArgument}{pid}/{started}");

    /// <summary>
    /// A process's start as every process on this machine reads it, or null when it cannot be read. On Linux, .NET derives
    /// Process.StartTime from a boot time each reading process computes from its own clocks, so two processes disagree in the
    /// last digits; the kernel's start in clock ticks since boot, from /proc, is the same for every reader. macOS and Windows
    /// report the start the kernel recorded.
    /// </summary>
    internal static long? ProcessStart(int pid)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // The command name in parentheses can hold spaces and parentheses; the fields after the last ')' cannot.
                string stat = File.ReadAllText(FormattableString.Invariant($"/proc/{pid}/stat"));
                string[] fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                // proc(5): the state is field 3 and starttime field 22.
                return long.Parse(fields[22 - 3], NumberStyles.None, CultureInfo.InvariantCulture);
            }

            using Process process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException
            or IndexOutOfRangeException or ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    // A stand-in's descendants belong to the same fixture or test host, even if their immediate parent exits first.
    private static string? inheritedOwner;
    private static TimeSpan StandInHangTimeout => inheritedOwner is null ? TestTiming.HangTimeout : TestTiming.ParallelHangTimeout;
    private static TimeSpan IgnoredStandInTimeout => inheritedOwner is null ? TestTiming.HangTimeout : TimeSpan.FromMinutes(20);

    // The fixture holds this lock until teardown. The OS also releases it if the test host exits before teardown.
    internal static FileStream OwnStandIns(string directory) =>
        File.Open(Path.Combine(directory, OwnerFile), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

    private static void AddOwner(List<string> command, string report)
    {
        if (inheritedOwner is string inherited)
        {
            command.Add(inherited);
        }
        else if (Path.IsPathFullyQualified(report) && File.Exists(OwnerPath(report)))
        {
            // The report is already a local binding in inventory probes. Reuse its directory for the lease.
            command.Add(LeaseArgument);
        }
        else if (CurrentHostOwner is string host)
        {
            command.Add(host);
        }
    }

    private static Timer? WatchOwner(ref string[] arguments)
    {
        int marker = Array.IndexOf(arguments, Marker);
        if (marker < 0) marker = Array.IndexOf(arguments, NativeMarker);
        int index = marker + 3;
        if (marker < 0 || arguments.Length <= index) return null;

        string owner = arguments[index];
        Action? check;
        if (owner == LeaseArgument)
        {
            string lease = OwnerPath(arguments[marker + 2]);
            check = () => CheckLease(lease);
        }
        else
        {
            check = HostCheck(owner);
        }

        if (check is null) return null;
        inheritedOwner = owner;
        arguments = [.. arguments.Take(index), .. arguments.Skip(index + 1)];
        return Watch(check);
    }

    internal static Timer? WatchHostOwner(string? owner, Action<int, long>? onOwnerGone = null) =>
        HostCheck(owner, onOwnerGone) is Action check ? Watch(check) : null;

    private static Action? HostCheck(string? owner, Action<int, long>? onOwnerGone = null)
    {
        if (owner is not null && owner.StartsWith(HostArgument, StringComparison.Ordinal)
            && owner[HostArgument.Length..].Split('/') is [string processId, string started]
            && int.TryParse(processId, NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
            && long.TryParse(started, NumberStyles.None, CultureInfo.InvariantCulture, out long start))
        {
            return () => CheckHost(pid, start, onOwnerGone);
        }

        return null;
    }

    private static Timer Watch(Action check)
    {
        check();
        TimeSpan interval = TimeSpan.FromMilliseconds(250);
        return new Timer(_ => check(), null, interval, interval);
    }

    private static string OwnerPath(string report) => Path.Combine(Path.GetDirectoryName(report)!, OwnerFile);

    private static void CheckLease(string owner)
    {
        try
        {
            using FileStream released = File.Open(owner, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (exception is not (FileNotFoundException or DirectoryNotFoundException))
        {
            // Opening a locked file is refused while the host holds the lease.
            return;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // A disposing fixture can remove the lease and its directory in the same step.
        }

        ExitForLostOwner();
    }

    private static void CheckHost(int pid, long started, Action<int, long>? onOwnerGone)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (!process.HasExited && ProcessStart(pid) == started) return;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The original test host is gone or can no longer be identified.
        }

        if (onOwnerGone is null) ExitForLostOwner();
        else onOwnerGone(pid, started);
    }

    private static void ExitForLostOwner() => Environment.Exit(OwnerGoneExitCode);
}
