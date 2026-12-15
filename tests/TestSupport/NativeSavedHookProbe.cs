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

        int main(int argc, char **argv) {
            if (argc != 3) return 40;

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
            var start = new ProcessStartInfo("/usr/bin/cc")
            {
                WorkingDirectory = source.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string argument in new[] { "-o", Path.GetFullPath(path), file })
                start.ArgumentList.Add(argument);
            ProcessResult result = BoundedProcess.Run(start, TestTiming.HangTimeout, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 },
                $"The native hook fixture did not build ({result.Description}).{Environment.NewLine}{result.StandardError}");
        }
        finally { source.Delete(recursive: true); }
    }
}
