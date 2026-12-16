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
        #include <wchar.h>
        #else
        #include <errno.h>
        #include <sys/stat.h>
        #include <unistd.h>
        extern char **environ;
        #endif

        static int environment_failure(const char *name) {
            fputs(name, stderr);
            fputc('\n', stderr);
            return 51;
        }

        static int inspect_input(const char *address, int require_pipe) {
        #ifdef _WIN32
            if (require_pipe && (GetFileType(GetStdHandle(STD_INPUT_HANDLE)) != FILE_TYPE_PIPE ||
                _lseeki64(_fileno(stdin), 0, SEEK_CUR) != -1)) return environment_failure("fixture-stdin-not-pipe");
            if (_setmode(_fileno(stdin), _O_BINARY) == -1) return environment_failure("fixture-binary-mode-failed");
        #else
            struct stat input;
            if (require_pipe && (fstat(STDIN_FILENO, &input) != 0 || !S_ISFIFO(input.st_mode) ||
                lseek(STDIN_FILENO, 0, SEEK_CUR) != -1 || errno != ESPIPE)) return environment_failure("fixture-stdin-not-pipe");
        #endif
            const char *marker = getenv("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            if (marker == NULL || strcmp(marker, "pipe fixture") != 0) return environment_failure("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            printf("address=<%s>\n", address);
            int next;
            while ((next = getchar()) != EOF) printf("%02X", (unsigned int)next);
            return ferror(stdin) ? environment_failure("fixture-stdin-read-failed") : 0;
        }

        static int inspect_environment(const char *expected) {
            const char *marker = getenv("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            if (marker == NULL || strcmp(marker, "pipe fixture") != 0)
                return environment_failure("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            int conversion_present;
            int conversion_empty;
            int launcher_present;
        #ifdef _WIN32
            // The Win32 block distinguishes an empty entry from an absent one.
            wchar_t *block = GetEnvironmentStringsW();
            if (block == NULL) return 49;
            conversion_present = conversion_empty = launcher_present = 0;
            for (const wchar_t *entry = block; *entry != L'\0'; entry += wcslen(entry) + 1) {
                const wchar_t *equals = wcschr(entry + (*entry == L'=' ? 1 : 0), L'=');
                if (equals == NULL || equals == entry) continue;
                int length = (int)(equals - entry);
                if (CompareStringOrdinal(entry, length, L"MSYS2_ARG_CONV_EXCL", -1, TRUE) == CSTR_EQUAL) {
                    conversion_present = 1;
                    conversion_empty = equals[1] == L'\0';
                }
                if (CompareStringOrdinal(entry, length, L"VERICAIRN_TEST_LAUNCHER_ONLY", -1, TRUE) == CSTR_EQUAL)
                    launcher_present = 1;

                int size = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, entry, length, NULL, 0, NULL, NULL);
                char *name = size > 0 ? malloc((size_t)size) : NULL;
                if (name == NULL || WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, entry, length, name, size, NULL, NULL) != size) {
                    free(name);
                    FreeEnvironmentStringsW(block);
                    return 49;
                }
                fwrite(name, 1, (size_t)size, stdout);
                putchar('\n');
                free(name);
            }
            FreeEnvironmentStringsW(block);
        #else
            const char *conversion = getenv("MSYS2_ARG_CONV_EXCL");
            conversion_present = conversion != NULL;
            conversion_empty = conversion_present && *conversion == '\0';
            launcher_present = getenv("VERICAIRN_TEST_LAUNCHER_ONLY") != NULL;
            for (char **variable = environ; *variable != NULL; ++variable) {
                const char *equals = strchr(*variable, '=');
                if (equals != NULL) printf("%.*s\n", (int)(equals - *variable), *variable);
            }
        #endif
            int expect_empty = strcmp(expected, "empty") == 0;
            if (conversion_present != expect_empty || (expect_empty && !conversion_empty))
                return environment_failure("MSYS2_ARG_CONV_EXCL");
            if (launcher_present) return environment_failure("VERICAIRN_TEST_LAUNCHER_ONLY");
            const char *level = getenv("SHLVL");
            if (level != NULL && strcmp(level, "17") == 0) puts("shell-level-fixture");
            else if (level != NULL && strcmp(level, "18") == 0) puts("shell-level-next");
            else puts("shell-level-other");
            return ferror(stdout) ? 50 : 0;
        }

        #ifndef _WIN32
        static int inspect_opaque(void) {
            const unsigned char *marker = (const unsigned char *)getenv("VERICAIRN_TEST_OPAQUE_MARKER");
            if (marker == NULL || marker[0] != 255 || marker[1] != 'q' || marker[2] != 0)
                return environment_failure("VERICAIRN_TEST_OPAQUE_MARKER");
            puts("opaque-marker-present");
            return 0;
        }
        #endif

        int main(int argc, char **argv) {
            if (argc != 3) return environment_failure("fixture-argv-count");
            if (strcmp(argv[1], "inspect-pipe") == 0) return inspect_input(argv[2], 1);
            if (strcmp(argv[1], "inspect-control") == 0) return inspect_input(argv[2], 0);
            if (strcmp(argv[1], "inspect-environment") == 0) return inspect_environment(argv[2]);
        #ifndef _WIN32
            if (strcmp(argv[1], "inspect-opaque") == 0) {
                int opaque = inspect_opaque();
                return opaque != 0 ? opaque : inspect_environment(argv[2]);
            }
        #endif

            if (strcmp(argv[1], "print") == 0) {
                puts(argv[2]);
                return 0;
            }

            int inspect = strcmp(argv[1], "inspect") == 0;
            if (inspect) printf("argv0=<%s>\n", argv[0]);
            if (strcmp(argv[1], "replay") == 0) puts(argv[2]);
            else printf("remote=<%s> address=<%s>\n", argv[1], argv[2]);
            if (inspect) {
                const char *marker = getenv("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
                if (marker == NULL || strcmp(marker, "saved-hook fixture") != 0)
                    return environment_failure("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            }

            int next;
            while ((next = getchar()) != EOF) putchar(next);
            return inspect ? 23 : 0;
        }
        """;

    // Git for Windows can find an .exe at a relative path with forward slashes
    // but fails to spawn it (git-for-windows/git#6542). Point Git at the same
    // physical hooks directory with an absolute name.
    internal static void ConfigureHooksPath(RepositoryProgramProbe probe, string hooks)
    {
        if (OperatingSystem.IsWindows()) probe.Git("config", "--local", "core.hooksPath", hooks.Replace('\\', '/'));
    }

    internal static string DescribeHookResult(ProcessResult result)
    {
        string observation = result.StandardError switch
        {
            var error when error.Contains("cannot spawn", StringComparison.Ordinal) => "Git could not spawn the hook",
            var error when error.Contains("cannot find a hook", StringComparison.Ordinal) => "Git could not find the hook",
            var error when error.Contains("syntax error", StringComparison.Ordinal) => "the shell reported a syntax error",
            var error when error.Contains("No such file or directory", StringComparison.Ordinal) => "a program or path was missing",
            _ => "no known Git or shell diagnostic",
        };
        return $"{result.Outcome}/{result.ExitCode}, started={result.Started}, {observation}";
    }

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
            string? visualCpp = windows ? Environment.GetEnvironmentVariable("VERICAIRN_TEST_NATIVE_C_COMPILER") : null;
            Assert.False(windows && Environment.GetEnvironmentVariable("CI") == "true" && visualCpp is null,
                "The CI runner must provision the Visual C++ compiler for the native hook fixture.");
            if (visualCpp is not null)
                Assert.True(Path.IsPathFullyQualified(visualCpp) && File.Exists(visualCpp), "The configured Visual C++ compiler is unavailable.");

            var start = new ProcessStartInfo(visualCpp ?? (windows ? "gcc.exe" : "/usr/bin/cc"))
            {
                WorkingDirectory = source.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            RepositoryProgramProbe.Allowlist(start);
            if (visualCpp is null)
            {
                if (windows) start.ArgumentList.Add("-static");
                foreach (string argument in new[] { "-o", output, file })
                    start.ArgumentList.Add(argument);
            }
            else
            {
                foreach (string name in new[] { "INCLUDE", "LIB" })
                {
                    string? value = Environment.GetEnvironmentVariable(name);
                    Assert.True(!string.IsNullOrEmpty(value), $"The Visual C++ developer environment is missing {name}.");
                    start.Environment[name] = value;
                }
                foreach (string argument in new[] { "/nologo", "/TC", "/MT", "/D_CRT_SECURE_NO_WARNINGS", "/Fe" + output, file })
                    start.ArgumentList.Add(argument);
            }

            ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, $"The native hook fixture did not build ({result.Description}).");
            if (windows) File.Move(output, path);
        }
        finally { source.Delete(recursive: true); }
    }
}
