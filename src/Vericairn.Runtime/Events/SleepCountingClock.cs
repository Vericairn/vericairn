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
    private static readonly Lazy<Guid?> BootId = new(ReadBootId);
    private static readonly Lazy<MachTimebase> MacTimebase = new(() => mach_timebase_info(out MachTimebase clock) == 0 ? clock : default);

    internal static SleepCountingClockSample? Sample(TimeProvider clock)
    {
        if (clock is ISleepCountingClock injected)
            return injected.GetSleepCountingSample();
        if (!ReferenceEquals(clock, TimeProvider.System))
            return null;

        try
        {
            TimeSpan? uptime = ReadUptime();
            return uptime is { } value ? new(value, BootId.Value) : null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static TimeSpan? ReadUptime()
    {
        if (OperatingSystem.IsMacOS())
        {
            MachTimebase clock = MacTimebase.Value;
            if (clock.Denominator == 0) return null;
            UInt128 nanos = (UInt128)mach_continuous_time() * clock.Numerator / clock.Denominator;
            return TimeSpan.FromTicks(checked((long)(nanos / 100)));
        }

        if (OperatingSystem.IsLinux() && clock_gettime(ClockBootTime, out LinuxTimespec time) == 0)
            return TimeSpan.FromTicks(checked((long)time.Seconds * TimeSpan.TicksPerSecond + (long)time.Nanoseconds / 100));

        if (OperatingSystem.IsWindows())
        {
            QueryInterruptTime(out ulong ticks);
            return TimeSpan.FromTicks(checked((long)ticks));
        }

        return null;
    }

    // Uptime alone does not identify a boot: it might already exceed the stored value when the daemon next starts.
    private static Guid? ReadBootId()
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return Guid.TryParse(File.ReadAllText("/proc/sys/kernel/random/boot_id"), out Guid id) ? id : null;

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

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQuerySystemInformation(int informationClass, out WindowsBootEnvironment information,
        uint size, IntPtr returnedSize);
}
