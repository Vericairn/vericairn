// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text;
using System.Text.Json;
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
        var keep = new Option<bool>("--keep-existing") { Description = "Retain and run the clone's current pre-push hook after the guard passes." };
        var workspace = new Option<bool>("--workspace") { Description = "Refuse a push from a managed workspace." };
        var remoteName = new Argument<string?>("remote-name") { Arity = ArgumentArity.ZeroOrOne, Description = "Remote name supplied by Git." };
        var remoteAddress = new Argument<string?>("remote-address") { Arity = ArgumentArity.ZeroOrOne, Description = "Remote address supplied by Git." };
        Options.Add(repository);
        Options.Add(install);
        Options.Add(remove);
        Options.Add(keep);
        Options.Add(workspace);
        Arguments.Add(remoteName);
        Arguments.Add(remoteAddress);
        Validators.Add(result =>
        {
            bool installing = result.GetValue(install) is not null;
            bool removing = result.GetValue(remove) is not null;
            bool inWorkspace = result.GetValue(workspace);
            string? resource = result.GetValue(repository);
            bool hasRemote = result.GetValue(remoteName) is not null || result.GetValue(remoteAddress) is not null;
            if (installing && removing || inWorkspace && (installing || removing || resource is not null))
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
            if (string.IsNullOrWhiteSpace(resource) || string.IsNullOrWhiteSpace(result.GetValue(remoteName))
                || result.GetValue(remoteAddress) is not { Length: > 0 } address)
                return Refuse(context, json, "guard.unavailable", "The hook needs its repository resource and Git's two remote arguments. Check it with vericairn doctor.");
            string directory = Directory.GetCurrentDirectory();
            return Judge(context, json, TimeSpan.FromMinutes(5), token =>
            {
                using EstateService service = EstateService.OpenReadOnly(root);
                using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
                return service.ChangesGuard(resource, directory, address, input, token);
            });
        });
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
