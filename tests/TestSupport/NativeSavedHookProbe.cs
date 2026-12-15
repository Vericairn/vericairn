// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Runtime.Providers;

namespace Vericairn.TestSupport;

internal static class NativeSavedHookProbe
{
    private const string Source = """
        #include <stdio.h>
        #include <stdlib.h>
        #include <string.h>

        #ifdef _WIN32
        #include <fcntl.h>
        #include <io.h>
        #include <windows.h>
        #else
        #include <errno.h>
        #include <sys/stat.h>
        #include <unistd.h>
        #endif

        static int inspect_input(const char *address, int require_pipe) {
        #ifdef _WIN32
            if (require_pipe && (GetFileType(GetStdHandle(STD_INPUT_HANDLE)) != FILE_TYPE_PIPE ||
                _lseeki64(_fileno(stdin), 0, SEEK_CUR) != -1)) return 45;
            if (_setmode(_fileno(stdin), _O_BINARY) == -1) return 46;
        #else
            struct stat input;
            if (require_pipe && (fstat(STDIN_FILENO, &input) != 0 || !S_ISFIFO(input.st_mode) ||
                lseek(STDIN_FILENO, 0, SEEK_CUR) != -1 || errno != ESPIPE)) return 45;
        #endif
            const char *marker = getenv("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            if (marker == NULL || strcmp(marker, "pipe fixture") != 0) return 47;
            printf("address=<%s>\n", address);
            int next;
            while ((next = getchar()) != EOF) printf("%02X", (unsigned int)next);
            return ferror(stdin) ? 48 : 0;
        }

        int main(int argc, char **argv) {
            if (argc != 3) return 40;
            if (strcmp(argv[1], "inspect-pipe") == 0) return inspect_input(argv[2], 1);
            if (strcmp(argv[1], "inspect-control") == 0) return inspect_input(argv[2], 0);

            if (strcmp(argv[1], "print") == 0) {
                puts(argv[2]);
                return 0;
            }

            int inspect = strcmp(argv[1], "inspect") == 0;
            if (inspect) printf("argv0=<%s>\n", argv[0]);
            if (strcmp(argv[1], "replay") == 0) puts(argv[2]);
            else printf("remote=<%s> address=<%s>\n", argv[1], argv[2]);
            if (inspect) {
                const char *value = getenv("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
                puts(value == NULL ? "(unset)" : value);
            }

            int next;
            while ((next = getchar()) != EOF) putchar(next);
            return inspect ? 23 : 0;
        }
        """;

    internal static void Write(string path)
    {
        // System executables copied out of the sealed macOS system volume can be denied at launch.
        DirectoryInfo source = Directory.CreateTempSubdirectory("vericairn-native-hook-");
        try
        {
            string file = Path.Combine(source.FullName, "hook.c");
            File.WriteAllText(file, Source);
            bool windows = OperatingSystem.IsWindows();
            string output = windows ? Path.Combine(source.FullName, "native-hook.exe") : Path.GetFullPath(path);
            var start = new ProcessStartInfo(windows ? "gcc.exe" : "/usr/bin/cc")
            {
                WorkingDirectory = source.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            RepositoryProgramProbe.Allowlist(start);
            if (windows) start.ArgumentList.Add("-static");
            foreach (string argument in new[] { "-o", output, file })
                start.ArgumentList.Add(argument);
            ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 },
                $"The native hook fixture did not build ({result.Description}).{Environment.NewLine}{result.StandardError}");
            if (windows) File.Move(output, path);
        }
        finally { source.Delete(recursive: true); }
    }
}
