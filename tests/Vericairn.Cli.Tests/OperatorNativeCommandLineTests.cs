// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class OperatorNativeCommandLineTests
{
    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public Task PrintedSaveThenActWritesUtf8AndSignsFromIt(string shell) =>
        ReplayStaleListing(shell, "act", "act listing.json");

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public Task PrintedSaveThenCloseWritesUtf8AndSignsFromIt(string shell) =>
        ReplayStaleListing(shell, "close", "close listing.json");

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public async Task PrintedSavePairsReuseBinaryLiteralFilename(string shell)
    {
        await ReplayStaleListing(shell, "act", "0b1010");
        await ReplayStaleListing(shell, "close", "0b1010");
    }

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public async Task PrintedSavePairsPreserveFormatCharactersInListingFilename(string shell)
    {
        await ReplayStaleListing(shell, "act", "file\u202E name.json");
        await ReplayStaleListing(shell, "close", "file\u202E name.json");
    }

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public Task PrintedDismissalPreservesTrailingBackslashesInReasonAndEstate(string shell) =>
        ReplayDismissal(shell, "The \"Old Work\" folder is archived\\", repeatedSeparators: true);

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public Task PrintedDismissalPreservesControlAndFormatCharactersInReason(string shell) =>
        ReplayDismissal(shell, "Read\u0007 the revised\u202E request.\n");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsReplayMeasuresTheEncodedCommand(bool cjk)
    {
        string[] values = LongDismissals("first", cjk ? null : "second");
        const string prefix = "vericairn operator act --ready --by operator --from listing.json";
        string original = prefix + string.Concat(values.Select(value => " --dismiss \"" + value + "\""));
        string rendered = prefix + string.Concat(values.Select(value => " --dismiss " + OperatorShellCommand.Quote(value, true, out _)))
            + " --encoded-args";
        Assert.True(original.Length <= 8191);
        Assert.True(rendered.Length > 8191);

        const string save = "vericairn operator act --ready --json --out listing.json";
        string refusal = OperatorCommandLines.Run([$"{save}\nthen: {rendered}"], windows: true);

        Assert.Contains("8,191", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(rendered, refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(save, refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Windows PowerShell 5.1", false)]
    [InlineData("Windows PowerShell 5.1", true)]
    [InlineData("PowerShell 7", false)]
    [InlineData("PowerShell 7", true)]
    [InlineData("cmd", false)]
    [InlineData("cmd", true)]
    public async Task OversizedWindowsReplayAsksForTheDismissalInput(string shell, bool cjk)
    {
        string shellPath = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            RecordEnvelope first = OperatorActTests.Request(fixture, "action");
            string? second = cjk ? null : OperatorActTests.Request(fixture, "action").Id;
            string[] dismissals = [.. LongDismissals(first.Id, second).SelectMany(value => new[] { "--dismiss", value })];
            int count = fixture.Estate.Load().Records.Count;

            CliHarness.Outcome refusal = await RunCli(scratch, ["--estate", fixture.Estate.Root, "operator", "act",
                "--ready", "--by", fixture.Estate.OperatorId, .. dismissals]);

            Assert.Equal(2, refusal.Code);
            Assert.Contains("8,191", refusal.Err, StringComparison.Ordinal);
            Assert.Contains("supply the full original values", refusal.Err, StringComparison.Ordinal);
            string listing = ReadOnlyRetry(refusal.Err, "act");
            Assert.True(listing.Length <= 8191);
            AssertSuccess(await RunShell(shell, shellPath, scratch, listing));
            Assert.Equal(count, fixture.Estate.Load().Records.Count);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public async Task PrintedRetryFromStdinSavesAndSignsFromAFile(string shell)
    {
        await ReplayStdin(shell, "act");
        await ReplayStdin(shell, "close");
    }

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public async Task LegacyUtf16ListingPrintsAReadOnlyUtf8Refresh(string shell)
    {
        await RefreshUtf16Listing(shell, "act");
        await RefreshUtf16Listing(shell, "close");
    }

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public async Task MalformedDismissalsOnlyReplayTheListing(string shell)
    {
        string shellPath = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            RecordEnvelope request = OperatorActTests.Request(fixture, "action");
            string[] prefix = ListingCommand(fixture, "act");
            string path = "listing.json";
            AssertSuccess(await RunCli(scratch, [.. prefix, "--json", "--out", path]));
            int count = fixture.Estate.Load().Records.Count;
            foreach ((string malformed, string missing) in new[] { ("=missing item", "Supply the request item id"),
                ($"request:{request.Id}=", "Supply a dismissal reason") })
            {
                CliHarness.Outcome refusal = await RunCli(scratch, [.. prefix, "--all", "--by", fixture.Estate.OperatorId,
                    "--dismiss", malformed, "--from", path]);

                Assert.Equal(2, refusal.Code);
                Assert.Contains(missing, refusal.Err, StringComparison.Ordinal);
                AssertSuccess(await RunShell(shell, shellPath, scratch, ReadOnlyRetry(refusal.Err, "act")));
                Assert.Equal(count, fixture.Estate.Load().Records.Count);
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Theory]
    [InlineData("Windows PowerShell 5.1")]
    [InlineData("PowerShell 7")]
    [InlineData("cmd")]
    [InlineData("POSIX sh")]
    public async Task IneligibleCloseSignerOnlyReplaysTheListing(string shell)
    {
        string shellPath = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            fixture.Add("STEP-1");
            int count = fixture.Estate.Load().Records.Count;

            CliHarness.Outcome refusal = await RunCli(scratch, [.. ListingCommand(fixture, "close"),
                "--all", "--select", "STEP-1", "--by", fixture.Estate.BuilderId]);

            Assert.Equal(2, refusal.Code);
            Assert.Contains("Choose an eligible operator with --by", refusal.Err, StringComparison.Ordinal);
            AssertSuccess(await RunShell(shell, shellPath, scratch, ReadOnlyRetry(refusal.Err, "close")));
            Assert.Equal(count, fixture.Estate.Load().Records.Count);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Theory]
    [InlineData("act")]
    [InlineData("close")]
    public async Task InvalidEncodedArgumentsAreRefusedBeforeReplacingListing(string verb)
    {
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            fixture.Add("STEP-1");
            int count = fixture.Estate.Load().Records.Count;
            string path = Path.Combine(scratch, "old listing.json");
            byte[] old = [0xff, 0xfe, 0x5b, 0x00];
            File.WriteAllBytes(path, old);
            foreach (string encoded in new[] { "utf8:not+base64!", "utf8:" + Convert.ToBase64String([0xc3, 0x28]) })
            {
                CliHarness.Outcome refusal = await RunCli(scratch, [.. ListingCommand(fixture, verb),
                    "--by", encoded, "--encoded-args", "--out", path]);

                Assert.Equal(1, refusal.Code);
                Assert.Contains("Invalid UTF-8 argument for --by.", refusal.Err, StringComparison.Ordinal);
                Assert.Equal(old, File.ReadAllBytes(path));
                Assert.Equal(count, fixture.Estate.Load().Records.Count);
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Theory]
    [InlineData("act")]
    [InlineData("close")]
    public async Task SelectionWithOutLeavesTheOldListingAndEstateUntouched(string verb)
    {
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            fixture.Add("STEP-1");
            string[] prefix = ListingCommand(fixture, verb);
            string path = Path.Combine(scratch, "old listing.json");
            AssertSuccess(await RunCli(scratch, [.. prefix, "--json", "--out", path]));
            byte[] old = File.ReadAllBytes(path);
            int count = fixture.Estate.Load().Records.Count;

            CliHarness.Outcome refusal = await RunCli(scratch, [.. prefix, "--select", "STEP-1", "--by",
                fixture.Estate.OperatorId, "--from", path, "--out", path]);

            Assert.Equal(2, refusal.Code);
            Assert.Contains("Use --out to save a listing", refusal.Err, StringComparison.Ordinal);
            Assert.Equal(old, File.ReadAllBytes(path));
            Assert.Equal(count, fixture.Estate.Load().Records.Count);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Theory]
    [InlineData("act")]
    [InlineData("close")]
    public async Task ListingWriteFailureLeavesTheOldBytesAndEstateUntouched(string verb)
    {
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            fixture.Add("STEP-1");
            string[] prefix = ListingCommand(fixture, verb);
            // A directory at the destination makes replacement fail after the new listing has been staged.
            string destination = Path.Combine(scratch, "listing.json");
            Directory.CreateDirectory(destination);
            string path = Path.Combine(destination, "previous.json");
            AssertSuccess(await RunCli(scratch, [.. prefix, "--json", "--out", path]));
            byte[] old = File.ReadAllBytes(path);
            int count = fixture.Estate.Load().Records.Count;

            CliHarness.Outcome refusal = await RunCli(scratch, [.. prefix, "--json", "--out", destination]);

            Assert.Equal(2, refusal.Code);
            Assert.Contains("Could not save the listing", refusal.Err, StringComparison.Ordinal);
            Assert.Equal(old, File.ReadAllBytes(path));
            Assert.Empty(Directory.EnumerateFiles(scratch, "*.tmp"));
            Assert.Equal(count, fixture.Estate.Load().Records.Count);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Theory]
    [InlineData("act")]
    [InlineData("close")]
    public async Task WindowsReplacementFailurePreservesTheLockedListing(string verb)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "This case verifies Windows file replacement while the prior listing is open.");
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            fixture.Add("STEP-1");
            string[] prefix = ListingCommand(fixture, verb);
            string path = Path.Combine(scratch, "old listing.json");
            AssertSuccess(await RunCli(scratch, [.. prefix, "--json", "--out", path]));
            byte[] old = File.ReadAllBytes(path);
            int count = fixture.Estate.Load().Records.Count;

            // The open reader allows a second reader but denies the delete sharing needed for replacement.
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                CliHarness.Outcome refusal = await RunCli(scratch, [.. prefix, "--json", "--out", path]);

                Assert.Equal(2, refusal.Code);
                Assert.Contains("Could not save the listing", refusal.Err, StringComparison.Ordinal);
                Assert.Equal(old, File.ReadAllBytes(path));
                Assert.Empty(Directory.EnumerateFiles(scratch, "*.tmp"));
                Assert.Equal(count, fixture.Estate.Load().Records.Count);
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    internal static async Task<CliHarness.Outcome> RunPrinted(string command)
    {
        string shell = OperatingSystem.IsWindows() ? "Windows PowerShell 5.1" : "POSIX sh";
        string path = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            return await RunShell(shell, path, scratch, command);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    private static string[] LongDismissals(string first, string? second) => second is null
        ? [$"request:{first}={new string('文', 2999)}\u202E"]
        : [$"request:{first}={new string('a', 3499)}$", $"request:{second}={new string('b', 3499)}$"];

    private static string[] ListingCommand(OperatorCloseFixture fixture, string verb) => verb == "act"
        ? ["--estate", fixture.Estate.Root, "operator", "act", "--ready"]
        : ["--estate", fixture.Estate.Root, "operator", "close"];

    private static async Task ReplayStdin(string shell, string verb)
    {
        string shellPath = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            var step = fixture.Add("STEP-1");
            string[] prefix = ListingCommand(fixture, verb);
            CliHarness.Outcome listing = await RunCli(scratch, [.. prefix, "--json"]);
            AssertSuccess(listing);
            int count = fixture.Estate.Load().Records.Count;
            // Act needs --ready. Close needs --by. The original listing for both requests is on stdin.
            string[] request = verb == "act"
                ? [.. prefix[..^1], "--by", fixture.Estate.OperatorId, "--select", "STEP-1", "--from", "-"]
                : [.. prefix, "--select", "STEP-1", "--from", "-"];

            CliHarness.Outcome refusal = await RunCli(scratch, request, listing.Out);

            Assert.Equal(2, refusal.Code);
            Assert.Equal(count, fixture.Estate.Load().Records.Count);
            Assert.DoesNotContain(" --from -", refusal.Err, StringComparison.Ordinal);
            await ReplayPair(shell, shellPath, scratch, refusal.Err, verb == "act" ? "listing.json" : "closing.json");
            Assert.Equal(step.Result.Id, Assert.Single(fixture.Estate.Load().OfType("acceptance")).Subject!.Id);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    private static async Task RefreshUtf16Listing(string shell, string verb)
    {
        string shellPath = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            fixture.Add("STEP-1");
            string[] prefix = ListingCommand(fixture, verb);
            CliHarness.Outcome listing = await RunCli(scratch, [.. prefix, "--json"]);
            AssertSuccess(listing);
            string oldPath = Path.Combine(scratch, "legacy listing.json");
            File.WriteAllText(oldPath, listing.Out, Encoding.Unicode);
            byte[] old = File.ReadAllBytes(oldPath);
            int count = fixture.Estate.Load().Records.Count;

            CliHarness.Outcome refusal = await RunCli(scratch, [.. prefix, "--select", "STEP-1",
                "--by", fixture.Estate.OperatorId, "--from", oldPath]);

            Assert.Equal(2, refusal.Code);
            Assert.Equal(count, fixture.Estate.Load().Records.Count);
            string refresh = ReadOnlyRetry(refusal.Err, verb);
            Assert.Contains(" --json --out ", refresh, StringComparison.Ordinal);
            AssertSuccess(await RunShell(shell, shellPath, scratch, refresh));
            AssertUtf8Listing(Path.Combine(scratch, verb == "act" ? "listing.json" : "closing.json"));
            Assert.Equal(old, File.ReadAllBytes(oldPath));
            Assert.Equal(count, fixture.Estate.Load().Records.Count);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    private static string ReadOnlyRetry(string refusal, string verb)
    {
        string[] lines = refusal.ReplaceLineEndings("\n").Split('\n');
        Assert.DoesNotContain(lines, line => line.TrimStart().StartsWith("then: ", StringComparison.Ordinal)
            || line.TrimStart().StartsWith("or: ", StringComparison.Ordinal));
        string command = Assert.Single(lines, line => line.StartsWith("Run: ", StringComparison.Ordinal))["Run: ".Length..];
        Assert.Contains(" operator " + verb, command, StringComparison.Ordinal);
        foreach (string option in new[] { "--all", "--select", "--dismiss", "--from" })
            Assert.DoesNotContain(" " + option, command, StringComparison.Ordinal);
        return command;
    }

    private static async Task ReplayStaleListing(string shell, string verb, string file)
    {
        string shellPath = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            var step = fixture.Add("STEP-1");
            string[] command = verb == "act" ? ["operator", "act", "--ready"] : ["operator", "close"];
            string[] prefix = ["--estate", fixture.Estate.Root, .. command];
            CliHarness.Outcome listing = await RunCli(scratch, [.. prefix, "--json"]);
            AssertSuccess(listing);
            string listingPath = Path.Combine(scratch, file);
            File.WriteAllText(listingPath, listing.Out);
            byte[] before = File.ReadAllBytes(listingPath);
            fixture.Review(step.Result, supersedes: step.Review.Id);

            CliHarness.Outcome refusal = await RunCli(scratch,
                [.. prefix, "--select", "STEP-1", "--by", fixture.Estate.OperatorId, "--from", file]);

            Assert.Equal(1, refusal.Code);
            Assert.Empty(fixture.Estate.Load().OfType("acceptance"));
            string save = await ReplayPair(shell, shellPath, scratch, refusal.Err, file);
            Assert.False(before.AsSpan().SequenceEqual(File.ReadAllBytes(listingPath)), "The exact listing path still holds the stale listing.");
            Assert.Contains(" --json --out ", save, StringComparison.Ordinal);
            if (file == "0b1010") Assert.False(File.Exists(Path.Combine(scratch, "10")));
            Assert.Equal(step.Result.Id, Assert.Single(fixture.Estate.Load().OfType("acceptance")).Subject!.Id);
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    private static async Task ReplayDismissal(string shell, string reason, bool repeatedSeparators = false)
    {
        string shellPath = FindShell(shell);
        string scratch = CliHarness.TempDirectory("operator-shell");
        string? clone = null;
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new OperatorCloseFixture();
            RecordEnvelope request = OperatorActTests.Request(fixture, "action");
            clone = CliHarness.Clone(fixture.Estate.Root, "operator shell estate");
            string estate = repeatedSeparators ? clone + new string(Path.DirectorySeparatorChar, 3) : clone;

            // Put the original values straight into argv to isolate the shell's handling of the printed correction.
            CliHarness.Outcome refusal = await RunCli(scratch, ["--estate", estate, "operator", "act", "--ready",
                "--by", fixture.Estate.OperatorId, "--dismiss", "request:" + request.Id + "=" + reason]);

            Assert.Equal(2, refusal.Code);
            Assert.Empty(EstateLoader.Load(clone).OfType("operator-request-close"));
            await ReplayPair(shell, shellPath, scratch, refusal.Err, "listing.json");
            RecordEnvelope dismissal = Assert.Single(EstateLoader.Load(clone).OfType("operator-request-close"));
            Assert.Equal(request.Id, dismissal.Subject!.Id);
            Assert.Equal(reason, EstateModel.BodyString(dismissal, "reason"));
            // Either path would open the same directory. Check the transported value as well as the successful dismissal.
            if (repeatedSeparators)
            {
                string argument = OperatingSystem.IsWindows()
                    ? "utf8:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(estate))
                    : "'" + estate.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
                Assert.Contains("--estate " + argument + " operator act", refusal.Err, StringComparison.Ordinal);
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
            if (clone is not null) CliHarness.Delete(clone);
        }
    }

    private static async Task<string> ReplayPair(string shell, string shellPath, string scratch, string refusal, string file)
    {
        string[] lines = refusal.ReplaceLineEndings("\n").Split('\n');
        string save = Assert.Single(lines, line => line.StartsWith("Run: ", StringComparison.Ordinal))["Run: ".Length..];
        string then = Assert.Single(lines, line => line.StartsWith("then: ", StringComparison.Ordinal))["then: ".Length..];
        AssertSuccess(await RunShell(shell, shellPath, scratch, save));
        AssertUtf8Listing(Path.Combine(scratch, file));
        AssertSuccess(await RunShell(shell, shellPath, scratch, then));
        return save;
    }

    private static void AssertUtf8Listing(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using JsonDocument saved = JsonDocument.Parse(new UTF8Encoding(false, true).GetString(bytes));
        Assert.Equal(JsonValueKind.Array, saved.RootElement.GetProperty("items").ValueKind);
    }

    private static string FindShell(string shell)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() == (shell == "POSIX sh"),
            shell == "POSIX sh" ? "This case exercises a POSIX shell." : $"This case exercises {shell} on Windows.");
        string? path = shell switch
        {
            "Windows PowerShell 5.1" => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            "PowerShell 7" => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(folder => Path.Combine(folder.Trim('"'), "pwsh.exe"))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"))
                .FirstOrDefault(File.Exists),
            "cmd" => Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            _ => "/bin/sh",
        };
        Assert.SkipWhen(!File.Exists(path), $"{shell} is unavailable on this machine.");
        return path!;
    }

    private static async Task<CliHarness.Outcome> RunShell(string shell, string shellPath, string scratch, string command)
    {
        ProcessStartInfo start = StartInfo(shellPath, scratch);
        if (shell == "POSIX sh")
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command);
        }
        else if (shell == "cmd")
        {
            // /s removes the outer quotes. The printed command inside them keeps its own quotes verbatim.
            start.Arguments = "/d /v:off /s /c \"" + command + "\"";
        }
        else
        {
            string version = shell == "PowerShell 7" ? "$PSVersionTable.PSVersion.Major -eq 7"
                : "$PSVersionTable.PSVersion.Major -eq 5 -and $PSVersionTable.PSVersion.Minor -eq 1";
            string script = $"if (!({version})) {{ exit 222 }}\n[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)\n"
                + command + "\nexit $LASTEXITCODE";
            foreach (string word in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
                start.ArgumentList.Add(word);
        }
        CliHarness.Outcome ran = await RunProcess(start);
        Assert.SkipWhen(ran.Code == 222, $"The installed shell is a different version from {shell}.");
        return ran;
    }

    private static Task<CliHarness.Outcome> RunCli(string scratch, string[] args, string? input = null)
    {
        ProcessStartInfo start = StartInfo(CliHarness.BuiltExecutable, scratch);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return RunProcess(start, input);
    }

    private static ProcessStartInfo StartInfo(string executable, string scratch)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = scratch,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment.Clear();
        foreach (string name in new[] { "SystemRoot", "windir", "ComSpec", "PATHEXT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64" })
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        start.Environment["PATH"] = Path.GetDirectoryName(CliHarness.BuiltExecutable) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["DOTNET_ROOT"] = Environment.GetEnvironmentVariable("DOTNET_ROOT")
            ?? Directory.GetParent(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))!.Parent!.Parent!.FullName;
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        start.Environment["TMPDIR"] = start.Environment["TMP"] = start.Environment["TEMP"] = scratch;
        start.Environment["VERICAIRN_OPERATOR_SHELL_TEST"] = "fixture";
        start.Environment[VericairnHome.EnvironmentVariable] = VericairnHome.Path();
        CliChildCustody.Isolate(start, startupHook: false);
        return start;
    }

    private static async Task<CliHarness.Outcome> RunProcess(ProcessStartInfo start, string? input = null)
    {
        using Process process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            if (input is not null) await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            return new(process.ExitCode, await output, await error);
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }

    private static void AssertSuccess(CliHarness.Outcome result) =>
        Assert.True(result.Code == 0, $"Command exited {result.Code}\n{result.Out}\n{result.Err}");
}
