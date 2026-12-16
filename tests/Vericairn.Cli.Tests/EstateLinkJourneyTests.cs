// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Vericairn.Runtime.Providers;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class EstateLinkJourneyTests
{
    [Theory]
    [InlineData("objects", "check")]
    [InlineData("objects", "export")]
    [InlineData("records", "check")]
    [InlineData("records", "export")]
    [InlineData("estate", "check")]
    [InlineData("estate", "export")]
    public void EstateCommandsRefuseLinksByTheirClonePath(string tree, string operation)
    {
        string scratch = CliHarness.TempDirectory("estate-link");
        string root = Path.Combine(scratch, "clone");
        string outside = Path.Combine(scratch, "external");
        string output = Path.Combine(scratch, "export.zip");
        Directory.CreateDirectory(root);
        string? link = null;
        bool linked = false;
        try
        {
            Init(root);
            string source = Path.Combine(root, tree);
            if (tree == "records")
            {
                link = Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).First();
                File.Move(link, outside);
                try { File.CreateSymbolicLink(link, outside); }
                catch (Exception exception) when (OperatingSystem.IsWindows()
                    && (exception is UnauthorizedAccessException || (exception.HResult & 0xffff) == 1314))
                {
                    Assert.Skip("Creating a file symlink needs Windows Developer Mode or the symbolic-link privilege.");
                }
            }
            else
            {
                link = source;
                Directory.CreateDirectory(source);
                File.WriteAllText(Path.Combine(source, "external-entry.txt"), "external content");
                Directory.Move(source, outside);
                CreateDirectoryLink(link, outside);
            }
            linked = true;

            string relative = Path.GetRelativePath(root, link).Replace('\\', '/');
            string[] args = operation == "export" ? ["--out", output] : [];
            foreach (string[] form in new string[][] { [], ["--json"] })
            {
                CliHarness.Outcome refused = CliHarness.Run(["--estate", root, .. form, "estate", operation, .. args]);
                Assert.Equal(2, refused.Code);
                Assert.Empty(refused.Out);
                Assert.Equal($"error: Refusing estate path \"{relative}\": symbolic links and reparse points are not permitted.\n", refused.Err);
                Assert.False(File.Exists(output));
            }
        }
        finally
        {
            if (linked && link is not null)
            {
                if (tree == "records") File.Delete(link);
                else Directory.Delete(link);
            }
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void RestorePrintsOnlyTheRefusedArchivePath()
    {
        string scratch = CliHarness.TempDirectory("restore-link");
        string archive = Path.Combine(scratch, "export.zip");
        string destination = Path.Combine(scratch, "destination");
        try
        {
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                zip.CreateEntry("objects/linked").ExternalAttributes = unchecked((int)0xa1ff0000); // Unix symlink.

            CliHarness.Outcome refused = CliHarness.Run("estate", "restore", "--from", archive, "--to", destination, "--json");
            Assert.Equal(2, refused.Code);
            Assert.Empty(refused.Out);
            Assert.Equal("error: Refusing estate path \"objects/linked\": symbolic links and reparse points are not permitted.\n", refused.Err);
            Assert.False(Directory.Exists(destination));
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public void CheckAndStatusNameTheDirectoryUsingItsOnDiskCase()
    {
        string scratch = CliHarness.TempDirectory("estate-link-case");
        string root = Path.Combine(scratch, "clone");
        string link = Path.Combine(root, "OBJECTS");
        bool linked = false;
        try
        {
            Init(root);
            string canonical = Path.Combine(root, "objects");
            if (Directory.Exists(canonical)) Directory.Move(canonical, Path.Combine(scratch, "original-objects"));
            string docs = Path.Combine(root, "docs");
            Directory.CreateDirectory(docs);
            CreateDirectoryLink(link, docs);
            linked = true;

            foreach (string[] command in new string[][] { ["estate", "check"], ["status"] })
            {
                CliHarness.Outcome refused = CliHarness.Run(["--estate", root, "--json", .. command]);
                Assert.Equal(2, refused.Code);
                Assert.Empty(refused.Out);
                string error = Assert.Single(refused.Err.Split('\n'), line => line.StartsWith("error: ", StringComparison.Ordinal));
                Assert.Equal("error: Refusing estate path \"OBJECTS\": symbolic links and reparse points are not permitted.", error);
            }
        }
        finally
        {
            if (linked) Directory.Delete(link);
            CliHarness.Delete(scratch);
        }
    }

    [Fact]
    public async Task CheckAndMcpStatusReportALinkAndContinueWalking()
    {
        string scratch = CliHarness.TempDirectory("estate-link-mcp");
        string root = Path.Combine(scratch, "clone");
        string link = Path.Combine(root, "docs", "linked");
        bool linked = false;
        try
        {
            Init(root);
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            string design = Path.Combine(root, "design");
            Directory.CreateDirectory(design);
            File.WriteAllText(Path.Combine(design, "target-only.txt"), "Fixture file below the link's target.");
            File.WriteAllText(Path.Combine(root, "docs", "zz.md"), "A later file.\r\n");
            CreateDirectoryLink(link, design);
            linked = true;

            CliHarness.Outcome check = CliHarness.Run("--estate", root, "--json", "estate", "check");
            Assert.True(check.Code == 1, $"Check exited {check.Code}.\n{check.Out}{check.Err}");
            using (JsonDocument report = JsonDocument.Parse(check.Out))
                AssertFindings(report.RootElement, "Code", "Location");

            const string messages = """
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}
                {"jsonrpc":"2.0","method":"notifications/initialized"}
                {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"estate_status","arguments":{}}}
                """;
            var start = new ProcessStartInfo(CliHarness.BuiltExecutable)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (string argument in new[] { "--estate", root, "mcp", "serve" }) start.ArgumentList.Add(argument);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            Task<string> error = process.StandardError.ReadToEndAsync(deadline.Token);
            try
            {
                await process.StandardInput.WriteLineAsync(messages.AsMemory(), deadline.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(deadline.Token);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(TestContext.Current.CancellationToken)
                        .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                }
            }

            string diagnostic = await error;
            Assert.True(process.ExitCode == 0, diagnostic);
            string[] replies = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, replies.Length);
            using JsonDocument reply = JsonDocument.Parse(replies[1]);
            Assert.Equal(2, reply.RootElement.GetProperty("id").GetInt32());
            Assert.True(reply.RootElement.TryGetProperty("result", out JsonElement result), reply.RootElement.GetRawText());
            Assert.False(result.GetProperty("isError").GetBoolean());
            JsonElement content = Assert.Single(result.GetProperty("content").EnumerateArray());
            using JsonDocument status = JsonDocument.Parse(content.GetProperty("text").GetString()!);
            AssertFindings(status.RootElement, "code", "location");
        }
        finally
        {
            if (linked) Directory.Delete(link);
            CliHarness.Delete(scratch);
        }

        static void AssertFindings(JsonElement report, string code, string location)
        {
            JsonElement[] findings = [.. report.GetProperty("findings").EnumerateArray()];
            JsonElement entry = Assert.Single(findings, f => f.GetProperty(code).GetString() == "layout.symlink");
            Assert.Equal("docs/linked", entry.GetProperty(location).GetString());
            Assert.Equal("error", entry.GetProperty("severity").GetString());
            Assert.DoesNotContain("target-only.txt", entry.GetRawText(), StringComparison.Ordinal);
            Assert.Contains(findings, f => f.GetProperty(code).GetString() == "layout.line-endings"
                && f.GetProperty(location).GetString() == "docs/zz.md");
            JsonElement repository = Assert.Single(report.GetProperty("policies").GetProperty("basis").GetProperty("repositories").EnumerateArray());
            Assert.False(repository.GetProperty("complete").GetBoolean());
        }
    }

    [Theory]
    [InlineData("check")]
    [InlineData("status")]
    [InlineData("export")]
    public void DocumentationFifosAreRefusedByPath(string operation)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The fixture requires a POSIX FIFO.");
        string scratch = CliHarness.TempDirectory("estate-docs-fifo");
        string root = Path.Combine(scratch, "clone");
        string archive = Path.Combine(scratch, "export.zip");
        try
        {
            Init(root);
            string docs = Path.Combine(root, "docs");
            Directory.CreateDirectory(docs);
            ProcessResult fifo = Run("mkfifo", Path.Combine(docs, "pipe.md"));
            Assert.Equal(ProcessOutcome.Exited, fifo.Outcome);
            Assert.Equal(0, fifo.ExitCode);

            string[] command = operation switch
            {
                "status" => ["status"],
                "export" => ["estate", "export", "--out", archive],
                _ => ["estate", "check"],
            };
            ProcessResult refused = Run(CliHarness.BuiltExecutable, ["--estate", root, "--json", .. command]);
            Assert.Equal(ProcessOutcome.Exited, refused.Outcome);
            Assert.Equal(2, refused.ExitCode);
            Assert.Empty(refused.StandardOutput);
            Assert.Contains("error: Refusing estate path \"docs/pipe.md\": not a regular file or directory.", refused.StandardError.Split('\n'));
            Assert.False(File.Exists(archive));
        }
        finally
        {
            CliHarness.Delete(scratch);
        }

        static ProcessResult Run(string executable, params string[] arguments)
        {
            var start = new ProcessStartInfo(executable);
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, TimeSpan.FromSeconds(15), cancellationToken: TestContext.Current.CancellationToken);
        }
    }

    private static void Init(string root) =>
        CliHarness.Ok("--estate", root, "estate", "init", "--name", "Example", "--slug", "example",
            "--purpose", "Check the clone boundary.", "--operator-name", "Operator", "--organization", "Example",
            "--commit", new string('a', 40));

    internal static void CreateDirectoryLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        // Junctions require no symbolic-link privilege. Expand the paths inside quotes so spaces
        // and shell metacharacters in fixture directories stay literal.
        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Arguments = "/d /v:off /c mklink /J \"%VERICAIRN_TEST_JUNCTION%\" \"%VERICAIRN_TEST_TARGET%\"",
        };
        RepositoryProgramProbe.Allowlist(start);
        start.Environment["VERICAIRN_TEST_JUNCTION"] = path;
        start.Environment["VERICAIRN_TEST_TARGET"] = target;
        // cmd.exe consumes the raw command line. The contained runner takes an ordinary argument list.
        using Process process = Process.Start(start)!;
        bool exited = process.WaitForExit(TestTiming.HangTimeoutMilliseconds);
        if (!exited)
        {
            process.Kill(entireProcessTree: true);
            Assert.True(process.WaitForExit(TestTiming.HangTimeoutMilliseconds), "The junction fixture could not be stopped.");
        }
        Assert.True(exited, "The junction fixture did not finish.");
        Assert.True(process.ExitCode == 0, "The junction fixture could not create its directory link.");
    }
}
