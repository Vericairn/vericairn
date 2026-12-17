// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Runtime.Providers;

namespace Vericairn.TestSupport;

internal static class NativeSavedHookProbe
{
    internal const string ObserveArguments = "VERICAIRN_TEST_OBSERVE_ARGUMENTS";
    internal const string ArgumentObservation = ".fixture-hook-arguments";
    internal const string ObserveShellArguments = "printf '%s\\000' \"$@\" > .fixture-hook-arguments\n";

    private const string Source = """
        #include <errno.h>
        #include <stdio.h>
        #include <stdlib.h>
        #include <string.h>

        #ifdef _WIN32
        #include <fcntl.h>
        #include <io.h>
        #include <windows.h>
        #include <wchar.h>
        #else
        #include <sys/stat.h>
        #include <unistd.h>
        extern char **environ;
        #endif

        static int environment_failure(const char *name) {
            fputs(name, stderr);
            fputc('\n', stderr);
            return 51;
        }

        #ifdef _WIN32
        static int marker_matches(const char *name, const char *expected) {
            const char *value = getenv(name);
            return value != NULL && strcmp(value, expected) == 0;
        }

        static int inspect_startup_paths(void) {
            const char *names[] = { "HOME", "TMPDIR", "TMP", "TEMP" };
            const wchar_t *wide_names[] = { L"HOME", L"TMPDIR", L"TMP", L"TEMP" };
            FILE *fixture = fopen(".fixture-startup-paths", "rb");
            if (fixture == NULL) return environment_failure("fixture-startup-paths");
            char record[32768], value[32768];
            wchar_t wide_value[32768];
            const size_t count = sizeof(names) / sizeof(names[0]);
            size_t i = 0;
            for (; i < count; ++i) {
                if (fgets(record, sizeof(record), fixture) == NULL) break;
                char *name = strtok(record, "\t");
                char *native = strtok(NULL, "\t");
                char *msys = strtok(NULL, "\n");
                if (name == NULL || strcmp(name, names[i]) != 0 || native == NULL || msys == NULL) break;
                wide_value[0] = L'\0';
                DWORD length = GetEnvironmentVariableW(wide_names[i], wide_value,
                    (DWORD)(sizeof(wide_value) / sizeof(wide_value[0])));
                if (length >= sizeof(wide_value) / sizeof(wide_value[0])) break;
                int bytes = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, wide_value, -1,
                    value, sizeof(value), NULL, NULL);
                if (bytes == 0) break;
                const char *comparison = strcmp(value, native) == 0 ? "native" : strcmp(value, msys) == 0 ? "msys" : "other";
                printf("fixture-path-%s-%s-%d\n", names[i], comparison, bytes - 1);
            }
            fclose(fixture);
            return i == count ? 0 : environment_failure("fixture-startup-paths");
        }

        static int inspect_arguments(int argc, char **argv) {
            FILE *file = fopen(".fixture-hook-arguments", "wb");
            if (file == NULL) return 57;
            for (int i = 1; i < argc; ++i) {
                size_t bytes = strlen(argv[i]) + 1;
                if (fwrite(argv[i], 1, bytes, file) != bytes) {
                    fclose(file);
                    return 58;
                }
            }
            return fclose(file) == 0 ? 0 : 59;
        }

        static int inspect_case_markers(const char *setting) {
            wchar_t *block = GetEnvironmentStringsW();
            if (block == NULL) return 49;
            const wchar_t *lower_expected = strcmp(setting, "different") == 0
                ? L"vericairn_test_case_marker=lower fixture" : L"vericairn_test_case_marker=upper fixture";
            int upper = 0, lower = 0;
            for (const wchar_t *entry = block; *entry != L'\0'; entry += wcslen(entry) + 1) {
                if (wcscmp(entry, L"VERICAIRN_TEST_CASE_MARKER=upper fixture") == 0) upper = 1;
                if (wcscmp(entry, lower_expected) == 0) lower = 1;
            }
            FreeEnvironmentStringsW(block);
            printf("fixture-case-upper-matches=%d\nfixture-case-lower-matches=%d\n", upper, lower);
            return upper && lower ? 0 : (upper ? 52 : lower ? 53 : 54);
        }

        static int start_case_markers(const char *setting) {
            wchar_t module[32768];
            DWORD length = GetModuleFileNameW(NULL, module, (DWORD)(sizeof(module) / sizeof(wchar_t)));
            if (length == 0 || length == sizeof(module) / sizeof(wchar_t)) return 55;
            wchar_t different_environment[] =
                L"VERICAIRN_TEST_CASE_MARKER=upper fixture\0vericairn_test_case_marker=lower fixture\0";
            wchar_t equal_environment[] =
                L"VERICAIRN_TEST_CASE_MARKER=upper fixture\0vericairn_test_case_marker=upper fixture\0";
            wchar_t different_command[] = L"fixture inspect-env different";
            wchar_t equal_command[] = L"fixture inspect-env equal";
            int different = strcmp(setting, "different") == 0;
            STARTUPINFOW startup = { 0 };
            PROCESS_INFORMATION process = { 0 };
            startup.cb = sizeof(startup);
            if (!CreateProcessW(module, different ? different_command : equal_command, NULL, NULL, FALSE,
                    CREATE_UNICODE_ENVIRONMENT, different ? different_environment : equal_environment, NULL,
                    &startup, &process)) {
                printf("fixture-CreateProcessW-error=%lu\n", GetLastError());
                return 56;
            }
            DWORD exit_code = 60;
            if (WaitForSingleObject(process.hProcess, 10000) == WAIT_OBJECT_0)
                GetExitCodeProcess(process.hProcess, &exit_code);
            else {
                TerminateProcess(process.hProcess, 60);
                WaitForSingleObject(process.hProcess, 10000);
            }
            CloseHandle(process.hThread);
            CloseHandle(process.hProcess);
            printf("fixture-case-upper-matches=%d\nfixture-case-lower-matches=%d\n",
                exit_code == 0 || exit_code == 52, exit_code == 0 || exit_code == 53);
            return (int)exit_code;
        }
        #endif

        static int inspect_input(const char *address, int require_pipe) {
        #ifdef _WIN32
            int fd = _fileno(stdin);
            if (require_pipe) {
                DWORD win32_type = GetFileType(GetStdHandle(STD_INPUT_HANDLE));
                fprintf(stderr, "fixture-stdin-win32-type=%lu\n", win32_type);
                DWORD crt_type = fd < 0 ? FILE_TYPE_UNKNOWN : GetFileType((HANDLE)_get_osfhandle(fd));
                fprintf(stderr, "fixture-stdin-crt-type=%lu\n", crt_type);
                if (win32_type != FILE_TYPE_PIPE || crt_type != FILE_TYPE_PIPE) return 52;
                errno = 0;
                __int64 current = _lseeki64(fd, 0, SEEK_CUR);
                int error = errno;
                fprintf(stderr, "fixture-stdin-seek-current=%lld\nfixture-stdin-seek-current-errno=%d\n", current, error);
            }
            if (fd < 0 || _setmode(fd, _O_BINARY) == -1) return environment_failure("fixture-binary-mode-failed");
        #else
            if (require_pipe) {
                struct stat input;
                int fifo = fstat(STDIN_FILENO, &input) == 0 && S_ISFIFO(input.st_mode);
                fprintf(stderr, "fixture-stdin-posix-fifo=%d\n", fifo);
                if (!fifo) return 52;
                errno = 0;
                off_t position = lseek(STDIN_FILENO, 0, SEEK_CUR);
                int error = errno;
                fprintf(stderr, "fixture-stdin-seek=%lld\nfixture-stdin-seek-errno=%d\n", (long long)position, error);
                if (position != -1 || error != ESPIPE) return 53;
            }
        #endif
            const char *marker = getenv("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            if (marker == NULL || strcmp(marker, "pipe fixture") != 0) return environment_failure("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            printf("address=<%s>\n", address);
        #ifdef _WIN32
            if (require_pipe) {
                unsigned char first;
                // Bypass stdio buffering for the first byte so a rewind of a disk file would
                // repeat that byte. The CRT's seek return value on a pipe is undefined.
                if (_read(fd, &first, 1) != 1) return environment_failure("fixture-stdin-first-read-failed");
                errno = 0;
                __int64 position = _lseeki64(fd, 0, SEEK_SET);
                int error = errno;
                fprintf(stderr, "fixture-stdin-seek=%lld\nfixture-stdin-seek-errno=%d\n", position, error);
                printf("%02X", (unsigned int)first);
            }
        #endif
            int next;
            while ((next = getchar()) != EOF) printf("%02X", (unsigned int)next);
            return ferror(stdin) ? environment_failure("fixture-stdin-read-failed") : 0;
        }

        static int inspect_environment(const char *expected) {
            const char *marker = getenv("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
            if (marker == NULL || strcmp(marker, "pipe fixture") != 0)
                return environment_failure("VERICAIRN_TEST_SAVED_HOOK_ENVIRONMENT");
        #ifdef _WIN32
            int original_path = 0, shell = 0, command = 0, invalid = 0, exact_case = 0;
        #endif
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
                if (wcscmp(entry, L"ORIGINAL_PATH=C:\\vericairn-fixture-a;C:\\vericairn-fixture-b") == 0) original_path = 1;
                if (wcscmp(entry, L"ORIGINAL_PATH=/c/vericairn-fixture-a:/c/vericairn-fixture-b") == 0) original_path = 2;
                if (wcscmp(entry, L"SHELL=C:\\vericairn-fixture-shell.exe") == 0) shell = 1;
                if (wcscmp(entry, L"SHELL=/c/vericairn-fixture-shell.exe") == 0) shell = 2;
                if (wcscmp(entry, L"comspec=command fixture") == 0) command = 1;
                if (wcscmp(entry, L"COMSPEC=command fixture") == 0) command = 2;
                if (wcscmp(entry, L"fixture-invalid=invalid identifier fixture") == 0) invalid = 1;
                if (wcscmp(entry, L"vericairn_test_exact_case=exact case fixture") == 0) exact_case = 1;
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
            puts(original_path == 1 ? "fixture-original-path-native" : original_path == 2
                ? "fixture-original-path-posix" : "fixture-original-path-other");
            puts(shell == 1 ? "fixture-shell-native" : shell == 2 ? "fixture-shell-posix" : "fixture-shell-other");
            puts(command == 1 ? "fixture-command-original" : command == 2
                ? "fixture-command-normalized" : "fixture-command-other");
            puts(invalid ? "fixture-invalid-present" : "fixture-invalid-absent");
            puts(exact_case ? "fixture-case-exact" : "fixture-case-other");
            puts(marker_matches("BASH_EXECUTION_STRING", "shell command fixture")
                ? "shell-command-marker" : "shell-command-startup");
            puts(marker_matches("PS1", "shell prompt fixture") ? "shell-prompt-marker" : "shell-prompt-startup");
            puts(marker_matches("_", "observer fixture") ? "fixture-underscore-seed"
                : marker_matches("_", "/usr/bin/env") ? "fixture-underscore-env"
                : marker_matches("_", "") ? "fixture-underscore-empty"
                : getenv("_") == NULL ? "fixture-underscore-absent" : "fixture-underscore-other");
            int paths = inspect_startup_paths();
            if (paths != 0) return paths;
        #else
            const char *conversion = getenv("MSYS2_ARG_CONV_EXCL");
            conversion_present = conversion != NULL;
            conversion_empty = conversion_present && *conversion == '\0';
            launcher_present = getenv("VERICAIRN_TEST_LAUNCHER_ONLY") != NULL;
            const char *invalid = getenv("fixture-invalid");
            puts(invalid && strcmp(invalid, "invalid identifier fixture") == 0
                ? "fixture-invalid-present" : "fixture-invalid-absent");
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
            const struct { const char *name; const char *seed; } owned[] = {
                { "IFS", "shell-owned fixture" }, { "OPTIND", "57" }, { "PPID", "90000000" }
            };
            for (size_t i = 0; i < sizeof(owned) / sizeof(owned[0]); ++i) {
                const char *value = getenv(owned[i].name);
                printf("fixture-unix-entry-%s-%s\n", owned[i].name, value == NULL ? "absent"
                    : strcmp(value, owned[i].seed) == 0 ? "seed" : "initialized");
            }
            return 0;
        }
        #endif

        int main(int argc, char **argv) {
        #ifdef _WIN32
            if (marker_matches("VERICAIRN_TEST_OBSERVE_ARGUMENTS", "fixture"))
                return inspect_arguments(argc, argv);
        #endif
            if (argc != 3) return environment_failure("fixture-argv-count");
            if (strcmp(argv[1], "inspect-pipe") == 0) return inspect_input(argv[2], 1);
            if (strcmp(argv[1], "inspect-control") == 0) return inspect_input(argv[2], 0);
            if (strcmp(argv[1], "inspect-environment") == 0) return inspect_environment(argv[2]);
        #ifdef _WIN32
            if (strcmp(argv[1], "inspect-env") == 0) return inspect_case_markers(argv[2]);
            if (strcmp(argv[1], "start-case-markers") == 0) return start_case_markers(argv[2]);
        #endif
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
    internal static byte[][]? ReadArguments(string observation)
    {
        if (!File.Exists(observation)) return null;
        byte[] bytes = File.ReadAllBytes(observation);
        File.Delete(observation);
        var arguments = new List<byte[]>();
        int start = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0) continue;
            arguments.Add(bytes[start..i]);
            start = i + 1;
        }
        return start == bytes.Length ? arguments.ToArray() : null;
    }

    internal static bool SameArguments(byte[][]? observed, byte[][]? reference) =>
        observed is not null && reference is not null && observed.Length == reference.Length
        && observed.Zip(reference).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));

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
