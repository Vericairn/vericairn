// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Signing;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public class CliChildCustodyTests
{
    [Fact]
    public void TheChildRuntimeDirectoryExistsInsideItsProfile()
    {
        string scratch = CliHarness.TempDirectory("child-custody");
        try
        {
            var start = new ProcessStartInfo();
            string home = Path.Combine(scratch, "home");
            start.Environment[VericairnHome.EnvironmentVariable] = home;

            CliChildCustody.Isolate(start);

            string runtime = Path.Combine(home, "test-user", "runtime");
            Assert.Equal(runtime, start.Environment["XDG_RUNTIME_DIR"]);
            Assert.True(Directory.Exists(runtime), "The child needs an existing XDG runtime directory.");
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(runtime));
        }
        finally { CliHarness.Delete(scratch); }
    }
}
