// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub.Releases;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Tests;

/// <summary>Runs the return steps that an upgrade prints, exactly as they stand, on an estate that the test makes (FIX-252).</summary>
internal static partial class UpgradeReturnFixture
{
    internal const string Resource = """{"kind":"service","name":"NAME","role":"A return test service.","location":{"url":"https://example.invalid/site"},"visibility":"public"}""";

    internal static RecordWritten WriteWorkOrder(EstateService estate, string op, string key)
    {
        JsonObject body = new()
        {
            ["key"] = key, ["kind"] = "ordinary", ["title"] = "Return test work",
            ["intent"] = "Test record custody.", ["scope"] = new JsonArray("Test the returned estate."),
            ["exitQuestion"] = "Can the earlier estate open and write?",
            ["inputs"] = new JsonArray(), ["deliverables"] = new JsonArray("A test result."),
        };
        WriteOutcome written = estate.NewRecord(new("work-order", op, PolicyFixture.Element(body)));
        Assert.True(written.Ok, written.Problem?.Message);
        return written.Written!;
    }

    internal static async Task<ReturnShell> InitRepository(string root, string? estateRoot = null)
    {
        TestPrerequisites.RequireGit();
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "core.autocrlf", "false");
        await Git(root, "config", "commit.gpgsign", "false");
        await KeepObjects(root);
        return new ReturnShell(Path.Combine(root, ".git", "return-fixture"), estateRoot ?? root);
    }

    // Windows PowerShell needs about half a minute for each run of the printed return, and a hosted job has an hour.
    internal static void OnWindowsRunOnly(bool row) => Assert.SkipWhen(OperatingSystem.IsWindows() && !row,
        "Windows runs one row for each kind of printed command. Its other rows run the same commands on another history.");

    // Git can repack a repository in the background after a commit, while a test reads or writes its objects.
    internal static async Task KeepObjects(string repository)
    {
        await Git(repository, "config", "maintenance.auto", "false");
        await Git(repository, "config", "gc.auto", "0");
    }

    internal static async Task CommitPaths(string root, string message, params string[] paths)
    {
        await Git(root, ["add", "--", .. paths]);
        await Git(root, ["commit", "-q", "-m", message, "--only", "--", .. paths]);
    }

    internal static RecordWritten Pin(string root, string op, string path)
    {
        using EstateService estate = EstateService.Open(root);
        DocumentPinResponse pin = estate.DocumentPin(new(path, op, "Pin the guide."));
        Assert.True(pin.Ok, pin.Problem?.Message);
        return pin.Written!;
    }

    internal static UpgradeReturn Upgrade(string root, string op, bool check, string? historyMemory = null)
    {
        using var releases = new PublishedReleaseFixture();
        using var client = new HttpClient(releases);
        using EstateService service = EstateService.OpenForUpgrade(root);
        service.HistoryMemoryHome = historyMemory;
        service.DependencyBuild = releases.Build;
        service.DependencyPlatform = "linux-x64";
        service.Providers = new ProviderRegistry { VericairnReleases = new GitHubReleaseSource(client) };
        service.Providers.Register(new GitCommandAdapter());
        (UpgradeResponse? response, Problem? problem) = service.Upgrade(new(PublishedReleaseFixture.Version, op, check) { OneWay = true });
        Assert.Null(problem);
        Assert.Equal(!check, response!.Applied);
        return response.Return!;
    }

    internal static RecordWritten Write(EstateService service, string op, string name)
    {
        WriteOutcome outcome = service.NewRecord(new NewRecordRequest("resource", op, RunEstate.Json(Resource.Replace("NAME", name, StringComparison.Ordinal))));
        Assert.True(outcome.Ok, outcome.Problem?.Message);
        return outcome.Written!;
    }

    internal static async Task<string> ReadRecord(string root, string commit, string path)
    {
        string bytes = await Git(root, "show", $"{commit}:{path}");
        using JsonDocument record = JsonDocument.Parse(bytes);
        return record.RootElement.GetProperty("id").GetString()!;
    }

    internal static async Task Commit(string root, string message, params string[] paths)
    {
        await Git(root, ["add", "-A", .. paths.Where(path => Path.Exists(Path.Combine(root, path)))]);
        await Git(root, "commit", "-q", "-m", message);
    }

    internal static Task<string> Git(string root, params string[] args) => Run(root, "git",
        ["-c", "core.autocrlf=false", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", .. args]);

    internal static void AssertRefusalNames(string name, ProcessResult refusal, bool fileSystemPath = false)
    {
        string message = refusal.Output + refusal.Error;
        if (OperatingSystem.IsWindows())
        {
            // Windows PowerShell can wrap a path at a space. Join-Path can also print native separators.
            message = Regex.Replace(message, @"[ \t]*\r?\n[ \t]*", " ");
            if (fileSystemPath)
                message = message.Replace('\\', '/');
        }
        Assert.Contains(name, message, StringComparison.Ordinal);
    }

    internal sealed record ProcessResult(int ExitCode, string Output, string Error);

    private static async Task<string> Run(string root, string program, string[] args)
    {
        ProcessResult result = await RunProcess(root, program, args);
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output.Trim();
    }

    internal static async Task<ProcessResult> RunProcess(string root, string program, string[] args, string? input = null, string? tools = null,
        IReadOnlyDictionary<string, string>? variables = null)
    {
        var info = new ProcessStartInfo(program)
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = input is not null, CreateNoWindow = true,
        };
        foreach (string argument in args) info.ArgumentList.Add(argument);
        RepositoryProgramProbe.Allowlist(info);
        if (OperatingSystem.IsWindows())
        {
            // Windows PowerShell keeps its list of the machine's modules here. Without the list, it can read every module at each start.
            foreach (string name in new[] { "PSModuleAnalysisCachePath", "LOCALAPPDATA" })
                if (Environment.GetEnvironmentVariable(name) is { } value) info.Environment[name] = value;
        }
        if (tools is not null) info.Environment["PATH"] = tools + Path.PathSeparator + info.Environment["PATH"];
        info.Environment["GIT_AUTHOR_NAME"] = "Test";
        info.Environment["GIT_AUTHOR_EMAIL"] = "test@example.invalid";
        info.Environment["GIT_COMMITTER_NAME"] = "Test";
        info.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        foreach ((string name, string value) in variables ?? new Dictionary<string, string>()) info.Environment[name] = value;
        using Process process = Process.Start(info)!;
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellation);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteLineAsync(input);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(cancellation).WaitAsync(TestTiming.HangTimeout, cancellation);
            await Task.WhenAll(output, error).WaitAsync(TestTiming.HangTimeout, cancellation);
            return new ProcessResult(process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    internal sealed class FileMigration : IRecordFormatMigration
    {
        internal const string ExistingFile = "operator notes.txt";
        internal const string NewFile = "docs/new directory/new upgrade file.txt";

        internal static byte[] UpdatedBytes => "Notes rewritten by the upgrade.\n"u8.ToArray();
        internal static byte[] CreatedBytes => "A file added by the upgrade.\n"u8.ToArray();

        public string Name => "stage-upgrade-return-files";
        public long FromFormat => 2;
        public long ToFormat => 3;
        internal int Applied { get; private set; }

        public void Apply(MigrationContext context)
        {
            Applied++;
            context.Stage(ExistingFile, UpdatedBytes);
            context.Stage(NewFile, CreatedBytes);
        }
    }

    internal sealed class ReturnShell
    {
        private readonly string tools;
        private readonly string root;
        private readonly string previous;

        /// <summary>What the person's own environment adds for the printed steps, such as the file of their Git settings.</summary>
        internal Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal);

        internal ReturnShell(string folder, string root, bool bootstrapOnly = false)
        {
            this.root = root;
            tools = Path.Combine(folder, "fixture commands");
            Directory.CreateDirectory(tools);
            // The shell reads the printed commands verbatim. Only the two runtime launches are stand-ins;
            // each test opens the restored estate with the earlier reader and exercises a real write below.
            if (OperatingSystem.IsWindows())
            {
                const string launcher = "@echo off\r\nif not exist \"%~2\\estate\\manifest.json\" exit /b 1\r\n";
                File.WriteAllText(Path.Combine(tools, "vericairn.cmd"), bootstrapOnly
                    ? "@echo off\r\necho Bootstrap must stop the runtime. 1>&2\r\nexit /b 1\r\n"
                    : launcher + "if not \"%~3 %~4\"==\"runtime stop\" exit /b 1\r\n");
                previous = Path.Combine(tools, "previous vericairn.cmd");
                File.WriteAllText(previous, launcher + "if \"%~3 %~4\"==\"estate check\" exit /b 0\r\nif not \"%~3 %~4\"==\"runtime start\" exit /b 1\r\n");
                File.WriteAllText(Path.Combine(root, "bootstrap.ps1"),
                    "if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'estate/manifest.json'))) { exit 1 }\n"
                    + "if (($args -join ' ') -notin @('runtime start', 'runtime stop', 'estate check')) { throw 'Unexpected bootstrap arguments.' }\nexit 0\n");
            }
            else
            {
                const string launcher = "#!/bin/sh\n[ -f \"$2/estate/manifest.json\" ] || exit 1\n";
                WriteExecutable(Path.Combine(tools, "vericairn"), bootstrapOnly
                    ? "#!/bin/sh\nprintf '%s\\n' 'Bootstrap must stop the runtime.' >&2\nexit 1\n"
                    : launcher + "[ \"$3 $4\" = 'runtime stop' ]\n");
                previous = Path.Combine(tools, "previous vericairn");
                WriteExecutable(previous, launcher + "[ \"$3 $4\" = 'runtime start' ] || [ \"$3 $4\" = 'estate check' ]\n");
                WriteExecutable(Path.Combine(root, "bootstrap"),
                    "#!/bin/sh\n[ -f estate/manifest.json ] || exit 1\ncase \"$*\" in 'runtime start'|'runtime stop'|'estate check') exit 0 ;; esac\nexit 1\n");
            }
        }

        internal async Task Follow(UpgradeReturn instructions, string? earlierFiles = null, string? upgradeCommit = null,
            string? wantedRecord = null, string? wantedPage = null)
        {
            ProcessResult result = await RunReturn(instructions, earlierFiles, upgradeCommit, wantedRecord, wantedPage);
            Assert.True(result.ExitCode == 0, result.Error + result.Output);
        }

        internal async Task<ProcessResult> RunReturn(UpgradeReturn instructions, string? earlierFiles = null,
            string? upgradeCommit = null, string? wantedRecord = null, string? wantedPage = null,
            Func<string, bool>? throughStep = null, string? stopBefore = null)
        {
            var mandatory = new List<string>();
            bool reachedStep = throughStep is null;
            foreach (string step in instructions.Steps.Where(step => !Optional(step)))
            {
                mandatory.AddRange(Commands(step));
                if (throughStep?.Invoke(step) == true)
                {
                    reachedStep = true;
                    break;
                }
            }
            Assert.True(reachedStep, "The printed steps do not separate the requested return phase.");
            if (stopBefore is not null)
            {
                int stop = mandatory.FindIndex(line => line.StartsWith(stopBefore, StringComparison.Ordinal));
                Assert.True(stop > 0, "The printed steps have no line that starts with " + stopBefore);
                mandatory.RemoveRange(stop, mandatory.Count - stop);
                mandatory.Add("exit 1");
            }
            Assert.NotEmpty(mandatory);
            UpgradeRestorePoint point = instructions.RestorePoint!;
            var input = new List<string> { point.Directory };
            if (earlierFiles is not null) input.Add(earlierFiles);
            if (instructions.Steps.Any(step => step.Contains("Full upgrade commit ID", StringComparison.Ordinal)))
                input.Add(upgradeCommit ?? string.Empty);
            if (instructions.Steps.Any(step => step.StartsWith("Run the previous build", StringComparison.Ordinal)))
                input.Add(previous);

            if (wantedRecord is not null)
            {
                string select = instructions.Steps.First(Optional);
                mandatory.AddRange(Commands(select));
                bool old = select.Contains("Saved branch or stash revision", StringComparison.Ordinal);
                input.Add("vericairn-after-upgrade-" + point.Id);
                input.Add(wantedRecord);
                if (!old) input.Add(wantedPage ?? string.Empty);
            }
            return await RunCommands("return", mandatory, string.Join('\n', input));
        }

        /// <summary>Runs one optional step alone, as it was printed.</summary>
        internal Task<ProcessResult> RunOptional(UpgradeReturn instructions, string named, params string[] input) =>
            RunCommands("recover", Commands(Assert.Single(instructions.Steps, step => Optional(step)
                && step.Contains(named, StringComparison.Ordinal))), string.Join('\n', input));

        internal async Task<ProcessResult> RunCommands(string name, IEnumerable<string> lines, string input)
        {
            string script = Path.Combine(tools, name + (OperatingSystem.IsWindows() ? ".ps1" : ".sh"));
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllLines(script, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                return await RunProcess(root, shell, ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], input, tools, Variables);
            }

            File.WriteAllLines(script, lines);
            // The macOS lane can run these fixtures in dash and zsh without adding a hosted CI dependency.
            string posixShell = Environment.GetEnvironmentVariable("VERICAIRN_TEST_RETURN_SHELL") ?? "/bin/sh";
            return await RunProcess(root, posixShell, [script], input, tools, Variables);
        }

        private static IEnumerable<string> Commands(string step) => step.Split('\n')
            .Where(line => line.StartsWith("    ", StringComparison.Ordinal))
            .Select(line => line[4..]);

        private static bool Optional(string step) => step.StartsWith("Optional recovery.", StringComparison.Ordinal) ||
            step.StartsWith("To bring back", StringComparison.Ordinal);

        internal static void WriteExecutable(string path, string contents)
        {
            File.WriteAllText(path, contents);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

    }

    internal static Task<ProcessResult> RunPrintedSiblingRecovery(ReturnShell commands, UpgradeReturn applied, string tip, string fork) =>
        tip.Length == 0
            ? commands.RunOptional(applied, "sibling branches", applied.RestorePoint!.Directory, string.Empty)
            : commands.RunOptional(applied, "sibling branches", applied.RestorePoint!.Directory, tip, fork);

    internal static RecordWritten WriteOne(string root, string op, string name)
    {
        using EstateService service = EstateService.Open(root);
        return Write(service, op, name);
    }

    internal static async Task RecoverListed(ReturnShell commands, UpgradeReturn applied, ProcessResult list, RecordWritten record, string branch)
    {
        Assert.Equal(1, Occurrences(list, record.Path));
        Assert.Equal(1, Occurrences(list, $"Left on {branch}. To recover by name: {record.Path}"));
        ProcessResult recovered = await commands.RunOptional(applied, "one wanted record", branch, record.Path, string.Empty);
        Assert.True(recovered.ExitCode == 0, recovered.Error + recovered.Output);
    }

    internal static int Occurrences(ProcessResult result, string text) =>
        result.Output.ReplaceLineEndings("\n").Split('\n').Count(line => line.Contains(text, StringComparison.Ordinal));
}
