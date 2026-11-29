// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;

namespace Vericairn.Cli.Tests;

public sealed partial class DocsPinCommandTests
{
    [Fact]
    public void PinRefusesAFifoWithoutWaitingForAWriter()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The fixture requires a POSIX FIFO.");
        string root = CliHarness.TempDirectory("docs-pin-fifo");
        try
        {
            string by = Initialize(root);
            string docs = Directory.CreateDirectory(Path.Combine(root, "docs")).FullName;
            ProcessResult fifo = Run("mkfifo", Path.Combine(docs, "pipe.md"));
            Assert.Equal(ProcessOutcome.Exited, fifo.Outcome);
            Assert.Equal(0, fifo.ExitCode);

            ProcessResult refused = Run(CliHarness.BuiltExecutable, "--estate", root, "docs", "pin", "docs/pipe.md", "--by", by,
                "--summary", "A FIFO cannot be pinned.");
            Assert.Equal(ProcessOutcome.Exited, refused.Outcome);
            Assert.Equal(2, refused.ExitCode);
            Assert.Empty(refused.StandardOutput);
            Assert.Contains("Refusing estate path \"docs/pipe.md\": not a regular file or directory.", refused.StandardError, StringComparison.Ordinal);
            Assert.Empty(EstateLoader.Load(root).Current("document-revision"));
        }
        finally { CliHarness.Delete(root); }

        static ProcessResult Run(string executable, params string[] arguments)
        {
            var start = new ProcessStartInfo(executable);
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, TimeSpan.FromSeconds(15), cancellationToken: TestContext.Current.CancellationToken);
        }
    }
}
