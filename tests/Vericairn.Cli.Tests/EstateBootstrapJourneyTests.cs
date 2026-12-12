// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Records.Updates;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class EstateBootstrapJourneyTests
{
    private static readonly string[] UnixToolDirectories = ["/usr/bin/", "/bin/", "/sbin/"];

    public static IEnumerable<object[]> NativeShells()
    {
        foreach (bool release in new[] { false, true })
        {
            if (OperatingSystem.IsWindows())
            {
                yield return ["powershell", release];
                yield return ["pwsh", release];
                if (release) yield return ["git-sh", release];
            }
            else yield return ["sh", release];
        }
    }

    [Theory]
    [MemberData(nameof(NativeShells))]
    public async Task NewlyInitializedEstateColdStartsAndReusesItsVerifiedToolchain(string shell, bool release)
    {
        string scratch = CliHarness.TempDirectory("bootstrap-journey");
        string root = Path.Combine(scratch, "estate with spaces");
        string home = Path.Combine(scratch, "home");
        string source = Path.Combine(scratch, "source");
        string download = Path.Combine(scratch, "release");
        try
        {
            string payload = CreatePayload(scratch);
            string commit = CreateSource(source);
            using var fixture = new PublishedReleaseFixture();
            string archive = ReleaseArchive.FileName(fixture.Build.Version, ReleaseBuild.Platform);
            if (release)
            {
                byte[] bytes = CreateArchive(payload);
                fixture.Files[archive] = bytes;
                string sums = Encoding.UTF8.GetString(fixture.Files["SHA256SUMS"]);
                fixture.Files["SHA256SUMS"] = Encoding.UTF8.GetBytes(string.Join('\n', sums.Split('\n').Select(line =>
                    line.EndsWith("  " + archive, StringComparison.Ordinal) ? ContentHash.Sha256(bytes)["sha256:".Length..] + "  " + archive : line)));
                fixture.WriteDirectory(download);
            }

            string[] arguments = ["--estate", root, "--json", "estate", "init", "--name", "Example", "--slug", "example",
                "--purpose", "Bootstrap cold start.", "--operator-name", "Operator", "--organization", "Example"];
            CliHarness.Outcome initialized = EstateInitCommandTests.WithVersion(
                release ? fixture.Build.Identity : "0.8.3+" + commit,
                release ? [.. arguments, "--release", "--from", download] : arguments);
            Assert.True(initialized.Code == 0, initialized.Out + initialized.Err);
            Assert.Equal(EstateBootstrapTests.WrittenJson, initialized.Json.GetProperty("bootstrap").GetRawText());
            EstateBootstrapTests.AssertInstalled(root);
            Assert.False(Directory.Exists(Path.Combine(root, ".vericairn", "toolchain")));
            if (shell == "git-sh") CreateZipToolPath(scratch);

            CliHarness.Outcome cold = await RunBootstrap(shell, root, home, source, payload, download);
            Assert.True(cold.Code == 0, cold.Out + cold.Err);
            Assert.Contains($"{(release ? 3 : 2)} records: 0 errors, 0 warnings", cold.Out, StringComparison.Ordinal);
            Assert.Contains(release ? "bootstrap: fetching " : "bootstrap: building ", cold.Out + cold.Err, StringComparison.Ordinal);
            string toolchain = Path.Combine(root, ".vericairn", "toolchain");
            if (release)
            {
                Assert.Equal(ContentHash.Sha256(fixture.Files[archive])["sha256:".Length..],
                    File.ReadAllText(Path.Combine(toolchain, "release", fixture.Build.Version, ReleaseBuild.Platform, ".sha256")));
                File.Delete(Path.Combine(download, archive));
            }
            else
                Assert.Equal($"commit={commit}\ndirty=false\noverride=false\npin={commit}",
                    File.ReadAllText(Path.Combine(toolchain, "source", commit, "bin", ".source")));

            CliHarness.Outcome warm = await RunBootstrap(shell, root, home, source, payload, download, "estate", "check");
            Assert.True(warm.Code == 0, warm.Out + warm.Err);
            Assert.Contains($"{(release ? 3 : 2)} records: 0 errors, 0 warnings", warm.Out, StringComparison.Ordinal);
            Assert.DoesNotContain("bootstrap: fetching ", warm.Out + warm.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("bootstrap: building ", warm.Out + warm.Err, StringComparison.Ordinal);
            EstateBootstrapTests.AssertInstalled(root);

            // --expect checks the copy against a history checkpoint known elsewhere first, and stops unless it holds it.
            CliHarness.Outcome expected = await RunBootstrap(shell, root, home, source, payload, download, "--expect", "01J00000000000000000000000", "status");
            Assert.True(expected.Code == 1, expected.Out + expected.Err);
            Assert.Contains("history.expected-missing", expected.Out, StringComparison.Ordinal);
            Assert.DoesNotContain("Principals:", expected.Out, StringComparison.Ordinal);
            CliHarness.Outcome incomplete = await RunBootstrap(shell, root, home, source, payload, download, "--expect");
            Assert.True(incomplete.Code != 0, incomplete.Out + incomplete.Err);
            Assert.Contains("--expect needs a history checkpoint", incomplete.Out + incomplete.Err, StringComparison.Ordinal);
        }
        finally { CliHarness.Delete(scratch); }
    }

    [Theory]
    [InlineData("unzip", false, "/bin/sh")]
    [InlineData("unzip", false, "/bin/ksh")]
    [InlineData("tar", false, "/bin/sh")]
    [InlineData("tar", true, "/bin/sh")]
    [InlineData("powershell", false, "/bin/sh")]
    [InlineData("none", false, "/bin/sh")]
    public async Task WindowsZipSelectsTheAvailableExtractorByAbsolutePath(string tool, bool noPathConversion, string shell)
    {
        // ksh93 quotes a command -v result that holds a space; only hosts that have it run that case.
        if (shell != "/bin/sh" && (OperatingSystem.IsWindows() || !File.Exists(shell))) Assert.Skip($"{shell} is not installed here.");
        string scratch = CliHarness.TempDirectory("bootstrap-zip");
        string root = Path.Combine(scratch, "estate with spaces");
        string download = Path.Combine(scratch, "release");
        const string version = "1.0.0";
        string archive = Path.Combine(download, $"vericairn-{version}-win-x64.zip");
        string stamp = Path.Combine(root, ".vericairn", "toolchain", "release", version, "win-x64", ".sha256");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "estate"));
            Directory.CreateDirectory(download);
            File.WriteAllText(archive, "pinned archive fixture\n");
            string hash = ContentHash.Sha256File(archive);
            File.WriteAllText(Path.Combine(root, "estate", "manifest.json"), $$"""
                {
                  "mode": "release",
                  "version": "{{version}}",
                  "win-x64": "{{hash}}"
                }
                """);
            File.WriteAllBytes(Path.Combine(root, "bootstrap"), EstateBootstrapTests.ShippedBytes("bootstrap"));
            string tools = CreateZipToolPath(scratch, standIns: true);
            string system32 = Path.Combine(scratch, "fake Windows", "System32");
            string powerShell = Path.Combine(system32, "WindowsPowerShell", "v1.0");
            Directory.CreateDirectory(powerShell);
            WriteShellTool(Path.Combine(tools, "uname"), "case \"$1\" in -s) echo MINGW64_NT ;; -m) echo x86_64 ;; *) exit 90 ;; esac");
            WriteShellTool(Path.Combine(tools, "cygpath"), """
                case "$1:$2" in
                  '-u:fake Windows') printf '%s/../fake Windows\n' "$PWD" ;;
                  -w:/*) printf 'native:%s\n' "$2" ;;
                  *) exit 91 ;;
                esac
                """);
            if (tool == "unzip")
                WriteZipExtractor(Path.Combine(tools, "unzip"), "unzip", """
                    [ "$1" = -q ] && [ "$3" = -d ] || exit 92
                    archive=$2 dir=$4
                    """);
            if (tool is "unzip" or "tar")
                // tar.exe is a native program: it must get the paths cygpath -w converted, not rely on Git Bash to convert them.
                WriteZipExtractor(Path.Combine(system32, "tar.exe"), "tar", """
                    [ "$1" = -xf ] && [ "$3" = -C ] || exit 93
                    case "$2:$4" in native:/*:native:/*) ;; *) echo "tar.exe got unconverted paths: $2 $4" >&2; exit 96 ;; esac
                    archive=${2#native:} dir=${4#native:}
                    """);
            if (tool != "none")
                WriteZipExtractor(Path.Combine(powerShell, "powershell.exe"), "powershell", """
                    [ "$1" = -NoProfile ] && [ "$2" = -Command ] && [ -z "${PSModulePath+x}" ] || exit 94
                    case "$3" in 'Expand-Archive -LiteralPath '*'-DestinationPath '*'-ErrorAction Stop') ;; *) exit 95 ;; esac
                    case "$VERICAIRN_BOOTSTRAP_ARCHIVE:$VERICAIRN_BOOTSTRAP_DESTINATION" in native:/*:native:/*) ;; *) exit 96 ;; esac
                    archive=${VERICAIRN_BOOTSTRAP_ARCHIVE#native:} dir=${VERICAIRN_BOOTSTRAP_DESTINATION#native:}
                    """);

            if (tool == "tar")
            {
                File.AppendAllText(archive, "bad bytes\n");
                CliHarness.Outcome rejected = await RunZipProbe(root, download, requireNoUnzip: true, noPathConversion, shell);
                Assert.Equal(2, rejected.Code);
                Assert.Contains("the manifest pins", rejected.Err, StringComparison.Ordinal);
                Assert.DoesNotContain("extractor ran", rejected.Err, StringComparison.Ordinal);
                Assert.Empty(rejected.Out);
                Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(stamp)!, "bin")));
                File.WriteAllText(archive, "pinned archive fixture\n");
            }

            CliHarness.Outcome result = await RunZipProbe(root, download, requireNoUnzip: tool != "unzip", noPathConversion, shell);
            if (tool == "none")
            {
                Assert.Equal(2, result.Code);
                Assert.Contains("install unzip", result.Err, StringComparison.Ordinal);
                Assert.Empty(result.Out);
                Assert.False(File.Exists(stamp));
            }
            else
            {
                Assert.True(result.Code == 0, result.Out + result.Err);
                Assert.Equal($"ran via {tool}\n", result.Out.ReplaceLineEndings("\n"));
                Assert.Contains($"extractor ran: {tool}", result.Err, StringComparison.Ordinal);
                Assert.Equal(hash["sha256:".Length..], File.ReadAllText(stamp).TrimEnd());
            }
        }
        finally { CliHarness.Delete(scratch); }
    }

    private static void WriteZipExtractor(string path, string tool, string checkArguments) => WriteShellTool(path, $$"""
        case "$0" in /*) ;; *) exit 97 ;; esac
        {{checkArguments}}
        [ -f "$archive" ] && [ -d "$dir" ] || exit 98
        printf 'extractor ran: {{tool}}\n' >&2
        mkdir "$dir/bin"
        printf '#!/bin/sh\nprintf "ran via {{tool}}\\n"\n' > "$dir/bin/vericairn.exe"
        chmod +x "$dir/bin/vericairn.exe"
        """);

    private static string CreateZipToolPath(string scratch, bool standIns = false)
    {
        string tools = Path.Combine(scratch, "bootstrap tools");
        Directory.CreateDirectory(tools);
        foreach (string name in new[] { "cat", "chmod", "cp", "cut", "dirname", "grep", "head", "mkdir", "rm", "sed", "sha256sum", "shasum" })
        {
            // Forward only the utilities the bootstrap needs. On Windows the real binaries stay beside their MSYS DLLs.
            string? program = OperatingSystem.IsWindows()
                ? name == "shasum" ? null : "/usr/bin/" + name
                : UnixToolDirectories.Select(dir => dir + name).FirstOrDefault(File.Exists);
            if (program is not null) WriteShellTool(Path.Combine(tools, name), $"exec {program} \"$@\"");
        }
        WriteShellTool(Path.Combine(tools, "tar"), "echo 'bootstrap invoked the PATH tar' >&2; exit 99");
        if (!standIns)
        {
            WriteShellTool(Path.Combine(tools, "uname"), "exec /usr/bin/uname \"$@\"");
            WriteShellTool(Path.Combine(tools, "cygpath"), "exec /usr/bin/cygpath \"$@\"");
        }
        return tools;
    }

    private static void WriteShellTool(string path, string body)
    {
        File.WriteAllText(path, "#!/bin/sh\nset -eu\n" + body + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    private static async Task<ProcessStartInfo> StartZipBootstrap(string root, bool requireNoUnzip, bool standIns = false,
        string bootstrapShell = "/bin/sh")
    {
        string shell = "/bin/sh";
        if (OperatingSystem.IsWindows())
        {
            ProcessStartInfo git = BootstrapStartInfo("git", root);
            git.ArgumentList.Add("--exec-path");
            CliHarness.Outcome execPath = await CaptureBootstrap(git);
            Assert.True(execPath.Code == 0, execPath.Err);
            shell = Path.GetFullPath(Path.Combine(execPath.Out.Trim(), "..", "..", "..", "usr", "bin", "sh.exe"));
            Assert.True(File.Exists(shell), $"Git for Windows' POSIX shell was not found at {shell}.");
        }
        var start = BootstrapStartInfo(shell, root);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("""
            export PATH='../bootstrap tools'
            if [ "$1" = true ] && command -v unzip >/dev/null 2>&1; then
              echo 'unzip was found in the restricted PATH' >&2; exit 89
            fi
            if [ "$2" = true ]; then
              export SYSTEMROOT='fake Windows' PSModulePath='PowerShell 7 modules'
            fi
            bootstrap_shell=$3
            shift 3
            exec "$bootstrap_shell" ./bootstrap "$@"
            """);
        start.ArgumentList.Add("bootstrap-test");
        start.ArgumentList.Add(requireNoUnzip ? "true" : "false");
        start.ArgumentList.Add(standIns ? "true" : "false");
        start.ArgumentList.Add(bootstrapShell);
        return start;
    }

    private static async Task<CliHarness.Outcome> RunZipProbe(string root, string download, bool requireNoUnzip,
        bool noPathConversion, string shell)
    {
        ProcessStartInfo start = await StartZipBootstrap(root, requireNoUnzip, standIns: true, shell);
        start.Environment["VERICAIRN_RELEASE_BASE"] = download.Replace('\\', '/');
        // Git Bash users set this to stop the MSYS runtime rewriting POSIX paths in a native program's arguments.
        if (noPathConversion) start.Environment["MSYS_NO_PATHCONV"] = "1";
        else start.Environment.Remove("MSYS_NO_PATHCONV");
        return await CaptureBootstrap(start);
    }

    private static string CreatePayload(string scratch)
    {
        // Exercise the real command line and estate checker without downloading a published release.
        string payload = Path.Combine(scratch, "payload");
        string bin = Path.Combine(payload, "bin");
        Directory.CreateDirectory(bin);
        string runtime = Path.Combine(AppContext.BaseDirectory, "runtimes");
        IEnumerable<string> files = Directory.EnumerateFiles(AppContext.BaseDirectory)
            .Where(file => file == CliHarness.BuiltExecutable || Path.GetExtension(file) is ".dll" or ".json");
        if (Directory.Exists(runtime)) files = files.Concat(Directory.EnumerateFiles(runtime, "*", SearchOption.AllDirectories));
        foreach (string file in files)
        {
            string target = Path.Combine(bin, Path.GetRelativePath(AppContext.BaseDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        CliChildCustody.IsolateBootstrapPayload(bin);
        return payload;
    }

    private static string CreateSource(string source)
    {
        string project = Path.Combine(source, "src", "Vericairn.Cli");
        Directory.CreateDirectory(project);
        // This local source fixture supplies the already built CLI as its build output. The
        // bootstrap still checks the git pin and invokes dotnet build, with no package restore.
        File.WriteAllText(Path.Combine(project, "Vericairn.Cli.csproj"), """
            <Project DefaultTargets="Build">
              <Target Name="Restore" />
              <Target Name="Build">
                <ItemGroup>
                  <RuntimeFile Include="$(BootstrapTestRuntime)/**/*" />
                </ItemGroup>
                <Copy SourceFiles="@(RuntimeFile)" DestinationFiles="@(RuntimeFile->'$(OutputPath)/%(RecursiveDir)%(Filename)%(Extension)')" />
              </Target>
            </Project>
            """);
        ContextJourneyTests.Git(source, "init", "-q", "-b", "main");
        ContextJourneyTests.Git(source, "config", "core.autocrlf", "false");
        ContextJourneyTests.Git(source, "add", ".");
        ContextJourneyTests.Git(source, "commit", "-q", "-m", "Bootstrap source fixture");
        return File.ReadAllText(Path.Combine(source, ".git", "refs", "heads", "main")).Trim();
    }

    private static byte[] CreateArchive(string payload)
    {
        using var bytes = new MemoryStream();
        if (OperatingSystem.IsWindows()) ZipFile.CreateFromDirectory(payload, bytes);
        else
        {
            using var gzip = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true);
            TarFile.CreateFromDirectory(payload, gzip, includeBaseDirectory: false);
        }
        return bytes.ToArray();
    }

    private static async Task<CliHarness.Outcome> RunBootstrap(string shell, string root, string home,
        string source, string payload, string download, params string[] arguments)
    {
        Directory.CreateDirectory(home);
        ProcessStartInfo start = shell == "git-sh" ? await StartZipBootstrap(root, requireNoUnzip: true)
            : BootstrapStartInfo(shell == "sh" ? Path.Combine(root, "bootstrap") : shell, root);
        if (shell is "powershell" or "pwsh")
            foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(root, "bootstrap.ps1") })
                start.ArgumentList.Add(argument);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        start.Environment[VericairnHome.EnvironmentVariable] = home;
        start.Environment["VERICAIRN_SOURCE"] = source;
        start.Environment["VERICAIRN_SOURCE_OVERRIDE"] = "0";
        start.Environment["VERICAIRN_RELEASE_BASE"] = shell == "git-sh" ? download.Replace('\\', '/') : download;
        start.Environment["BootstrapTestRuntime"] = Path.Combine(payload, "bin");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        // Windows PowerShell computes its own module path when started fresh, as a person starts it. A path inherited from
        // the PowerShell 7 that runs CI's test step points it at modules it cannot load, so even Get-FileHash goes missing.
        if (shell == "powershell") start.Environment.Remove("PSModulePath");
        CliChildCustody.Isolate(start, startupHook: false);
        return await CaptureBootstrap(start);
    }

    private static ProcessStartInfo BootstrapStartInfo(string program, string root) => new(program)
    {
        WorkingDirectory = root,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
    };

    private static async Task<CliHarness.Outcome> CaptureBootstrap(ProcessStartInfo start)
    {
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        try
        {
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            await Task.WhenAll(output, error).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            return new(process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TestTiming.HangTimeout);
            }
        }
    }
}
