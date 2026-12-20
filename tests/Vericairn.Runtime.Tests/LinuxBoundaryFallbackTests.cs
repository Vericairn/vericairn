// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class LinuxBoundaryFallbackTests
{
    [Fact]
    public async Task LinuxBoundaryClosesAroundAnUnreapedDescendantWhenDescriptorOpenFails()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux procfs and process groups.");
        const string compiler = "/usr/bin/cc";
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" || File.Exists(compiler),
            "Requires the native C compiler installed on hosted Linux.");

        DirectoryInfo workspace = Directory.CreateTempSubdirectory("vc-boundary-fallback-");
        try
        {
            string directory = workspace.FullName;
            string program = await CompileFixture(compiler, directory);
            string releaseRoot = Path.Combine(directory, "release-root");
            string releaseSibling = Path.Combine(directory, "release-sibling");
            ContainedProcess root = ContainedProcess.Start(StartInfo(program, directory, "root"));
            try
            {
                // The keeper stays outside the owned group and delays reaping its child until the test closes its input.
                ProcessStartInfo keeperStart = StartInfo(program, directory, "keeper", root.Id.ToString(CultureInfo.InvariantCulture));
                keeperStart.RedirectStandardInput = true;
                keeperStart.RedirectStandardOutput = true;
                using Process keeper = Process.Start(keeperStart)!;
                try
                {
                    CancellationToken cancellation = TestContext.Current.CancellationToken;
                    string? report = await keeper.StandardOutput.ReadLineAsync(cancellation).AsTask()
                        .WaitAsync(TestTiming.HangTimeout, cancellation);
                    int descendant = int.Parse(Assert.IsType<string>(report), CultureInfo.InvariantCulture);
                    Assert.Equal(root.Id, getpgid(descendant));

                    File.WriteAllText(releaseRoot, "");
                    Assert.True(root.WaitForExit(TestTiming.HangTimeout));
                    Assert.Equal(0, root.ExitCode);

                    int descriptorAttempts = 0;
                    root.LinuxNamedDescriptorOpen = pid =>
                    {
                        Assert.Equal(descendant, pid);
                        descriptorAttempts++;
                        return -1;
                    };
                    string proc = FormattableString.Invariant($"/proc/{descendant}");
                    Assert.True(SpinWait.SpinUntil(() => IsExitedLeaderWithThreads(proc, 2), TestTiming.HangTimeout));
                    Assert.False(root.BoundaryExited());
                    Assert.True(descriptorAttempts > 0);

                    File.WriteAllText(releaseSibling, "");
                    Assert.True(SpinWait.SpinUntil(() => IsExitedLeaderWithThreads(proc, 1), TestTiming.HangTimeout));
                    descriptorAttempts = 0;
                    Assert.True(root.BoundaryExited(), "The fully exited descendant is still present and must allow boundary closure.");
                    Assert.Equal(2, descriptorAttempts);
                    Assert.True(IsExitedLeaderWithThreads(proc, 1));
                }
                finally
                {
                    File.WriteAllText(releaseSibling, "");
                    keeper.StandardInput.Close();
                    WaitForFixture(keeper);
                }
                Assert.Equal(0, keeper.ExitCode);
            }
            finally
            {
                try
                {
                    if (!root.WaitForExit(TimeSpan.Zero)) root.Signal(force: true);
                }
                finally
                {
                    root.Close();
                }
            }
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    private static bool IsExitedLeaderWithThreads(string proc, int count) =>
        RunProcesses.ReadLinuxStat(Path.Combine(proc, "stat")) is { StartTicks: not null, Exited: true }
        && File.ReadLines(Path.Combine(proc, "status")).Any(line => line.StartsWith("Threads:", StringComparison.Ordinal)
            && int.TryParse(line.AsSpan("Threads:".Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int threads)
            && threads == count);

    private static async Task<string> CompileFixture(string compiler, string directory)
    {
        string source = Path.Combine(directory, "boundary.c");
        string program = Path.Combine(directory, "boundary");
        await File.WriteAllTextAsync(source, """
            #include <pthread.h>
            #include <stdio.h>
            #include <stdlib.h>
            #include <string.h>
            #include <sys/wait.h>
            #include <unistd.h>

            static void wait_for_file(const char *path) {
                while (access(path, F_OK) != 0)
                    usleep(10000);
            }

            static void *keep_sibling_live(void *unused) {
                printf("%ld\n", (long)getpid());
                fflush(stdout);
                wait_for_file("release-sibling");
                return NULL;
            }

            int main(int argc, char **argv) {
                alarm(180);
                if (argc == 2 && strcmp(argv[1], "root") == 0) {
                    wait_for_file("release-root");
                    return 0;
                }
                if (argc != 3 || strcmp(argv[1], "keeper") != 0)
                    return 1;

                pid_t child = fork();
                if (child == -1)
                    return 2;
                if (child == 0) {
                    pthread_t sibling;
                    alarm(180);
                    if (setpgid(0, (pid_t)strtol(argv[2], NULL, 10)) != 0
                        || pthread_create(&sibling, NULL, keep_sibling_live, NULL) != 0)
                        _exit(3);
                    pthread_exit(NULL);
                }

                int status;
                (void)getchar();
                return waitpid(child, &status, 0) == child && WIFEXITED(status) ? WEXITSTATUS(status) : 4;
            }
            """, TestContext.Current.CancellationToken);
        ProcessStartInfo start = StartInfo(compiler, directory, "-pthread", source, "-o", program);
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.Environment["TMPDIR"] = directory;
        using Process build = Process.Start(start)!;
        WaitForFixture(build);
        Assert.Equal(0, build.ExitCode);
        return program;
    }

    private static ProcessStartInfo StartInfo(string program, string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = directory };
        start.Environment.Clear();
        start.Environment["VERICAIRN_PROCESS_TEST_CHILD"] = "1";
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    private static void WaitForFixture(Process process)
    {
        if (process.WaitForExit(TestTiming.HangTimeoutMilliseconds)) return;
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        Assert.Fail("The native fixture did not exit.");
    }

    [DllImport("libc")]
    private static extern int getpgid(int pid);
}
