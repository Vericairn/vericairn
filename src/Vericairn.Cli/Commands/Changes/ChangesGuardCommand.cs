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
        : base("guard", "Install or remove the pre-push hook, or judge Git's proposed updates read-only.")
    {
        var repository = new Option<string?>("--repository") { Description = "Repository resource id." };
        var install = new Option<string?>("--install") { Description = "Install the guard in a matching clone." };
        var remove = new Option<string?>("--remove") { Description = "Remove this estate's guard and restore any retained hook." };
        var inventoryOnly = new Option<bool>("--inventory-only")
        {
            Description = "With --remove, forget an absent additional clone. This verifies nothing about the former checkout or hook.",
        };
        var keep = new Option<bool>("--keep-existing") { Description = "Run the verified saved copy of the current pre-push hook after the guard passes. The hook sees the saved copy's path as its name. Adapt hooks that depend on their own name or location." };
        var workspace = new Option<bool>("--workspace") { Description = "Refuse a push from a managed workspace." };
        var savedHook = new Option<string?>("--run-saved-hook") { Hidden = true };
        var savedInput = new Option<string?>("--saved-hook-input") { Hidden = true };
        var savedShell = new Option<string?>("--saved-hook-shell") { Hidden = true };
        var savedConversion = new Option<string?>("--saved-hook-conversion") { Hidden = true };
        var remoteName = new Argument<string?>("remote-name") { Arity = ArgumentArity.ZeroOrOne, Description = "Remote name supplied by Git." };
        var remoteAddress = new Argument<string?>("remote-address") { Arity = ArgumentArity.ZeroOrOne, Description = "Remote address supplied by Git." };
        Options.Add(repository);
        Options.Add(install);
        Options.Add(remove);
        Options.Add(inventoryOnly);
        Options.Add(keep);
        Options.Add(workspace);
        Options.Add(savedHook);
        Options.Add(savedInput);
        Options.Add(savedShell);
        Options.Add(savedConversion);
        Arguments.Add(remoteName);
        Arguments.Add(remoteAddress);
        Validators.Add(result =>
        {
            bool installing = result.GetValue(install) is not null;
            bool removing = result.GetValue(remove) is not null;
            bool inWorkspace = result.GetValue(workspace);
            string? resource = result.GetValue(repository);
            bool hasRemote = result.GetValue(remoteName) is not null || result.GetValue(remoteAddress) is not null;
            bool chaining = result.GetValue(savedHook) is not null;
            string? shell = result.GetValue(savedShell);
            string? conversion = result.GetValue(savedConversion);
            if ((shell is not null || conversion is not null) && (!chaining || !OperatingSystem.IsWindows()
                || shell is null || conversion is null || conversion != "unset" && !conversion.StartsWith("set:", StringComparison.Ordinal)))
                result.AddError("A Windows saved-hook invocation needs its Git shell and original argument conversion setting.");
            else if (chaining != (result.GetValue(savedInput) is not null) || chaining && (installing || removing || inWorkspace))
                result.AddError("A saved hook invocation needs its running shim and input paths.");
            else if (installing && removing || inWorkspace && (installing || removing || resource is not null))
                result.AddError("Choose one mode: --install, --remove, --workspace, or a Git hook invocation.");
            else if ((installing || removing) && hasRemote)
                result.AddError("Use a clone path with --install or --remove. Git's remote arguments apply to the hook.");
            else if (result.GetValue(keep) && !installing)
                result.AddError("--keep-existing requires --install.");
            else if (result.GetValue(inventoryOnly) && !removing)
                result.AddError("--inventory-only requires --remove.");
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
                return new GuardManagement(context).Remove(root, resource, path, json, result.GetValue(inventoryOnly));
            string? name = result.GetValue(remoteName);
            if (string.IsNullOrWhiteSpace(resource) || string.IsNullOrWhiteSpace(name)
                || result.GetValue(remoteAddress) is not { Length: > 0 } address)
                return Refuse(context, json, "guard.unavailable", "The hook needs its repository resource and Git's two remote arguments. Check it with vericairn doctor.");
            string directory = Directory.GetCurrentDirectory();
            int verdict = Judge(context, json, TimeSpan.FromMinutes(5), token =>
            {
                using EstateService service = EstateService.OpenReadOnly(root);
                using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
                return service.ChangesGuard(resource, directory, address, GitPrePushUpdates.Read(input), token);
            });
            if (verdict != CommandContext.Clean || result.GetValue(savedHook) is not string shim || result.GetValue(savedInput) is not string replay)
                return verdict;
            GitPushGuardHooks.WindowsSavedHookLaunch? windowsLaunch = result.GetValue(savedShell) is string shell
                ? new(shell, result.GetValue(savedConversion) is { } value && value != "unset" ? value[4..] : null)
                : null;
            return Chain(context, json, directory, shim, replay, root, resource, name, address, windowsLaunch);
        });
    }

    private static int Chain(CommandContext context, bool json, string directory, string shim, string input, string root,
        string repository, string remoteName, string address, GitPushGuardHooks.WindowsSavedHookLaunch? windowsLaunch)
    {
        try
        {
            ProcessResult result = GitPushGuardHooks.RunSavedHook(directory, shim, input, root, repository, remoteName, address,
                windowsLaunch: windowsLaunch, cancellationToken: context.CancellationToken);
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
