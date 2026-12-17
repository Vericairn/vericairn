// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Cli;

namespace Vericairn.Cli.Tests;

public sealed class OperatorShellCommandTests
{
    [Theory]
    [InlineData("/h=listing.json")]
    [InlineData("/?=listing.json")]
    [InlineData("-h=listing.json")]
    [InlineData("-helpful.json")]
    [InlineData("@listing.json")]
    [InlineData("=listing.json")]
    [InlineData("--help")]
    [InlineData("--")]
    [InlineData("")]
    public void AttachedPathsReachThePinnedParserAsOptionValues(string path)
    {
        var root = new RootCommand();
        var group = new Command("operator");
        var act = new Command("act");
        root.Subcommands.Add(group);
        group.Subcommands.Add(act);
        var from = new Option<string>("--from");
        var output = new Option<string>("--out");
        act.Options.Add(from);
        act.Options.Add(output);
        var encoding = OperatorShellCommand.AddEncodingOption(act, from, output);

        foreach (bool windows in new[] { false, true })
        {
            string source = Word(from);
            string destination = Word(output);
            var parsed = root.Parse(["operator", "act", source, destination, "--encoded-args"]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(path, OperatorShellCommand.Decode(parsed.GetValue(from), parsed.GetValue(encoding)));
            Assert.Equal(path, OperatorShellCommand.Decode(parsed.GetValue(output), parsed.GetValue(encoding)));

            string Word(Option<string> option)
            {
                string rendered = OperatorShellCommand.QuoteOption(option.Name, path, windows, out _);
                // These inputs have no embedded quotes. Remove the surrounding shell quotes to get native argv.
                if (rendered[0] is '\'' or '"') rendered = rendered[1..^1];
                Assert.StartsWith(option.Name + "=", rendered, StringComparison.Ordinal);
                return rendered;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedUnicodeWithOrWithoutAnEncodingTriggerCannotBeRendered(bool control)
    {
        string value = "dismissal " + (char)0xd800 + (control ? "\n" : string.Empty);
        var command = new OperatorShellCommand(null, "act");
        command.Option("--dismiss", value);

        Assert.Contains("usable Unicode text", command.TryRender(out string line), StringComparison.Ordinal);
        Assert.Empty(line);
    }

    [Fact]
    public void PosixWordBudgetIncludesTheEncodedBytesAndTerminator()
    {
        const string value = "close:STEP-1=";
        const int wordLimit = 128;
        string userWord = value + new string('a', 99) + "\n";
        string renderedWord = OperatorShellCommand.QuoteOption("--dismiss", userWord, windows: false, out bool encoded);

        Assert.True(encoded);
        Assert.True(OperatorShellCommand.FitsPosix([userWord], 4096, wordLimit, 0));
        Assert.False(OperatorShellCommand.FitsPosix([renderedWord], 4096, wordLimit, 0));
        Assert.True(OperatorShellCommand.FitsPosix([new string('a', wordLimit - 1)], 4096, wordLimit, 0));
        Assert.False(OperatorShellCommand.FitsPosix([new string('a', wordLimit)], 4096, wordLimit, 0));
    }

    [Fact]
    public void PosixAggregateBudgetCountsMultibyteWordsAlongsideTheEnvironmentAndPointers()
    {
        string[] words = ["vericairn", "operator", "act", "'--dismiss=request:1=理由'", "'--dismiss=request:2=理由'"];
        const int environment = 41;
        int required = System.Text.Encoding.UTF8.GetByteCount(string.Join(' ', words)) + 1
            + environment + (words.Length + 2) * IntPtr.Size;

        Assert.True(OperatorShellCommand.FitsPosix(words, required, required, environment));
        Assert.False(OperatorShellCommand.FitsPosix(words, required - 1, required, environment));
    }

    [Fact]
    public void PosixRendererWithholdsACommandWithAnOversizedNativeWord()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This test uses the host's POSIX exec limits.");
        int length = OperatingSystem.IsLinux() ? 26 * Environment.SystemPageSize : 1024 * 1024;
        var command = new OperatorShellCommand(null, "act");
        command.Option("--dismiss", new string('a', length) + "\n");

        Assert.Contains("argument size limit", command.TryRender(out string line), StringComparison.Ordinal);
        Assert.Empty(line);
    }
}
