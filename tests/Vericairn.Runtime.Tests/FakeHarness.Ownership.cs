// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

internal static partial class FakeHarness
{
    private const string OwnerFile = ".stand-in-owner";
    private const string LeaseArgument = "vericairn-stand-in-lease";
    private const string HostArgument = "vericairn-stand-in-host=";
    internal const int OwnerGoneExitCode = 71;

    private static readonly Lazy<string?> HostOwner = new(() => RunProcesses.StartedUtcTicks(Environment.ProcessId) is long started
        ? HostOwnerIdentity(Environment.ProcessId, started) : null);
    internal static string? CurrentHostOwner => HostOwner.Value;

    internal static string HostOwnerIdentity(int pid, long startedUtcTicks) =>
        FormattableString.Invariant($"{HostArgument}{pid}/{startedUtcTicks}");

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
            && long.TryParse(started, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
        {
            return () => CheckHost(pid, ticks, onOwnerGone);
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

    private static void CheckHost(int pid, long ticks, Action<int, long>? onOwnerGone)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == ticks) return;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The original test host is gone or can no longer be identified.
        }

        if (onOwnerGone is null) ExitForLostOwner();
        else onOwnerGone(pid, ticks);
    }

    private static void ExitForLostOwner() => Environment.Exit(OwnerGoneExitCode);
}
