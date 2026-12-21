// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Events;

namespace Vericairn.Runtime.Workers;

/// <summary>A harness launched inside a boundary before it can execute: a POSIX process group or a Windows Job Object.</summary>
internal sealed class ContainedProcess
{
    private readonly object lifecycle = new();
    private readonly TaskCompletionSource resourcesClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SafeFileHandle? job;
    private readonly SafeProcessHandle? windowsProcess;
    private volatile bool closed;
    private int detached;

    internal Func<int[], (int Count, int Error)>? ProcessInventory { get; set; }
    internal Func<IEnumerable<string>>? ProcfsDirectories { get; set; }
    internal Func<int, int>? LinuxNamedDescriptorOpen { get; set; }
    internal Func<int, int, int>? UnixSignal { get; set; }
    internal Func<uint>? WindowsJobInventory { get; set; }
    private bool exited;
    private int exitCode;

    private ContainedProcess(int id, StreamReader output, StreamReader error, SafeFileHandle? job = null, SafeProcessHandle? windowsProcess = null)
    {
        Id = id;
        StandardOutput = output;
        StandardError = error;
        this.job = job;
        this.windowsProcess = windowsProcess;
    }

    internal bool IsClosed => resourcesClosed.Task.IsCompletedSuccessfully;
    internal Task WhenClosed => resourcesClosed.Task;

    public int Id { get; }

    public StreamReader StandardOutput { get; }

    public StreamReader StandardError { get; }

    public int ExitCode => exited ? exitCode : throw new InvalidOperationException("Exit has not been observed.");

    /// <summary>
    /// Starts <paramref name="info"/> inside its boundary. From 0.9.4 (FIX-161) the program is started by the absolute path
    /// <see cref="ProgramPath"/> resolves for its <see cref="ProcessStartInfo.FileName"/>; one that cannot be resolved throws
    /// <see cref="ProgramNotFoundException"/>, a <see cref="Win32Exception"/>, before anything is created. Its environment's PATH, when
    /// it is this process's own, loses its empty and relative entries (<see cref="ProgramPath.NarrowSearchPath(ProcessStartInfo)"/>).
    /// From 0.9.4 (FIX-165), on Windows a batch program starts through the system directory's cmd.exe (<see cref="WindowsCommandLine"/>),
    /// which the job contains with everything the script starts; one whose path or arguments cmd.exe cannot be given as data throws
    /// <see cref="BatchArgumentRefusedException"/>, a <see cref="Win32Exception"/>, before anything is created. On Windows every start's
    /// environment also holds <see cref="ProgramPath.NoCurrentDirectorySearch"/>, so cmd.exe finds what a script names bare in PATH
    /// only, not in the working directory (the workspace, for runs and setup commands).
    /// </summary>
    public static ContainedProcess Start(ProcessStartInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        string program = ProgramPath.Resolve(info.FileName);
        if (OperatingSystem.IsWindows())
        {
            (string application, string command) = WindowsCommandLine(program, info.ArgumentList, ProgramPath.CommandInterpreter);
            ProgramPath.NarrowSearchPath(info);
            return StartWindows(info, application, command);
        }

        ProgramPath.NarrowSearchPath(info);
        return StartUnix(info, program);
    }

    // The caller verifies the absolute executable path and owns the input handle until launch completes.
    // Unix snapshots carry argument and environment bytes directly to the native vectors.
    internal static ContainedProcess StartVerifiedUnix(ProcessStartInfo info, SafeFileHandle input,
        byte[] environment, byte[][] arguments, SafeFileHandle? lease = null)
    {
        if (OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(info.FileName))
            throw new ArgumentException("A verified Unix program needs an absolute path.", nameof(info));
        try { return StartUnix(info, info.FileName, input, environment: environment, arguments: arguments, lease: lease); }
        catch (Win32Exception error) when (error.NativeErrorCode == 8) // ENOEXEC: Git retries a script without a shebang using sh.
        {
            return StartUnix(info, "/bin/sh", input, info.FileName, environment, arguments, lease);
        }
    }

    internal static ContainedProcess StartVerifiedWindows(ProcessStartInfo info, SafeFileHandle inputPipe,
        string environmentBlock)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(info.FileName))
            throw new ArgumentException("A verified Windows program needs an absolute path.", nameof(info));
        // The inheritable duplicate used for stdin must refer to the same pipe object.
        const uint fileTypePipe = 3;
        if (GetFileType(inputPipe) != fileTypePipe)
            throw new IOException("A verified Windows program needs a pipe for standard input.");
        string command = string.Join(' ', new[] { Quote(info.FileName) }.Concat(info.ArgumentList.Select(Quote)));
        return StartWindows(info, info.FileName, command, inputPipe, environmentBlock);
    }

    /// <summary>
    /// The application name and command line a Windows start of <paramref name="program"/>, a resolved absolute path, passes to
    /// CreateProcessW. A program is its own application name, so nothing is searched for, and the command line is its path and its
    /// arguments, each quoted the C runtime's way. From 0.9.4 (FIX-165) a batch program, which Windows runs only through cmd.exe, has
    /// the interpreter <paramref name="interpreter"/> gives as its application name, and the command line names that interpreter,
    /// quoted, before the command <see cref="ProgramPath.BatchArguments"/> writes; that command is written, or refused, before the
    /// interpreter is looked for.
    /// </summary>
    internal static (string Application, string CommandLine) WindowsCommandLine(string program, IReadOnlyList<string> arguments, Func<string> interpreter)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(interpreter);
        if (!ProgramPath.IsBatch(program, windows: true))
        {
            return (program, string.Join(' ', new[] { program }.Concat(arguments).Select(Quote)));
        }

        string batch = ProgramPath.BatchArguments(program, arguments);
        string cmd = interpreter();
        return (cmd, Quote(cmd) + " " + batch);
    }

    public bool WaitForExit(TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            if (RootExited())
            {
                return true;
            }

            Thread.Sleep(10);
        }
        while (watch.Elapsed < timeout);
        return RootExited();
    }

    public bool BoundaryExited()
    {
        if (OperatingSystem.IsWindows() || WindowsJobInventory is not null)
        {
            uint active;
            if (WindowsJobInventory is not null)
            {
                active = WindowsJobInventory();
            }
            else if (QueryInformationJobObject(job!, 1, out JobAccounting queried, Marshal.SizeOf<JobAccounting>(), out _))
            {
                active = queried.ActiveProcesses;
            }
            else
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            return active == 0;
        }

        return UnixMembersExited();
    }

    // A reparented descendant can remain present until reaped. Require two stable inventories with observed exits so a child
    // created while its parent exits cannot disappear between enumeration and exit inspection. Unreadable is never exited.
    internal bool UnixMembersExited(string? procfs = null) =>
        ExitedMembers(out HashSet<int> first, procfs) && ExitedMembers(out HashSet<int> second, procfs) && first.SetEquals(second);

    private bool ExitedMembers(out HashSet<int> members, string? procfs)
    {
        members = [];
        if (procfs is null && OperatingSystem.IsMacOS())
        {
            int[] ids = new int[256];
            int count;
            while (true)
            {
                int error;
                if (ProcessInventory is not null)
                {
                    (count, error) = ProcessInventory(ids);
                }
                else
                {
                    Marshal.SetLastPInvokeError(0);
                    count = proc_listpids(2, (uint)Id, ids, ids.Length * sizeof(int));
                    error = Marshal.GetLastPInvokeError();
                }

                // libproc returns zero on syscall failure, not minus one. Never turn a denied inventory into an empty group.
                if (count < 0 || (count == 0 && error != 0))
                {
                    return false;
                }

                if (count < (ids.Length - 1) * sizeof(int))
                {
                    break;
                }

                ids = new int[checked(ids.Length * 2)];
            }

            byte[] info = new byte[256];
            foreach (int member in ids.Take(count / sizeof(int)).Where(p => p != 0))
            {
                members.Add(member);
                if (member == Id && exited)
                {
                    continue;
                }
                int read = proc_pidinfo(member, 3, 0, info, info.Length); // PROC_PIDTBSDINFO; pbi_status follows pbi_flags.
                if (read < 8)
                {
                    if (kill(member, 0) != 0 && Marshal.GetLastPInvokeError() == 3)
                    {
                        continue;
                    }

                    return false;
                }

                if (BitConverter.ToUInt32(info, 4) != 5) // SZOMB
                {
                    return false;
                }
            }

            return true;
        }

        // The procfs inventory and the pidfds used to check member exit must name the same PIDs.
        procfs ??= "/proc";
        bool pidNamespaceUnavailable = RunProcesses.ReadLinuxPidNamespace(procfs) is null;
        if (!(pidNamespaceUnavailable
            ? HasSingleLinuxPidView(procfs)
            : ProcfsInventoryVisible(File.ReadAllText(Path.Combine(procfs, "mounts")))))
        {
            return false;
        }

        foreach (string directory in ProcfsDirectories?.Invoke() ?? Directory.EnumerateDirectories(procfs))
        {
            if (!int.TryParse(Path.GetFileName(directory), out int member))
            {
                continue;
            }

            try
            {
                string stat = File.ReadAllText(Path.Combine(directory, "stat"));
                string[] fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                if (fields.Length < 3 || !int.TryParse(fields[2], out int group))
                {
                    return false;
                }

                if (group == Id)
                {
                    members.Add(member);
                    // The owned root's wait already proves exit. Other leader states need whole-process evidence.
                    if (!(member == Id && exited)
                        && (fields[0] is not ("Z" or "X" or "x") || !LinuxProcessDescriptor.HasExited(member, LinuxNamedDescriptorOpen,
                            procfsGroupExited: RunProcesses.ParseLinuxStat(stat) is { WholeGroupExited: true })))
                    {
                        return false;
                    }
                }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // In the single PID view, corroborate a missing stat with kernel absence before skipping it.
                if (pidNamespaceUnavailable && !UnixProcessGone(member))
                {
                    return false;
                }
            }
            catch (Exception error) when (pidNamespaceUnavailable && error is (IOException or UnauthorizedAccessException))
            {
                return false;
            }
        }

        // The unreaped leader must still be visible. A filtered or unavailable procfs view is never an empty boundary.
        return members.Contains(Id);
    }

    // A run whose worker died has no owner to inventory its group. Only ESRCH, no process left in the group, is an absence;
    // a member owned by another user (EPERM) or a zombie not yet reaped by its new parent still counts as present.
    internal static bool UnixGroupGone(int group) => group > 0 && UnixIdGone(-group);

    internal static bool UnixProcessGone(int process) => process > 0 && UnixIdGone(process);

    private static bool UnixIdGone(int id) => kill(id, 0) != 0 && Marshal.GetLastPInvokeError() == 3;

    internal static bool ProcfsInventoryVisible(string mounts)
    {
        string[]? mounted = mounts.Split('\n').Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .LastOrDefault(fields => fields.Length >= 4 && fields[1] == "/proc");
        return mounted is not null && mounted[2] == "proc"
            && ProcfsShowsAllPids(mounted[3]);
    }

    private static bool ProcfsShowsAllPids(string options) =>
        !options.Split(',').Any(option => option.StartsWith("hidepid=", StringComparison.Ordinal) && option is not ("hidepid=0" or "hidepid=off"));

    internal static bool HasSingleLinuxPidView(string procfs, bool requireBootId = false)
    {
        try
        {
            string self = Path.Combine(procfs, "self");
            string? bootIdPath = requireBootId ? "/proc/" + SleepCountingClock.LinuxBootIdEntry : null;
            if (!HasUnobscuredProcfsMount(File.ReadLines(Path.Combine(procfs, "thread-self", "mountinfo")), bootIdPath))
            {
                return false;
            }

            // Linux includes mnt in this directory and lists pid and pid_for_children whenever CONFIG_PID_NS is enabled,
            // even when the links cannot be read. A complete inventory of the original directory distinguishes absence from denial.
            string[] namespaces = Directory.GetFileSystemEntries(Path.Combine(self, "ns"));
            if (!namespaces.Any(path => Path.GetFileName(path) == "mnt")
                || namespaces.Any(path => Path.GetFileName(path) is "pid" or "pid_for_children"))
            {
                return false;
            }

            string[] status = File.ReadAllLines(Path.Combine(self, "status"));
            string pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            return status.Any(line => line.StartsWith("Pid:", StringComparison.Ordinal) && line.AsSpan(4).Trim().SequenceEqual(pid))
                && !status.Any(line => line.StartsWith("NStgid:", StringComparison.Ordinal)
                    || line.StartsWith("NSpid:", StringComparison.Ordinal)
                    || line.StartsWith("NSpgid:", StringComparison.Ordinal)
                    || line.StartsWith("NSsid:", StringComparison.Ordinal));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool HasUnobscuredProcfsMount(IEnumerable<string> mountInfo, string? bootIdPath = null)
    {
        bool found = false;
        foreach (string line in mountInfo)
        {
            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int separator = Array.IndexOf(fields, "-");
            if (separator < 6 || separator + 3 >= fields.Length)
            {
                return false;
            }

            string mountPoint = fields[4];
            if (mountPoint == "/proc")
            {
                // mountinfo fields 4 and 5 give the filesystem root and mount point. The options after the
                // separator include procfs's visibility flags. A bound subtree cannot inventory the whole group.
                string options = fields[separator + 3];
                if (found || fields[3] != "/" || fields[separator + 1] != "proc"
                    || !ProcfsShowsAllPids(options) || options.Split(',').Contains("subset=pid"))
                {
                    return false;
                }

                found = true;
            }
            else if (mountPoint.StartsWith("/proc/", StringComparison.Ordinal))
            {
                // Recovery also needs the boot ID from this procfs. Ordinary supervision needs only the process inventory.
                if (bootIdPath is not null && (mountPoint == bootIdPath || bootIdPath.StartsWith(mountPoint + "/", StringComparison.Ordinal)))
                    return false;

                // A covering mount can hide the namespace evidence or an individual process.
                string entry = mountPoint.Split('/')[2];
                if (entry is "self" or "thread-self" || int.TryParse(entry, out _))
                {
                    return false;
                }
            }
        }

        return found;
    }

    public void Signal(bool force)
    {
        lock (lifecycle)
        {
            SignalOwned(force);
        }
    }

    private void SignalOwned(bool force)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (OperatingSystem.IsWindows())
        {
            if (force && !TerminateJobObject(job!, 137))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        else
        {
            // Even a cached exit observation is not permission to signal after another component stole child ownership.
            _ = UnixStatus();
            int result = UnixSignal?.Invoke(-Id, force ? 9 : 15) ?? kill(-Id, force ? 9 : 15);
            if (result != 0 && Marshal.GetLastPInvokeError() != 3)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    // When record observation is abandoned, native ownership continues without settling or releasing any reservation.
    public void Detach()
    {
        if (Interlocked.Exchange(ref detached, 1) != 0 || closed)
        {
            return;
        }

        var owner = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (WaitForExit(TimeSpan.FromSeconds(1)) && BoundaryExited())
                    {
                        Close();
                        return;
                    }
                }
                catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException)
                {
                    // Inventory failures retain ownership and are retried.
                }

                if (closed)
                {
                    return;
                }

                Thread.Sleep(100);
            }
        }) { IsBackground = true, Name = "vericairn-native-owner" };
        owner.Start();
    }

    public void Close()
    {
        lock (lifecycle)
        {
            CloseOwned();
        }
    }

    private void CloseOwned()
    {
        if (closed)
        {
            return;
        }

        closed = true;
        if (!OperatingSystem.IsWindows())
        {
            // WNOWAIT pins the leader's PID until no further group signal can be sent. Reap exactly once, here.
            int result;
            do
            {
                result = waitpid(Id, out _, 0);
            }
            while (result < 0 && Marshal.GetLastPInvokeError() == 4);
        }

        try
        {
            StandardOutput.Dispose();
        }
        finally
        {
            try
            {
                StandardError.Dispose();
            }
            finally
            {
                windowsProcess?.Dispose();
                job?.Dispose();
                resourcesClosed.TrySetResult();
            }
        }
    }

    private bool RootExited()
    {
        if (exited)
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            uint wait = WaitForProcess(windowsProcess!, 0);
            if (wait == uint.MaxValue)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            if (wait != 0)
            {
                return false;
            }

            if (!GetExitCodeProcess(windowsProcess!, out uint code))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            exitCode = unchecked((int)code);
        }
        else
        {
            // siginfo_t is 128 bytes on Linux and smaller on Darwin. Both start with signo, errno, code;
            // Linux aligns its union to eight bytes; Darwin puts pid immediately after code.
            byte[] info;
            try
            {
                info = UnixStatus();
            }
            catch (Win32Exception exception) when (exception.NativeErrorCode == 4)
            {
                return false;
            }

            if (BitConverter.ToInt32(info, OperatingSystem.IsMacOS() ? 12 : 16) == 0)
            {
                return false;
            }

            int code = BitConverter.ToInt32(info, 8);
            int status = BitConverter.ToInt32(info, OperatingSystem.IsMacOS() ? 20 : 24);
            exitCode = code == 1 ? status : 128 + status; // CLD_EXITED or signal death

        }

        exited = true;
        return true;
    }

    private byte[] UnixStatus()
    {
        byte[] info = new byte[128];
        if (waitid(1, (uint)Id, info, 4 | 1 | (OperatingSystem.IsMacOS() ? 0x20 : 0x1000000)) < 0) // P_PID, WEXITED | WNOHANG | WNOWAIT
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return info;
    }

    internal static void VerifyUnixHost(int processId, bool autoReap = false)
    {
        if (processId == 1 || autoReap)
        {
            // .NET's SIGCHLD handler reaps all children as PID 1, including children started through native APIs.
            throw new Providers.ProviderRefusedException("A POSIX worker needs exclusive child ownership: run it under an init process, without ignored SIGCHLD or automatic child reaping.");
        }
    }

    // posix_spawn installs the group and redirections atomically, before the executable runs. addchdir_np is supplied by both
    // macOS and Linux's libc; there is no shell, fork of the managed runtime, or dependency on a setsid utility. The program is an
    // absolute path, so posix_spawnp searches no directory; it stays posix_spawnp so nothing else about the start changes.
    private static ContainedProcess StartUnix(ProcessStartInfo info, string program, SafeFileHandle? input = null, string? script = null,
        byte[]? environment = null, byte[][]? arguments = null, SafeFileHandle? lease = null)
    {
        VerifyUnixHost(Environment.ProcessId);
        byte[] signalAction = new byte[256];
        if (sigaction(OperatingSystem.IsMacOS() ? 20 : 17, 0, signalAction) != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        int signalFlags = BitConverter.ToInt32(signalAction, OperatingSystem.IsMacOS() ? 12 : 136);
        VerifyUnixHost(Environment.ProcessId, BitConverter.ToInt64(signalAction, 0) == 1
            || (signalFlags & (OperatingSystem.IsMacOS() ? 0x20 : 2)) != 0); // SIG_IGN or SA_NOCLDWAIT
        nint attributes = Marshal.AllocHGlobal(1024);
        nint actions = Marshal.AllocHGlobal(1024);
        var descriptors = new List<int>();
        var streams = new List<StreamReader>();
        var strings = new List<nint>();
        bool attrReady = false;
        bool actionsReady = false;
        bool created = false;
        int pid = 0;
        try
        {
            Check(posix_spawnattr_init(attributes));
            attrReady = true;
            Check(posix_spawn_file_actions_init(actions));
            actionsReady = true;
            Check(posix_spawnattr_setpgroup(attributes, 0));
            Check(posix_spawnattr_setflags(attributes, 2)); // POSIX_SPAWN_SETPGROUP on Linux and macOS.
            Check(posix_spawn_file_actions_addchdir_np(actions, info.WorkingDirectory));
            int[] output = Pipe();
            int[] error = Pipe();
            if (input is null)
                Check(posix_spawn_file_actions_addopen(actions, 0, "/dev/null", UnixFileOpenFlags.ReadOnly, 0));
            else
                Check(posix_spawn_file_actions_adddup2(actions, input.DangerousGetHandle().ToInt32(), 0));
            Redirect(output, 1);
            Redirect(error, 2);
            if (lease is not null)
            {
                // Keep the snapshot lock through the hook and its interpreter even if the guard dies.
                // Darwin has an explicit inherit action. Linux spawn's same-fd dup2 clears close-on-exec.
                int descriptor = lease.DangerousGetHandle().ToInt32();
                Check(OperatingSystem.IsMacOS() ? posix_spawn_file_actions_addinherit_np(actions, descriptor)
                    : posix_spawn_file_actions_adddup2(actions, descriptor, descriptor));
            }
            string[] command = script is null ? [program] : [program, script];
            IEnumerable<nint> suppliedArguments = arguments is null
                ? info.ArgumentList.Select(Utf8)
                : arguments.Select(Bytes);
            nint argv = Vector(command.Select(Utf8).Concat(suppliedArguments));
            nint env = Vector(environment is null
                ? info.Environment.Select(e => Utf8(e.Key + "=" + e.Value))
                : Entries(environment));
            Check(posix_spawnp(out pid, program, actions, attributes, argv, env));
            created = true;
            _ = close(output[1]);
            descriptors.Remove(output[1]);
            _ = close(error[1]);
            descriptors.Remove(error[1]);
            var result = new ContainedProcess(pid, TakeReader(output[0]), TakeReader(error[0]));
            streams.Clear();
            return result;

            StreamReader TakeReader(int descriptor)
            {
                // Transfer each descriptor once, including failure while constructing the second stream.
                descriptors.Remove(descriptor);
                var handle = new SafeFileHandle(descriptor, ownsHandle: true);
                try
                {
                    StreamReader reader = Reader(handle);
                    streams.Add(reader);
                    return reader;
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }

            int[] Pipe()
            {
                int[] pair = new int[2];
                if (pipe(pair) != 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                descriptors.AddRange(pair);
                foreach (int descriptor in pair)
                {
                    // fcntl is variadic: its third argument is passed on the stack on Darwin Arm64.
                    // The runtime's fixed-signature wrapper applies that platform ABI; it is imported by its
                    // file name, the only one a self-contained single-file build resolves. Only dup2's
                    // explicit standard-output targets may survive exec, never these observation pipes.
                    if (SetDescriptorFlags(descriptor, 1) != 0) // FD_CLOEXEC
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    }
                }

                return pair;
            }

            void Redirect(int[] pair, int target)
            {
                Check(posix_spawn_file_actions_adddup2(actions, pair[1], target));
                Check(posix_spawn_file_actions_addclose(actions, pair[0]));
                Check(posix_spawn_file_actions_addclose(actions, pair[1]));
            }

            nint Utf8(string value)
            {
                nint pointer = Marshal.StringToCoTaskMemUTF8(value);
                strings.Add(pointer);
                return pointer;
            }

            nint Bytes(byte[] value)
            {
                nint pointer = Marshal.AllocCoTaskMem(value.Length + 1);
                strings.Add(pointer);
                Marshal.Copy(value, 0, pointer, value.Length);
                Marshal.WriteByte(pointer, value.Length, 0);
                return pointer;
            }

            IEnumerable<nint> Entries(byte[] block)
            {
                if (block.Length == 0) yield break;
                nint pointer = Bytes(block);
                for (int start = 0; start < block.Length;)
                {
                    yield return pointer + start;
                    int end = Array.IndexOf(block, (byte)0, start);
                    if (end < 0) yield break;
                    start = end + 1;
                }
            }

            nint Vector(IEnumerable<nint> pointers)
            {
                nint[] items = pointers.Append(nint.Zero).ToArray();
                nint vector = Marshal.AllocCoTaskMem(items.Length * nint.Size);
                strings.Add(vector);
                Marshal.Copy(items, 0, vector, items.Length);
                return vector;
            }
        }
        catch (Exception exception) when (created)
        {
            var owner = new ContainedProcess(pid, StreamReader.Null, StreamReader.Null);
            owner.Detach();
            throw new RunLaunchException(DateTimeOffset.UtcNow, exception, owner.WhenClosed);
        }
        finally
        {
            foreach (StreamReader stream in streams)
            {
                stream.Dispose();
            }

            foreach (int descriptor in descriptors)
            {
                _ = close(descriptor);
            }

            foreach (nint pointer in strings)
            {
                Marshal.FreeCoTaskMem(pointer);
            }

            if (actionsReady)
            {
                _ = posix_spawn_file_actions_destroy(actions);
            }

            if (attrReady)
            {
                _ = posix_spawnattr_destroy(attributes);
            }

            Marshal.FreeHGlobal(actions);
            Marshal.FreeHGlobal(attributes);
        }
    }

    private static StreamReader Reader(SafeFileHandle handle) => new(new FileStream(handle, FileAccess.Read), new UTF8Encoding(false));

    private static void Check(int error)
    {
        if (error != 0)
        {
            throw new Win32Exception(error);
        }
    }

    private static ContainedProcess StartWindows(ProcessStartInfo info, string application, string command, SafeFileHandle? replay = null,
        string? environmentBlock = null)
    {
        SafeFileHandle job = CreateJobObjectW(0, null);
        if (job.IsInvalid)
        {
            job.Dispose();
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var handles = new List<SafeFileHandle>();
        SafeProcessHandle? processHandle = null;
        SafeWaitHandle? thread = null;
        bool resumed = false;
        bool transferred = false;
        try
        {
            // No breakaway; closing the worker's last handle terminates the job. Assignment precedes resumption.
            var limits = new JobLimits { Basic = new BasicLimits { LimitFlags = 0x2000 } };
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>()))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var security = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
            (SafeFileHandle Read, SafeFileHandle Write) Output()
            {
                if (!CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref security, 0))
                {
                    read.Dispose();
                    write.Dispose();
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                handles.AddRange([read, write]);
                if (!SetHandleInformation(read, 1, 0))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                return (read, write);
            }

            (SafeFileHandle stdout, SafeFileHandle output) = Output();
            (SafeFileHandle stderr, SafeFileHandle error) = Output();
            SafeFileHandle StandardInput()
            {
                if (replay is null)
                {
                    (SafeFileHandle read, SafeFileHandle write) = Output();
                    if (!SetHandleInformation(read, 1, 1))
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    write.Dispose();
                    return read;
                }

                nint current = GetCurrentProcess();
                if (!DuplicateHandle(current, replay, current, out SafeFileHandle duplicate, 0, true, 2)) // DUPLICATE_SAME_ACCESS
                {
                    duplicate.Dispose();
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
                handles.Add(duplicate);
                return duplicate;
            }

            SafeFileHandle stdin = StandardInput();
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Flags = 0x100, Input = stdin.DangerousGetHandle(), Output = output.DangerousGetHandle(), Error = error.DangerousGetHandle() };
            // The application name is an absolute path, the program's or for a batch program cmd.exe's, so CreateProcess searches no
            // directory; the command line starts with the same path, quoted, as the program's own first argument (WindowsCommandLine).
            string environment = environmentBlock ?? string.Join('\0', info.Environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => e.Key + "=" + e.Value)) + "\0\0";
            if (!CreateProcessW(application, (command + "\0").ToCharArray(), 0, 0, true, 0x4 | 0x400 | 0x08000000, environment, info.WorkingDirectory, ref startup, out ProcessInformation process))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            processHandle = new SafeProcessHandle(process.Process, ownsHandle: true);
            thread = new SafeWaitHandle(process.Thread, ownsHandle: true);
            if (!AssignProcessToJobObject(job, processHandle) || ResumeThread(thread) == uint.MaxValue)
            {
                int failure = Marshal.GetLastPInvokeError();
                if (!TerminateProcess(processHandle, 137) || WaitForProcess(processHandle, 5000) != 0)
                {
                    throw new RunLaunchException(DateTimeOffset.UtcNow, new Win32Exception(failure));
                }

                throw new Win32Exception(failure);
            }

            resumed = true;
            foreach (SafeFileHandle handle in new[] { stdin, output, error })
            {
                handle.Dispose();
            }

            var result = new ContainedProcess((int)process.Id, Reader(stdout), Reader(stderr), job, processHandle);
            handles.Clear();
            transferred = true;
            return result;
        }
        catch (Exception exception) when (resumed)
        {
            throw new RunLaunchException(DateTimeOffset.UtcNow, exception);
        }
        finally
        {
            thread?.Dispose();
            foreach (SafeFileHandle handle in handles)
            {
                handle.Dispose();
            }

            if (!transferred)
            {
                job.Dispose();
                processHandle?.Dispose();
            }
        }
    }

    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }

            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }

        return text.Append('\\', slashes * 2).Append('"').ToString();
    }

#pragma warning disable SYSLIB1054 // Runtime marshalling avoids requiring unsafe code in the project.
#pragma warning disable CA2101 // Unix strings are explicitly UTF-8; Windows entry points explicitly use UTF-16.
    [DllImport("libproc.dylib", SetLastError = true)] private static extern int proc_listpids(uint kind, uint group, [Out] int[] buffer, int size);
    [DllImport("libproc.dylib", SetLastError = true)] private static extern int proc_pidinfo(int pid, int flavor, ulong argument, [Out] byte[] buffer, int size);
    [DllImport("libc", SetLastError = true)] private static extern int kill(int pid, int signal);
    [DllImport("libc", SetLastError = true)] private static extern int sigaction(int signal, nint action, [Out] byte[] previous);
    [DllImport("libc", SetLastError = true)] private static extern int waitid(int kind, uint pid, [Out] byte[] info, int options);
    [DllImport("libc", SetLastError = true)] private static extern int waitpid(int pid, out int status, int options);
    [DllImport("libc", SetLastError = true)] private static extern int pipe([Out] int[] pair);
    [DllImport("libSystem.Native", EntryPoint = "SystemNative_FcntlSetFD", SetLastError = true)] private static extern int SetDescriptorFlags(int descriptor, int flags);
    [DllImport("libc")] private static extern int close(int descriptor);
    [DllImport("libc")] private static extern int posix_spawnattr_init(nint attributes);
    [DllImport("libc")] private static extern int posix_spawnattr_destroy(nint attributes);
    [DllImport("libc")] private static extern int posix_spawnattr_setpgroup(nint attributes, int group);
    [DllImport("libc")] private static extern int posix_spawnattr_setflags(nint attributes, short flags);
    [DllImport("libc")] private static extern int posix_spawn_file_actions_init(nint actions);
    [DllImport("libc")] private static extern int posix_spawn_file_actions_destroy(nint actions);
    [DllImport("libc")] private static extern int posix_spawn_file_actions_adddup2(nint actions, int source, int target);
    [DllImport("libc")] private static extern int posix_spawn_file_actions_addinherit_np(nint actions, int descriptor);
    [DllImport("libc")] private static extern int posix_spawn_file_actions_addclose(nint actions, int descriptor);
    [DllImport("libc")] private static extern int posix_spawn_file_actions_addopen(nint actions, int descriptor, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);
    [DllImport("libc")] private static extern int posix_spawn_file_actions_addchdir_np(nint actions, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("libc")] private static extern int posix_spawnp(out int pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string executable, nint actions, nint attributes, nint arguments, nint environment);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern uint GetFileType(SafeFileHandle handle);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(nint sourceProcess, SafeFileHandle source, nint targetProcess,
        out SafeFileHandle duplicate, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateJobObjectW(nint security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobLimits information, int size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out JobAccounting information, int size, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes attributes, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateProcessW(string? application, [In, Out] char[] command, nint processSecurity, nint threadSecurity, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, string environment, string directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(SafeWaitHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(SafeProcessHandle process, uint code);
    [DllImport("kernel32.dll", EntryPoint = "WaitForSingleObject", SetLastError = true)] private static extern uint WaitForProcess(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054

    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Length; public nint Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo { public int Size; public nint Reserved, Desktop, Title; public uint X, Y, XSize, YSize, XCount, YCount, Fill, Flags; public ushort Show, ReservedSize; public nint ReservedData, Input, Output, Error; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public nint Process, Thread; public uint Id, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits { public long ProcessTime, JobTime; public uint LimitFlags; public nuint Minimum, Maximum; public uint ActiveLimit; public nuint Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct JobLimits { public BasicLimits Basic; public IoCounters Io; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob; }
    [StructLayout(LayoutKind.Sequential)] private struct JobAccounting { public long UserTime, KernelTime, PeriodUser, PeriodKernel; public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses; }
}

/// <summary>A failure after process creation: dispatch is uncertain and the allowance remains reserved.</summary>
internal sealed class RunLaunchException(DateTimeOffset launchedAt, Exception inner, Task? boundaryClosed = null) : Exception("Observation failed after process creation.", inner)
{
    public DateTimeOffset LaunchedAt { get; } = launchedAt;
    public Task? BoundaryClosed { get; } = boundaryClosed;
}
