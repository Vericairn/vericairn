// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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
        byte[] bytes = File.ReadAllBytes(Path.Combine(scratch, file));
        using JsonDocument saved = JsonDocument.Parse(new UTF8Encoding(false, true).GetString(bytes));
        Assert.Equal(JsonValueKind.Array, saved.RootElement.GetProperty("items").ValueKind);
        AssertSuccess(await RunShell(shell, shellPath, scratch, then));
        return save;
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

    private static Task<CliHarness.Outcome> RunCli(string scratch, string[] args)
    {
        ProcessStartInfo start = StartInfo(CliHarness.BuiltExecutable, scratch);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return RunProcess(start);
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

    private static async Task<CliHarness.Outcome> RunProcess(ProcessStartInfo start)
    {
        using Process process = Process.Start(start)!;
        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return new(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }

    private static void AssertSuccess(CliHarness.Outcome result) =>
        Assert.True(result.Code == 0, $"Command exited {result.Code}\n{result.Out}\n{result.Err}");
}
