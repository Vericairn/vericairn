// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli;

internal sealed class ChangesGuardCommand : Command
{
    internal ChangesGuardCommand(CommandContext context)
        : base("guard", "Install or remove the pre-push hook, or judge Git's proposed updates read-only. "
            + "The judgment scans the added lines and each commit's message, author and committer for secrets. "
            + "A public repository needs one completed changes scan --history on record before its first push. "
            + "What that scan finds does not hold a later push, unless the pushed branch has a finding that the target does not have.")
    {
        var repository = new Option<string?>("--repository") { Description = "Repository resource id." };
        var install = new Option<string?>("--install") { Description = "Install the guard in a matching clone." };
        var remove = new Option<string?>("--remove") { Description = "Remove this estate's guard and restore any retained hook." };
        var keep = new Option<bool>("--keep-existing") { Description = KeepExistingDescription };
        var workspace = new Option<bool>("--workspace") { Description = "Refuse a push from a managed workspace." };
        var savedHook = new Option<bool>(GitPushGuardShim.RunKept) { Hidden = true };
        var remoteName = new Argument<string?>("remote-name") { Arity = ArgumentArity.ZeroOrOne, Description = "Remote name supplied by Git." };
        var remoteAddress = new Argument<string?>("remote-address") { Arity = ArgumentArity.ZeroOrOne, Description = "Remote address supplied by Git." };
        Options.Add(repository);
        Options.Add(install);
        Options.Add(remove);
        Options.Add(keep);
        Options.Add(workspace);
        Options.Add(savedHook);
        Arguments.Add(remoteName);
        Arguments.Add(remoteAddress);
        Validators.Add(result =>
        {
            bool installing = result.GetValue(install) is not null;
            bool removing = result.GetValue(remove) is not null;
            bool inWorkspace = result.GetValue(workspace);
            string? resource = result.GetValue(repository);
            bool hasRemote = result.GetValue(remoteName) is not null || result.GetValue(remoteAddress) is not null;
            if (result.GetValue(savedHook) && (installing || removing || inWorkspace || hasRemote))
                result.AddError("A saved hook invocation needs Git's arguments and input from the current shim.");
            else if (installing && removing || inWorkspace && (installing || removing || resource is not null))
                result.AddError("Choose one mode: --install, --remove, --workspace, or a Git hook invocation.");
            else if ((installing || removing) && hasRemote)
                result.AddError("Use a clone path with --install or --remove. Git's remote arguments apply to the hook.");
            else if (result.GetValue(keep) && !installing)
                result.AddError("--keep-existing requires --install.");
        });
        SetAction(result =>
        {
            string root = result.GetValue(context.EstateOption)!;
            string? resource = result.GetValue(repository);
            bool json = result.GetValue(context.JsonOption);
            if (result.GetValue(workspace))
                return Refuse(context, json, "guard.workspace",
                    "A managed workspace cannot push. Carry its commits through vericairn changes push from the registered clone.");
            if (result.GetValue(install) is string destination)
                return new GuardManagement(context).Install(root, resource, destination, result.GetValue(keep), json);
            if (result.GetValue(remove) is string path)
                return new GuardManagement(context).Remove(root, resource, path, json);
            bool chaining = result.GetValue(savedHook);
            string? address = result.GetValue(remoteAddress);
            if (string.IsNullOrWhiteSpace(resource) || !chaining
                && (string.IsNullOrWhiteSpace(result.GetValue(remoteName)) || string.IsNullOrEmpty(address)))
                return Refuse(context, json, "guard.unavailable", "The hook needs its repository resource and Git's two remote arguments. Check it with vericairn doctor.");
            string directory = Directory.GetCurrentDirectory();
            using Stream stdin = Console.OpenStandardInput();
            GitPushGuardInput? kept = null;
            try
            {
                int verdict = Judge(context, json, TimeSpan.FromMinutes(5), token =>
                {
                    if (chaining) kept = GitPushGuardInput.Read(stdin, token);
                    using EstateService service = EstateService.OpenReadOnly(root);
                    using var input = new StreamReader(kept?.Refs ?? stdin, new UTF8Encoding(false, true),
                        detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    return service.ChangesGuard(resource, directory, kept?.RemoteAddress ?? address!, GitPrePushUpdates.Read(input, includeTags: true), token);
                });
                return verdict == CommandContext.Clean && kept is not null
                    ? Chain(context, json, directory, kept, root, resource)
                    : verdict;
            }
            finally { kept?.Dispose(); }
        });
    }

    internal const string KeepExistingDescription =
        "Run the verified saved copy after the guard passes. The hook sees the saved copy's path as its name. "
        + "On Windows a native kept hook receives the arguments delivered by Git's shell launch of the shim. "
        + "Compared with Git's direct native launch, the shell can cut off a quoted argument after about 8,186 bytes "
        + "with MSYS=glob or MSYS unset, expand a bracket pattern matching a file with MSYS=glob or MSYS unset, "
        + "or change embedded double quotes with doubled trailing backslashes with MSYS=noglob. "
        + "These five cases pass the argument check. With MSYS=glob or MSYS unset, a bracket pattern matching "
        + "two or more files expands into extra arguments. The guard refuses without running the kept hook. "
        + "Rename the remote or set MSYS=noglob and retry. "
        + "On Unix the guard uses a private snapshot in the temporary directory or, if unusable, in the hooks directory. "
        + "If neither location has protected ancestry and allows writing and execution, the push stops. "
        + "Cleanup diagnostics preserve the hook's exit status. "
        + "The guard and doctor sweep verified leftovers in the clone's hooks directory and the current temporary root. "
        + "They find leftovers in a different temporary root when that root is used again. "
        + "Adapt hooks that depend on their own name or location. The hook receives Git's environment at the shim's first command. "
        + "Shell start-up can set PWD and SHLVL on macOS, PWD on Linux (SHLVL also with Bash), "
        + "and PWD, SHLVL, TERM, MSYSTEM, SYSTEMROOT and WINDIR in Git for Windows. "
        + "MSYS can convert PATH, ORIGINAL_PATH, HOME, SHELL, LD_LIBRARY_PATH, TMPDIR, TMP and TEMP and uppercase "
        + "COMMONPROGRAMFILES, COMSPEC, MSYSTEM, PATH, PROGRAMFILES, SYSTEMDRIVE, SYSTEMROOT, TEMP, TMP and WINDIR. "
        + "MSYS can represent drive directory entries named =X: as !X:. "
        + "Dash omits invalid shell identifiers and manages exported IFS, OPTIND and PPID. Bash also manages BASH, BASHOPTS, BASH_VERSION, "
        + "BASH_VERSINFO, BASH_SUBSHELL, BASH_COMMAND, BASH_EXECUTION_STRING, COMP_WORDBREAKS, HISTCMD, IFS, LINENO, OLDPWD, OPTERR, OPTIND, "
        + "POSIXLY_CORRECT, PPID, PS1, PS2, RANDOM and SHELLOPTS. The Windows conversion override applies only to the guard launcher.";

    private static int Chain(CommandContext context, bool json, string directory, GitPushGuardInput kept, string root,
        string repository)
    {
        try
        {
            kept.Rewind();
            ProcessResult result = GitPushGuardHooks.RunSavedHook(directory, kept, root, repository,
                cancellationToken: context.CancellationToken);
            if (result is not { Outcome: ProcessOutcome.Exited, ExitCode: int code })
                return Refuse(context, json, "guard.unavailable", "The saved pre-push hook " + result.Description + ".");
            context.Output.Write(result.StandardOutput);
            context.Error.Write(result.StandardError);
            return code;
        }
        catch (ProviderRefusedException error) { return Refuse(context, json, "guard.unavailable", error.Message); }
    }

    internal static int Judge(CommandContext context, bool json, TimeSpan timeout, Func<CancellationToken, IReadOnlyList<string>> judge)
    {
        try
        {
            IReadOnlyList<string> warnings = ClientOperation.RunAsync("ChangesGuard", token => Task.Run(() => judge(token), token),
                mayHaveEffect: false, timeout: timeout, cancellationToken: context.CancellationToken).GetAwaiter().GetResult();
            if (json) context.Output.WriteLine(JsonSerializer.Serialize(new { ok = true, warnings }, ProtocolJson.Options));
            else foreach (string warning in warnings) CommandContext.WriteRuntime(context.Error, warning);
            return CommandContext.Clean;
        }
        catch (GuardRefusedException error) { return Refuse(context, json, error.Code, error.Message); }
        catch (ProviderRefusedException error) { return Refuse(context, json, "guard.unavailable", error.Message); }
        catch (ClientTimeoutException)
        {
            return Refuse(context, json, "guard.unavailable", "The push judgment did not finish before its deadline. Check the estate, Git remote and scanner, then retry.");
        }
        catch (OperationCanceledException)
        {
            return Refuse(context, json, "guard.unavailable", "The push judgment was canceled. Retry when ready.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Data.Common.DbException or ArgumentException or NotSupportedException)
        {
            return Refuse(context, json, "guard.unavailable", "The guard could not open or read the estate or clone. Check both with vericairn doctor. " + error.Message);
        }
    }

    private static int Refuse(CommandContext context, bool json, string code, string message)
    {
        message = SecretShapes.RedactOutput(message);
        if (json) context.Output.WriteLine(JsonSerializer.Serialize(new { ok = false, problem = new { code, message } }, ProtocolJson.Options));
        else CommandContext.WriteRuntime(context.Error, code + ": " + message);
        return CommandContext.HasErrors;
    }
}
