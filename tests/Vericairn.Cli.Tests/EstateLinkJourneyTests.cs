// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.IO.Compression;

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
            CliHarness.Ok("--estate", root, "estate", "init", "--name", "Example", "--slug", "example",
                "--purpose", "Check the clone boundary.", "--operator-name", "Operator", "--organization", "Example",
                "--commit", new string('a', 40));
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

    internal static void CreateDirectoryLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        var start = new ProcessStartInfo("cmd.exe") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "/d", "/c", "mklink", "/J", path, target }) start.ArgumentList.Add(arg);
        using Process process = Process.Start(start)!;
        string diagnostic = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 && (diagnostic.Contains("privilege", StringComparison.OrdinalIgnoreCase)
            || diagnostic.Contains("access is denied", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Skip("This Windows account lacks the permission to create a directory junction.");
        }
        Assert.True(process.ExitCode == 0, diagnostic);
    }
}
