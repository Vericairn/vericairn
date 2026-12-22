// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.InteropServices;
using System.Text;

namespace Vericairn.Runtime.Events;

/// <summary>Optional suspend-aware elapsed time supplied by the event time provider.</summary>
internal interface ISleepCountingClock
{
    SleepCountingClockSample? GetSleepCountingSample();
}

internal readonly record struct SleepCountingClockSample(TimeSpan Uptime, Guid? BootId);

internal static class SleepCountingClock
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int ClockBootTime = 7;
    private const int SystemBootEnvironmentInformation = 90;
    private const string FallbackPath = "wall time and monotonic time";
    private static readonly ElapsedClock Fallback = new(FallbackPath, () => null);
    private static readonly Lazy<ElapsedClock> SystemClock = new(SelectSystemClock);
    private static readonly Lazy<Guid?> BootId = new(ReadBootId);
    private static readonly Lazy<MachTimebase> MacTimebase = new(() => mach_timebase_info(out MachTimebase clock) == 0 ? clock : default);

    internal static Guid? CurrentBootId => BootId.Value;

    internal const string LinuxBootIdEntry = "sys/kernel/random/boot_id";

    internal static Guid? ReadLinuxBootId(string procfs)
    {
        try
        {
            return Guid.TryParse(File.ReadAllText(Path.Combine(procfs, LinuxBootIdEntry)), out Guid id) && id != Guid.Empty ? id : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static SleepCountingClockSample? Sample(TimeProvider clock)
    {
        if (clock is ISleepCountingClock injected)
            return injected.GetSleepCountingSample();
        if (!ReferenceEquals(clock, TimeProvider.System))
            return null;

        TimeSpan? uptime = SystemClock.Value.Read();
        return uptime is { } value ? new(value, CurrentBootId) : null;
    }

    internal static string PathName(TimeProvider clock)
    {
        if (clock is ISleepCountingClock injected && injected.GetSleepCountingSample() is not null)
            return "provided sleep-counting clock";
        return ReferenceEquals(clock, TimeProvider.System) ? SystemClock.Value.Name : FallbackPath;
    }

    private static ElapsedClock SelectSystemClock()
    {
        if (OperatingSystem.IsMacOS())
            return Available(new("mach_continuous_time", ReadMacUptime)) ?? Fallback;
        if (OperatingSystem.IsLinux())
            return Available(new("CLOCK_BOOTTIME", ReadLinuxUptime)) ?? Fallback;
        if (OperatingSystem.IsWindows())
            return SelectWindowsClock(ReadWindowsInterruptTime, ReadWindowsTickCount);
        return Fallback;
    }

    internal static ElapsedClock SelectWindowsClock(Func<TimeSpan?> interruptTime, Func<TimeSpan?> tickCount) =>
        Available(new("QueryInterruptTime", interruptTime)) ??
        Available(new("GetTickCount64 (QueryInterruptTime unavailable)", tickCount)) ??
        Fallback;

    private static ElapsedClock? Available(ElapsedClock clock)
    {
        try { return clock.Read() is not null ? clock : null; }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static TimeSpan? ReadMacUptime()
    {
        MachTimebase clock = MacTimebase.Value;
        if (clock.Denominator == 0) return null;
        UInt128 nanos = (UInt128)mach_continuous_time() * clock.Numerator / clock.Denominator;
        return TimeSpan.FromTicks(checked((long)(nanos / 100)));
    }

    private static TimeSpan? ReadLinuxUptime() =>
        clock_gettime(ClockBootTime, out LinuxTimespec time) == 0
            ? TimeSpan.FromTicks(checked((long)time.Seconds * TimeSpan.TicksPerSecond + (long)time.Nanoseconds / 100))
            : null;

    private static TimeSpan? ReadWindowsInterruptTime()
    {
        QueryInterruptTime(out ulong ticks);
        return TimeSpan.FromTicks(checked((long)ticks));
    }

    private static TimeSpan? ReadWindowsTickCount() =>
        TimeSpan.FromTicks(checked((long)GetTickCount64() * TimeSpan.TicksPerMillisecond));

    internal sealed record ElapsedClock(string Name, Func<TimeSpan?> Read);

    // Uptime alone does not identify a boot: it might already exceed the stored value when the daemon next starts.
    private static Guid? ReadBootId()
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return ReadLinuxBootId("/proc");

            if (OperatingSystem.IsMacOS())
            {
                var bytes = new byte[37]; // The UUID and its trailing NUL.
                nuint size = (nuint)bytes.Length;
                if (sysctlbyname("kern.bootsessionuuid", bytes, ref size, IntPtr.Zero, 0) != 0 || size != (nuint)bytes.Length)
                    return null;
                return Guid.TryParse(Encoding.ASCII.GetString(bytes, 0, bytes.Length - 1), out Guid id) ? id : null;
            }

            if (OperatingSystem.IsWindows() &&
                NtQuerySystemInformation(SystemBootEnvironmentInformation, out WindowsBootEnvironment info,
                    (uint)Marshal.SizeOf<WindowsBootEnvironment>(), IntPtr.Zero) >= 0 && info.BootId != Guid.Empty)
                return info.BootId;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            // The elapsed clock still works for the lifetime of this daemon when the boot ID is unavailable.
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MachTimebase
    {
        internal uint Numerator;
        internal uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxTimespec
    {
        internal nint Seconds;
        internal nint Nanoseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsBootEnvironment
    {
        internal Guid BootId;
        internal uint FirmwareType;
        internal ulong BootFlags;
    }

    [DllImport(LibSystem)]
    private static extern ulong mach_continuous_time();

    [DllImport(LibSystem)]
    private static extern int mach_timebase_info(out MachTimebase timebase);

    [DllImport(LibSystem)]
    private static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] byte[] value,
        ref nuint size, IntPtr newValue, nuint newSize);

    [DllImport("libc")]
    private static extern int clock_gettime(int clock, out LinuxTimespec time);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void QueryInterruptTime(out ulong ticks);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ulong GetTickCount64();

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQuerySystemInformation(int informationClass, out WindowsBootEnvironment information,
        uint size, IntPtr returnedSize);
}
