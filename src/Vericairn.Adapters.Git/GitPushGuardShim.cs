// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>The versioned pre-push shim Git runs, including in Git for Windows.</summary>
internal static class GitPushGuardShim
{
    internal const int Contract = 5;
    internal const string RunKept = "--run-saved-hook";
    internal const string Hook = "pre-push";
    internal const string HookWithExecutableSuffix = "pre-push.exe";
    internal const string Previous = "pre-push.before-vericairn";
    private const string ContractPrefix = "#!/bin/sh\n# vericairn push guard contract ";
    private const string Contract2 = ContractPrefix + "2\n# ";
    private const string Contract3 = ContractPrefix + "3\n# ";
    private const string Contract4 = ContractPrefix + "4\n# ";
    private const string WindowsConversion = "MSYS2_ARG_CONV_EXCL='*' ";
    private const string LegacyConversion = "export MSYS2_ARG_CONV_EXCL='*'\n";
    private static readonly string Header = FormattableString.Invariant($"{ContractPrefix}{Contract}\n# ");
    private const UnixFileMode Executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    internal sealed record Binding(string[] Command, string? Estate, string? Repository, string? CloneIdentity, string? SavedHookIdentity,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SavedHookWasSuffixed = false);

    internal static IReadOnlyList<string> CommandLine(Assembly commandAssembly)
    {
        string? process = Environment.ProcessPath;
        bool isEntry = Assembly.GetEntryAssembly() == commandAssembly;
        // The .NET host supplies a framework deps path only when it resolves a shared framework.
        bool frameworkDependent = AppContext.GetData("FX_DEPS_FILE") is string deps && Absolute(deps);
        bool dotnetHost = frameworkDependent
            && string.Equals(Path.GetFileNameWithoutExtension(process), "dotnet", StringComparison.OrdinalIgnoreCase);
        if (isEntry && !dotnetHost && Absolute(process)) return [process!];

        if (frameworkDependent)
        {
            string? dotnet = dotnetHost ? process : ProgramPath.TryResolve("dotnet");
            string? assembly = isEntry ? Environment.GetCommandLineArgs()[0] : ResolveHostedCommandAssembly(commandAssembly);
            if (Absolute(dotnet) && Absolute(assembly) && File.Exists(assembly)
                && string.Equals(Path.GetExtension(assembly), ".dll", StringComparison.OrdinalIgnoreCase))
                return [dotnet!, assembly!];
        }

        throw new ProviderRefusedException("guard.unavailable: the command line's absolute launch path could not be determined.");
    }

    private static string? ResolveHostedCommandAssembly(Assembly commandAssembly)
    {
        // A framework-dependent caller can use the CLI in process. Use the runtime's resolved
        // file for the default load context, without consulting assembly locations in a bundle.
        if (AssemblyLoadContext.GetLoadContext(commandAssembly) != AssemblyLoadContext.Default
            || AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string assemblies)
            return null;

        string fileName = commandAssembly.GetName().Name + ".dll";
        return assemblies.Split(Path.PathSeparator)
            .FirstOrDefault(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase));
    }

    internal static byte[] CreateWorkspace(IReadOnlyList<string> commandLine)
        => Render(new(commandLine.ToArray(), null, null, null, null));

    internal static byte[] CreateClone(IReadOnlyList<string> commandLine, string estate, string repository, string cloneIdentity,
        string? savedHookIdentity, bool savedHookWasSuffixed = false)
        => Render(new(commandLine.ToArray(), Path.TrimEndingDirectorySeparator(Path.GetFullPath(estate)), repository, cloneIdentity,
            savedHookIdentity, savedHookWasSuffixed));

    private static byte[] Render(Binding binding, int version = Contract, bool legacyUnixLauncherEnvironment = false)
    {
        if (binding.Command is not { Length: 1 or 2 } || binding.Command.Any(p => !Absolute(p))
            || binding.Estate is not null && !Absolute(binding.Estate)
            || binding.Estate is not null && (string.IsNullOrEmpty(binding.Repository) || string.IsNullOrEmpty(binding.CloneIdentity))
            || binding.Repository?.Any(char.IsControl) == true
            || binding.SavedHookWasSuffixed && (!OperatingSystem.IsWindows() || binding.SavedHookIdentity is null)
            || binding.Estate is null && (binding.Repository is not null || binding.CloneIdentity is not null || binding.SavedHookIdentity is not null))
            throw new ArgumentException("The guard requires absolute launch and estate paths and a verified clone identity.");

        string launcher = string.Join(" ", binding.Command.Select(QuotePath));
        string mode = binding.Estate is null ? " --workspace" : $" --estate {QuotePath(binding.Estate)} --repository {Quote(binding.Repository!)}";
        bool prior = version == 2;
        string header = version switch { 2 => Contract2, 3 => Contract3, 4 => Contract4, _ => Header };
        string invocation = $"{launcher} changes guard{mode} -- \"$@\"";
        string script = header + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(binding)) + "\n";
        string checks = (prior && (OperatingSystem.IsWindows() || legacyUnixLauncherEnvironment) ? LegacyConversion : string.Empty)
            + $"if [ ! -f {QuotePath(binding.Command[0])} ]; then\n"
            + "    printf '%s\\n' 'guard.unavailable: the installed command line is missing. Run vericairn doctor --repair-guard.' >&2\n"
            + "    exit 1\nfi\n";
        if (binding.Command.Length == 2)
        {
            checks += $"if [ ! -f {QuotePath(binding.Command[1])} ]; then\n"
                + "    printf '%s\\n' 'guard.unavailable: the installed command assembly is missing. Run vericairn doctor --repair-guard.' >&2\n"
                + "    exit 1\nfi\n";
        }

        if (version >= 4 && binding.SavedHookIdentity is not null)
        {
            // Capture with the first command. The only reader of this anonymous pipe is the
            // guard. On Windows, env is an MSYS process, so its snapshot includes empty entries
            // that MSYS would omit when starting a native executable.
            // Write Git's arguments as separate NUL-delimited fields. They never cross the
            // MSYS native command-line conversion used to start the guard launcher.
            string launcherConversion = OperatingSystem.IsWindows() ? WindowsConversion : string.Empty;
            string paths = OperatingSystem.IsWindows()
                ? "shim=$(/usr/bin/cygpath -am -- \"$0\") || exit 1\n"
                    + "shell=$(/usr/bin/cygpath -am -- /bin/sh.exe) || exit 1\n"
                : "shim=$0\nshell=\n";
            // MSYS globbing can split one Git argument into several before the first command.
            // Send only a refusal marker in that case, never a partial argument or ref frame.
            string arity = OperatingSystem.IsWindows() && version >= 5
                ? $"if [ \"$#\" -gt 2 ]; then printf '%s\\000' '{GitPushGuardInput.WindowsArgumentExpansion}'; exit 1; fi\n"
                : string.Empty;
            return Encoding.UTF8.GetBytes(script + "{\n( exec /usr/bin/env -0 ) && printf '\\000' || exit 1\n" + checks
                + arity + "[ \"$#\" -eq 2 ] || exit 1\n" + paths
                + "printf '%s\\000' \"$shim\" \"$shell\" \"$1\" \"$2\" && /bin/cat && printf '\\000'\n"
                + "} | (\n"
                + $"    ( {launcherConversion}exec {launcher} changes guard{mode} {RunKept} )\n"
                // An absent launcher can close the pipe before the capture command finishes.
                // Keep the diagnostic if the producer could not reach its check.
                + "    status=$?\n    if [ \"$status\" -ne 0 ]; then\n" + checks
                + "    fi\n    exit \"$status\"\n)\n");
        }

        script += checks;
        string conversion = OperatingSystem.IsWindows() && !prior ? WindowsConversion : string.Empty;
        if (binding.SavedHookIdentity is null) return Encoding.UTF8.GetBytes(script + $"{conversion}exec {invocation}\n");

        script += (prior
                ? "umask 077\ninput=$(mktemp \"${TMPDIR:-/tmp}/vericairn-guard.XXXXXXXX\") || exit 1\n"
                : "input=$(umask 077; mktemp \"${TMPDIR:-/tmp}/vericairn-guard.XXXXXXXX\") || exit 1\n")
            + "trap 'rm -f -- \"$input\"' EXIT\n"
            + "trap 'exit 1' HUP INT TERM\n"
            + "cat > \"$input\" || exit 1\n"
            + "shim=$0\nsaved_input=$input\n";
        if (OperatingSystem.IsWindows())
        {
            // Git Bash supplies POSIX paths while the native launcher needs drive-qualified paths.
            script += "shim=$(cygpath -am -- \"$shim\") || exit 1\n"
                + "saved_input=$(cygpath -am -- \"$input\") || exit 1\n";
        }
        string chain = $"{launcher} changes guard{mode} --run-saved-hook \"$shim\" --saved-hook-input \"$saved_input\"";
        if (prior) return Encoding.UTF8.GetBytes(script + chain + " -- \"$@\" < \"$input\"\n");
        if (OperatingSystem.IsWindows())
        {
            script += "saved_shell=$(cygpath -am -- /bin/sh.exe) || exit 1\n"
                + "prior_conversion=unset\n"
                + "if [ \"${MSYS2_ARG_CONV_EXCL+x}\" = x ]; then prior_conversion=\"set:$MSYS2_ARG_CONV_EXCL\"; fi\n";
            chain += " --saved-hook-shell \"$saved_shell\" --saved-hook-conversion \"$prior_conversion\"";
        }
        // The parent owns input cleanup. The exec in a subshell gives the launcher Git's shell environment.
        return Encoding.UTF8.GetBytes(script + $"( {conversion}exec {chain} -- \"$@\" ) < \"$input\"\n");
    }

    // The byte comparison makes a comment copied into a foreign hook insufficient to mark it as ours.
    internal static Binding? ReadBinding(byte[] bytes)
    {
        string text = Encoding.UTF8.GetString(bytes);
        string header = text.StartsWith(Contract2, StringComparison.Ordinal) ? Contract2
            : text.StartsWith(Contract3, StringComparison.Ordinal) ? Contract3
            : text.StartsWith(Contract4, StringComparison.Ordinal) ? Contract4 : Header;
        int version = header == Contract2 ? 2 : header == Contract3 ? 3 : header == Contract4 ? 4 : Contract;
        if (!text.StartsWith(header, StringComparison.Ordinal)) return null;
        int end = text.IndexOf('\n', header.Length);
        if (end < 0) return null;
        try
        {
            Binding? binding = JsonSerializer.Deserialize<Binding>(Convert.FromBase64String(text[header.Length..end]));
            return binding is not null && (binding.Estate is null) == (binding.Repository is null)
                && (bytes.AsSpan().SequenceEqual(Render(binding, version))
                    || version == 2 && !OperatingSystem.IsWindows()
                        && bytes.AsSpan().SequenceEqual(Render(binding, version, legacyUnixLauncherEnvironment: true)))
                ? binding : null;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    internal static bool OlderContract(byte[] bytes)
    {
        string text = Encoding.UTF8.GetString(bytes);
        if (!text.StartsWith(ContractPrefix, StringComparison.Ordinal)) return false;
        int end = text.IndexOf('\n', ContractPrefix.Length);
        return end > ContractPrefix.Length && int.TryParse(text.AsSpan(ContractPrefix.Length, end - ContractPrefix.Length),
            System.Globalization.CultureInfo.InvariantCulture, out int version) && version < Contract;
    }

    internal static void Write(string path, byte[] bytes)
    {
        using var directory = RegularFileHandle.OpenUnredirectedRoot(Path.GetDirectoryName(path)!, windowsRelativeEntries: OperatingSystem.IsWindows());
        Publish(directory, Path.GetFileName(path), bytes, overwrite: false);
    }

    internal static string TemporaryName() => ".vericairn-guard-" + Guid.NewGuid().ToString("N");

    internal static string Publish(RegularFileHandle.OpenedDirectory directory, string leaf, byte[] bytes, bool overwrite,
        string? targetIdentity = null)
    {
        string temporary = TemporaryName();
        string? identity = null;
        try
        {
            using (var stream = new FileStream(directory.CreateFile(temporary, Executable, exactMode: true), FileAccess.Write))
            {
                identity = RegularFileHandle.Identity(stream.SafeFileHandle);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            directory.Move(temporary, directory, leaf, overwrite, sourceIdentity: identity, targetIdentity: targetIdentity);
            string published = identity;
            identity = null;
            return published;
        }
        finally
        {
            if (identity is not null && directory.HasEntry(temporary)) directory.Remove(temporary, identity);
        }
    }

    private static bool Absolute(string? path) => path is not null && Path.IsPathFullyQualified(path) && !path.Any(char.IsControl);

    private static string QuotePath(string path) => Quote(OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path);

    private static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
}
