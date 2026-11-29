// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.IO.Compression;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class EstatePortabilityNameTests
{
    [Theory]
    [InlineData("meeting 10:30.md")]
    [InlineData("meeting\\notes.md")]
    public void CheckWarnsAndExportPreservesLiteralPosixNames(string name)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The fixture uses names that are literal on POSIX filesystems.");
        string scratch = CliHarness.TempDirectory("estate-posix-names");
        string root = Path.Combine(scratch, "clone");
        string archive = Path.Combine(scratch, "export.zip");
        const string content = "# Meeting notes\n";
        try
        {
            CliHarness.Ok("--estate", root, "estate", "init", "--name", "Example", "--slug", "example",
                "--purpose", "Keep working filenames.", "--operator-name", "Operator", "--organization", "Example",
                "--commit", new string('a', 40));
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            File.WriteAllText(Path.Combine(root, "docs", name), content);

            CliHarness.Outcome check = CliHarness.Ok("--estate", root, "estate", "check");
            Assert.Contains("WARNING writing.source-unavailable", check.Out, StringComparison.Ordinal);

            CliHarness.Ok("--estate", root, "estate", "export", "--out", archive);
            using ZipArchive zip = ZipFile.OpenRead(archive);
            ZipArchiveEntry entry = Assert.Single(zip.Entries, candidate => candidate.FullName == "docs/" + name);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal(content, reader.ReadToEnd());
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }
}
